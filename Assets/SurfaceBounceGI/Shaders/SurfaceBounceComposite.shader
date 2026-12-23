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
            float4 _SBVol0_Extra;  // x = normalOffset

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

            static const float2 k_NearSpiral[10] =
            {
                float2( 1.000,  0.000), float2( 0.809,  0.588), float2( 0.309,  0.951),
                float2(-0.309,  0.951), float2(-0.809,  0.588), float2(-1.000,  0.000),
                float2(-0.809, -0.588), float2(-0.309, -0.951), float2( 0.309, -0.951),
                float2( 0.809, -0.588)
            };

            float3 BoostSaturation(float3 rgb, float sat)
            {
                float luma = dot(rgb, float3(0.2126, 0.7152, 0.0722));
                return max(0.0, lerp(luma.xxx, rgb, sat));
            }

            float ComputeBoxEdgeWeight(float3 uvw, float edgeBlend)
            {
                if (any(uvw <= 0.0) || any(uvw >= 1.0))
                    return 0.0;
                float3 d = min(uvw, 1.0 - uvw);
                float minD = min(d.x, min(d.y, d.z));
                return smoothstep(0.0, max(edgeBlend, 0.02), minD);
            }

            // C1-smooth cubic trilinear lookup eliminates visible grid diamonds between probes
            void SampleSmoothSH(
                TEXTURE3D_PARAM(texL0, smp),
                TEXTURE3D(texL1X), TEXTURE3D(texL1Y), TEXTURE3D(texL1Z),
                float3 uvw,
                out float3 l0, out float3 l1x, out float3 l1y, out float3 l1z)
            {
                uint w, h, d;
                texL0.GetDimensions(w, h, d);
                float3 dims = max(float3(w, h, d), 1.0);
                float3 tc = uvw * dims - 0.5;
                float3 f = frac(tc);
                float3 fs = f * f * (3.0 - 2.0 * f);
                float3 smoothUVW = (floor(tc) + fs + 0.5) / dims;

                l0  = SAMPLE_TEXTURE3D_LOD(texL0,  smp, smoothUVW, 0).rgb;
                l1x = SAMPLE_TEXTURE3D_LOD(texL1X, smp, smoothUVW, 0).rgb;
                l1y = SAMPLE_TEXTURE3D_LOD(texL1Y, smp, smoothUVW, 0).rgb;
                l1z = SAMPLE_TEXTURE3D_LOD(texL1Z, smp, smoothUVW, 0).rgb;
            }

            half3 EvalBounceSH(float3 l0, float3 l1x, float3 l1y, float3 l1z, float3 n, float contrast)
            {
                float3 r0 = max(l0, 0.0);
                float3 r1 = l1x * n.x + l1y * n.y + l1z * n.z;
                float3 lenL1 = sqrt(l1x * l1x + l1y * l1y + l1z * l1z + 1e-6);
                float3 q = 0.5 * (1.0 + clamp(r1 / lenL1, -1.0, 1.0));
                float3 a = saturate((lenL1 / max(r0, 1e-4)) * contrast);
                float3 lobe = pow(q * q * (3.0 - 2.0 * q), max(contrast, 0.5));
                float3 sh = r0 * (1.0 - a * 0.85) + r0 * a * (lobe * 1.85);
                return half3(max(0.0, sh));
            }

            // High-detail real-time near-camera screen-space color bounce (distance-gated by _NearDetailParams.x)
            half3 EvaluateNearCameraBounce(float2 uv, float3 centerPosWS, float3 centerN, float linearEyeDepth, float2 pixelCoord)
            {
                float maxDist = _NearDetailParams.x;
                float fadeWidth = max(_NearDetailParams.y, 0.1);
                float distFade = 1.0 - smoothstep(max(0.0, maxDist - fadeWidth), maxDist, linearEyeDepth);
                if (distFade <= 1e-4)
                    return 0;

                float worldRadius = _NearDetailParams.w;
                float projScale = max(abs(_SurfaceBounce_Proj[1][1]), 0.5);
                float uvRadius = clamp((worldRadius * projScale) / max(linearEyeDepth * 2.0, 0.15), 0.008, 0.14);

                float3 bounceSum = 0.0;
                float weightSum = 0.0;

                // Deterministic 20-tap spiral (zero per-pixel stipple noise, no TAA required)
                [unroll]
                for (int i = 0; i < 10; i++)
                {
                    float2 dir = k_NearSpiral[i];
                    [unroll]
                    for (int step = 1; step <= 2; step++)
                    {
                        float fracR = (step == 1) ? 0.42 : 0.88;
                        float2 sUV = uv + dir * (uvRadius * fracR);
                        if (sUV.x <= 0.002 || sUV.x >= 0.998 || sUV.y <= 0.002 || sUV.y >= 0.998)
                            continue;

                        float sDepth = SampleSceneDepth(sUV);
                        #if UNITY_REVERSED_Z
                        if (sDepth <= 1e-5) continue;
                        #else
                        if (sDepth >= 0.99999) continue;
                        #endif

                        float3 sPosWS = ComputeWorldSpacePosition(sUV, sDepth, _SurfaceBounce_InvViewProj);
                        float3 delta = sPosWS - centerPosWS;
                        float dLen = length(delta);
                        if (dLen <= 0.02 || dLen >= worldRadius * 1.4)
                            continue;

                        float3 toSample = delta / dLen;
                        float recvCos = saturate(dot(centerN, toSample) - 0.04);
                        if (recvCos <= 1e-4)
                            continue;

                        float3 sN = normalize(SampleSceneNormals(sUV));
                        float emitCos = saturate(dot(sN, -toSample) * 0.85 + 0.15);

                        float prox = 1.0 - saturate(dLen / (worldRadius * 1.4));
                        float w = recvCos * emitCos * (prox * prox);

                        float3 sCol = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, sUV, 0).rgb;
                        sCol = clamp(sCol, 0.0, 8.0);
                        bounceSum += sCol * w;
                        weightSum += w;
                    }
                }

                if (weightSum <= 1e-4)
                    return 0;

                float3 nearRGB = (bounceSum / 8.0);
                nearRGB = BoostSaturation(nearRGB, max(_NearDetailExtra.x, 0.0));
                return half3(nearRGB * (_NearDetailParams.z * distFade));
            }

            #define EVAL_SB_VOL(idx) \
            if (_SBVol##idx##_Params.x > 0.5) \
            { \
                float3 uvw = mul(_SBVol##idx##_WorldToNorm, float4(worldPos + normalWS * _SBVol##idx##_Extra.x, 1.0)).xyz; \
                float w = ComputeBoxEdgeWeight(uvw, _SBVol##idx##_Params.y); \
                if (w > 1e-4) \
                { \
                    float3 l0, l1x, l1y, l1z; \
                    SampleSmoothSH(TEXTURE3D_ARGS(_SBVol##idx##_L0, sampler_LinearClamp), _SBVol##idx##_L1X, _SBVol##idx##_L1Y, _SBVol##idx##_L1Z, uvw, l0, l1x, l1y, l1z); \
                    accumBounce += EvalBounceSH(l0, l1x, l1y, l1z, normalWS, _SBVol##idx##_Params.w) * (_SBVol##idx##_Params.z * w); \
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
                float3 normalWS = normalize(SampleSceneNormals(uv));

                float3 accumBounce = 0.0;
                float totalWeight = 0.0;

                EVAL_SB_VOL(0)
                EVAL_SB_VOL(1)
                EVAL_SB_VOL(2)
                EVAL_SB_VOL(3)

                if (totalWeight <= 1e-4)
                    return half4(0, 0, 0, 0);

                half3 bounceIrradiance = half3(accumBounce / max(totalWeight, 1.0));

                // Add high-detail near-camera screen-space bounce smoothly within Near Detail Distance
                if (_SurfaceBounceFlags.y > 0.5)
                {
                    float eyeDepth = LinearEyeDepth(depth, _ZBufferParams);
                    bounceIrradiance += EvaluateNearCameraBounce(uv, worldPos, normalWS, eyeDepth, uv * _ScreenParams.xy) * saturate(totalWeight);
                }

                // Multiply by receiving surface diffuse albedo in Linear HDR space
                half3 diffuseAlbedo = half3(0.5, 0.5, 0.5);
                if (_SurfaceBounceFlags.x > 0.5)
                {
                    uint2 px = uint2(input.positionCS.xy);
                    half4 g0 = LOAD_TEXTURE2D_X(_GBuffer0, px);
                    diffuseAlbedo = g0.rgb;
                }

                half3 outColor = bounceIrradiance * diffuseAlbedo;
                return half4(max(half3(0, 0, 0), outColor), 0.0);
            }
            ENDHLSL
        }
    }
}
