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
            #pragma vertex Vert
            #pragma fragment Frag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionOS : TEXCOORD0;
                float3 normalOS   : TEXCOORD1;
                float3 positionWS : TEXCOORD2;
                float3 normalWS   : TEXCOORD3;
                half   fogFactor  : TEXCOORD4;
                #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                    float4 shadowCoord : TEXCOORD5;
                #endif
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            struct FaceParams
            {
                float2 eyeLook;
                float blink;
                float squint;
                float upperLid;
                float eyeScale;
                float pupilScale;
                float eyeTilt;

                float browHeight;
                float browTilt;
                float browArch;
                float browAsym;

                float mouthOpen;
                float mouthSmile;
                float mouthWidth;
                float mouthSkew;
                float showTeeth;
                float tongueOut;
            };

            // ---------------------------------------------------------
            // 2D SDF Helpers
            // ---------------------------------------------------------
            float SdCircle(float2 p, float r)
            {
                return length(p) - r;
            }

            float SdOval(float2 p, float2 r)
            {
                float k0 = length(p / r);
                float k1 = length(p / (r * r));
                return (k1 > 1e-5) ? k0 * (k0 - 1.0) / k1 : -min(r.x, r.y);
            }

            float SdRoundBox(float2 p, float2 b, float r)
            {
                float2 q = abs(p) - b + r;
                return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
            }

            float SdSegment(float2 p, float2 a, float2 b)
            {
                float2 pa = p - a;
                float2 ba = b - a;
                float denom = max(dot(ba, ba), 1e-6);
                float h = saturate(dot(pa, ba) / denom);
                return length(pa - ba * h);
            }

            float SdQuadCurve(float2 p, float2 a, float2 c, float2 b)
            {
                float2 p0 = a;
                float d = 1e6;
                [unroll]
                for (int i = 1; i <= 4; i++)
                {
                    float t = i * 0.25;
                    float omt = 1.0 - t;
                    float2 p1 = omt * omt * a + 2.0 * omt * t * c + t * t * b;
                    d = min(d, SdSegment(p, p0, p1));
                    p0 = p1;
                }
                return d;
            }

            float AaMask(float d)
            {
                float aa = max(fwidth(d), 0.0015);
                return 1.0 - smoothstep(-aa, aa, d);
            }

            // ---------------------------------------------------------
            // Preset Expression Library (matches 1..13)
            // ---------------------------------------------------------
            FaceParams GetPresetParams(int id)
            {
                FaceParams f;
                f.eyeLook = float2(0.0, 0.0);
                f.blink = 0.0;
                f.squint = 0.0;
                f.upperLid = 0.0;
                f.eyeScale = 1.0;
                f.pupilScale = 1.0;
                f.eyeTilt = 0.0;

                f.browHeight = 0.1;
                f.browTilt = 0.0;
                f.browArch = 0.4;
                f.browAsym = 0.0;

                f.mouthOpen = 0.75;
                f.mouthSmile = 0.85;
                f.mouthWidth = 1.05;
                f.mouthSkew = 0.0;
                f.showTeeth = 1.0;
                f.tongueOut = 0.0;

                if (id == 1) // Happy
                {
                    f.squint = 0.18;
                    f.browHeight = 0.2;
                    f.browArch = 0.55;
                    f.mouthOpen = 0.72;
                    f.mouthSmile = 0.90;
                    f.mouthWidth = 1.05;
                    f.showTeeth = 1.0;
                }
                else if (id == 2) // Excited
                {
                    f.eyeScale = 1.15;
                    f.pupilScale = 1.15;
                    f.browHeight = 0.55;
                    f.browArch = 0.75;
                    f.mouthOpen = 0.95;
                    f.mouthSmile = 1.0;
                    f.mouthWidth = 1.18;
                    f.showTeeth = 1.0;
                }
                else if (id == 3) // Surprised
                {
                    f.eyeScale = 1.22;
                    f.pupilScale = 0.65;
                    f.browHeight = 0.80;
                    f.browTilt = -0.25;
                    f.browArch = 0.85;
                    f.mouthOpen = 0.65;
                    f.mouthSmile = 0.0;
                    f.mouthWidth = 0.45;
                    f.showTeeth = 0.25;
                }
                else if (id == 4) // Shock
                {
                    f.eyeScale = 1.32;
                    f.pupilScale = 0.40;
                    f.browHeight = 0.95;
                    f.browTilt = -0.35;
                    f.browArch = 0.95;
                    f.mouthOpen = 1.0;
                    f.mouthSmile = -0.25;
                    f.mouthWidth = 0.68;
                    f.showTeeth = 0.85;
                }
                else if (id == 5) // Laughing
                {
                    f.blink = 0.98;
                    f.squint = 0.65;
                    f.browHeight = 0.45;
                    f.browArch = 0.75;
                    f.mouthOpen = 0.95;
                    f.mouthSmile = 1.0;
                    f.mouthWidth = 1.22;
                    f.showTeeth = 1.0;
                }
                else if (id == 6) // Mischievous
                {
                    f.eyeLook = float2(0.45, 0.1);
                    f.upperLid = 0.32;
                    f.squint = 0.25;
                    f.eyeTilt = 0.55;
                    f.browHeight = -0.15;
                    f.browTilt = 0.75;
                    f.browArch = 0.3;
                    f.browAsym = 0.65;
                    f.mouthOpen = 0.35;
                    f.mouthSmile = 0.70;
                    f.mouthWidth = 0.95;
                    f.mouthSkew = 0.65;
                    f.showTeeth = 0.9;
                }
                else if (id == 7) // Sneaky
                {
                    f.eyeLook = float2(-0.55, 0.0);
                    f.upperLid = 0.48;
                    f.squint = 0.42;
                    f.eyeTilt = 0.25;
                    f.browHeight = -0.20;
                    f.browTilt = 0.30;
                    f.browArch = 0.25;
                    f.browAsym = -0.70;
                    f.mouthOpen = 0.04;
                    f.mouthSmile = 0.65;
                    f.mouthWidth = 0.92;
                    f.mouthSkew = 0.75;
                    f.showTeeth = 0.0;
                }
                else if (id == 8) // Angry
                {
                    f.upperLid = 0.35;
                    f.squint = 0.20;
                    f.eyeTilt = 0.90;
                    f.pupilScale = 0.80;
                    f.browHeight = -0.55;
                    f.browTilt = 1.0;
                    f.browArch = -0.25;
                    f.mouthOpen = 0.55;
                    f.mouthSmile = -0.75;
                    f.mouthWidth = 0.95;
                    f.showTeeth = 1.0;
                }
                else if (id == 9) // Determined
                {
                    f.upperLid = 0.22;
                    f.squint = 0.25;
                    f.eyeTilt = 0.65;
                    f.browHeight = -0.35;
                    f.browTilt = 0.75;
                    f.browArch = 0.1;
                    f.mouthOpen = 0.32;
                    f.mouthSmile = -0.20;
                    f.mouthWidth = 0.88;
                    f.showTeeth = 1.0;
                }
                else if (id == 10) // Worried
                {
                    f.eyeLook = float2(0.0, 0.2);
                    f.upperLid = 0.18;
                    f.eyeTilt = -0.75;
                    f.pupilScale = 0.85;
                    f.browHeight = 0.25;
                    f.browTilt = -0.95;
                    f.browArch = 0.45;
                    f.mouthOpen = 0.35;
                    f.mouthSmile = -0.65;
                    f.mouthWidth = 0.72;
                    f.showTeeth = 0.5;
                }
                else if (id == 11) // Scared
                {
                    f.eyeScale = 1.25;
                    f.pupilScale = 0.42;
                    f.eyeTilt = -0.55;
                    f.browHeight = 0.70;
                    f.browTilt = -0.90;
                    f.browArch = 0.65;
                    f.mouthOpen = 0.85;
                    f.mouthSmile = -0.85;
                    f.mouthWidth = 0.85;
                    f.showTeeth = 0.95;
                }
                else if (id == 12) // Disgusted
                {
                    f.upperLid = 0.40;
                    f.squint = 0.48;
                    f.eyeTilt = 0.60;
                    f.browHeight = -0.40;
                    f.browTilt = 0.85;
                    f.browArch = -0.15;
                    f.mouthOpen = 0.65;
                    f.mouthSmile = -0.60;
                    f.mouthWidth = 0.82;
                    f.mouthSkew = -0.30;
                    f.showTeeth = 0.65;
                    f.tongueOut = 1.0;
                }
                else if (id == 13) // Tired
                {
                    f.eyeLook = float2(0.0, -0.35);
                    f.upperLid = 0.65;
                    f.squint = 0.18;
                    f.eyeTilt = -0.35;
                    f.browHeight = -0.15;
                    f.browTilt = -0.45;
                    f.browArch = 0.20;
                    f.mouthOpen = 0.15;
                    f.mouthSmile = -0.45;
                    f.mouthWidth = 0.62;
                    f.showTeeth = 0.0;
                }

                return f;
            }

            FaceParams ResolveFaceParams()
            {
                int id = (int)round(_Expression);
                if (id > 0)
                {
                    return GetPresetParams(clamp(id, 1, 13));
                }

                FaceParams f;
                f.eyeLook = _EyeLook.xy;
                f.blink = _Blink;
                f.squint = _Squint;
                f.upperLid = _UpperLid;
                f.eyeScale = _EyeScale;
                f.pupilScale = _PupilScale;
                f.eyeTilt = _EyeTilt;

                f.browHeight = _BrowHeight;
                f.browTilt = _BrowTilt;
                f.browArch = _BrowArch;
                f.browAsym = _BrowAsymmetry;

                f.mouthOpen = _MouthOpen;
                f.mouthSmile = _MouthSmile;
                f.mouthWidth = _MouthWidth;
                f.mouthSkew = _MouthSkew;
                f.showTeeth = _ShowTeeth;
                f.tongueOut = _TongueOut;
                return f;
            }

            // ---------------------------------------------------------
            // Vertex Shader (Zero Vertex Manipulation)
            // ---------------------------------------------------------
            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normInputs = GetVertexNormalInputs(input.normalOS);

                output.positionCS = posInputs.positionCS;
                output.positionOS = input.positionOS.xyz;
                output.normalOS = input.normalOS;
                output.positionWS = posInputs.positionWS;
                output.normalWS = normInputs.normalWS;
                output.fogFactor = ComputeFogFactor(posInputs.positionCS.z);
                #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                    output.shadowCoord = GetShadowCoord(posInputs);
                #endif
                return output;
            }

            // ---------------------------------------------------------
            // Cartoon Toon Lighting
            // ---------------------------------------------------------
            half3 EvaluateToonLighting(half3 albedo, float3 positionWS, float3 normalWS, float3 viewDirWS, float4 shadowCoord)
            {
                Light mainLight = GetMainLight(shadowCoord);

                float NdotL = dot(normalWS, mainLight.direction);
                float lightAtten = mainLight.distanceAttenuation * mainLight.shadowAttenuation;
                float litFactor = smoothstep(_ShadowThreshold - _ShadowSoftness, _ShadowThreshold + _ShadowSoftness, NdotL * lightAtten);

                half3 ambient = SampleSH(normalWS);
                half3 directLit = mainLight.color * lerp(_ShadowTint.rgb, half3(1.0, 1.0, 1.0), litFactor);
                half3 color = albedo * (directLit + ambient * 0.55);

                #if defined(_ADDITIONAL_LIGHTS)
                    uint lightCount = GetAdditionalLightsCount();
                    for (uint li = 0u; li < lightCount; ++li)
                    {
                        Light addLight = GetAdditionalLight(li, positionWS, half4(1, 1, 1, 1));
                        float addNdotL = saturate(dot(normalWS, addLight.direction));
                        float addStep = smoothstep(0.05, 0.35, addNdotL * addLight.distanceAttenuation * addLight.shadowAttenuation);
                        color += albedo * addLight.color * addStep * 0.65;
                    }
                #endif

                float fresnel = pow(saturate(1.0 - dot(normalWS, viewDirWS)), _RimPower);
                color += _RimColor.rgb * fresnel * _RimStrength * saturate(NdotL * 0.5 + 0.5);
                return color;
            }

            // ---------------------------------------------------------
            // Fragment Shader: Procedural SDF Rat Face
            // ---------------------------------------------------------
            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float3 nOS = normalize(input.normalOS);
                float3 pOS = input.positionOS;

                // Front hemisphere mask in Head object space (-Y is front, +Z is up)
                float frontMask = smoothstep(-0.04, -0.24, nOS.y) * smoothstep(0.03, -0.08, pOS.y);

                // Cylindrical-blended 2D face canvas so cheeks don't stretch
                float angleX = atan2(pOS.x, max(0.08, -pOS.y)) * 0.42;
                float fx = lerp(pOS.x, angleX, _FrontWrap);
                float fy = pOS.z;
                float2 p = (float2(fx, fy) - _FaceOffset.xy) / max(0.001, _FaceScale);

                FaceParams fp = ResolveFaceParams();

                // -----------------------------------------------------
                // 1. Base Fur, Cream Muzzle Patch, and Soft Blush
                // -----------------------------------------------------
                float muzzleField = SdOval(p - float2(0.0, -0.28), float2(0.35, 0.21));
                float muzzleMask = (1.0 - smoothstep(-0.08, 0.08, muzzleField)) * frontMask;
                half3 albedo = lerp(_FurColor.rgb, _MuzzleColor.rgb, muzzleMask * 0.88);

                float blushDist = SdOval(float2(abs(p.x) - 0.28, p.y + 0.22), float2(0.09, 0.055));
                float blushMask = (1.0 - smoothstep(-0.04, 0.05, blushDist)) * frontMask;
                albedo = lerp(albedo, _BlushColor.rgb, blushMask * _BlushStrength);

                if (frontMask > 0.001)
                {
                    float sideSign = (p.x >= 0.0) ? 1.0 : -1.0;

                    // -------------------------------------------------
                    // 2. Eyes (Left & Right)
                    // -------------------------------------------------
                    float2 eyeCenter = float2(0.118, 0.068);
                    float2 eyeRadii = float2(0.080, 0.096) * float2(lerp(1.0, 1.08, saturate(fp.eyeScale - 1.0)), fp.eyeScale);
                    float2 ep = float2(abs(p.x) - eyeCenter.x, p.y - eyeCenter.y);

                    float dEye = SdOval(ep, eyeRadii);
                    float eyeOutlineMask = AaMask(dEye - 0.008);
                    float scleraMask = AaMask(dEye);

                    // Iris, Pupil & Catchlights
                    float2 lookOffset = float2(fp.eyeLook.x * sideSign, fp.eyeLook.y) * float2(0.028, 0.034);
                    float2 ip = ep - lookOffset;
                    float irisR = 0.042 * clamp(fp.pupilScale * 0.35 + 0.65, 0.6, 1.15);
                    float pupilR = 0.024 * fp.pupilScale;

                    float dIris = SdCircle(ip, irisR);
                    float dPupil = SdCircle(ip, pupilR);
                    float dHighlight1 = SdCircle(ip - float2(0.013 * sideSign, 0.016), 0.011);
                    float dHighlight2 = SdCircle(ip - float2(-0.011 * sideSign, -0.012), 0.0045);

                    half3 eyeColor = _ScleraColor.rgb;
                    // Subtle upper sclera shadow
                    eyeColor = lerp(eyeColor, eyeColor * half3(0.84, 0.85, 0.92), smoothstep(0.02, eyeRadii.y, ep.y) * 0.55);
                    eyeColor = lerp(eyeColor, _IrisColor.rgb, AaMask(dIris));
                    eyeColor = lerp(eyeColor, _PupilColor.rgb, AaMask(dPupil));
                    eyeColor = lerp(eyeColor, half3(1.0, 1.0, 1.0), saturate(AaMask(dHighlight1) + AaMask(dHighlight2)));

                    // Eyelids (Blink + Upper Droop + Lower Squint + Tilt)
                    float eyeH = eyeRadii.y;
                    float tiltOffset = fp.eyeTilt * (ep.x / max(0.02, eyeRadii.x)) * 0.032;
                    float lidMeetY = lerp(-0.015, 0.01, fp.upperLid);

                    float upperEdge = lerp(eyeH + 0.02, lidMeetY, saturate(fp.blink + fp.upperLid * (1.0 - fp.blink))) + tiltOffset;
                    float lowerEdge = lerp(-eyeH - 0.02, lidMeetY, saturate(fp.blink + fp.squint * (1.0 - fp.blink)));

                    // Slight cartoon curve on eyelids
                    float lidArch = 0.015 * (1.0 - saturate((ep.x * ep.x) / (eyeRadii.x * eyeRadii.x)));
                    upperEdge += lidArch * (1.0 - fp.blink * 1.4);
                    lowerEdge -= lidArch * (1.0 - fp.squint * 1.6);

                    float openDist = max(ep.y - upperEdge, lowerEdge - ep.y);
                    float openMask = 1.0 - smoothstep(-0.003, 0.003, openDist);

                    // Eyelid crease line where lids cover sclera
                    float closedCrease = 1.0 - smoothstep(0.0, 0.009, abs(ep.y - (upperEdge + lowerEdge) * 0.5));
                    float upperCrease = 1.0 - smoothstep(0.0, 0.008, abs(ep.y - upperEdge));
                    float lowerCrease = 1.0 - smoothstep(0.0, 0.006, abs(ep.y - lowerEdge));

                    half3 lidSkin = _FurColor.rgb * half3(0.88, 0.87, 0.92);
                    half3 eyeRegionCol = lerp(lidSkin, eyeColor, openMask);
                    float lidLine = (fp.blink > 0.85) ? closedCrease : saturate(upperCrease * step(upperEdge, eyeH * 0.95) + lowerCrease * step(-eyeH * 0.95, lowerEdge) * 0.7);
                    eyeRegionCol = lerp(eyeRegionCol, _OutlineColor.rgb, lidLine * scleraMask);

                    albedo = lerp(albedo, _OutlineColor.rgb, eyeOutlineMask * frontMask);
                    albedo = lerp(albedo, eyeRegionCol, scleraMask * frontMask);

                    // -------------------------------------------------
                    // 3. Eyebrows
                    // -------------------------------------------------
                    float asymSide = (p.x >= 0.0) ? fp.browAsym : -fp.browAsym * 0.35;
                    float browY = 0.198 + fp.browHeight * 0.042 + asymSide * 0.032;
                    float2 bp = float2(abs(p.x) - 0.125, p.y - browY);

                    float innerY = -fp.browTilt * 0.034 + abs(asymSide) * 0.01;
                    float outerY = fp.browTilt * 0.024;
                    float midY = 0.5 * (innerY + outerY) + fp.browArch * 0.038;

                    float dBrow = SdQuadCurve(bp, float2(-0.068, innerY), float2(0.0, midY), float2(0.072, outerY)) - 0.016;
                    float browMask = AaMask(dBrow) * frontMask;
                    albedo = lerp(albedo, _BrowColor.rgb, browMask);

                    // -------------------------------------------------
                    // 4. Mouth, Teeth & Tongue
                    // -------------------------------------------------
                    float2 mp = p - float2(0.0, -0.355);
                    float mouthW = 0.225 * fp.mouthWidth;
                    float u = clamp(mp.x / max(0.02, mouthW), -1.0, 1.0);
                    float u2 = u * u;

                    // Asymmetric smirk skew
                    mp.y -= fp.mouthSkew * (mp.x / max(0.05, mouthW)) * 0.032;

                    // Smile / Frown curve
                    float smileCurve = fp.mouthSmile * (u2 * 0.058 - 0.018);
                    float openAmt = saturate(fp.mouthOpen);
                    float halfH = lerp(0.005, 0.078, openAmt) * sqrt(saturate(1.0 - u2 * 0.90)) + 0.005;
                    float yMid = smileCurve - openAmt * 0.035 * (1.0 - u2 * 0.72);

                    float dx = max(abs(mp.x) - mouthW, 0.0);
                    float dy = abs(mp.y - yMid) - halfH;
                    float dMouth = (dx > 0.0) ? length(float2(dx, max(dy, 0.0))) - 0.005 : dy;

                    float outlineThick = 0.009;
                    float mouthOuterMask = AaMask(dMouth - outlineThick) * frontMask;
                    float mouthInnerMask = AaMask(dMouth) * frontMask;

                    // Mouth cavity color
                    half3 mouthCol = _MouthInsideColor.rgb;

                    float smileCenter = fp.mouthSmile * -0.018;
                    float halfHCenter = lerp(0.005, 0.078, openAmt) + 0.005;
                    float yMidCenter = smileCenter - openAmt * 0.035;
                    float yTopCenter = yMidCenter + halfHCenter;
                    float yBotCenter = yMidCenter - halfHCenter;

                    // Tongue inside bottom of open mouth
                    float2 tongueBase = float2(0.0, yBotCenter + 0.018);
                    float dInnerTongue = min(
                        SdCircle(mp - tongueBase - float2(-0.022, 0.0), 0.040),
                        SdCircle(mp - tongueBase - float2(0.022, 0.0), 0.040)
                    );
                    float innerTongueMask = AaMask(dInnerTongue) * step(0.25, openAmt);
                    mouthCol = lerp(mouthCol, _TongueColor.rgb, innerTongueMask);

                    // Upper Buck Teeth + Side Teeth
                    float toothDrop = yTopCenter - 0.018;
                    float dBuckL = SdRoundBox(mp - float2(-0.023, toothDrop), float2(0.019, 0.024), 0.006);
                    float dBuckR = SdRoundBox(mp - float2(0.023, toothDrop), float2(0.019, 0.024), 0.006);
                    float dSideTeeth = SdRoundBox(float2(abs(mp.x) - 0.076, mp.y - (toothDrop + 0.008)), float2(0.032, 0.014), 0.005);

                    float dUpperTeeth = min(dBuckL, dBuckR);
                    if (fp.mouthWidth > 0.7)
                    {
                        dUpperTeeth = min(dUpperTeeth, dSideTeeth);
                    }
                    float upperTeethMask = AaMask(dUpperTeeth) * fp.showTeeth * step(0.18, openAmt);

                    // Lower Teeth
                    float dLowerTeeth = SdRoundBox(mp - float2(0.0, yBotCenter + 0.010), float2(0.080 * fp.mouthWidth, 0.014), 0.005);
                    float lowerTeethMask = AaMask(dLowerTeeth) * fp.showTeeth * smoothstep(0.35, 0.65, openAmt);

                    // Tooth outline/gap separator
                    float teethCombined = min(dUpperTeeth, (openAmt > 0.35) ? dLowerTeeth : 1.0);
                    float teethOutline = AaMask(teethCombined - 0.004) * fp.showTeeth * step(0.18, openAmt);
                    mouthCol = lerp(mouthCol, _OutlineColor.rgb, teethOutline * 0.65);
                    mouthCol = lerp(mouthCol, _TeethColor.rgb, saturate(upperTeethMask + lowerTeethMask));

                    // Composite mouth over face
                    albedo = lerp(albedo, _OutlineColor.rgb, mouthOuterMask);
                    albedo = lerp(albedo, mouthCol, mouthInnerMask);

                    // Optional Tongue Sticking Out (Disgusted / Silly)
                    if (fp.tongueOut > 0.01)
                    {
                        float tLen = 0.075 * fp.tongueOut;
                        float2 tp = mp - float2(0.0, yBotCenter - tLen * 0.45);
                        float dOutTongue = SdRoundBox(tp, float2(0.052, 0.045 + tLen * 0.5), 0.046);
                        float outTongueMask = AaMask(dOutTongue) * frontMask;
                        float outTongueOutline = AaMask(dOutTongue - 0.008) * frontMask;
                        float dTongueCrease = SdSegment(tp, float2(0.0, 0.02), float2(0.0, -0.02 - tLen * 0.4)) - 0.004;

                        half3 outTongueCol = lerp(_TongueColor.rgb, _OutlineColor.rgb * 0.5 + _TongueColor.rgb * 0.5, AaMask(dTongueCrease) * 0.65);
                        albedo = lerp(albedo, _OutlineColor.rgb, outTongueOutline);
                        albedo = lerp(albedo, outTongueCol, outTongueMask);
                    }
                }

                float3 normalWS = normalize(input.normalWS);
                float3 viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                    float4 shadowCoord = input.shadowCoord;
                #elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                    float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                #else
                    float4 shadowCoord = float4(0, 0, 0, 0);
                #endif
                half3 finalColor = EvaluateToonLighting(albedo, input.positionWS, normalWS, viewDirWS, shadowCoord);
                finalColor = MixFog(finalColor, input.fogFactor);

                return half4(finalColor, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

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

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask R
            Cull Back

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

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            ZWrite On
            Cull Back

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
