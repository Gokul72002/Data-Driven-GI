Shader "Hidden/SurfaceBounceGI/Composite"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest Always
        // Additive HDR blending: zero cost outside volume boxes!
        Blend One One

        Pass
        {
            Name "SurfaceBounceGI_Composite"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragBounce
            #pragma target 4.5
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareNormalsTexture.hlsl"

            TEXTURE2D_X(_GBuffer0);
            float4 _SurfaceBounceFlags; // x = hasGBuffer0 (1 Deferred), y = useNearDetail
            float4 _NearDetailParams;   // x = maxDist, y = fadeWidth, z = intensity, w = worldRadius
            float4 _NearDetailExtra;    // x = saturation
            float4x4 _SurfaceBounce_InvViewProj;
            float4x4 _SurfaceBounce_Proj;

            // Up to 4 active SurfaceBounceVolumes per camera view
            TEXTURE3D(_SBVol0_L0); TEXTURE3D(_SBVol0_L1X); TEXTURE3D(_SBVol0_L1Y); TEXTURE3D(_SBVol0_L1Z);
            float4x4 _SBVol0_WorldToNorm;
            float4 _SBVol0_Params; // x = active, y = edgeBlendNorm, z = intensity, w = directionalContrast
            float4 _SBVol0_Extra;  // x = normalOffset, yzw = grid dims (x, y, z)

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

            static const float2 k_NearSpiral[6] =
            {
                float2( 1.000,  0.000), float2( 0.500,  0.866), float2(-0.500,  0.866),
                float2(-1.000,  0.000), float2(-0.500, -0.866), float2( 0.500, -0.866)
            };

            half3 BoostSaturation(half3 rgb, half sat)
            {
                half luma = dot(rgb, half3(0.2126h, 0.7152h, 0.0722h));
                return max(half3(0, 0, 0), lerp(luma.xxx, rgb, sat));
            }

            float ComputeBoxEdgeWeight(float3 uvw, float edgeBlend)
            {
                if (any(uvw <= 0.0) || any(uvw >= 1.0))
                    return 0.0;
                float3 d = min(uvw, 1.0 - uvw);
                float minD = min(d.x, min(d.y, d.z));
                return smoothstep(0.0, max(edgeBlend, 0.02), minD);
            }

            // C1-smooth cubic trilinear lookup using CPU-precomputed volume dims (avoids GetDimensions per pixel!)
            void SampleSmoothSH(
                TEXTURE3D_PARAM(texL0, smp),
                TEXTURE3D(texL1X), TEXTURE3D(texL1Y), TEXTURE3D(texL1Z),
                float3 uvw, float3 dims,
                out half3 l0, out half3 l1x, out half3 l1y, out half3 l1z)
            {
                float3 tc = uvw * dims - 0.5;
                float3 f = frac(tc);
                float3 fs = f * f * (3.0 - 2.0 * f);
                float3 smoothUVW = (floor(tc) + fs + 0.5) * rcp(dims);

                l0  = SAMPLE_TEXTURE3D_LOD(texL0,  smp, smoothUVW, 0).rgb;
                l1x = SAMPLE_TEXTURE3D_LOD(texL1X, smp, smoothUVW, 0).rgb;
                l1y = SAMPLE_TEXTURE3D_LOD(texL1Y, smp, smoothUVW, 0).rgb;
                l1z = SAMPLE_TEXTURE3D_LOD(texL1Z, smp, smoothUVW, 0).rgb;
            }

            half3 EvalBounceSH(half3 l0, half3 l1x, half3 l1y, half3 l1z, half3 n, half contrast)
            {
                half3 r0 = max(l0, half3(0, 0, 0));
                half3 r1 = l1x * n.x + l1y * n.y + l1z * n.z;
                half3 lenL1 = sqrt(l1x * l1x + l1y * l1y + l1z * l1z + half(1e-5h));
                // Geomerics non-negative SH with subtle wrap for smoother shadow separation & richer color bleed
                half3 q = half(0.5h) * (half(1.0h) + clamp(r1 / lenL1, half(-1.0h), half(1.0h)));
                half3 a = saturate((lenL1 / max(r0, half(1e-4h))) * contrast);
                half3 s = q * q * (half(3.0h) - half(2.0h) * q);
                half3 lobe = pow(max(s, half3(1e-5h, 1e-5h, 1e-5h)), max(contrast * half(0.92h), half(0.5h)));
                half3 sh = r0 * (half(1.0h) - a * half(0.82h)) + r0 * a * (lobe * half(1.88h));
                return max(half3(0, 0, 0), sh);
            }

            // High-detail real-time near-camera screen-space color bounce (distance-gated by _NearDetailParams.x)
            half3 EvaluateNearCameraBounce(float2 uv, float3 centerPosWS, half3 centerN, float linearEyeDepth)
            {
                float maxDist = _NearDetailParams.x;
                float fadeWidth = max(_NearDetailParams.y, 0.1);
                float distFade = 1.0 - smoothstep(max(0.0, maxDist - fadeWidth), maxDist, linearEyeDepth);
                if (distFade <= 1e-4)
                    return 0;

                float worldRadius = _NearDetailParams.w;
                float worldRadiusMax = worldRadius * 1.4;
                float invWorldRadiusMax = rcp(max(worldRadiusMax, 0.01));
                float worldRadiusMaxSq = worldRadiusMax * worldRadiusMax;
                float projScale = max(abs(_SurfaceBounce_Proj[1][1]), 0.5);
                float uvRadius = clamp((worldRadius * projScale) / max(linearEyeDepth * 2.0, 0.15), 0.008, 0.14);

                half3 bounceSum = 0;
                half weightSum = 0;

                // Deterministic 12-tap spiral (zero stipple noise, no TAA required)
                [unroll]
                for (int i = 0; i < 6; i++)
                {
                    float2 dir = k_NearSpiral[i];
                    [unroll]
                    for (int step = 1; step <= 2; step++)
                    {
                        float fracR = (step == 1) ? 0.45 : 0.90;
                        float2 sUV = uv + dir * (uvRadius * fracR);
                        if (any(sUV <= 0.002) || any(sUV >= 0.998))
                            continue;

                        float sDepth = SampleSceneDepth(sUV);
                        #if UNITY_REVERSED_Z
                        if (sDepth <= 1e-5) continue;
                        #else
                        if (sDepth >= 0.99999) continue;
                        #endif

                        float3 sPosWS = ComputeWorldSpacePosition(sUV, sDepth, _SurfaceBounce_InvViewProj);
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

                        half3 sN = half3(SampleSceneNormals(sUV));
                        half emitCos = saturate(dot(sN, -toSample) * half(0.85h) + half(0.15h));

                        // Smooth bilateral distance taper prevents foreground silhouettes bleeding halos onto far walls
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

                half3 nearRGB = BoostSaturation(bounceSum * half(0.2h), half(max(_NearDetailExtra.x, 0.0)));
                return nearRGB * half(_NearDetailParams.z * distFade);
            }

            // Coarse world-space box check BEFORE sampling full-res scene normals!
            bool IsNearAnyVolume(float3 worldPos)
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

            #define EVAL_SB_VOL(idx) \
            if (_SBVol##idx##_Params.x > 0.5) \
            { \
                float3 uvw = mul(_SBVol##idx##_WorldToNorm, float4(worldPos + float3(normalWS) * _SBVol##idx##_Extra.x, 1.0)).xyz; \
                float w = ComputeBoxEdgeWeight(uvw, _SBVol##idx##_Params.y); \
                if (w > 1e-4) \
                { \
                    half3 l0, l1x, l1y, l1z; \
                    SampleSmoothSH(TEXTURE3D_ARGS(_SBVol##idx##_L0, sampler_LinearClamp), _SBVol##idx##_L1X, _SBVol##idx##_L1Y, _SBVol##idx##_L1Z, uvw, max(_SBVol##idx##_Extra.yzw, 1.0), l0, l1x, l1y, l1z); \
                    accumBounce += EvalBounceSH(l0, l1x, l1y, l1z, normalWS, half(_SBVol##idx##_Params.w)) * half(_SBVol##idx##_Params.z * w); \
                    totalWeight += w; \
                } \
            }

            half4 FragBounce(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;

                float depth = SampleSceneDepth(uv);
                #if UNITY_REVERSED_Z
                if (depth <= 1e-5)
                    return half4(0, 0, 0, 0);
                #else
                if (depth >= 0.99999)
                    return half4(0, 0, 0, 0);
                #endif

                float3 worldPos = ComputeWorldSpacePosition(uv, depth, _SurfaceBounce_InvViewProj);

                // Early-out outside all bounce volume boxes BEFORE sampling normals or GBuffer!
                if (!IsNearAnyVolume(worldPos))
                    return half4(0, 0, 0, 0);

                half3 normalWS = half3(normalize(SampleSceneNormals(uv)));

                half3 accumBounce = 0;
                float totalWeight = 0.0;

                EVAL_SB_VOL(0)
                EVAL_SB_VOL(1)
                EVAL_SB_VOL(2)
                EVAL_SB_VOL(3)

                if (totalWeight <= 1e-4)
                    return half4(0, 0, 0, 0);

                half3 bounceIrradiance = accumBounce * half(rcp(max(totalWeight, 1.0)));

                // Add high-detail near-camera screen-space bounce smoothly within Near Detail Distance
                if (_SurfaceBounceFlags.y > 0.5)
                {
                    float eyeDepth = LinearEyeDepth(depth, _ZBufferParams);
                    if (eyeDepth < _NearDetailParams.x)
                    {
                        bounceIrradiance += EvaluateNearCameraBounce(uv, worldPos, normalWS, eyeDepth) * half(saturate(totalWeight));
                    }
                }

                // Multiply by receiving surface diffuse albedo in Linear HDR space
                half3 diffuseAlbedo = half3(0.5h, 0.5h, 0.5h);
                if (_SurfaceBounceFlags.x > 0.5)
                {
                    diffuseAlbedo = LOAD_TEXTURE2D_X(_GBuffer0, uint2(input.positionCS.xy)).rgb;
                }

                half3 outColor = bounceIrradiance * diffuseAlbedo;
                return half4(max(half3(0, 0, 0), outColor), 0.0h);
            }
            ENDHLSL
        }
    }
}
