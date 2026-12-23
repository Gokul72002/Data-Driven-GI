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
                float4 shadowAtlasInfo;      // xy = tile uv scale, zw = unused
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
            float4 _Vol0_Params; // x = active (0/1), y = edgeBlendNorm, z = indirectBoost

            TEXTURE3D(_Vol1_L0);
            TEXTURE3D(_Vol1_L1X);
            TEXTURE3D(_Vol1_L1Y);
            TEXTURE3D(_Vol1_L1Z);
            float4x4 _Vol1_WorldToNorm;
            float4 _Vol1_Params;

            float4x4 _InteriorGI_InvViewProj;
            float4 _InteriorGI_CompositeParams; // x = directAOStrength, y = indirectAOStrength, z = skyAmbientKeep, w = specularBounceStrength
            float4 _InteriorGI_ShadowAtlasTexel; // x = 1/atlasSize

            static const float2 k_ShadowInner4[4] =
            {
                float2( 0.45,  0.00),
                float2(-0.45,  0.00),
                float2( 0.00,  0.45),
                float2( 0.00, -0.45)
            };

            static const float2 k_ShadowOuter8[8] =
            {
                float2( 1.0000,  0.0000),
                float2( 0.7071,  0.7071),
                float2( 0.0000,  1.0000),
                float2(-0.7071,  0.7071),
                float2(-1.0000,  0.0000),
                float2(-0.7071, -0.7071),
                float2( 0.0000, -1.0000),
                float2( 0.7071, -0.7071)
            };

            // Manual 2x2 Bilinear PCF: converts binary depth comparison into a smooth sub-texel gradient (zero stipple noise)
            float SampleShadowBilinearPCF(float2 atlasUV, float compareDist, float2 tileMin, float2 tileMax)
            {
                float2 texelSize = _InteriorGI_ShadowAtlasTexel.xy;
                float2 atlasSize = _InteriorGI_ShadowAtlasTexel.zw;

                float2 texelPos = atlasUV * atlasSize - 0.5;
                float2 f = frac(texelPos);
                float2 baseUV = (floor(texelPos) + 0.5) * texelSize;

                float2 uv00 = clamp(baseUV, tileMin, tileMax);
                float2 uv10 = clamp(baseUV + float2(texelSize.x, 0.0), tileMin, tileMax);
                float2 uv01 = clamp(baseUV + float2(0.0, texelSize.y), tileMin, tileMax);
                float2 uv11 = clamp(baseUV + texelSize, tileMin, tileMax);

                float d00 = SAMPLE_TEXTURE2D_LOD(_InteriorGI_ShadowAtlas, sampler_InteriorGI_ShadowAtlas, uv00, 0).r;
                float d10 = SAMPLE_TEXTURE2D_LOD(_InteriorGI_ShadowAtlas, sampler_InteriorGI_ShadowAtlas, uv10, 0).r;
                float d01 = SAMPLE_TEXTURE2D_LOD(_InteriorGI_ShadowAtlas, sampler_InteriorGI_ShadowAtlas, uv01, 0).r;
                float d11 = SAMPLE_TEXTURE2D_LOD(_InteriorGI_ShadowAtlas, sampler_InteriorGI_ShadowAtlas, uv11, 0).r;

                float s00 = (compareDist <= d00) ? 1.0 : 0.0;
                float s10 = (compareDist <= d10) ? 1.0 : 0.0;
                float s01 = (compareDist <= d01) ? 1.0 : 0.0;
                float s11 = (compareDist <= d11) ? 1.0 : 0.0;

                return lerp(lerp(s00, s10, f.x), lerp(s01, s11, f.x), f.y);
            }

            // Multi-bounce colored AO approximation (keeps crevices warm/tinted instead of muddy grey)
            half3 AOMultiBounce(half visibility, half3 albedo)
            {
                half3 a =  2.0404 * albedo - 0.3324;
                half3 b = -4.7951 * albedo + 0.6417;
                half3 c =  2.7552 * albedo + 0.6903;
                return max(visibility, ((visibility * a + b) * visibility + c) * visibility);
            }

            // Smooth C1-continuous (cubic) 3D texture lookup to eliminate linear grid creases
            void SampleVolumeSmooth(TEXTURE3D_PARAM(texL0, smp), TEXTURE3D(texL1X), TEXTURE3D(texL1Y), TEXTURE3D(texL1Z), float3 uvw, out float3 l0, out float3 l1x, out float3 l1y, out float3 l1z)
            {
                uint w, h, d;
                texL0.GetDimensions(w, h, d);
                float3 texDims = max(float3(w, h, d), 1.0);
                float3 tc = uvw * texDims - 0.5;
                float3 f = frac(tc);
                float3 fSmooth = f * f * (3.0 - 2.0 * f);
                float3 smoothUVW = (floor(tc) + fSmooth + 0.5) / texDims;

                l0  = SAMPLE_TEXTURE3D_LOD(texL0,  smp, smoothUVW, 0).rgb;
                l1x = SAMPLE_TEXTURE3D_LOD(texL1X, smp, smoothUVW, 0).rgb;
                l1y = SAMPLE_TEXTURE3D_LOD(texL1Y, smp, smoothUVW, 0).rgb;
                l1z = SAMPLE_TEXTURE3D_LOD(texL1Z, smp, smoothUVW, 0).rgb;
            }

            // Geomerics non-negative SH evaluation for smooth directional bounce light with crisp plane separation
            half3 EvaluateNonNegativeSH(float3 l0, float3 l1x, float3 l1y, float3 l1z, float3 n, float contrast)
            {
                float3 r0 = max(l0, 0.0);
                float3 r1 = l1x * n.x + l1y * n.y + l1z * n.z;
                float3 lenL1 = sqrt(l1x * l1x + l1y * l1y + l1z * l1z + 1e-6);
                float3 q = 0.5 * (1.0 + clamp(r1 / lenL1, -1.0, 1.0));
                // Clamp linearity to [0, 1] so r0 * (1 - a) never goes negative!
                float3 a = saturate((lenL1 / max(r0, 1e-4)) * contrast);
                float3 lobe = pow(q * q * (3.0 - 2.0 * q), max(contrast, 0.5));
                float3 sh = r0 * (1.0 - a) + r0 * a * (lobe * 1.65);
                return half3(max(0.0, sh));
            }

            float ComputeVolumeWeight(float3 uvw, float edgeBlend)
            {
                if (any(uvw < 0.0) || any(uvw > 1.0))
                    return 0.0;
                float3 d = min(uvw, 1.0 - uvw);
                float minD = min(d.x, min(d.y, d.z));
                return saturate(minD / max(edgeBlend, 0.02));
            }

            void EvaluateRoomVolumes(float3 worldPos, float3 normalWS, out half3 outDiffuseGI, out half3 outDominantDir, out half outWeight)
            {
                outDiffuseGI = 0;
                outDominantDir = half3(0, 1, 0);
                outWeight = 0;

                float3 accumGI = 0;
                float3 accumDom = 0;
                float totalW = 0;

                if (_Vol0_Params.x > 0.5)
                {
                    float3 samplePos0 = worldPos + normalWS * 0.18;
                    float3 uvw = mul(_Vol0_WorldToNorm, float4(samplePos0, 1.0)).xyz;
                    float w = ComputeVolumeWeight(uvw, _Vol0_Params.y);
                    if (w > 1e-4)
                    {
                        float3 l0, l1x, l1y, l1z;
                        SampleVolumeSmooth(TEXTURE3D_ARGS(_Vol0_L0, sampler_LinearClamp), _Vol0_L1X, _Vol0_L1Y, _Vol0_L1Z, uvw, l0, l1x, l1y, l1z);

                        float contrast = max(_Vol0_Params.w, 0.5);
                        half3 gi = EvaluateNonNegativeSH(l0, l1x, l1y, l1z, normalWS, contrast) * _Vol0_Params.z;
                        float3 dom = float3(dot(l1x, 0.333), dot(l1y, 0.333), dot(l1z, 0.333));
                        accumGI += gi * w;
                        accumDom += dom * w;
                        totalW += w;
                    }
                }

                if (_Vol1_Params.x > 0.5)
                {
                    float3 samplePos1 = worldPos + normalWS * 0.18;
                    float3 uvw = mul(_Vol1_WorldToNorm, float4(samplePos1, 1.0)).xyz;
                    float w = ComputeVolumeWeight(uvw, _Vol1_Params.y);
                    if (w > 1e-4)
                    {
                        float3 l0, l1x, l1y, l1z;
                        SampleVolumeSmooth(TEXTURE3D_ARGS(_Vol1_L0, sampler_LinearClamp), _Vol1_L1X, _Vol1_L1Y, _Vol1_L1Z, uvw, l0, l1x, l1y, l1z);

                        float contrast = max(_Vol1_Params.w, 0.5);
                        half3 gi = EvaluateNonNegativeSH(l0, l1x, l1y, l1z, normalWS, contrast) * _Vol1_Params.z;
                        float3 dom = float3(dot(l1x, 0.333), dot(l1y, 0.333), dot(l1z, 0.333));
                        accumGI += gi * w;
                        accumDom += dom * w;
                        totalW += w;
                    }
                }

                if (totalW > 1e-4)
                {
                    outDiffuseGI = half3(accumGI / max(totalW, 1.0));
                    float domLen = length(accumDom);
                    outDominantDir = (domLen > 1e-4) ? half3(accumDom / domLen) : half3(0, 1, 0);
                    outWeight = saturate(totalW);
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

            half SampleCachedShadow(InteriorGILightData l, float3 worldPos, float3 normalWS, float2 pixelCoord)
            {
                if (l.shadowParams.x < 0.5)
                    return 1.0;

                float3 lightPos = l.positionAndRange.xyz;
                float range = max(l.positionAndRange.w, 0.01);
                float3 lightDir = normalize(lightPos - worldPos);
                float NdotLShadow = saturate(dot(normalWS, lightDir));

                // Slope-scaled world-space receiver normal bias (stronger only at grazing angles)
                float normalBiasMeters = l.shadowParams.z * lerp(1.25, 0.45, NdotLShadow);
                float3 biasedWS = worldPos + normalWS * normalBiasMeters;
                float3 fromLight = biasedWS - lightPos;
                float dist01 = length(fromLight) / range;
                if (dist01 >= 1.0)
                    return 0.0;

                int face = 0;
                if (l.forwardAndType.w > 1.5)
                    face = SelectCubeFace(fromLight);

                float4 clipPos = mul(l.shadowMatrices[face], float4(biasedWS, 1.0));
                if (clipPos.w <= 1e-4)
                    return 1.0;

                float2 uv = (clipPos.xy / clipPos.w) * 0.5 + 0.5;
                if (uv.x <= 0.001 || uv.x >= 0.999 || uv.y <= 0.001 || uv.y >= 0.999)
                {
                    // Spot lights clip to 0 outside their cone; AreaRect & Point stay lit at frustum borders
                    return (l.forwardAndType.w >= 0.5 && l.forwardAndType.w < 1.5) ? 0.0 : 1.0;
                }

                float4 sb = l.tileScaleBias[face];
                float2 tileMin = sb.zw + _InteriorGI_ShadowAtlasTexel.x * 1.5;
                float2 tileMax = sb.zw + sb.xy - _InteriorGI_ShadowAtlasTexel.x * 1.5;
                float2 baseAtlasUV = clamp(uv * sb.xy + sb.zw, tileMin, tileMax);
                // Constant world-space bias (meters) divided by range so increasing range NEVER erases 3D object shadows!
                float worldBias = l.shadowParams.y * lerp(2.5, 1.0, NdotLShadow);
                float compareDist = dist01 - (worldBias / range);

                // Hard Edge Mode: crisp single 2x2 Bilinear PCF (anti-aliased, zero noise)
                if (l.shadowAtlasInfo.x < 0.5)
                {
                    return half(SampleShadowBilinearPCF(baseAtlasUV, compareDist, tileMin, tileMax));
                }

                // Smooth Edge Mode: deterministic 13-tap Bilinear PCF (52 comparisons, zero stipple noise)
                float filterRadius = _InteriorGI_ShadowAtlasTexel.x * clamp(1.0 + l.rightAndWidth.w * 1.35 * l.shadowParams.w, 0.75, 4.5);

                float shadowSum = SampleShadowBilinearPCF(baseAtlasUV, compareDist, tileMin, tileMax) * 1.5;
                float weightSum = 1.5;

                [unroll]
                for (int i = 0; i < 4; i++)
                {
                    float2 tapUV = clamp(baseAtlasUV + k_ShadowInner4[i] * filterRadius, tileMin, tileMax);
                    shadowSum += SampleShadowBilinearPCF(tapUV, compareDist, tileMin, tileMax) * 1.25;
                    weightSum += 1.25;
                }

                [unroll]
                for (int j = 0; j < 8; j++)
                {
                    float2 tapUV = clamp(baseAtlasUV + k_ShadowOuter8[j] * filterRadius, tileMin, tileMax);
                    shadowSum += SampleShadowBilinearPCF(tapUV, compareDist, tileMin, tileMax) * 0.85;
                    weightSum += 0.85;
                }

                return half(shadowSum / weightSum);
            }

            half3 EvaluateDirectLight(InteriorGILightData l, float3 worldPos, float3 normalWS, float3 viewDirWS, BRDFData brdf, float2 pixelCoord)
            {
                float3 lightPos = l.positionAndRange.xyz;
                float range = max(l.positionAndRange.w, 0.01);
                float3 centerToPos = worldPos - lightPos;
                float centerDist = length(centerToPos);
                if (centerDist >= range)
                    return 0;

                float3 emitPos = lightPos;
                float3 right = l.rightAndWidth.xyz;
                float3 up = l.upAndHeight.xyz;
                float halfW = l.rightAndWidth.w * 0.5;
                float halfH = l.upAndHeight.w * 0.5;

                // AreaRect closest-point diffuse & representative-point specular
                float3 specTargetPos = lightPos;
                if (l.forwardAndType.w < 0.5) // AreaRect
                {
                    float lx = clamp(dot(centerToPos, right), -halfW, halfW);
                    float ly = clamp(dot(centerToPos, up), -halfH, halfH);
                    emitPos = lightPos + right * lx + up * ly;

                    float3 refl = reflect(-viewDirWS, normalWS);
                    float3 fwd = l.forwardAndType.xyz;
                    float denom = dot(refl, fwd);
                    if (abs(denom) > 1e-4)
                    {
                        float t = dot(lightPos - worldPos, fwd) / denom;
                        float3 hit = worldPos + refl * max(t, 0.0);
                        float3 hOff = hit - lightPos;
                        specTargetPos = lightPos + right * clamp(dot(hOff, right), -halfW, halfW) + up * clamp(dot(hOff, up), -halfH, halfH);
                    }
                    else
                    {
                        specTargetPos = emitPos;
                    }
                }
                else
                {
                    // Soft sphere representative point for Spot/Point specular
                    float3 refl = reflect(-viewDirWS, normalWS);
                    float3 Lc = lightPos - worldPos;
                    float3 centerToRay = dot(Lc, refl) * refl - Lc;
                    float lenCTR = length(centerToRay);
                    specTargetPos = lightPos + centerToRay * saturate(halfW / max(lenCTR, 1e-4));
                }

                float3 toLight = emitPos - worldPos;
                float dist = length(toLight);
                float3 L = toLight / max(dist, 0.001);

                float NdotL = saturate(dot(normalWS, L));
                if (NdotL <= 0.0)
                    return 0;

                // Energy-conserving inverse-square falloff with smooth range windowing
                float dist01 = saturate(centerDist / range);
                float rangeFade = saturate(1.0 - pow(dist01, 4.0));
                rangeFade *= rangeFade;
                float atten = rangeFade / max(dist * dist + 0.15, 0.15);

                // Smooth AreaRect horizon & rectangular barn-door shaping (eliminates hard perpendicular banding)
                if (l.forwardAndType.w < 0.5)
                {
                    float3 fwd = normalize(l.forwardAndType.xyz);
                    float planeDist = dot(centerToPos, fwd);
                    float horizon = l.shadowAtlasInfo.z > 0.5 ? 1.0 : smoothstep(-0.08, 0.12, planeDist);
                    if (horizon <= 1e-4)
                        return 0;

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
                else if (l.forwardAndType.w < 1.5) // Spot cone shaping
                {
                    float3 fwd = normalize(l.forwardAndType.xyz);
                    float3 dirFromEmit = normalize(worldPos - emitPos);
                    float cosTheta = dot(dirFromEmit, fwd);
                    float cosOuter = l.giParams.z;
                    float cosInner = lerp(cosOuter, 1.0, saturate(l.giParams.w));
                    atten *= smoothstep(cosOuter, cosInner, cosTheta);
                }

                if (atten <= 1e-4)
                    return 0;

                half shadow = SampleCachedShadow(l, worldPos, normalWS, pixelCoord);
                if (shadow <= 1e-4)
                    return 0;

                half3 radiance = half3(l.colorAndIntensity.rgb) * half(l.colorAndIntensity.w * atten * shadow);
                half3 diffuseTerm = brdf.diffuse * half(NdotL);

                // Specular using representative point (clamped to prevent grazing-angle firefly noise)
                float3 specL = normalize(specTargetPos - worldPos);
                float specNdotL = saturate(dot(normalWS, specL));
                float grazingFade = smoothstep(0.02, 0.18, NdotL);
                half specStrength = min(DirectBRDFSpecular(brdf, normalWS, specL, viewDirWS), half(8.0));
                half3 specTerm = brdf.specular * specStrength * half(specNdotL * grazingFade);

                return (diffuseTerm + specTerm) * radiance;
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
                EvaluateRoomVolumes(worldPos, normalWS, roomGI, domDir, volWeight);

                // Suppress outdoor skybox SH ambient inside interior rooms while preserving material emission & Unity lights
                half3 skySH = SampleSH(normalWS);
                half3 approxSkyTerm = skySH * brdf.diffuse * gbuf.occlusion;
                half skyRemove = saturate(volWeight) * (1.0h - half(_InteriorGI_CompositeParams.z));
                half3 baseLighting = max(half3(0, 0, 0), sceneColor.rgb - approxSkyTerm * skyRemove);

                // Apply AO to existing scene direct lighting
                half3 finalColor = baseLighting * directAO;

                // Add Room Indirect & Bounce Diffuse + Specular Bounce
                if (volWeight > 1e-4)
                {
                    half3 indirectDiffuse = roomGI * brdf.diffuse * indirectMultiAO;

                    // Subtle glossy bounce reflection aligned with dominant room bounce direction
                    half3 H = normalize(domDir + viewDirWS);
                    half NoH = saturate(dot(normalWS, H));
                    half fresnel = Pow4(1.0h - saturate(dot(normalWS, viewDirWS)));
                    half specBounce = pow(NoH, lerp(2.0h, 24.0h, gbuf.smoothness)) * lerp(0.08h, 0.45h, gbuf.smoothness);
                    half3 indirectSpec = roomGI * lerp(brdf.specular, half3(1, 1, 1), fresnel * 0.5h) * specBounce * half(_InteriorGI_CompositeParams.w) * ao;

                    finalColor += (indirectDiffuse + indirectSpec) * volWeight;
                }

                // Add Custom Frustum-Culled Direct Lights (AreaRect / Spot / Point + Cached Soft Shadows)
                half3 customDirect = 0;
                for (int i = 0; i < _InteriorGILightCount; i++)
                {
                    customDirect += EvaluateDirectLight(_InteriorGILights[i], worldPos, normalWS, viewDirWS, brdf, float2(pixelCoord));
                }

                finalColor += customDirect * directAO;
                return half4(finalColor, sceneColor.a);
            }
            ENDHLSL
        }
    }
}
