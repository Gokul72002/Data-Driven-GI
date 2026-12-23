Shader "Custom/RatCartoonFaceURP"
{
    Properties
    {
        [Header(Expression Preset)]
        [Enum(Custom,0, Happy,1, Excited,2, Surprised,3, Shock,4, Laughing,5, Mischievous,6, Sneaky,7, Angry,8, Determined,9, Worried,10, Scared,11, Disgusted,12, Tired,13)]
        _Expression ("Expression", Float) = 1

        [Header(Face Placement on Head Mesh)]
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull Mode", Float) = 0
        _FaceOffset ("Face Offset (XY)", Vector) = (0.0, 0.0, 0.0, 0.0)
        _FaceScale ("Face Scale", Range(0.5, 2.0)) = 1.0
        _FrontWrap ("Cheek Wrap Amount", Range(0.0, 1.0)) = 0.5

        [Header(Colors and Shading)]
        _FurColor ("Fur Color", Color) = (0.45, 0.46, 0.56, 1.0)
        _MuzzleColor ("Muzzle / Cheek Color", Color) = (0.85, 0.77, 0.72, 1.0)
        _BlushColor ("Cheek Blush Color", Color) = (0.92, 0.52, 0.55, 1.0)
        _BlushStrength ("Cheek Blush Strength", Range(0.0, 1.0)) = 0.18
        _ShadowTint ("Shadow Tint", Color) = (0.45, 0.43, 0.58, 1.0)
        _ShadowThreshold ("Toon Shadow Threshold", Range(-0.5, 0.8)) = 0.15
        _ShadowSoftness ("Toon Shadow Softness", Range(0.01, 0.5)) = 0.12
        _RimColor ("Rim Light Color", Color) = (0.85, 0.88, 1.0, 1.0)
        _RimStrength ("Rim Light Strength", Range(0.0, 1.0)) = 0.25
        _RimPower ("Rim Power", Range(1.0, 8.0)) = 3.5

        [Header(Facial Feature Colors)]
        _OutlineColor ("Line / Outline Color", Color) = (0.08, 0.07, 0.10, 1.0)
        _BrowColor ("Eyebrow Color", Color) = (0.13, 0.12, 0.16, 1.0)
        _ScleraColor ("Eye White (Sclera)", Color) = (0.98, 0.98, 0.99, 1.0)
        _IrisColor ("Iris Color", Color) = (0.58, 0.28, 0.10, 1.0)
        _PupilColor ("Pupil Color", Color) = (0.05, 0.04, 0.07, 1.0)
        _MouthInsideColor ("Mouth Cavity Color", Color) = (0.28, 0.05, 0.09, 1.0)
        _TeethColor ("Teeth Color", Color) = (0.98, 0.96, 0.92, 1.0)
        _TongueColor ("Tongue Color", Color) = (0.90, 0.34, 0.44, 1.0)

        [Header(Custom Manual Controls)]
        _EyeLook ("Eye Look (XY)", Vector) = (0.0, 0.0, 0.0, 0.0)
        _Blink ("Blink", Range(0.0, 1.0)) = 0.0
        _Squint ("Lower Lid Squint", Range(0.0, 1.0)) = 0.0
        _UpperLid ("Upper Lid Droop", Range(0.0, 1.0)) = 0.0
        _EyeScale ("Eye Scale", Range(0.6, 1.35)) = 1.0
        _PupilScale ("Pupil Scale", Range(0.35, 1.35)) = 1.0
        _EyeTilt ("Eye Lid Tilt (Angry/Sad)", Range(-1.0, 1.0)) = 0.0

        _BrowHeight ("Brow Height", Range(-1.0, 1.0)) = 0.1
        _BrowTilt ("Brow Tilt (+Angry / -Worried)", Range(-1.0, 1.0)) = 0.0
        _BrowArch ("Brow Arch", Range(-1.0, 1.0)) = 0.4
        _BrowAsymmetry ("Brow Asymmetry", Range(-1.0, 1.0)) = 0.0

        _MouthOpen ("Mouth Open", Range(0.0, 1.0)) = 0.75
        _MouthSmile ("Mouth Smile (+Happy / -Frown)", Range(-1.0, 1.0)) = 0.85
        _MouthWidth ("Mouth Width", Range(0.35, 1.3)) = 1.05
        _MouthSkew ("Mouth Skew", Range(-1.0, 1.0)) = 0.0
        _ShowTeeth ("Show Teeth", Range(0.0, 1.0)) = 1.0
        _TongueOut ("Tongue Out", Range(0.0, 1.0)) = 0.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry"
        }
        LOD 200

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float _Expression;
            float4 _FaceOffset;
            float _FaceScale;
            float _FrontWrap;

            half4 _FurColor;
            half4 _MuzzleColor;
            half4 _BlushColor;
            float _BlushStrength;
            half4 _ShadowTint;
            float _ShadowThreshold;
            float _ShadowSoftness;
            half4 _RimColor;
            float _RimStrength;
            float _RimPower;

            half4 _OutlineColor;
            half4 _BrowColor;
            half4 _ScleraColor;
            half4 _IrisColor;
            half4 _PupilColor;
            half4 _MouthInsideColor;
            half4 _TeethColor;
            half4 _TongueColor;

            float4 _EyeLook;
            float _Blink;
            float _Squint;
            float _UpperLid;
            float _EyeScale;
            float _PupilScale;
            float _EyeTilt;

            float _BrowHeight;
            float _BrowTilt;
            float _BrowArch;
            float _BrowAsymmetry;

            float _MouthOpen;
            float _MouthSmile;
            float _MouthWidth;
            float _MouthSkew;
            float _ShowTeeth;
            float _TongueOut;
        CBUFFER_END
        ENDHLSL

        // -------------------------------------------------------------
        // Forward Rendering Pass
        // -------------------------------------------------------------
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            Cull [_Cull]
            ZWrite On
            ZTest LEqual
            Blend One Zero
            ColorMask RGBA

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex RatVert
            #pragma fragment ForwardFrag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "RatCartoonFaceCommon.hlsl"

            half4 ForwardFrag(RatVaryings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float3 nOS = normalize(input.normalOS);
                half3 albedo = EvaluateRatFaceAlbedo(input.positionOS, nOS);

                float3 normalWS = normalize(input.normalWS);
                float3 viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                half3 finalColor = EvaluateToonLighting(albedo, input.positionWS, normalWS, viewDirWS, GetRatShadowCoord(input));
                finalColor = MixFog(finalColor, input.fogFactor);

                return half4(finalColor, 1.0);
            }
            ENDHLSL
        }

        // -------------------------------------------------------------
        // Deferred Rendering Pass (UniversalGBuffer)
        // Outputs exact toon-shaded color to lighting/emission buffer
        // with zero PBR diffuse/specular so Forward & Deferred match.
        // -------------------------------------------------------------
        Pass
        {
            Name "GBuffer"
            Tags { "LightMode" = "UniversalGBuffer" }

            Cull [_Cull]
            ZWrite On
            ZTest LEqual
            Blend One Zero

            HLSLPROGRAM
            #pragma target 4.5
            #pragma exclude_renderers gles3 glcore

            #pragma vertex RatVert
            #pragma fragment GBufferFrag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile _ LIGHTMAP_SHADOW_MIXING
            #pragma multi_compile _ SHADOWS_SHADOWMASK
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile_fragment _ _RENDER_PASS_ENABLED
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer

            #include "RatCartoonFaceCommon.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/GBufferOutput.hlsl"

            GBufferFragOutput GBufferFrag(RatVaryings input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float3 nOS = normalize(input.normalOS);
                half3 albedo = EvaluateRatFaceAlbedo(input.positionOS, nOS);

                float3 normalWS = normalize(input.normalWS);
                float3 viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                half3 finalColor = EvaluateToonLighting(albedo, input.positionWS, normalWS, viewDirWS, GetRatShadowCoord(input));

                // Skip URP PBR deferred lighting on this toon face so visuals match ForwardLit exactly.
                uint materialFlags = kMaterialFlagReceiveShadowsOff | kMaterialFlagSpecularHighlightsOff;

                GBufferFragOutput output;
                output.gBuffer0 = half4(0.0, 0.0, 0.0, PackGBufferMaterialFlags(materialFlags));
                output.gBuffer1 = half4(0.0, 0.0, 0.0, 0.0);
                output.gBuffer2 = half4(PackGBufferNormal(normalWS), 0.0);
                output.color    = half4(finalColor, 1.0);

                #if defined(GBUFFER_FEATURE_DEPTH)
                    output.depth = input.positionCS.z;
                #endif

                #if defined(GBUFFER_FEATURE_SHADOWMASK)
                    output.shadowMask = half4(1.0, 1.0, 1.0, 1.0);
                #endif

                #if defined(GBUFFER_FEATURE_RENDERING_LAYERS)
                    output.meshRenderingLayers = EncodeMeshRenderingLayer();
                #endif

                return output;
            }
            ENDHLSL
        }

        // -------------------------------------------------------------
        // Shadow Caster Pass
        // -------------------------------------------------------------
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings ShadowVert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);

                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);

                #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                    float3 lightDirectionWS = normalize(_LightPosition - positionWS);
                #else
                    float3 lightDirectionWS = _LightDirection;
                #endif

                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS));
                output.positionCS = ApplyShadowClamping(positionCS);
                return output;
            }

            half4 ShadowFrag(Varyings input) : SV_TARGET
            {
                return 0;
            }
            ENDHLSL
        }

        // -------------------------------------------------------------
        // Depth Only Pass
        // -------------------------------------------------------------
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask R
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings DepthVert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                return output;
            }

            half DepthFrag(Varyings input) : SV_TARGET
            {
                return input.positionCS.z;
            }
            ENDHLSL
        }

        // -------------------------------------------------------------
        // Depth Normals Pass
        // -------------------------------------------------------------
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex DepthNormVert
            #pragma fragment DepthNormFrag
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS   : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings DepthNormVert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            half4 DepthNormFrag(Varyings input) : SV_TARGET
            {
                #if defined(_GBUFFER_NORMALS_OCT)
                    float3 normalWS = normalize(input.normalWS);
                    float2 octNormalWS = PackNormalOctQuadEncode(normalWS);
                    float2 remappedOctNormalWS = saturate(octNormalWS * 0.5 + 0.5);
                    half3 packedNormalWS = PackFloat2To888(remappedOctNormalWS);
                    return half4(packedNormalWS, 0.0);
                #else
                    float3 normalWS = normalize(input.normalWS);
                    return half4(normalWS, 0.0);
                #endif
            }
            ENDHLSL
        }
    }

    FallBack "Universal Render Pipeline/Simple Lit"
}
