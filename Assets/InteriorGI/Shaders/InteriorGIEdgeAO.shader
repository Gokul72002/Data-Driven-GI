Shader "Hidden/InteriorGI/EdgeAO"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest Always

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareNormalsTexture.hlsl"

        float4x4 _InteriorGI_InvViewProj;
        float4 _AOParams;      // x = intensity, y = worldRadius, z = falloff, w = edgeCreaseBoost
        float4 _AOBlurParams;  // x = depthSensitivity, y = normalPower, zw = texelSize

        float3 ReconstructPosWS(float2 uv, float deviceDepth)
        {
            return ComputeWorldSpacePosition(uv, deviceDepth, _InteriorGI_InvViewProj);
        }

        half4 PackAONormal(half ao, half3 n)
        {
            return half4(ao, n * half3(0.5, 0.5, 0.5) + half3(0.5, 0.5, 0.5));
        }
        ENDHLSL

        // Pass 0: Dynamic Edge/Crease Detection + Smooth Hemisphere AO
        Pass
        {
            Name "InteriorGI_EdgeAO"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragEdgeAO
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            static const float2 k_SpiralDirs[12] =
            {
                float2( 1.000,  0.000), float2( 0.866,  0.500), float2( 0.500,  0.866),
                float2( 0.000,  1.000), float2(-0.500,  0.866), float2(-0.866,  0.500),
                float2(-1.000,  0.000), float2(-0.866, -0.500), float2(-0.500, -0.866),
                float2( 0.000, -1.000), float2( 0.500, -0.866), float2( 0.866, -0.500)
            };

            half4 FragEdgeAO(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;

                float centerDepth = SampleSceneDepth(uv);
                #if UNITY_REVERSED_Z
                if (centerDepth <= 1e-5)
                    return half4(1.0, 0.5, 0.5, 1.0);
                #else
                if (centerDepth >= 0.99999)
                    return half4(1.0, 0.5, 0.5, 1.0);
                #endif

                float3 centerPosWS = ReconstructPosWS(uv, centerDepth);
                float3 centerN = normalize(SampleSceneNormals(uv));
                float linearEyeDepth = LinearEyeDepth(centerDepth, _ZBufferParams);

                float2 texel = _CameraDepthTexture_TexelSize.xy;
                if (texel.x <= 0.0)
                    texel = _AOBlurParams.zw;

                // 1) Dynamic Geometric Edge / Crease Detection (wall-floor, wall-wall, frame-wall)
                float creaseAccum = 0.0;
                float2 edgeOffsets[4] = { float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1) };
                [unroll]
                for (int e = 0; e < 4; e++)
                {
                    float2 nUV = saturate(uv + edgeOffsets[e] * texel * 1.5);
                    float nDepth = SampleSceneDepth(nUV);
                    float3 nPosWS = ReconstructPosWS(nUV, nDepth);
                    float3 nNormal = normalize(SampleSceneNormals(nUV));

                    float3 delta = nPosWS - centerPosWS;
                    float dist = length(delta);
                    if (dist < _AOParams.y * 1.5 && dist > 1e-4)
                    {
                        float concavity = dot(delta / dist, centerN);
                        float normalDiff = 1.0 - saturate(dot(centerN, nNormal));
                        // Only darken concave corners/creases, never flat planes or convex edges
                        float concaveCrease = smoothstep(0.08, 0.65, concavity) * smoothstep(0.04, 0.45, normalDiff);
                        float closeness = 1.0 - saturate(dist / max(_AOParams.y, 0.05));
                        creaseAccum += concaveCrease * closeness;
                    }
                }
                float creaseAO = saturate(creaseAccum * 0.45 * _AOParams.w);

                // 2) Multi-Direction Hemisphere AO (deterministic interleaved rotation -> zero temporal flicker)
                float2 pixelCoord = uv * _ScreenParams.xy;
                float angleNoise = InterleavedGradientNoise(pixelCoord, 0) * 6.2831853;
                float sa, ca;
                sincos(angleNoise, sa, ca);
                float2x2 rotMat = float2x2(ca, -sa, sa, ca);

                // Project world radius to screen UV radius
                float worldRadius = _AOParams.y;
                float projScale = max(abs(UNITY_MATRIX_P[1][1]), 0.5);
                float uvRadius = clamp((worldRadius * projScale) / max(linearEyeDepth * 2.0, 0.1), 0.004, 0.12);

                float occSum = 0.0;
                const float rcpSamples = 1.0 / 24.0;
                [unroll]
                for (int i = 0; i < 12; i++)
                {
                    float2 dir = mul(rotMat, k_SpiralDirs[i]);
                    [unroll]
                    for (int s = 1; s <= 2; s++)
                    {
                        float fracStep = (float(s) - 0.25) * 0.5;
                        float2 sampleUV = uv + dir * (uvRadius * fracStep);
                        if (sampleUV.x <= 0.001 || sampleUV.x >= 0.999 || sampleUV.y <= 0.001 || sampleUV.y >= 0.999)
                            continue;

                        float sDepth = SampleSceneDepth(sampleUV);
                        #if UNITY_REVERSED_Z
                        if (sDepth <= 1e-5) continue;
                        #else
                        if (sDepth >= 0.99999) continue;
                        #endif

                        float3 sPosWS = ReconstructPosWS(sampleUV, sDepth);
                        float3 v = sPosWS - centerPosWS;
                        float vLenSq = dot(v, v);
                        float vLen = sqrt(max(vLenSq, 1e-6));

                        float bias = 0.015 + 0.002 * linearEyeDepth;
                        float cosAngle = (dot(v, centerN) - bias) / vLen;
                        float distFalloff = 1.0 - saturate(vLen / max(worldRadius, 0.01));
                        float falloffWeight = pow(distFalloff, _AOParams.z);

                        occSum += saturate(cosAngle) * falloffWeight;
                    }
                }

                float hemiAO = saturate(occSum * rcpSamples * 2.1);
                float combinedOcc = saturate(max(hemiAO, creaseAO * 0.85) * _AOParams.x);
                half finalAO = half(1.0 - combinedOcc);

                return PackAONormal(finalAO, half3(centerN));
            }
            ENDHLSL
        }

        // Pass 1: Edge-Preserving Bilateral Horizontal Blur
        Pass
        {
            Name "InteriorGI_BilateralBlurH"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragBlurH

            half4 FragBlurH(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                float2 stepUV = float2(_AOBlurParams.z, 0.0);

                half4 centerSample = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, uv);
                half centerAO = centerSample.r;
                half3 centerN = normalize(centerSample.gba * 2.0 - 1.0);
                float centerEye = LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams);

                static const float k_Gauss[5] = { 0.227027, 0.1945946, 0.1216216, 0.054054, 0.016216 };

                half totalAO = centerAO * k_Gauss[0];
                half totalW = k_Gauss[0];

                [unroll]
                for (int i = -4; i <= 4; i++)
                {
                    if (i == 0) continue;
                    float2 sUV = saturate(uv + stepUV * float(i) * 1.25);
                    half4 sData = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, sUV);
                    half3 sN = normalize(sData.gba * 2.0 - 1.0);
                    float sEye = LinearEyeDepth(SampleSceneDepth(sUV), _ZBufferParams);

                    float depthDiff = abs(sEye - centerEye) / max(centerEye * 0.05, 0.02);
                    float wDepth = exp(-depthDiff * _AOBlurParams.x);
                    float wNorm = pow(saturate(dot(centerN, sN)), _AOBlurParams.y);
                    float w = k_Gauss[abs(i)] * wDepth * wNorm;

                    totalAO += sData.r * w;
                    totalW += w;
                }

                return half4(totalAO / max(totalW, 1e-4), centerSample.gba);
            }
            ENDHLSL
        }

        // Pass 2: Edge-Preserving Bilateral Vertical Blur (outputs clean single-channel AO)
        Pass
        {
            Name "InteriorGI_BilateralBlurV"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragBlurV

            half4 FragBlurV(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;
                float2 stepUV = float2(0.0, _AOBlurParams.w);

                half4 centerSample = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, uv);
                half centerAO = centerSample.r;
                half3 centerN = normalize(centerSample.gba * 2.0 - 1.0);
                float centerEye = LinearEyeDepth(SampleSceneDepth(uv), _ZBufferParams);

                static const float k_Gauss[5] = { 0.227027, 0.1945946, 0.1216216, 0.054054, 0.016216 };

                half totalAO = centerAO * k_Gauss[0];
                half totalW = k_Gauss[0];

                [unroll]
                for (int i = -4; i <= 4; i++)
                {
                    if (i == 0) continue;
                    float2 sUV = saturate(uv + stepUV * float(i) * 1.25);
                    half4 sData = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, sUV);
                    half3 sN = normalize(sData.gba * 2.0 - 1.0);
                    float sEye = LinearEyeDepth(SampleSceneDepth(sUV), _ZBufferParams);

                    float depthDiff = abs(sEye - centerEye) / max(centerEye * 0.05, 0.02);
                    float wDepth = exp(-depthDiff * _AOBlurParams.x);
                    float wNorm = pow(saturate(dot(centerN, sN)), _AOBlurParams.y);
                    float w = k_Gauss[abs(i)] * wDepth * wNorm;

                    totalAO += sData.r * w;
                    totalW += w;
                }

                half finalAO = saturate(totalAO / max(totalW, 1e-4));
                return half4(finalAO, finalAO, finalAO, 1.0);
            }
            ENDHLSL
        }
    }
}
