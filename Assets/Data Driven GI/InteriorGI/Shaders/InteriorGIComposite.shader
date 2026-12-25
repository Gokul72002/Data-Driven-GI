Shader "Hidden/InteriorGI/Composite"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            Name "InteriorGI_Composite"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragComposite
            #pragma target 4.5
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/GBufferInput.hlsl"

            struct InteriorGILightData
            {
                float4 positionAndRange;     // xyz = pos, w = range
                float4 forwardAndType;       // xyz = forward, w = type (0 Area, 1 Spot, 2 Point)
                float4 rightAndWidth;        // xyz = right, w = width
                float4 upAndHeight;          // xyz = up, w = height
                float4 colorAndIntensity;    // rgb = color, w = intensity
                float4 giParams;             // x = indirectIntensity, y = bounceIntensity, z = cosOuter, w = spotSoftness
                float4 shadowParams;         // x = castShadows (0/1), y = bias, z = normalBias, w = softness
                float4 shadowAtlasInfo;      // x = smoothShadow, y = barnDoorSlope, z = doubleSided, w = barnDoorLength
                float4 tileScaleBias[6];
                float4x4 shadowMatrices[6];
            };

            StructuredBuffer<InteriorGILightData> _InteriorGILights;
            int _InteriorGILightCount;

            TEXTURE2D_X(_InteriorGI_AOTexture);
            TEXTURE2D(_InteriorGI_ShadowAtlas);
            SAMPLER(sampler_InteriorGI_ShadowAtlas);

            // Up to 2 blended 3D Room Irradiance Volumes per camera view
            TEXTURE3D(_Vol0_L0);
            TEXTURE3D(_Vol0_L1X);
            TEXTURE3D(_Vol0_L1Y);
            TEXTURE3D(_Vol0_L1Z);
            float4x4 _Vol0_WorldToNorm;
            float4 _Vol0_Params; // x = active (0/1), y = edgeBlendNorm, z = indirectBoost, w = contrast
            float4 _Vol0_Dims;   // xyz = grid dims, w = unused

            TEXTURE3D(_Vol1_L0);
            TEXTURE3D(_Vol1_L1X);
            TEXTURE3D(_Vol1_L1Y);
            TEXTURE3D(_Vol1_L1Z);
            float4x4 _Vol1_WorldToNorm;
            float4 _Vol1_Params;
            float4 _Vol1_Dims;

            float4x4 _InteriorGI_InvViewProj;
            float4x4 _InteriorGI_View;
            float4x4 _InteriorGI_GPUProj;
            float4 _InteriorGI_CompositeParams; // x = directAOStrength, y = indirectAOStrength, z = skyAmbientKeep, w = specularBounceStrength
            float4 _InteriorGI_ShadowAtlasTexel; // xy = 1/atlasSize, zw = atlasSize

            // Unified SurfaceBounceGI (reuses depth, normals, GBuffer0, worldPos & color copy in ONE pass!)
            float4 _SBFlags;           // x = activeVolumeCount, y = useNearDetail, z = globalBounceMultiplier
            float4 _SBNearDetailParams; // x = maxDist, y = fadeWidth, z = intensity, w = worldRadius
            float4 _SBNearDetailExtra;  // x = saturation

            TEXTURE3D(_SBVol0_L0); TEXTURE3D(_SBVol0_L1X); TEXTURE3D(_SBVol0_L1Y); TEXTURE3D(_SBVol0_L1Z);
            float4x4 _SBVol0_WorldToNorm;
            float4 _SBVol0_Params; // x = active, y = edgeBlendNorm, z = intensity, w = directionalContrast
            float4 _SBVol0_Extra;  // x = normalOffset, yzw = grid dims

            TEXTURE3D(_SBVol1_L0); TEXTURE3D(_SBVol1_L1X); TEXTURE3D(_SBVol1_L1Y); TEXTURE3D(_SBVol1_L1Z);
            float4x4 _SBVol1_WorldToNorm;
            float4 _SBVol1_Params;
            float4 _SBVol1_Extra;

            TEXTURE3D(_SBVol2_L0); TEXTURE3D(_SBVol2_L1X); TEXTURE3D(_SBVol2_L1Y); TEXTURE3D(_SBVol2_L1Z);
            float4x4 _SBVol2_WorldToNorm;
            float4 _SBVol2_Params;
            float4 _SBVol2_Extra;

            TEXTURE3D(_SBVol3_L0); TEXTURE3D(_SBVol3_L1X); TEXTURE3D(_SBVol3_L1Y); TEXTURE3D(_SBVol3_L1Z);
            float4x4 _SBVol3_WorldToNorm;
            float4 _SBVol3_Params;
            float4 _SBVol3_Extra;

            static const float2 k_SBNearSpiral[6] =
            {
                float2( 1.000,  0.000), float2( 0.500,  0.866), float2(-0.500,  0.866),
                float2(-1.000,  0.000), float2(-0.500, -0.866), float2( 0.500, -0.866)
            };

            static const float2 k_ShadowDiag4[4] =
            {
                float2( 0.7071,  0.7071),
                float2(-0.7071,  0.7071),
                float2(-0.7071, -0.7071),
                float2( 0.7071, -0.7071)
            };

            static const float2 k_ShadowCardinal4[4] =
            {
                float2( 1.0000,  0.0000),
                float2(-1.0000,  0.0000),
                float2( 0.0000,  1.0000),
                float2( 0.0000, -1.0000)
            };

            static const float2 k_ShadowInner4[4] =
            {
                float2( 0.45,  0.00),
                float2(-0.45,  0.00),
                float2( 0.00,  0.45),
                float2( 0.00, -0.45)
            };

            // Deterministic 8-tap Vogel disk used ONLY by Directional penumbra pixels (Step 2 PCSS)
            static const float2 k_DirVogel8[8] =
            {
                float2( 0.2500,  0.0000),
                float2(-0.3193,  0.2921),
                float2( 0.0490, -0.5569),
                float2( 0.4024,  0.5250),
                float2(-0.7429, -0.1046),
                float2( 0.6710, -0.4910),
                float2(-0.2030,  0.8780),
                float2(-0.3910, -0.9204)
            };

            // Dual-output Gather PCF for Directional PCSS: returns visibility AND accumulates occluded blocker depths at zero extra fetch cost
            float SampleShadowBilinearPCFDual(float2 atlasUV, float compareDist, float2 tileMin, float2 tileMax, inout float blockerSum, inout float blockerCount)
            {
                float2 texelSize = _InteriorGI_ShadowAtlasTexel.xy;
                float2 atlasSize = _InteriorGI_ShadowAtlasTexel.zw;
                float2 texelPos = atlasUV * atlasSize - 0.5;
                float2 f = frac(texelPos);

                #if defined(PLATFORM_SUPPORT_GATHER)
                float2 gatherMin = tileMin + texelSize * 0.5;
                float2 gatherMax = tileMax - texelSize * 0.5;
                float2 gatherUV = clamp((floor(texelPos) + 1.0) * texelSize, gatherMin, gatherMax);
                float4 g = GATHER_RED_TEXTURE2D(_InteriorGI_ShadowAtlas, sampler_InteriorGI_ShadowAtlas, gatherUV);
                #else
                float2 baseUV = (floor(texelPos) + 0.5) * texelSize;
                float4 g;
                g.w = SAMPLE_TEXTURE2D_LOD(_InteriorGI_ShadowAtlas, sampler_InteriorGI_ShadowAtlas, clamp(baseUV, tileMin, tileMax), 0).r;
                g.z = SAMPLE_TEXTURE2D_LOD(_InteriorGI_ShadowAtlas, sampler_InteriorGI_ShadowAtlas, clamp(baseUV + float2(texelSize.x, 0.0), tileMin, tileMax), 0).r;
                g.x = SAMPLE_TEXTURE2D_LOD(_InteriorGI_ShadowAtlas, sampler_InteriorGI_ShadowAtlas, clamp(baseUV + float2(0.0, texelSize.y), tileMin, tileMax), 0).r;
                g.y = SAMPLE_TEXTURE2D_LOD(_InteriorGI_ShadowAtlas, sampler_InteriorGI_ShadowAtlas, clamp(baseUV + texelSize, tileMin, tileMax), 0).r;
                #endif

                float4 b = float4(
                    (g.x < compareDist) ? 1.0 : 0.0,
                    (g.y < compareDist) ? 1.0 : 0.0,
                    (g.z < compareDist) ? 1.0 : 0.0,
                    (g.w < compareDist) ? 1.0 : 0.0);
                blockerSum += dot(g, b);
                blockerCount += dot(b, 1.0);

                float4 s = 1.0 - b;
                return lerp(lerp(s.w, s.z, f.x), lerp(s.x, s.y, f.x), f.y);
            }

            // Hardware GatherRed 2x2 Bilinear PCF: 4x fewer texture instructions with identical sub-texel output!
            float SampleShadowBilinearPCF(float2 atlasUV, float compareDist, float2 tileMin, float2 tileMax)
            {
                float2 texelSize = _InteriorGI_ShadowAtlasTexel.xy;
                float2 atlasSize = _InteriorGI_ShadowAtlasTexel.zw;

                float2 texelPos = atlasUV * atlasSize - 0.5;
                float2 f = frac(texelPos);

                #if defined(PLATFORM_SUPPORT_GATHER)
                // GatherRed fetches (0,1)->x, (1,1)->y, (1,0)->z, (0,0)->w around the texel corner
                float2 gatherMin = tileMin + texelSize * 0.5;
                float2 gatherMax = tileMax - texelSize * 0.5;
                float2 gatherUV = clamp((floor(texelPos) + 1.0) * texelSize, gatherMin, gatherMax);
                float4 g = GATHER_RED_TEXTURE2D(_InteriorGI_ShadowAtlas, sampler_InteriorGI_ShadowAtlas, gatherUV);
                float4 s = float4(
                    (compareDist <= g.x) ? 1.0 : 0.0,
                    (compareDist <= g.y) ? 1.0 : 0.0,
                    (compareDist <= g.z) ? 1.0 : 0.0,
                    (compareDist <= g.w) ? 1.0 : 0.0);
                return lerp(lerp(s.w, s.z, f.x), lerp(s.x, s.y, f.x), f.y);
                #else
                float2 baseUV = (floor(texelPos) + 0.5) * texelSize;
                float2 uv00 = clamp(baseUV, tileMin, tileMax);
                float2 uv10 = clamp(baseUV + float2(texelSize.x, 0.0), tileMin, tileMax);
                float2 uv01 = clamp(baseUV + float2(0.0, texelSize.y), tileMin, tileMax);
                float2 uv11 = clamp(baseUV + texelSize, tileMin, tileMax);

                float s00 = (compareDist <= SAMPLE_TEXTURE2D_LOD(_InteriorGI_ShadowAtlas, sampler_InteriorGI_ShadowAtlas, uv00, 0).r) ? 1.0 : 0.0;
                float s10 = (compareDist <= SAMPLE_TEXTURE2D_LOD(_InteriorGI_ShadowAtlas, sampler_InteriorGI_ShadowAtlas, uv10, 0).r) ? 1.0 : 0.0;
                float s01 = (compareDist <= SAMPLE_TEXTURE2D_LOD(_InteriorGI_ShadowAtlas, sampler_InteriorGI_ShadowAtlas, uv01, 0).r) ? 1.0 : 0.0;
                float s11 = (compareDist <= SAMPLE_TEXTURE2D_LOD(_InteriorGI_ShadowAtlas, sampler_InteriorGI_ShadowAtlas, uv11, 0).r) ? 1.0 : 0.0;
                return lerp(lerp(s00, s10, f.x), lerp(s01, s11, f.x), f.y);
                #endif
            }

            // Multi-bounce colored AO approximation (keeps crevices warm/tinted instead of muddy grey)
            half3 AOMultiBounce(half visibility, half3 albedo)
            {
                half3 a =  2.0404h * albedo - 0.3324h;
                half3 b = -4.7951h * albedo + 0.6417h;
                half3 c =  2.7552h * albedo + 0.6903h;
                return max(visibility, ((visibility * a + b) * visibility + c) * visibility);
            }

            // Smooth C1-continuous (cubic) 3D texture lookup using CPU-precomputed dimensions (zero GetDimensions!)
            void SampleVolumeSmooth(
                TEXTURE3D_PARAM(texL0, smp),
                TEXTURE3D(texL1X), TEXTURE3D(texL1Y), TEXTURE3D(texL1Z),
                float3 uvw, float3 texDims,
                out half3 l0, out half3 l1x, out half3 l1y, out half3 l1z)
            {
                float3 tc = uvw * texDims - 0.5;
                float3 f = frac(tc);
                float3 fSmooth = f * f * (3.0 - 2.0 * f);
                float3 smoothUVW = (floor(tc) + fSmooth + 0.5) * rcp(texDims);

                l0  = SAMPLE_TEXTURE3D_LOD(texL0,  smp, smoothUVW, 0).rgb;
                l1x = SAMPLE_TEXTURE3D_LOD(texL1X, smp, smoothUVW, 0).rgb;
                l1y = SAMPLE_TEXTURE3D_LOD(texL1Y, smp, smoothUVW, 0).rgb;
                l1z = SAMPLE_TEXTURE3D_LOD(texL1Z, smp, smoothUVW, 0).rgb;
            }

            // Geomerics non-negative SH evaluation for smooth directional bounce light with crisp plane separation
            half3 EvaluateNonNegativeSH(half3 l0, half3 l1x, half3 l1y, half3 l1z, half3 n, half contrast)
            {
                half3 r0 = max(l0, half3(0, 0, 0));
                half3 r1 = l1x * n.x + l1y * n.y + l1z * n.z;
                half3 lenL1 = sqrt(l1x * l1x + l1y * l1y + l1z * l1z + half(1e-5h));
                half3 q = half(0.5h) * (half(1.0h) + clamp(r1 / lenL1, half(-1.0h), half(1.0h)));
                half3 a = saturate((lenL1 / max(r0, half(1e-4h))) * contrast);
                half3 s = q * q * (half(3.0h) - half(2.0h) * q);
                half3 lobe = pow(max(s, half3(1e-5h, 1e-5h, 1e-5h)), max(contrast, half(0.5h)));
                half3 sh = r0 * (half(1.0h) - a) + r0 * a * (lobe * half(1.65h));
                return max(half3(0, 0, 0), sh);
            }

            float ComputeVolumeWeight(float3 uvw, float edgeBlend)
            {
                if (any(uvw < 0.0) || any(uvw > 1.0))
                    return 0.0;
                float3 d = min(uvw, 1.0 - uvw);
                float minD = min(d.x, min(d.y, d.z));
                return saturate(minD * rcp(max(edgeBlend, 0.02)));
            }

            void EvaluateRoomVolumes(float3 worldPos, half3 normalWS, out half3 outDiffuseGI, out half3 outDominantDir, out half outWeight)
            {
                outDiffuseGI = 0;
                outDominantDir = half3(0, 1, 0);
                outWeight = 0;

                half3 accumGI = 0;
                half3 accumDom = 0;
                float totalW = 0;
                float3 samplePos = worldPos + float3(normalWS) * 0.18;

                if (_Vol0_Params.x > 0.5)
                {
                    float3 uvw = mul(_Vol0_WorldToNorm, float4(samplePos, 1.0)).xyz;
                    float w = ComputeVolumeWeight(uvw, _Vol0_Params.y);
                    if (w > 1e-4)
                    {
                        half3 l0, l1x, l1y, l1z;
                        SampleVolumeSmooth(TEXTURE3D_ARGS(_Vol0_L0, sampler_LinearClamp), _Vol0_L1X, _Vol0_L1Y, _Vol0_L1Z, uvw, max(_Vol0_Dims.xyz, 1.0), l0, l1x, l1y, l1z);

                        half contrast = half(max(_Vol0_Params.w, 0.5));
                        half3 gi = EvaluateNonNegativeSH(l0, l1x, l1y, l1z, normalWS, contrast) * half(_Vol0_Params.z);
                        half3 dom = half3(dot(l1x, half(0.333h)), dot(l1y, half(0.333h)), dot(l1z, half(0.333h)));
                        accumGI += gi * half(w);
                        accumDom += dom * half(w);
                        totalW += w;
                    }
                }

                if (_Vol1_Params.x > 0.5)
                {
                    float3 uvw = mul(_Vol1_WorldToNorm, float4(samplePos, 1.0)).xyz;
                    float w = ComputeVolumeWeight(uvw, _Vol1_Params.y);
                    if (w > 1e-4)
                    {
                        half3 l0, l1x, l1y, l1z;
                        SampleVolumeSmooth(TEXTURE3D_ARGS(_Vol1_L0, sampler_LinearClamp), _Vol1_L1X, _Vol1_L1Y, _Vol1_L1Z, uvw, max(_Vol1_Dims.xyz, 1.0), l0, l1x, l1y, l1z);

                        half contrast = half(max(_Vol1_Params.w, 0.5));
                        half3 gi = EvaluateNonNegativeSH(l0, l1x, l1y, l1z, normalWS, contrast) * half(_Vol1_Params.z);
                        half3 dom = half3(dot(l1x, half(0.333h)), dot(l1y, half(0.333h)), dot(l1z, half(0.333h)));
                        accumGI += gi * half(w);
                        accumDom += dom * half(w);
                        totalW += w;
                    }
                }

                if (totalW > 1e-4)
                {
                    outDiffuseGI = accumGI * half(rcp(max(totalW, 1.0)));
                    half domLen = length(accumDom);
                    outDominantDir = (domLen > half(1e-4h)) ? (accumDom / domLen) : half3(0, 1, 0);
                    outWeight = half(saturate(totalW));
                }
            }

            int SelectCubeFace(float3 dir)
            {
                float3 ad = abs(dir);
                if (ad.x >= ad.y && ad.x >= ad.z)
                    return dir.x > 0.0 ? 0 : 1;
                if (ad.y >= ad.x && ad.y >= ad.z)
                    return dir.y > 0.0 ? 2 : 3;
                return dir.z > 0.0 ? 4 : 5;
            }

            half SampleCachedShadow(InteriorGILightData l, float3 worldPos, float3 normalWS)
            {
                if (l.shadowParams.x < 0.5)
                    return 1.0h;

                float3 lightPos = l.positionAndRange.xyz;
                float range = max(l.positionAndRange.w, 0.01);
                float invRange = rcp(range);
                float3 lightDir = normalize(lightPos - worldPos);
                float NdotLShadow = saturate(dot(normalWS, lightDir));

                float normalBiasMeters = l.shadowParams.z * lerp(1.25, 0.45, NdotLShadow);
                float3 biasedWS = worldPos + normalWS * normalBiasMeters;
                float3 fromLight = biasedWS - lightPos;
                float dist01 = length(fromLight) * invRange;
                if (dist01 >= 1.0)
                    return 0.0h;

                int face = 0;
                if (l.forwardAndType.w > 1.5)
                    face = SelectCubeFace(fromLight);

                float4 clipPos = mul(l.shadowMatrices[face], float4(biasedWS, 1.0));
                if (clipPos.w <= 1e-4)
                    return 1.0h;

                float2 uv = (clipPos.xy * rcp(clipPos.w)) * 0.5 + 0.5;
                if (uv.x <= 0.001 || uv.x >= 0.999 || uv.y <= 0.001 || uv.y >= 0.999)
                    return (l.forwardAndType.w >= 0.5 && l.forwardAndType.w < 1.5) ? 0.0h : 1.0h;

                float4 sb = l.tileScaleBias[face];
                float texel = _InteriorGI_ShadowAtlasTexel.x;
                float2 tileMin = sb.zw + texel * 1.5;
                float2 tileMax = sb.zw + sb.xy - texel * 1.5;
                float2 baseAtlasUV = clamp(uv * sb.xy + sb.zw, tileMin, tileMax);
                float worldBias = l.shadowParams.y * lerp(2.5, 1.0, NdotLShadow);
                float compareDist = dist01 - (worldBias * invRange);

                // Hard Edge Mode: single hardware-gathered 2x2 Bilinear PCF (1 gather op!)
                if (l.shadowAtlasInfo.x < 0.5)
                    return half(SampleShadowBilinearPCF(baseAtlasUV, compareDist, tileMin, tileMax));

                // Smooth Edge Mode: Hierarchical 13-tap Bilinear PCF with 5-tap early-out
                // ~85% of interior pixels (fully lit or deep shadow) finish in just 5 gather ops instead of 13 (or 52!)
                float filterRadius = texel * clamp(1.0 + l.rightAndWidth.w * 1.35 * l.shadowParams.w, 0.75, 4.5);

                float sCenter = SampleShadowBilinearPCF(baseAtlasUV, compareDist, tileMin, tileMax);
                float diagSum = 0.0;
                [unroll]
                for (int d = 0; d < 4; d++)
                {
                    float2 tapUV = clamp(baseAtlasUV + k_ShadowDiag4[d] * filterRadius, tileMin, tileMax);
                    diagSum += SampleShadowBilinearPCF(tapUV, compareDist, tileMin, tileMax);
                }

                float probeSum = sCenter + diagSum;
                if (probeSum >= 4.999) return 1.0h;
                if (probeSum <= 0.001) return 0.0h;

                // Penumbra pixel only: complete the full deterministic 13-tap filter (zero stipple noise!)
                float shadowSum = sCenter * 1.5 + diagSum * 0.85;
                float weightSum = 1.5 + 4.0 * 0.85;

                [unroll]
                for (int i = 0; i < 4; i++)
                {
                    float2 tapUV = clamp(baseAtlasUV + k_ShadowInner4[i] * filterRadius, tileMin, tileMax);
                    shadowSum += SampleShadowBilinearPCF(tapUV, compareDist, tileMin, tileMax) * 1.25;
                    weightSum += 1.25;
                }

                [unroll]
                for (int c = 0; c < 4; c++)
                {
                    float2 tapUV = clamp(baseAtlasUV + k_ShadowCardinal4[c] * filterRadius, tileMin, tileMax);
                    shadowSum += SampleShadowBilinearPCF(tapUV, compareDist, tileMin, tileMax) * 0.85;
                    weightSum += 0.85;
                }

                return half(shadowSum * rcp(weightSum));
            }

            half SampleDirectionalShadowPCSS(InteriorGILightData l, float3 worldPos, float3 normalWS, float NdotL, float2 pixelCoord)
            {
                if (l.shadowParams.x < 0.5)
                    return 1.0h;

                float3 sunRayDir = normalize(l.forwardAndType.xyz);
                float orthoDepthSpan = max(l.positionAndRange.w, 1e-4);
                float orthoMinZ = l.shadowAtlasInfo.w;
                float worldTexelSize = max(l.rightAndWidth.w, 1e-4);

                // World-texel-scaled slope normal bias (zero shadow acne, zero peter-panning)
                float slope = sqrt(saturate(1.0 - NdotL * NdotL));
                float normalBiasMeters = worldTexelSize * (l.shadowParams.z * 16.0) * slope;
                float3 biasedWS = worldPos + normalWS * normalBiasMeters;

                // Cross-platform linear [0, 1] orthographic depth (Safeguard #1 — never relies on raw clipPos.z)
                float projDepth = dot(biasedWS - l.positionAndRange.xyz, sunRayDir);
                float receiverDepth = (projDepth - orthoMinZ) * rcp(orthoDepthSpan);
                if (receiverDepth <= 0.0 || receiverDepth >= 1.0)
                    return 1.0h;

                float4 clipPos = mul(l.shadowMatrices[0], float4(biasedWS, 1.0));
                if (clipPos.w <= 1e-4)
                    return 1.0h;

                float2 uv = (clipPos.xy * rcp(clipPos.w)) * 0.5 + 0.5;
                if (any(uv <= 0.0) || any(uv >= 1.0))
                    return 1.0h;

                float4 sb = l.tileScaleBias[0];
                float texel = _InteriorGI_ShadowAtlasTexel.x;
                // Strict 1-texel inner inset so 2x2 Gather never bleeds across neighboring atlas tiles
                float2 tileMin = sb.zw + texel;
                float2 tileMax = sb.zw + sb.xy - texel;
                float2 baseAtlasUV = clamp(uv * sb.xy + sb.zw, tileMin, tileMax);

                float receiverDepthBiased = receiverDepth - (l.shadowParams.y * rcp(orthoDepthSpan));

                // Hard mode: single hardware-gathered 2x2 bilinear PCF
                if (l.shadowAtlasInfo.x < 0.5)
                    return half(SampleShadowBilinearPCF(baseAtlasUV, receiverDepthBiased, tileMin, tileMax));

                // Smooth mode: 5-tap hierarchical early-out with zero-extra-fetch blocker accumulation
                float sunAngularScale = max(0.1, l.upAndHeight.w * l.shadowParams.w);
                float searchRadius = texel * clamp(2.0 * sunAngularScale, 1.5, 6.0);

                float blockerSum = 0.0;
                float blockerCount = 0.0;
                float sCenter = SampleShadowBilinearPCFDual(baseAtlasUV, receiverDepthBiased, tileMin, tileMax, blockerSum, blockerCount);
                float diagSum = 0.0;

                [unroll]
                for (int d = 0; d < 4; d++)
                {
                    float2 tapUV = clamp(baseAtlasUV + k_ShadowDiag4[d] * searchRadius, tileMin, tileMax);
                    diagSum += SampleShadowBilinearPCFDual(tapUV, receiverDepthBiased, tileMin, tileMax, blockerSum, blockerCount);
                }

                float probeSum = sCenter + diagSum;
                if (probeSum >= 4.999) return 1.0h;
                if (probeSum <= 0.001) return 0.0h;

                // Penumbra pixel only: scale-independent blocker distance converted to tile UV radius (capped at 8 texels)
                float avgBlockerDepth = (blockerCount > 0.5) ? (blockerSum / blockerCount) : receiverDepthBiased;
                float blockerDistM = max(0.0, receiverDepthBiased - avgBlockerDepth) * orthoDepthSpan;
                float orthoHalfWidth = max(l.shadowAtlasInfo.z, 0.5);
                float penumbraWorld = blockerDistM * (0.045 * sunAngularScale);
                float filterRadius = penumbraWorld * rcp(2.0 * orthoHalfWidth) * sb.x;
                filterRadius = clamp(filterRadius, texel * 0.75, texel * 8.0);

                float angle = InterleavedGradientNoise(pixelCoord, 0) * 6.2831853;
                float sa, ca;
                sincos(angle, sa, ca);
                float2x2 rotMat = float2x2(ca, -sa, sa, ca);

                float shadowSum = sCenter * 1.5;
                float weightSum = 1.5;

                [unroll]
                for (int v = 0; v < 8; v++)
                {
                    float2 offset = mul(rotMat, k_DirVogel8[v]) * filterRadius;
                    float2 tapUV = clamp(baseAtlasUV + offset, tileMin, tileMax);
                    shadowSum += SampleShadowBilinearPCF(tapUV, receiverDepthBiased, tileMin, tileMax);
                    weightSum += 1.0;
                }

                return half(shadowSum * rcp(weightSum));
            }

            // Lightweight short-range Screen-Space Contact Shadows (Directional only; strictly gated by Safeguards #1-#4)
            half EvaluateDirectionalContactShadow(float3 worldPos, float3 normalWS, float3 L, float contactLength, float2 pixelCoord)
            {
                // Skip during low-res SurfaceBounceVolume cubemap probe captures (16x16 / 32x32)
                if (_ScreenParams.x < 128.0)
                    return 1.0h;

                float3 originVS = mul(_InteriorGI_View, float4(worldPos, 1.0)).xyz;
                float eyeDepth = -originVS.z;
                if (eyeDepth <= 0.05 || eyeDepth >= 25.0)
                    return 1.0h;

                float distFade = 1.0 - smoothstep(18.0, 25.0, eyeDepth);
                if (distFade <= 1e-4)
                    return 1.0h;

                // Slight normal nudge prevents grazing self-intersection acne
                float3 startWS = worldPos + normalWS * (0.004 + 0.0012 * eyeDepth);
                float3 startVS = mul(_InteriorGI_View, float4(startWS, 1.0)).xyz;
                float3 dirVS = normalize(mul((float3x3)_InteriorGI_View, L));

                const int kSteps = 8;
                float stepLen = contactLength * rcp(float(kSteps));
                float thickness = clamp(contactLength * 0.18, 0.025, 0.12);
                float jitter = InterleavedGradientNoise(pixelCoord, 1);

                half occlusion = 0.0h;
                [unroll]
                for (int i = 0; i < kSteps; i++)
                {
                    float t = (float(i) + jitter) * stepLen;
                    float3 rayPosVS = startVS + dirVS * t;
                    float rayEyeDepth = -rayPosVS.z;
                    if (rayEyeDepth <= 0.05)
                        break;

                    float4 rayClip = mul(_InteriorGI_GPUProj, float4(rayPosVS, 1.0));
                    if (rayClip.w <= 1e-4)
                        break;

                    float2 rayUV = (rayClip.xy * rcp(rayClip.w)) * 0.5 + 0.5;
                    if (any(rayUV <= 0.0) || any(rayUV >= 1.0))
                        break;

                    float rawDepth = SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture, sampler_PointClamp, rayUV, 0).r;
                    float sceneEyeDepth = LinearEyeDepth(rawDepth, _ZBufferParams);
                    float delta = rayEyeDepth - sceneEyeDepth;

                    // Tight anti-halo thickness test
                    if (delta > 0.002 && delta < thickness)
                    {
                        float2 edge = min(rayUV, 1.0 - rayUV);
                        float edgeFade = smoothstep(0.0, 0.05, min(edge.x, edge.y));
                        float hitFade = 1.0 - smoothstep(0.65, 1.0, float(i + 1) * rcp(float(kSteps)));
                        occlusion = half(edgeFade * hitFade * distFade);
                        break;
                    }
                }

                return 1.0h - occlusion;
            }

            half3 EvaluateDirectionalLight(InteriorGILightData l, float3 worldPos, float3 normalWS, float3 viewDirWS, BRDFData brdf, float2 pixelCoord)
            {
                float3 L = normalize(-l.forwardAndType.xyz);
                float NdotL = saturate(dot(normalWS, L));
                if (NdotL <= 0.0)
                    return 0;

                half shadow = SampleDirectionalShadowPCSS(l, worldPos, normalWS, NdotL, pixelCoord);
                if (shadow <= half(1e-4h))
                    return 0;

                // Optional short-range SSCS strictly gated to lit, partially/fully visible pixels
                if (l.giParams.z > 0.5 && l.giParams.w > 0.001 && shadow > half(0.05h))
                {
                    half contactShadow = EvaluateDirectionalContactShadow(worldPos, normalWS, L, l.giParams.w, pixelCoord);
                    shadow *= contactShadow;
                    if (shadow <= half(1e-4h))
                        return 0;
                }

                half3 radiance = half3(l.colorAndIntensity.rgb) * half(l.colorAndIntensity.w) * shadow;
                half3 diffuseTerm = brdf.diffuse * half(NdotL);

                float grazingFade = smoothstep(0.02, 0.18, NdotL);
                half specStrength = min(DirectBRDFSpecular(brdf, normalWS, L, viewDirWS), half(8.0h));
                half3 specTerm = brdf.specular * specStrength * half(NdotL * grazingFade);

                return (diffuseTerm + specTerm) * radiance;
            }

            half3 EvaluateDirectLight(InteriorGILightData l, float3 worldPos, float3 normalWS, float3 viewDirWS, BRDFData brdf, float2 pixelCoord)
            {
                // Isolated Directional Sun/Moon path (parallel rays, zero distance attenuation, contact-hardening PCSS)
                if (l.forwardAndType.w > 2.5)
                    return EvaluateDirectionalLight(l, worldPos, normalWS, viewDirWS, brdf, pixelCoord);

                float3 lightPos = l.positionAndRange.xyz;
                float range = max(l.positionAndRange.w, 0.01);
                float3 centerToPos = worldPos - lightPos;
                float centerDistSq = dot(centerToPos, centerToPos);
                // Fast squared-distance range early-out before sqrt / shaping
                if (centerDistSq >= range * range)
                    return 0;

                float3 fwd = normalize(l.forwardAndType.xyz);
                float3 right = l.rightAndWidth.xyz;
                float3 up = l.upAndHeight.xyz;
                float halfW = l.rightAndWidth.w * 0.5;
                float halfH = l.upAndHeight.w * 0.5;
                float lType = l.forwardAndType.w;

                // Early-out behind single-sided AreaRect BEFORE representative-point math!
                float planeDist = 0.0;
                float horizon = 1.0;
                if (lType < 0.5)
                {
                    planeDist = dot(centerToPos, fwd);
                    horizon = l.shadowAtlasInfo.z > 0.5 ? 1.0 : smoothstep(-0.08, 0.12, planeDist);
                    if (horizon <= 1e-4)
                        return 0;
                }

                // Closest-point emitter position for diffuse
                float3 emitPos = lightPos;
                if (lType < 0.5) // AreaRect
                {
                    float lx = clamp(dot(centerToPos, right), -halfW, halfW);
                    float ly = clamp(dot(centerToPos, up), -halfH, halfH);
                    emitPos = lightPos + right * lx + up * ly;
                }

                float3 toLight = emitPos - worldPos;
                float distSq = dot(toLight, toLight);
                float invDist = rsqrt(max(distSq, 1e-6));
                float3 L = toLight * invDist;

                float NdotL = saturate(dot(normalWS, L));
                if (NdotL <= 0.0)
                    return 0;

                // Energy-conserving inverse-square falloff with smooth range windowing (d2*d2 replaces pow!)
                float dist01 = saturate(sqrt(centerDistSq) * rcp(range));
                float d2 = dist01 * dist01;
                float rangeFade = saturate(1.0 - d2 * d2);
                rangeFade *= rangeFade;
                float atten = rangeFade * rcp(max(distSq + 0.15, 0.15));

                if (lType < 0.5) // AreaRect barn-door shaping
                {
                    float emitterCos = l.shadowAtlasInfo.z > 0.5 ? abs(dot(-L, fwd)) : saturate(dot(-L, fwd));
                    float emitterShape = lerp(0.25, 1.0, emitterCos);

                    float absPlaneDist = abs(planeDist);
                    float localX = abs(dot(centerToPos, right));
                    float localY = abs(dot(centerToPos, up));
                    float maxExtentX = halfW + absPlaneDist * l.shadowAtlasInfo.y;
                    float maxExtentY = halfH + absPlaneDist * l.shadowAtlasInfo.y;
                    float softMargin = max(0.12, absPlaneDist * l.giParams.w * 0.65);

                    float barnX = 1.0 - smoothstep(maxExtentX - softMargin, maxExtentX + softMargin, localX);
                    float barnY = 1.0 - smoothstep(maxExtentY - softMargin, maxExtentY + softMargin, localY);
                    atten *= horizon * emitterShape * barnX * barnY;
                }
                else if (lType < 1.5) // Spot cone shaping
                {
                    float cosTheta = dot(-L, fwd);
                    float cosOuter = l.giParams.z;
                    float cosInner = lerp(cosOuter, 1.0, saturate(l.giParams.w));
                    atten *= smoothstep(cosOuter, cosInner, cosTheta);
                }

                if (atten <= 1e-4)
                    return 0;

                half shadow = SampleCachedShadow(l, worldPos, normalWS);
                if (shadow <= half(1e-4h))
                    return 0;

                // Representative-point specular ONLY computed for visible, lit, unshadowed pixels!
                float3 refl = reflect(-viewDirWS, normalWS);
                float3 specTargetPos = emitPos;
                if (lType < 0.5) // AreaRect
                {
                    float denom = dot(refl, fwd);
                    if (abs(denom) > 1e-4)
                    {
                        float t = dot(lightPos - worldPos, fwd) * rcp(denom);
                        float3 hit = worldPos + refl * max(t, 0.0);
                        float3 hOff = hit - lightPos;
                        specTargetPos = lightPos + right * clamp(dot(hOff, right), -halfW, halfW) + up * clamp(dot(hOff, up), -halfH, halfH);
                    }
                }
                else
                {
                    float3 Lc = lightPos - worldPos;
                    float3 centerToRay = dot(Lc, refl) * refl - Lc;
                    float lenCTR = length(centerToRay);
                    specTargetPos = lightPos + centerToRay * saturate(halfW * rcp(max(lenCTR, 1e-4)));
                }

                half3 radiance = half3(l.colorAndIntensity.rgb) * half(l.colorAndIntensity.w * atten) * shadow;
                half3 diffuseTerm = brdf.diffuse * half(NdotL);

                float3 specL = normalize(specTargetPos - worldPos);
                float specNdotL = saturate(dot(normalWS, specL));
                float grazingFade = smoothstep(0.02, 0.18, NdotL);
                half specStrength = min(DirectBRDFSpecular(brdf, normalWS, specL, viewDirWS), half(8.0h));
                half3 specTerm = brdf.specular * specStrength * half(specNdotL * grazingFade);

                return (diffuseTerm + specTerm) * radiance;
            }

            half3 BoostSBSaturation(half3 rgb, half sat)
            {
                half luma = dot(rgb, half3(0.2126h, 0.7152h, 0.0722h));
                return max(half3(0, 0, 0), lerp(luma.xxx, rgb, sat));
            }

            float ComputeSBBoxEdgeWeight(float3 uvw, float edgeBlend)
            {
                if (any(uvw <= 0.0) || any(uvw >= 1.0))
                    return 0.0;
                float3 d = min(uvw, 1.0 - uvw);
                float minD = min(d.x, min(d.y, d.z));
                return smoothstep(0.0, max(edgeBlend, 0.02), minD);
            }

            half3 EvalSBBounceSH(half3 l0, half3 l1x, half3 l1y, half3 l1z, half3 n, half contrast)
            {
                half3 r0 = max(l0, half3(0, 0, 0));
                half3 r1 = l1x * n.x + l1y * n.y + l1z * n.z;
                half3 lenL1 = sqrt(l1x * l1x + l1y * l1y + l1z * l1z + half(1e-5h));
                half3 q = half(0.5h) * (half(1.0h) + clamp(r1 / lenL1, half(-1.0h), half(1.0h)));
                half3 a = saturate((lenL1 / max(r0, half(1e-4h))) * contrast);
                half3 s = q * q * (half(3.0h) - half(2.0h) * q);
                half3 lobe = pow(max(s, half3(1e-5h, 1e-5h, 1e-5h)), max(contrast * half(0.92h), half(0.5h)));
                half3 sh = r0 * (half(1.0h) - a * half(0.82h)) + r0 * a * (lobe * half(1.88h));
                return max(half3(0, 0, 0), sh);
            }

            bool IsNearAnySBVolume(float3 worldPos)
            {
                if (_SBVol0_Params.x > 0.5)
                {
                    float3 uvw = mul(_SBVol0_WorldToNorm, float4(worldPos, 1.0)).xyz;
                    if (all(uvw >= -0.20) && all(uvw <= 1.20)) return true;
                }
                if (_SBVol1_Params.x > 0.5)
                {
                    float3 uvw = mul(_SBVol1_WorldToNorm, float4(worldPos, 1.0)).xyz;
                    if (all(uvw >= -0.20) && all(uvw <= 1.20)) return true;
                }
                if (_SBVol2_Params.x > 0.5)
                {
                    float3 uvw = mul(_SBVol2_WorldToNorm, float4(worldPos, 1.0)).xyz;
                    if (all(uvw >= -0.20) && all(uvw <= 1.20)) return true;
                }
                if (_SBVol3_Params.x > 0.5)
                {
                    float3 uvw = mul(_SBVol3_WorldToNorm, float4(worldPos, 1.0)).xyz;
                    if (all(uvw >= -0.20) && all(uvw <= 1.20)) return true;
                }
                return false;
            }

            half3 EvaluateSBNearCameraBounce(float2 uv, float3 centerPosWS, half3 centerN, float linearEyeDepth)
            {
                float maxDist = _SBNearDetailParams.x;
                float fadeWidth = max(_SBNearDetailParams.y, 0.1);
                float distFade = 1.0 - smoothstep(max(0.0, maxDist - fadeWidth), maxDist, linearEyeDepth);
                if (distFade <= 1e-4)
                    return 0;

                float worldRadius = _SBNearDetailParams.w;
                float worldRadiusMax = worldRadius * 1.4;
                float invWorldRadiusMax = rcp(max(worldRadiusMax, 0.01));
                float worldRadiusMaxSq = worldRadiusMax * worldRadiusMax;
                float projScale = max(abs(_InteriorGI_GPUProj[1][1]), 0.5);
                float uvRadius = clamp((worldRadius * projScale) / max(linearEyeDepth * 2.0, 0.15), 0.008, 0.14);

                half3 bounceSum = 0;
                half weightSum = 0;

                [unroll]
                for (int i = 0; i < 6; i++)
                {
                    float2 dir = k_SBNearSpiral[i];
                    [unroll]
                    for (int step = 1; step <= 2; step++)
                    {
                        float fracR = (step == 1) ? 0.45 : 0.90;
                        float2 sUV = uv + dir * (uvRadius * fracR);
                        if (any(sUV <= 0.002) || any(sUV >= 0.998))
                            continue;

                        float sDepth = SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture, sampler_PointClamp, sUV, 0).r;
                        #if UNITY_REVERSED_Z
                        if (sDepth <= 1e-5) continue;
                        #else
                        if (sDepth >= 0.99999) continue;
                        #endif

                        float3 sPosWS = ComputeWorldSpacePosition(sUV, sDepth, _InteriorGI_InvViewProj);
                        float3 delta = sPosWS - centerPosWS;
                        float dSq = dot(delta, delta);
                        if (dSq <= 0.0004 || dSq >= worldRadiusMaxSq)
                            continue;

                        float invD = rsqrt(dSq);
                        float dLen = dSq * invD;
                        half3 toSample = half3(delta * invD);
                        half recvCos = saturate(dot(centerN, toSample) - half(0.04h));
                        if (recvCos <= half(1e-4h))
                            continue;

                        uint2 sCoord = uint2(clamp(sUV * _ScreenParams.xy, float2(0, 0), _ScreenParams.xy - 1.0));
                        half3 sN = half3(UnpackGBuffers(sCoord).normalWS);
                        half emitCos = saturate(dot(sN, -toSample) * half(0.85h) + half(0.15h));

                        half distNorm = half(saturate(dLen * invWorldRadiusMax));
                        half prox = (half(1.0h) - distNorm);
                        half silhouetteFade = half(1.0h) - smoothstep(half(0.62h), half(0.98h), distNorm);
                        half w = recvCos * emitCos * (prox * prox) * silhouetteFade;

                        half3 sCol = min(SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, sUV, 0).rgb, half3(8.0h, 8.0h, 8.0h));
                        bounceSum += sCol * w;
                        weightSum += w;
                    }
                }

                if (weightSum <= half(1e-4h))
                    return 0;

                half3 nearRGB = BoostSBSaturation(bounceSum * half(0.2h), half(max(_SBNearDetailExtra.x, 0.0)));
                return nearRGB * half(_SBNearDetailParams.z * distFade);
            }

            #define EVAL_UNIFIED_SB_VOL(idx) \
            if (_SBVol##idx##_Params.x > 0.5) \
            { \
                float3 uvw = mul(_SBVol##idx##_WorldToNorm, float4(worldPos + float3(normalWS) * _SBVol##idx##_Extra.x, 1.0)).xyz; \
                float w = ComputeSBBoxEdgeWeight(uvw, _SBVol##idx##_Params.y); \
                if (w > 1e-4) \
                { \
                    half3 l0, l1x, l1y, l1z; \
                    SampleVolumeSmooth(TEXTURE3D_ARGS(_SBVol##idx##_L0, sampler_LinearClamp), _SBVol##idx##_L1X, _SBVol##idx##_L1Y, _SBVol##idx##_L1Z, uvw, max(_SBVol##idx##_Extra.yzw, 1.0), l0, l1x, l1y, l1z); \
                    accumBounce += EvalSBBounceSH(l0, l1x, l1y, l1z, normalWS, half(_SBVol##idx##_Params.w)) * half(_SBVol##idx##_Params.z * w); \
                    totalWeight += w; \
                } \
            }

            half3 EvaluateUnifiedSurfaceBounce(float2 uv, float3 worldPos, half3 normalWS, float depth, half3 baseColor)
            {
                if (!IsNearAnySBVolume(worldPos))
                    return 0;

                half3 accumBounce = 0;
                float totalWeight = 0.0;

                EVAL_UNIFIED_SB_VOL(0)
                EVAL_UNIFIED_SB_VOL(1)
                EVAL_UNIFIED_SB_VOL(2)
                EVAL_UNIFIED_SB_VOL(3)

                if (totalWeight <= 1e-4)
                    return 0;

                half3 bounceIrradiance = accumBounce * half(rcp(max(totalWeight, 1.0)));

                if (_SBFlags.y > 0.5)
                {
                    float eyeDepth = LinearEyeDepth(depth, _ZBufferParams);
                    if (eyeDepth < _SBNearDetailParams.x)
                    {
                        bounceIrradiance += EvaluateSBNearCameraBounce(uv, worldPos, normalWS, eyeDepth) * half(saturate(totalWeight));
                    }
                }

                return max(half3(0, 0, 0), bounceIrradiance * baseColor);
            }

            half4 FragComposite(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;

                half4 sceneColor = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, uv);
                uint2 pixelCoord = uint2(input.positionCS.xy);
                GBufferData gbuf = UnpackGBuffers(pixelCoord);
                float depth = gbuf.depth;

                #if UNITY_REVERSED_Z
                if (depth <= 1e-5)
                    return sceneColor;
                #else
                if (depth >= 0.99999)
                    return sceneColor;
                #endif

                BRDFData brdf = GBufferDataToBRDFData(gbuf);

                float3 worldPos = ComputeWorldSpacePosition(uv, depth, _InteriorGI_InvViewProj);
                float3 normalWS = normalize(gbuf.normalWS);
                float3 viewDirWS = normalize(_WorldSpaceCameraPos.xyz - worldPos);

                half ao = SAMPLE_TEXTURE2D_X_LOD(_InteriorGI_AOTexture, sampler_LinearClamp, uv, 0).r;
                half directAO = lerp(1.0h, ao, half(_InteriorGI_CompositeParams.x));
                half3 indirectMultiAO = AOMultiBounce(lerp(1.0h, ao, half(_InteriorGI_CompositeParams.y)), gbuf.baseColor);

                // Evaluate 3D Room Volume Indirect + Bounce GI
                half3 roomGI;
                half3 domDir;
                half volWeight;
                EvaluateRoomVolumes(worldPos, half3(normalWS), roomGI, domDir, volWeight);

                half3 baseLighting = sceneColor.rgb;
                // Only evaluate SampleSH when actually inside a volume AND removing sky ambient!
                if (volWeight > half(1e-4h) && _InteriorGI_CompositeParams.z < 0.999)
                {
                    half3 skySH = SampleSH(normalWS);
                    half3 approxSkyTerm = skySH * brdf.diffuse * gbuf.occlusion;
                    half skyRemove = saturate(volWeight) * (1.0h - half(_InteriorGI_CompositeParams.z));
                    baseLighting = max(half3(0, 0, 0), baseLighting - approxSkyTerm * skyRemove);
                }

                // Apply AO to existing scene direct lighting
                half3 finalColor = baseLighting * directAO;

                // Add Room Indirect & Bounce Diffuse + Specular Bounce
                if (volWeight > half(1e-4h))
                {
                    half3 indirectDiffuse = roomGI * brdf.diffuse * indirectMultiAO;

                    half3 H = normalize(domDir + half3(viewDirWS));
                    half NoH = max(saturate(dot(half3(normalWS), H)), half(1e-4h));
                    half fresnel = Pow4(1.0h - saturate(dot(half3(normalWS), half3(viewDirWS))));
                    half specBounce = pow(NoH, lerp(2.0h, 24.0h, gbuf.smoothness)) * lerp(0.08h, 0.45h, gbuf.smoothness);
                    half3 indirectSpec = roomGI * lerp(brdf.specular, half3(1, 1, 1), fresnel * 0.5h) * specBounce * half(_InteriorGI_CompositeParams.w) * ao;

                    finalColor += (indirectDiffuse + indirectSpec) * volWeight;
                }

                // Add Custom Frustum-Culled Direct Lights (AreaRect / Spot / Point / Directional + Cached Soft Shadows)
                half3 customDirect = 0;
                float2 pixelCoordF = float2(pixelCoord);
                for (int i = 0; i < _InteriorGILightCount; i++)
                {
                    customDirect += EvaluateDirectLight(_InteriorGILights[i], worldPos, normalWS, viewDirWS, brdf, pixelCoordF);
                }

                finalColor += customDirect * directAO;

                // Unified SurfaceBounceGI (0 extra fullscreen passes, reuses depth/normal/worldPos/GBuffer0/colorCopy)
                if (_SBFlags.x > 0.5 && _ScreenParams.x >= 128.0)
                {
                    half3 sbBounce = EvaluateUnifiedSurfaceBounce(uv, worldPos, half3(normalWS), depth, gbuf.baseColor);
                    finalColor += sbBounce;
                }

                return half4(finalColor, sceneColor.a);
            }
            ENDHLSL
        }
    }
}
