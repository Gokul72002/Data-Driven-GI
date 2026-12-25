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
        // Precomputed on CPU for fast linear-depth world-ray reconstruction (replaces 28 float4x4 multiplies/pixel!)
        float4 _AO_Ray00;  // xyz = world-space ray at uv (0,0) per unit eyeDepth
        float4 _AO_RayDX;  // xyz = delta ray per unit U
        float4 _AO_RayDY;  // xyz = delta ray per unit V
        float4 _AOParams;      // x = intensity, y = worldRadius, z = falloff, w = edgeCreaseBoost
        float4 _AOBlurParams;  // x = depthSensitivity, y = normalPower, zw = texelSize

        float3 ReconstructPosWSFast(float2 uv, float eyeDepth)
        {
            return _WorldSpaceCameraPos.xyz + (_AO_Ray00.xyz + _AO_RayDX.xyz * uv.x + _AO_RayDY.xyz * uv.y) * eyeDepth;
        }

        half4 PackAONormal(half ao, half3 n)
        {
            return half4(ao, n * half3(0.5h, 0.5h, 0.5h) + half3(0.5h, 0.5h, 0.5h));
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

            static const float2 k_EdgeOffsets[4] =
            {
                float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1)
            };

            half4 FragEdgeAO(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uv = input.texcoord;

                float centerDepth = SampleSceneDepth(uv);
                #if UNITY_REVERSED_Z
                if (centerDepth <= 1e-5)
                    return half4(1.0h, 0.5h, 0.5h, 1.0h);
                #else
                if (centerDepth >= 0.99999)
                    return half4(1.0h, 0.5h, 0.5h, 1.0h);
                #endif

                float linearEyeDepth = LinearEyeDepth(centerDepth, _ZBufferParams);
                // Keep all relative vectors in camera-relative world space (subtracting camPos cancels out!)
                float3 centerRay = _AO_Ray00.xyz + _AO_RayDX.xyz * uv.x + _AO_RayDY.xyz * uv.y;
                float3 centerRelWS = centerRay * linearEyeDepth;
                float3 centerN = normalize(SampleSceneNormals(uv));

                float2 texel = _CameraDepthTexture_TexelSize.xy;
                if (texel.x <= 0.0)
                    texel = _AOBlurParams.zw;

                float worldRadius = max(_AOParams.y, 0.05);
                float invRadius = rcp(worldRadius);
                float edgeMaxDist = worldRadius * 1.5;
                float edgeMaxDistSq = edgeMaxDist * edgeMaxDist;
                float falloffExp = _AOParams.z;
                float2 edgeStep = texel * 1.5;

                // 1) Dynamic Geometric Edge / Crease Detection (wall-floor, wall-wall, frame-wall)
                float creaseAccum = 0.0;
                [unroll]
                for (int e = 0; e < 4; e++)
                {
                    float2 nUV = saturate(uv + k_EdgeOffsets[e] * edgeStep);
                    float nEye = LinearEyeDepth(SampleSceneDepth(nUV), _ZBufferParams);
                    float3 nRelWS = (_AO_Ray00.xyz + _AO_RayDX.xyz * nUV.x + _AO_RayDY.xyz * nUV.y) * nEye;
                    float3 delta = nRelWS - centerRelWS;
                    float distSq = dot(delta, delta);

                    if (distSq < edgeMaxDistSq && distSq > 1e-8)
                    {
                        float invDist = rsqrt(distSq);
                        float dist = distSq * invDist;
                        float3 nNormal = normalize(SampleSceneNormals(nUV));
                        float concavity = dot(delta * invDist, centerN);
                        float normalDiff = 1.0 - saturate(dot(centerN, nNormal));
                        float concaveCrease = smoothstep(0.08, 0.65, concavity) * smoothstep(0.04, 0.45, normalDiff);
                        float closeness = 1.0 - saturate(dist * invRadius);
                        creaseAccum += concaveCrease * closeness;
                    }
                }
                float creaseAO = saturate(creaseAccum * 0.45 * _AOParams.w);

                // 2) Multi-Direction Hemisphere AO (deterministic interleaved rotation -> zero temporal flicker)
                float angleNoise = InterleavedGradientNoise(uv * _ScreenParams.xy, 0) * 6.2831853;
                float sa, ca;
                sincos(angleNoise, sa, ca);
                float2x2 rotMat = float2x2(ca, -sa, sa, ca);

                float projScale = max(abs(UNITY_MATRIX_P[1][1]), 0.5);
                float uvRadius = clamp((worldRadius * projScale) / max(linearEyeDepth * 2.0, 0.1), 0.004, 0.12);
                float bias = 0.015 + 0.002 * linearEyeDepth;

                float occSum = 0.0;
                const float rcpSamples = 1.0 / 24.0;
                [unroll]
                for (int i = 0; i < 12; i++)
                {
                    float2 dir = mul(rotMat, k_SpiralDirs[i]);
                    float2 step1 = dir * (uvRadius * 0.375);
                    float2 step2 = dir * (uvRadius * 0.875);

                    [unroll]
                    for (int s = 0; s < 2; s++)
                    {
                        float2 sampleUV = uv + (s == 0 ? step1 : step2);
                        if (any(sampleUV <= 0.001) || any(sampleUV >= 0.999))
                            continue;

                        float sDepth = SampleSceneDepth(sampleUV);
                        #if UNITY_REVERSED_Z
                        if (sDepth <= 1e-5) continue;
                        #else
                        if (sDepth >= 0.99999) continue;
                        #endif

                        float sEye = LinearEyeDepth(sDepth, _ZBufferParams);
                        float3 sRelWS = (_AO_Ray00.xyz + _AO_RayDX.xyz * sampleUV.x + _AO_RayDY.xyz * sampleUV.y) * sEye;
                        float3 v = sRelWS - centerRelWS;
                        float vLenSq = dot(v, v);
                        float invLen = rsqrt(max(vLenSq, 1e-6));
                        float vLen = vLenSq * invLen;

                        float cosAngle = (dot(v, centerN) - bias) * invLen;
                        if (cosAngle <= 0.0)
                            continue;

                        float distFalloff = 1.0 - saturate(vLen * invRadius);
                        if (distFalloff <= 1e-4)
                            continue;

                        float falloffWeight = exp2(log2(distFalloff) * falloffExp);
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
                float centerDepth = SampleSceneDepth(uv);
                half4 centerSample = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, uv);

                // Skip blurring sky pixels
                #if UNITY_REVERSED_Z
                if (centerDepth <= 1e-5)
                    return centerSample;
                #else
                if (centerDepth >= 0.99999)
                    return centerSample;
                #endif

                float2 stepUV = float2(_AOBlurParams.z * 1.25, 0.0);
                half centerAO = centerSample.r;
                half3 centerN = normalize(centerSample.gba * 2.0h - 1.0h);
                float centerEye = LinearEyeDepth(centerDepth, _ZBufferParams);
                float invEyeScale = rcp(max(centerEye * 0.05, 0.02));
                half depthSens = half(_AOBlurParams.x);
                half normPower = half(_AOBlurParams.y);

                static const half k_Gauss[5] = { 0.227027h, 0.1945946h, 0.1216216h, 0.054054h, 0.016216h };

                half totalAO = centerAO * k_Gauss[0];
                half totalW = k_Gauss[0];

                [unroll]
                for (int i = -4; i <= 4; i++)
                {
                    if (i == 0) continue;
                    float2 sUV = saturate(uv + stepUV * float(i));
                    half4 sData = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, sUV);
                    half3 sN = normalize(sData.gba * 2.0h - 1.0h);
                    float sEye = LinearEyeDepth(SampleSceneDepth(sUV), _ZBufferParams);

                    half depthDiff = half(abs(sEye - centerEye) * invEyeScale);
                    half wDepth = exp(-depthDiff * depthSens);
                    half ndot = max(saturate(dot(centerN, sN)), half(1e-4h));
                    half wNorm = pow(ndot, normPower);
                    half w = k_Gauss[abs(i)] * wDepth * wNorm;

                    totalAO += sData.r * w;
                    totalW += w;
                }

                return half4(totalAO / max(totalW, half(1e-4h)), centerSample.gba);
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
                float centerDepth = SampleSceneDepth(uv);

                #if UNITY_REVERSED_Z
                if (centerDepth <= 1e-5)
                    return half4(1.0h, 1.0h, 1.0h, 1.0h);
                #else
                if (centerDepth >= 0.99999)
                    return half4(1.0h, 1.0h, 1.0h, 1.0h);
                #endif

                float2 stepUV = float2(0.0, _AOBlurParams.w * 1.25);
                half4 centerSample = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, uv);
                half centerAO = centerSample.r;
                half3 centerN = normalize(centerSample.gba * 2.0h - 1.0h);
                float centerEye = LinearEyeDepth(centerDepth, _ZBufferParams);
                float invEyeScale = rcp(max(centerEye * 0.05, 0.02));
                half depthSens = half(_AOBlurParams.x);
                half normPower = half(_AOBlurParams.y);

                static const half k_Gauss[5] = { 0.227027h, 0.1945946h, 0.1216216h, 0.054054h, 0.016216h };

                half totalAO = centerAO * k_Gauss[0];
                half totalW = k_Gauss[0];

                [unroll]
                for (int i = -4; i <= 4; i++)
                {
                    if (i == 0) continue;
                    float2 sUV = saturate(uv + stepUV * float(i));
                    half4 sData = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, sUV);
                    half3 sN = normalize(sData.gba * 2.0h - 1.0h);
                    float sEye = LinearEyeDepth(SampleSceneDepth(sUV), _ZBufferParams);

                    half depthDiff = half(abs(sEye - centerEye) * invEyeScale);
                    half wDepth = exp(-depthDiff * depthSens);
                    half ndot = max(saturate(dot(centerN, sN)), half(1e-4h));
                    half wNorm = pow(ndot, normPower);
                    half w = k_Gauss[abs(i)] * wDepth * wNorm;

                    totalAO += sData.r * w;
                    totalW += w;
                }

                half finalAO = saturate(totalAO / max(totalW, half(1e-4h)));
                return half4(finalAO, finalAO, finalAO, 1.0h);
            }
            ENDHLSL
        }
    }
}
