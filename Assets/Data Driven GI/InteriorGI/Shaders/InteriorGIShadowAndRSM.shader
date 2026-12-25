Shader "Hidden/InteriorGI/ShadowAndRSM"
{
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

            float4 _LightOriginRange;  // Local: xyz=pos, w=range | Dir: xyz=orthoCenterWS, w=orthoDepthSpan
            float4 _LightForwardAngle; // Dir: xyz=sunRayDir, w=orthoMinZ
            float _IsDirectional;      // 0 = radial (unchanged), 1 = orthographic linear [0,1]
            float4 _ShadowBiasParams;  // x = depthBias, y = normalBias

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
                float dist01;
                if (_IsDirectional > 0.5)
                {
                    float projDepth = dot(input.positionWS - _LightOriginRange.xyz, normalize(_LightForwardAngle.xyz));
                    dist01 = saturate((projDepth - _LightForwardAngle.w) / max(_LightOriginRange.w, 1e-4));
                }
                else
                {
                    dist01 = saturate(length(input.positionWS - _LightOriginRange.xyz) / max(_LightOriginRange.w, 0.01));
                }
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

            TEXTURE2D(_RSM_BaseMap);
            SAMPLER(sampler_RSM_BaseMap);

            float4 _RSM_BaseColor;
            float4 _RSM_BaseMap_ST;
            float4 _LightOriginRange;   // xyz = pos, w = range
            float4 _LightForwardAngle;  // xyz = forward, w = cosHalfAngle (or -2 for point)
            float4 _LightColorBounce;   // rgb = color * intensity * bounceIntensity, w = isArea (1) or not (0)
            float4 _LightAreaRight;     // xyz = right, w = width
            float4 _LightAreaUp;        // xyz = up, w = height
            float4 _LightRsmShape;      // x = doubleSided (0/1), y = barnDoorSlope, z = spotSoftness, w = unused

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
                float4 fluxAndDist    : SV_Target0; // rgb = reflected bounce flux (linear HDR), a = dist01
                float4 normalAndValid : SV_Target1; // xyz = normalWS, w = 1
                float4 posAndArea     : SV_Target2; // xyz = exact worldPos, w = valid (1)
            };

            Varyings VertRSM(Attributes input)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.normalWS = normalize(TransformObjectToWorldNormal(input.normalOS));
                o.uv = input.uv * _RSM_BaseMap_ST.xy + _RSM_BaseMap_ST.zw;
                o.positionCS = TransformWorldToHClip(o.positionWS);
                return o;
            }

            RSMOut FragRSM(Varyings input)
            {
                RSMOut o;
                float3 n = normalize(input.normalWS);

                float3 lightPos = _LightOriginRange.xyz;
                float range = max(_LightOriginRange.w, 0.01);
                float3 centerToPos = input.positionWS - lightPos;

                // Representative point for AreaRect lights
                float3 emitPos = lightPos;
                float isArea = step(0.5, _LightColorBounce.w);
                if (isArea > 0.5)
                {
                    float dx = clamp(dot(centerToPos, _LightAreaRight.xyz), -_LightAreaRight.w * 0.5, _LightAreaRight.w * 0.5);
                    float dy = clamp(dot(centerToPos, _LightAreaUp.xyz), -_LightAreaUp.w * 0.5, _LightAreaUp.w * 0.5);
                    emitPos = lightPos + _LightAreaRight.xyz * dx + _LightAreaUp.xyz * dy;
                }

                float3 toLight = emitPos - input.positionWS;
                float dist = length(toLight);
                float3 L = toLight / max(dist, 0.001);

                float NdotL = saturate(dot(n, L));
                float distFromCenter = length(centerToPos);
                float dist01 = saturate(distFromCenter / range);

                // Smooth windowed inverse-square falloff (d2*d2 replaces expensive pow!)
                float d2 = dist01 * dist01;
                float rangeFade = saturate(1.0 - d2 * d2);
                rangeFade *= rangeFade;
                float atten = rangeFade * rcp(max(dist * dist + 0.15, 0.15));

                if (_LightForwardAngle.w > -1.5)
                {
                    float3 fwd = normalize(_LightForwardAngle.xyz);
                    if (isArea > 0.5)
                    {
                        float planeDist = dot(centerToPos, fwd);
                        if (_LightRsmShape.x < 0.5 && planeDist <= 0.0)
                            atten = 0.0;
                        float absPlane = abs(planeDist);
                        float emitterCos = saturate(dot(-L, fwd));
                        float lx = abs(dot(centerToPos, _LightAreaRight.xyz));
                        float ly = abs(dot(centerToPos, _LightAreaUp.xyz));
                        float maxX = _LightAreaRight.w * 0.5 + absPlane * _LightRsmShape.y;
                        float maxY = _LightAreaUp.w * 0.5 + absPlane * _LightRsmShape.y;
                        float margin = max(0.1, absPlane * _LightRsmShape.z * 0.65);
                        float bx = 1.0 - smoothstep(maxX - margin, maxX + margin, lx);
                        float by = 1.0 - smoothstep(maxY - margin, maxY + margin, ly);
                        atten *= bx * by * lerp(0.35, 1.0, emitterCos);
                    }
                    else
                    {
                        float cosTheta = dot(normalize(input.positionWS - emitPos), fwd);
                        float spotAtten = smoothstep(_LightForwardAngle.w, lerp(_LightForwardAngle.w, 1.0, 0.45), cosTheta);
                        atten *= spotAtten;
                    }
                }

                // True surface albedo in Linear HDR space (no property shadowing!)
                float3 albedo = SAMPLE_TEXTURE2D(_RSM_BaseMap, sampler_RSM_BaseMap, input.uv).rgb * _RSM_BaseColor.rgb;
                // Lambert exitance bounce: albedo * incomingIrradiance (no premature 1/PI double-division)
                float3 flux = max(albedo, 0.0) * _LightColorBounce.rgb * (NdotL * atten);

                o.fluxAndDist = float4(flux, dist01);
                o.normalAndValid = float4(n, 1.0);
                o.posAndArea = float4(input.positionWS, 1.0);
                return o;
            }
            ENDHLSL
        }
    }
}
