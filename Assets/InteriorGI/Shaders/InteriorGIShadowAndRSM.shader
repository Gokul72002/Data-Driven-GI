Shader "Hidden/InteriorGI/ShadowAndRSM"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.75, 0.75, 0.75, 1)
        _BaseMap ("Base Map", 2D) = "white" {}
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        // Pass 0: Tile-local clear (respects Viewport + Scissor without wiping other cached light tiles)
        Pass
        {
            Name "ClearShadowTile"
            ZWrite On
            ZTest Always
            Cull Off

            HLSLPROGRAM
            #pragma vertex VertClear
            #pragma fragment FragClear
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                uint vertexID : SV_VertexID;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings VertClear(Attributes input)
            {
                Varyings o;
                float2 uv = float2((input.vertexID << 1) & 2, input.vertexID & 2);
                o.positionCS = float4(uv * 2.0 - 1.0, UNITY_RAW_FAR_CLIP_VALUE, 1.0);
                return o;
            }

            float4 FragClear(Varyings i, out float outDepth : SV_Depth) : SV_Target
            {
                outDepth = UNITY_RAW_FAR_CLIP_VALUE;
                return float4(1.0, 1.0, 1.0, 1.0);
            }
            ENDHLSL
        }

        // Pass 1: Linear Radial Shadow Depth into Cached Shadow Atlas
        Pass
        {
            Name "ShadowDepth"
            ZWrite On
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex VertShadow
            #pragma fragment FragShadow
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float4 _LightOriginRange; // xyz = light origin, w = range
            float4 _ShadowBiasParams; // x = depthBias, y = normalBias

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
            };

            Varyings VertShadow(Attributes input)
            {
                Varyings o;
                float3 posWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionWS = posWS;
                o.positionCS = TransformWorldToHClip(posWS);
                return o;
            }

            float4 FragShadow(Varyings input) : SV_Target
            {
                float dist01 = saturate(length(input.positionWS - _LightOriginRange.xyz) / max(_LightOriginRange.w, 0.01));
                return float4(dist01, dist01, dist01, 1.0);
            }
            ENDHLSL
        }

        // Pass 2: Reflective Shadow Map (RSM) Capture for Bounce Color Bleeding
        Pass
        {
            Name "RSMCapture"
            ZWrite On
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex VertRSM
            #pragma fragment FragRSM
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            float4 _BaseColor;
            float4 _BaseMap_ST;
            float4 _LightOriginRange;   // xyz = pos, w = range
            float4 _LightForwardAngle;  // xyz = forward, w = cosHalfAngle (or -2 for point)
            float4 _LightColorBounce;   // rgb = color * intensity * bounceIntensity, w = isArea (1) or not (0)
            float4 _LightAreaRight;     // xyz = right, w = width
            float4 _LightAreaUp;        // xyz = up, w = height

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float2 uv         : TEXCOORD2;
            };

            struct RSMOut
            {
                float4 fluxAndDist : SV_Target0; // rgb = reflected bounce flux, a = dist01
                float4 normalAndValid : SV_Target1; // xyz = normalWS, w = 1
            };

            Varyings VertRSM(Attributes input)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.normalWS = normalize(TransformObjectToWorldNormal(input.normalOS));
                o.uv = input.uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
                o.positionCS = TransformWorldToHClip(o.positionWS);
                return o;
            }

            RSMOut FragRSM(Varyings input)
            {
                RSMOut o;
                float3 n = normalize(input.normalWS);

                float3 lightPos = _LightOriginRange.xyz;
                float range = max(_LightOriginRange.w, 0.01);

                // Representative point for AreaRect lights
                float3 emitPos = lightPos;
                if (_LightColorBounce.w > 0.5)
                {
                    float3 offset = input.positionWS - lightPos;
                    float dx = clamp(dot(offset, _LightAreaRight.xyz), -_LightAreaRight.w * 0.5, _LightAreaRight.w * 0.5);
                    float dy = clamp(dot(offset, _LightAreaUp.xyz), -_LightAreaUp.w * 0.5, _LightAreaUp.w * 0.5);
                    emitPos = lightPos + _LightAreaRight.xyz * dx + _LightAreaUp.xyz * dy;
                }

                float3 toLight = emitPos - input.positionWS;
                float dist = length(toLight);
                float3 L = toLight / max(dist, 0.001);

                float NdotL = saturate(dot(n, L));
                float distFromCenter = length(input.positionWS - lightPos);
                float dist01 = saturate(distFromCenter / range);

                float rangeFade = saturate(1.0 - pow(dist01, 4.0));
                rangeFade *= rangeFade;
                float atten = rangeFade / (1.0 + dist * dist * 0.35);

                if (_LightForwardAngle.w > -1.5)
                {
                    float3 fwd = normalize(_LightForwardAngle.xyz);
                    if (_LightColorBounce.w > 0.5 && dot(input.positionWS - lightPos, fwd) <= 0.0)
                        atten = 0.0;
                    float cosTheta = dot(normalize(input.positionWS - emitPos), fwd);
                    float spotAtten = smoothstep(_LightForwardAngle.w, lerp(_LightForwardAngle.w, 1.0, 0.45), cosTheta);
                    atten *= spotAtten;
                }

                float3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).rgb * _BaseColor.rgb;
                float3 flux = albedo * _LightColorBounce.rgb * (NdotL * atten);

                o.fluxAndDist = float4(flux, dist01);
                o.normalAndValid = float4(n, 1.0);
                return o;
            }
            ENDHLSL
        }
    }
}
