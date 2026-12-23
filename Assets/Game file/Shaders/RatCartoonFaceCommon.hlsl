#ifndef RAT_CARTOON_FACE_COMMON_INCLUDED
#define RAT_CARTOON_FACE_COMMON_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

struct RatAttributes
{
    float4 positionOS : POSITION;
    float3 normalOS   : NORMAL;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct RatVaryings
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
    float2 invR = 1.0 / r;
    float2 pr = p * invR;
    float k0 = length(pr);
    float k1 = length(pr * invR);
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

half AaMask(float d)
{
    float aa = max(fwidth(d), 0.0015);
    return (half)(1.0 - smoothstep(-aa, aa, d));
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
// Shared Vertex Shader (Zero Vertex Manipulation)
// ---------------------------------------------------------
RatVaryings RatVert(RatAttributes input)
{
    RatVaryings output = (RatVaryings)0;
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
// Shared Procedural SDF Face Albedo
// ---------------------------------------------------------
half3 EvaluateRatFaceAlbedo(float3 pOS, float3 nOS)
{
    // Front hemisphere mask in Head object space (-Y is front, +Z is up)
    half frontMask = (half)(smoothstep(-0.04, -0.24, nOS.y) * smoothstep(0.03, -0.08, pOS.y));

    // Skip all SDF work on the back of the head
    if (frontMask <= 0.001h)
    {
        return _FurColor.rgb;
    }

    // Cylindrical-blended 2D face canvas so cheeks don't stretch
    float angleX = atan2(pOS.x, max(0.08, -pOS.y)) * 0.42;
    float fx = lerp(pOS.x, angleX, _FrontWrap);
    float fy = pOS.z;
    float2 p = (float2(fx, fy) - _FaceOffset.xy) / max(0.001, _FaceScale);

    // 1. Base Fur, Cream Muzzle Patch, and Soft Blush
    float muzzleField = SdOval(p - float2(0.0, -0.28), float2(0.35, 0.21));
    half muzzleMask = (half)(1.0 - smoothstep(-0.08, 0.08, muzzleField)) * frontMask;
    half3 albedo = lerp(_FurColor.rgb, _MuzzleColor.rgb, muzzleMask * 0.88h);

    float blushDist = SdOval(float2(abs(p.x) - 0.28, p.y + 0.22), float2(0.09, 0.055));
    half blushMask = (half)(1.0 - smoothstep(-0.04, 0.05, blushDist)) * frontMask;
    albedo = lerp(albedo, _BlushColor.rgb, blushMask * (half)_BlushStrength);

    FaceParams fp = ResolveFaceParams();
    float sideSign = (p.x >= 0.0) ? 1.0 : -1.0;

    // 2. Eyes (Left & Right)
    float2 eyeCenter = float2(0.118, 0.068);
    float2 eyeRadii = float2(0.080, 0.096) * float2(lerp(1.0, 1.08, saturate(fp.eyeScale - 1.0)), fp.eyeScale);
    float2 ep = float2(abs(p.x) - eyeCenter.x, p.y - eyeCenter.y);

    float dEye = SdOval(ep, eyeRadii);
    half eyeOutlineMask = AaMask(dEye - 0.008);
    half scleraMask = AaMask(dEye);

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
    eyeColor = lerp(eyeColor, eyeColor * half3(0.84, 0.85, 0.92), (half)(smoothstep(0.02, eyeRadii.y, ep.y) * 0.55));
    eyeColor = lerp(eyeColor, _IrisColor.rgb, AaMask(dIris));
    eyeColor = lerp(eyeColor, _PupilColor.rgb, AaMask(dPupil));
    eyeColor = lerp(eyeColor, half3(1.0, 1.0, 1.0), saturate(AaMask(dHighlight1) + AaMask(dHighlight2)));

    // Eyelids (Blink + Upper Droop + Lower Squint + Tilt)
    float eyeH = eyeRadii.y;
    float tiltOffset = fp.eyeTilt * (ep.x / max(0.02, eyeRadii.x)) * 0.032;
    float lidMeetY = lerp(-0.015, 0.01, fp.upperLid);

    float upperEdge = lerp(eyeH + 0.02, lidMeetY, saturate(fp.blink + fp.upperLid * (1.0 - fp.blink))) + tiltOffset;
    float lowerEdge = lerp(-eyeH - 0.02, lidMeetY, saturate(fp.blink + fp.squint * (1.0 - fp.blink)));

    float lidArch = 0.015 * (1.0 - saturate((ep.x * ep.x) / (eyeRadii.x * eyeRadii.x)));
    upperEdge += lidArch * (1.0 - fp.blink * 1.4);
    lowerEdge -= lidArch * (1.0 - fp.squint * 1.6);

    float openDist = max(ep.y - upperEdge, lowerEdge - ep.y);
    half openMask = (half)(1.0 - smoothstep(-0.003, 0.003, openDist));

    float closedCrease = 1.0 - smoothstep(0.0, 0.009, abs(ep.y - (upperEdge + lowerEdge) * 0.5));
    float upperCrease = 1.0 - smoothstep(0.0, 0.008, abs(ep.y - upperEdge));
    float lowerCrease = 1.0 - smoothstep(0.0, 0.006, abs(ep.y - lowerEdge));

    half3 lidSkin = _FurColor.rgb * half3(0.88, 0.87, 0.92);
    half3 eyeRegionCol = lerp(lidSkin, eyeColor, openMask);
    half lidLine = (half)((fp.blink > 0.85) ? closedCrease : saturate(upperCrease * step(upperEdge, eyeH * 0.95) + lowerCrease * step(-eyeH * 0.95, lowerEdge) * 0.7));
    eyeRegionCol = lerp(eyeRegionCol, _OutlineColor.rgb, lidLine * scleraMask);

    albedo = lerp(albedo, _OutlineColor.rgb, eyeOutlineMask * frontMask);
    albedo = lerp(albedo, eyeRegionCol, scleraMask * frontMask);

    // 3. Eyebrows
    float asymSide = (p.x >= 0.0) ? fp.browAsym : -fp.browAsym * 0.35;
    float browY = 0.198 + fp.browHeight * 0.042 + asymSide * 0.032;
    float2 bp = float2(abs(p.x) - 0.125, p.y - browY);

    float innerY = -fp.browTilt * 0.034 + abs(asymSide) * 0.01;
    float outerY = fp.browTilt * 0.024;
    float midY = 0.5 * (innerY + outerY) + fp.browArch * 0.038;

    float dBrow = SdQuadCurve(bp, float2(-0.068, innerY), float2(0.0, midY), float2(0.072, outerY)) - 0.016;
    half browMask = AaMask(dBrow) * frontMask;
    albedo = lerp(albedo, _BrowColor.rgb, browMask);

    // 4. Mouth, Teeth & Tongue
    float2 mp = p - float2(0.0, -0.355);
    float mouthW = 0.225 * fp.mouthWidth;
    float u = clamp(mp.x / max(0.02, mouthW), -1.0, 1.0);
    float u2 = u * u;

    mp.y -= fp.mouthSkew * (mp.x / max(0.05, mouthW)) * 0.032;

    float smileCurve = fp.mouthSmile * (u2 * 0.058 - 0.018);
    float openAmt = saturate(fp.mouthOpen);
    float halfH = lerp(0.005, 0.078, openAmt) * sqrt(saturate(1.0 - u2 * 0.90)) + 0.005;
    float yMid = smileCurve - openAmt * 0.035 * (1.0 - u2 * 0.72);

    float dx = max(abs(mp.x) - mouthW, 0.0);
    float dy = abs(mp.y - yMid) - halfH;
    float dMouth = (dx > 0.0) ? length(float2(dx, max(dy, 0.0))) - 0.005 : dy;

    float outlineThick = 0.009;
    half mouthOuterMask = AaMask(dMouth - outlineThick) * frontMask;
    half mouthInnerMask = AaMask(dMouth) * frontMask;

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
    half innerTongueMask = AaMask(dInnerTongue) * (half)step(0.25, openAmt);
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
    half teethGate = (half)(fp.showTeeth * step(0.18, openAmt));
    half upperTeethMask = AaMask(dUpperTeeth) * teethGate;

    // Lower Teeth
    float dLowerTeeth = SdRoundBox(mp - float2(0.0, yBotCenter + 0.010), float2(0.080 * fp.mouthWidth, 0.014), 0.005);
    half lowerTeethMask = AaMask(dLowerTeeth) * (half)(fp.showTeeth * smoothstep(0.35, 0.65, openAmt));

    // Tooth outline/gap separator
    float teethCombined = min(dUpperTeeth, (openAmt > 0.35) ? dLowerTeeth : 1.0);
    half teethOutline = AaMask(teethCombined - 0.004) * teethGate;
    mouthCol = lerp(mouthCol, _OutlineColor.rgb, teethOutline * 0.65h);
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
        half outTongueMask = AaMask(dOutTongue) * frontMask;
        half outTongueOutline = AaMask(dOutTongue - 0.008) * frontMask;
        float dTongueCrease = SdSegment(tp, float2(0.0, 0.02), float2(0.0, -0.02 - tLen * 0.4)) - 0.004;

        half3 outTongueCol = lerp(_TongueColor.rgb, _OutlineColor.rgb * 0.5h + _TongueColor.rgb * 0.5h, AaMask(dTongueCrease) * 0.65h);
        albedo = lerp(albedo, _OutlineColor.rgb, outTongueOutline);
        albedo = lerp(albedo, outTongueCol, outTongueMask);
    }

    return albedo;
}

// ---------------------------------------------------------
// Shared Cartoon Toon Lighting
// ---------------------------------------------------------
half3 EvaluateToonLighting(half3 albedo, float3 positionWS, float3 normalWS, float3 viewDirWS, float4 shadowCoord)
{
    Light mainLight = GetMainLight(shadowCoord);

    float NdotL = dot(normalWS, mainLight.direction);
    float lightAtten = mainLight.distanceAttenuation * mainLight.shadowAttenuation;
    half litFactor = (half)smoothstep(_ShadowThreshold - _ShadowSoftness, _ShadowThreshold + _ShadowSoftness, NdotL * lightAtten);

    half3 ambient = SampleSH(normalWS);
    half3 directLit = mainLight.color * lerp(_ShadowTint.rgb, half3(1.0, 1.0, 1.0), litFactor);
    half3 color = albedo * (directLit + ambient * 0.55h);

    #if defined(_ADDITIONAL_LIGHTS)
        uint lightCount = GetAdditionalLightsCount();
        for (uint li = 0u; li < lightCount; ++li)
        {
            Light addLight = GetAdditionalLight(li, positionWS, half4(1, 1, 1, 1));
            float addNdotL = saturate(dot(normalWS, addLight.direction));
            half addStep = (half)smoothstep(0.05, 0.35, addNdotL * addLight.distanceAttenuation * addLight.shadowAttenuation);
            color += albedo * addLight.color * addStep * 0.65h;
        }
    #endif

    half fresnel = (half)pow(saturate(1.0 - dot(normalWS, viewDirWS)), _RimPower);
    color += _RimColor.rgb * fresnel * (half)(_RimStrength * saturate(NdotL * 0.5 + 0.5));
    return color;
}

float4 GetRatShadowCoord(RatVaryings input)
{
    #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
        return input.shadowCoord;
    #elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
        return TransformWorldToShadowCoord(input.positionWS);
    #else
        return float4(0, 0, 0, 0);
    #endif
}

#endif // RAT_CARTOON_FACE_COMMON_INCLUDED
