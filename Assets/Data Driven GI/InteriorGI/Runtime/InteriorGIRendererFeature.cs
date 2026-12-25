using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace FunGame.InteriorGI
{
    public enum ShadowEdgeOverride
    {
        UsePerLight = 0,
        ForceHard = 1,
        ForceSmooth = 2
    }

    public enum ShadowAtlasResolution
    {
        Atlas1024 = 1024,
        Atlas2048 = 2048,
        Atlas4096 = 4096
    }

    [Serializable]
    public class InteriorGISettings
    {
        [Header("Edge-Detected Smooth Ambient Occlusion")]
        [Range(0f, 3f)] public float aoIntensity = 1.15f;
        [Range(0.1f, 2.5f)] public float aoWorldRadius = 0.65f;
        [Range(0.5f, 4f)] public float aoFalloff = 1.6f;
        [Range(0f, 3f)] public float edgeCreaseBoost = 1.35f;
        [Tooltip("Half-res AO is faster on mobile; Full-res AO gives razor-sharp corners.")]
        public bool downsampleAO = false;
        [Range(1f, 20f)] public float blurDepthSensitivity = 8.0f;
        [Range(1f, 32f)] public float blurNormalPower = 14.0f;

        [Header("Lighting & GI Balance")]
        [Tooltip("Global strength of localized surface-to-surface albedo bounce / color bleeding.")]
        [Range(0f, 5f)] public float indirectBounceIntensity = 1.8f;
        [Tooltip("Saturation boost for color bleeding in linear space so bounced wall/floor colors read vividly after tonemapping.")]
        [Range(0f, 2.5f)] public float bounceColorSaturation = 1.4f;
        [Tooltip("Flat direct-to-indirect room fill. Keep low (0.05-0.2) for strong luminance separation between lit, indirect, recessed, and corner areas.")]
        [Range(0f, 2f)] public float indirectRoomFill = 0.12f;
        [Tooltip("L1 SH directional contrast. Higher values give stronger value separation between differently oriented faces in shadow.")]
        [Range(0.5f, 2.5f)] public float giDirectionalContrast = 1.35f;
        [Range(0f, 1f)] public float directAOStrength = 0.28f;
        [Range(0f, 1.5f)] public float indirectAOStrength = 1.15f;
        [Tooltip("0 removes outdoor skybox ambient inside rooms so interior contrast shines; 1 keeps full Unity skybox ambient.")]
        [Range(0f, 1f)] public float skyAmbientKeep = 0.02f;
        [Range(0f, 2f)] public float specularBounceStrength = 0.75f;

        [Header("Shadow Quality")]
        [Tooltip("Maximum cached shadow atlas resolution (4096 = 4K). Higher allows sharper shadows and up to 4K per-light tiles.")]
        public ShadowAtlasResolution shadowAtlasResolution = ShadowAtlasResolution.Atlas4096;
        [Tooltip("Use per-light Hard/Smooth edge setting, or override all lights globally.")]
        public ShadowEdgeOverride shadowEdgeMode = ShadowEdgeOverride.UsePerLight;

        [Header("Cache Budgeting")]
        [Tooltip("Maximum dirty lights to re-render per frame (0 = unlimited). Helps prevent frame spikes if many objects move simultaneously.")]
        [Range(0, 8)] public int maxDirtyLightUpdatesPerFrame = 4;

        [Header("Unified Surface Bounce GI (Single-Pass)")]
        [Tooltip("Evaluates SurfaceBounceVolume color bleeding inside this single composite pass (eliminates duplicate fullscreen reads).")]
        public bool enableUnifiedSurfaceBounce = true;
        [Range(0f, 4f)] public float surfaceBounceMultiplier = 1.0f;
        [Tooltip("Adds deterministic near-camera screen-space bounce reusing the existing HDR color copy.")]
        public bool enableNearCameraDetail = true;
        [Range(1f, 30f)] public float nearDetailDistance = 12.0f;
        [Range(0.5f, 10f)] public float nearDetailFadeWidth = 3.0f;
        [Range(0f, 3f)] public float nearDetailIntensity = 1.2f;
        [Range(0.2f, 2.5f)] public float nearDetailWorldRadius = 1.0f;
        [Range(0f, 2.5f)] public float nearDetailSaturation = 1.35f;
    }

    [DisallowMultipleRendererFeature("Interior GI")]
    [SupportedOnRenderer(typeof(UniversalRendererData))]
    public class InteriorGIRendererFeature : ScriptableRendererFeature
    {
        public static bool UnifiedBounceCompositeActive = false;

        [SerializeField] private InteriorGISettings m_Settings = new InteriorGISettings();

        [Header("Internal Shaders (Auto-assigned)")]
        [SerializeField] private Shader m_ShadowAndRsmShader;
        [SerializeField] private ComputeShader m_VolumeBakeCompute;
        [SerializeField] private Shader m_EdgeAOShader;
        [SerializeField] private Shader m_CompositeShader;

        private InteriorGIRenderPass m_Pass;
        private Material m_ShadowRsmMat;
        private Material m_EdgeAOMat;
        private Material m_CompositeMat;

        public InteriorGISettings Settings => m_Settings;

        public override void Create()
        {
            AssignDefaultShaders();
            RecreateMaterials();

            if (m_Pass == null)
                m_Pass = new InteriorGIRenderPass(name);
        }

        private void OnValidate()
        {
            AssignDefaultShaders();
        }

        private void AssignDefaultShaders()
        {
            if (m_ShadowAndRsmShader == null)
                m_ShadowAndRsmShader = Shader.Find("Hidden/InteriorGI/ShadowAndRSM");
            if (m_EdgeAOShader == null)
                m_EdgeAOShader = Shader.Find("Hidden/InteriorGI/EdgeAO");
            if (m_CompositeShader == null)
                m_CompositeShader = Shader.Find("Hidden/InteriorGI/Composite");

#if UNITY_EDITOR
            if (m_VolumeBakeCompute == null)
            {
                string[] guids = UnityEditor.AssetDatabase.FindAssets("InteriorGIVolumeBake t:ComputeShader");
                if (guids.Length > 0)
                {
                    string path = UnityEditor.AssetDatabase.GUIDToAssetPath(guids[0]);
                    m_VolumeBakeCompute = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
                }
            }
            if (m_ShadowAndRsmShader == null)
                m_ShadowAndRsmShader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>("Assets/Data Driven GI/InteriorGI/Shaders/InteriorGIShadowAndRSM.shader");
            if (m_EdgeAOShader == null)
                m_EdgeAOShader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>("Assets/Data Driven GI/InteriorGI/Shaders/InteriorGIEdgeAO.shader");
            if (m_CompositeShader == null)
                m_CompositeShader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>("Assets/Data Driven GI/InteriorGI/Shaders/InteriorGIComposite.shader");
#endif
        }

        private void RecreateMaterials()
        {
            if (m_ShadowRsmMat == null && m_ShadowAndRsmShader != null)
                m_ShadowRsmMat = CoreUtils.CreateEngineMaterial(m_ShadowAndRsmShader);
            if (m_EdgeAOMat == null && m_EdgeAOShader != null)
                m_EdgeAOMat = CoreUtils.CreateEngineMaterial(m_EdgeAOShader);
            if (m_CompositeMat == null && m_CompositeShader != null)
                m_CompositeMat = CoreUtils.CreateEngineMaterial(m_CompositeShader);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            CameraType camType = renderingData.cameraData.cameraType;
            if (camType == CameraType.Preview || camType == CameraType.Reflection || UniversalRenderer.IsOffscreenDepthTexture(ref renderingData.cameraData))
                return;

            AssignDefaultShaders();
            RecreateMaterials();

            if (m_ShadowRsmMat == null || m_EdgeAOMat == null || m_CompositeMat == null || m_VolumeBakeCompute == null)
                return;

            bool isProbeCapture = FunGame.SurfaceBounceGI.SurfaceBounceRendererFeature.IsCapturingProbes;
            UnifiedBounceCompositeActive = m_Settings != null && m_Settings.enableUnifiedSurfaceBounce;
            if (!isProbeCapture)
                InteriorGIManager.UpdateDirtyTracking();

            m_Pass.renderPassEvent = RenderPassEvent.AfterRenderingDeferredLights;
            m_Pass.ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal);
            m_Pass.Setup(m_Settings, m_ShadowRsmMat, m_EdgeAOMat, m_CompositeMat, m_VolumeBakeCompute, isProbeCapture);
            renderer.EnqueuePass(m_Pass);
        }

        protected override void Dispose(bool disposing)
        {
            UnifiedBounceCompositeActive = false;
            m_Pass?.Dispose();
            m_Pass = null;
            CoreUtils.Destroy(m_ShadowRsmMat); m_ShadowRsmMat = null;
            CoreUtils.Destroy(m_EdgeAOMat); m_EdgeAOMat = null;
            CoreUtils.Destroy(m_CompositeMat); m_CompositeMat = null;
        }
    }

    internal class InteriorGIRenderPass : ScriptableRenderPass
    {
        private const int RsmSize = 32;
        private const int RsmGridDimSpot = 8;  // 64 VPLs
        private const int RsmGridDimPoint = 4; // 16 per face -> 96 VPLs
        private const int MaxVplCapacity = InteriorGIManager.AtlasTilesPerRow * InteriorGIManager.AtlasTilesPerRow * 64; // 4096

        [StructLayout(LayoutKind.Sequential)]
        private struct InteriorGILightGPU
        {
            public Vector4 positionAndRange;
            public Vector4 forwardAndType;
            public Vector4 rightAndWidth;
            public Vector4 upAndHeight;
            public Vector4 colorAndIntensity;
            public Vector4 giParams;
            public Vector4 shadowParams;
            public Vector4 shadowAtlasInfo;
            public Vector4 tile0, tile1, tile2, tile3, tile4, tile5;
            public Matrix4x4 mat0, mat1, mat2, mat3, mat4, mat5;

            public void SetTile(int index, Vector4 val)
            {
                switch (index)
                {
                    case 0: tile0 = val; break;
                    case 1: tile1 = val; break;
                    case 2: tile2 = val; break;
                    case 3: tile3 = val; break;
                    case 4: tile4 = val; break;
                    case 5: tile5 = val; break;
                }
            }

            public void SetMatrix(int index, Matrix4x4 mat)
            {
                switch (index)
                {
                    case 0: mat0 = mat; break;
                    case 1: mat1 = mat; break;
                    case 2: mat2 = mat; break;
                    case 3: mat3 = mat; break;
                    case 4: mat4 = mat; break;
                    case 5: mat5 = mat; break;
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BounceVPLGPU
        {
            public Vector3 positionWS;
            public float range;
            public Vector3 normalWS;
            public float pad0;
            public Vector3 fluxRGB;
            public float pad1;
        }

        private static readonly Vector3[] k_CubeDirs =
        {
            Vector3.right, Vector3.left,
            Vector3.up, Vector3.down,
            Vector3.forward, Vector3.back
        };

        private static readonly Vector3[] k_CubeUps =
        {
            Vector3.up, Vector3.up,
            Vector3.back, Vector3.forward,
            Vector3.up, Vector3.up
        };

        // Property IDs
        private static readonly int s_BlitTextureId = Shader.PropertyToID("_BlitTexture");
        private static readonly int s_BlitScaleBiasId = Shader.PropertyToID("_BlitScaleBias");
        private static readonly int s_CameraDepthTexId = Shader.PropertyToID("_CameraDepthTexture");
        private static readonly int s_CameraNormalsTexId = Shader.PropertyToID("_CameraNormalsTexture");
        private static readonly int s_GBuffer0Id = Shader.PropertyToID("_GBuffer0");
        private static readonly int s_GBuffer1Id = Shader.PropertyToID("_GBuffer1");
        private static readonly int s_GBuffer2Id = Shader.PropertyToID("_GBuffer2");

        private static readonly int s_InvViewProjId = Shader.PropertyToID("_InteriorGI_InvViewProj");
        private static readonly int s_ViewMatId = Shader.PropertyToID("_InteriorGI_View");
        private static readonly int s_GPUProjMatId = Shader.PropertyToID("_InteriorGI_GPUProj");
        private static readonly int s_AORay00Id = Shader.PropertyToID("_AO_Ray00");
        private static readonly int s_AORayDXId = Shader.PropertyToID("_AO_RayDX");
        private static readonly int s_AORayDYId = Shader.PropertyToID("_AO_RayDY");
        private static readonly int s_AOParamsId = Shader.PropertyToID("_AOParams");
        private static readonly int s_AOBlurParamsId = Shader.PropertyToID("_AOBlurParams");
        private static readonly int s_AOTextureId = Shader.PropertyToID("_InteriorGI_AOTexture");
        private static readonly int s_ShadowAtlasId = Shader.PropertyToID("_InteriorGI_ShadowAtlas");
        private static readonly int s_ShadowAtlasTexelId = Shader.PropertyToID("_InteriorGI_ShadowAtlasTexel");
        private static readonly int s_LightsBufferId = Shader.PropertyToID("_InteriorGILights");
        private static readonly int s_LightCountId = Shader.PropertyToID("_InteriorGILightCount");
        private static readonly int s_CompositeParamsId = Shader.PropertyToID("_InteriorGI_CompositeParams");

        private static readonly int s_Vol0L0Id = Shader.PropertyToID("_Vol0_L0");
        private static readonly int s_Vol0L1XId = Shader.PropertyToID("_Vol0_L1X");
        private static readonly int s_Vol0L1YId = Shader.PropertyToID("_Vol0_L1Y");
        private static readonly int s_Vol0L1ZId = Shader.PropertyToID("_Vol0_L1Z");
        private static readonly int s_Vol0WorldToNormId = Shader.PropertyToID("_Vol0_WorldToNorm");
        private static readonly int s_Vol0ParamsId = Shader.PropertyToID("_Vol0_Params");
        private static readonly int s_Vol0DimsId = Shader.PropertyToID("_Vol0_Dims");

        private static readonly int s_Vol1L0Id = Shader.PropertyToID("_Vol1_L0");
        private static readonly int s_Vol1L1XId = Shader.PropertyToID("_Vol1_L1X");
        private static readonly int s_Vol1L1YId = Shader.PropertyToID("_Vol1_L1Y");
        private static readonly int s_Vol1L1ZId = Shader.PropertyToID("_Vol1_L1Z");
        private static readonly int s_Vol1WorldToNormId = Shader.PropertyToID("_Vol1_WorldToNorm");
        private static readonly int s_Vol1ParamsId = Shader.PropertyToID("_Vol1_Params");
        private static readonly int s_Vol1DimsId = Shader.PropertyToID("_Vol1_Dims");

        // Unified SurfaceBounceGI property IDs
        private const int MaxSBVolumes = 4;
        private static readonly int s_SBFlagsId = Shader.PropertyToID("_SBFlags");
        private static readonly int s_SBNearDetailParamsId = Shader.PropertyToID("_SBNearDetailParams");
        private static readonly int s_SBNearDetailExtraId = Shader.PropertyToID("_SBNearDetailExtra");
        private static readonly int[] s_SBVolL0 = { Shader.PropertyToID("_SBVol0_L0"), Shader.PropertyToID("_SBVol1_L0"), Shader.PropertyToID("_SBVol2_L0"), Shader.PropertyToID("_SBVol3_L0") };
        private static readonly int[] s_SBVolL1X = { Shader.PropertyToID("_SBVol0_L1X"), Shader.PropertyToID("_SBVol1_L1X"), Shader.PropertyToID("_SBVol2_L1X"), Shader.PropertyToID("_SBVol3_L1X") };
        private static readonly int[] s_SBVolL1Y = { Shader.PropertyToID("_SBVol0_L1Y"), Shader.PropertyToID("_SBVol1_L1Y"), Shader.PropertyToID("_SBVol2_L1Y"), Shader.PropertyToID("_SBVol3_L1Y") };
        private static readonly int[] s_SBVolL1Z = { Shader.PropertyToID("_SBVol0_L1Z"), Shader.PropertyToID("_SBVol1_L1Z"), Shader.PropertyToID("_SBVol2_L1Z"), Shader.PropertyToID("_SBVol3_L1Z") };
        private static readonly int[] s_SBVolMat = { Shader.PropertyToID("_SBVol0_WorldToNorm"), Shader.PropertyToID("_SBVol1_WorldToNorm"), Shader.PropertyToID("_SBVol2_WorldToNorm"), Shader.PropertyToID("_SBVol3_WorldToNorm") };
        private static readonly int[] s_SBVolParams = { Shader.PropertyToID("_SBVol0_Params"), Shader.PropertyToID("_SBVol1_Params"), Shader.PropertyToID("_SBVol2_Params"), Shader.PropertyToID("_SBVol3_Params") };
        private static readonly int[] s_SBVolExtra = { Shader.PropertyToID("_SBVol0_Extra"), Shader.PropertyToID("_SBVol1_Extra"), Shader.PropertyToID("_SBVol2_Extra"), Shader.PropertyToID("_SBVol3_Extra") };

        private struct SBVolSlotData
        {
            public Texture l0, l1x, l1y, l1z;
            public Matrix4x4 worldToNorm;
            public Vector4 paramsVec;
            public Vector4 extraVec;
        }

        private readonly SBVolSlotData[] m_SBSlotBuffer = new SBVolSlotData[MaxSBVolumes];
        private readonly List<FunGame.SurfaceBounceGI.SurfaceBounceVolume> m_VisibleSBVolumes = new List<FunGame.SurfaceBounceGI.SurfaceBounceVolume>(MaxSBVolumes);

        private static readonly int s_LightOriginRangeId = Shader.PropertyToID("_LightOriginRange");
        private static readonly int s_ShadowBiasParamsId = Shader.PropertyToID("_ShadowBiasParams");
        private static readonly int s_IsDirectionalId = Shader.PropertyToID("_IsDirectional");
        private static readonly int s_LightForwardAngleId = Shader.PropertyToID("_LightForwardAngle");
        private static readonly int s_LightColorBounceId = Shader.PropertyToID("_LightColorBounce");
        private static readonly int s_LightAreaRightId = Shader.PropertyToID("_LightAreaRight");
        private static readonly int s_LightAreaUpId = Shader.PropertyToID("_LightAreaUp");
        private static readonly int s_LightRsmShapeId = Shader.PropertyToID("_LightRsmShape");
        private static readonly int s_BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int s_ColorId = Shader.PropertyToID("_Color");
        private static readonly int s_BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int s_MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int s_BaseMapSTId = Shader.PropertyToID("_BaseMap_ST");
        private static readonly int s_RsmBaseColorId = Shader.PropertyToID("_RSM_BaseColor");
        private static readonly int s_RsmBaseMapId = Shader.PropertyToID("_RSM_BaseMap");
        private static readonly int s_RsmBaseMapSTId = Shader.PropertyToID("_RSM_BaseMap_ST");

        // Persistent GPU cache resources
        private RenderTexture m_ShadowAtlasColor;
        private RenderTexture m_ShadowAtlasDepth;
        private RenderTexture m_RsmFluxRT;
        private RenderTexture m_RsmNormalRT;
        private RenderTexture m_RsmPositionRT;
        private RenderTexture m_RsmDepthRT;
        private readonly RenderTargetIdentifier[] m_RsmMrts = new RenderTargetIdentifier[3];
        private Texture3D m_FallbackTex3D;
        private RenderTexture m_FallbackWhiteAO;
        private RTHandle m_FallbackWhiteAOH;

        private GraphicsBuffer m_LightGpuBuffer;
        private GraphicsBuffer m_VplBuffer;
        private int m_ActiveVplEnd = 0;

        private readonly InteriorGILightGPU[] m_GpuLightArray = new InteriorGILightGPU[InteriorGIManager.MaxShaderLights];
        private readonly Plane[] m_FrustumPlanes = new Plane[6];
        private readonly List<InteriorGILight> m_VisibleLights = new List<InteriorGILight>(16);
        private readonly List<InteriorGIRoomVolume> m_VisibleVolumes = new List<InteriorGIRoomVolume>(4);
        private readonly List<InteriorGILight> m_DirtyLights = new List<InteriorGILight>(16);
        private readonly List<InteriorGIRoomVolume> m_DirtyVolumes = new List<InteriorGIRoomVolume>(4);
        private readonly List<InteriorGIManager.TrackedRendererData> m_TempOccluders = new List<InteriorGIManager.TrackedRendererData>(128);

        private readonly MaterialPropertyBlock m_PassMpb = new MaterialPropertyBlock();

        private InteriorGISettings m_Settings;
        private Material m_ShadowRsmMat;
        private Material m_EdgeAOMat;
        private Material m_CompositeMat;
        private ComputeShader m_VolumeBakeCompute;
        private bool m_IsProbeCapture;

        private readonly ProfilingSampler m_SamplerCache = new ProfilingSampler("InteriorGI_UpdateCache");
        private readonly ProfilingSampler m_SamplerAO = new ProfilingSampler("InteriorGI_EdgeAO");
        private readonly ProfilingSampler m_SamplerBlurH = new ProfilingSampler("InteriorGI_BilateralBlurH");
        private readonly ProfilingSampler m_SamplerBlurV = new ProfilingSampler("InteriorGI_BilateralBlurV");
        private readonly ProfilingSampler m_SamplerComp = new ProfilingSampler("InteriorGI_Composite");

        public InteriorGIRenderPass(string featureName)
        {
            profilingSampler = new ProfilingSampler(featureName);
        }

        public void Setup(InteriorGISettings settings, Material shadowRsmMat, Material edgeAOMat, Material compositeMat, ComputeShader volumeBakeCompute, bool isProbeCapture)
        {
            m_Settings = settings;
            m_ShadowRsmMat = shadowRsmMat;
            m_EdgeAOMat = edgeAOMat;
            m_CompositeMat = compositeMat;
            m_VolumeBakeCompute = volumeBakeCompute;
            m_IsProbeCapture = isProbeCapture;
        }

        private void EnsurePersistentResources()
        {
            int targetAtlasSize = m_Settings != null ? (int)m_Settings.shadowAtlasResolution : 4096;
            InteriorGIManager.SetShadowAtlasSize(targetAtlasSize);
            int atlasSize = InteriorGIManager.ShadowAtlasSize;

            if (m_ShadowAtlasColor != null && m_ShadowAtlasColor.width != atlasSize)
                ReleaseRT(ref m_ShadowAtlasColor);
            if (m_ShadowAtlasDepth != null && m_ShadowAtlasDepth.width != atlasSize)
                ReleaseRT(ref m_ShadowAtlasDepth);

            if (m_ShadowAtlasColor == null || !m_ShadowAtlasColor.IsCreated())
            {
                // R16_UNorm cuts 4K atlas VRAM & bandwidth in half (64 MB -> 32 MB) with 0.15 mm precision at 10 m range!
                GraphicsFormat shadowFmt = GraphicsFormat.R32_SFloat;
                if (SystemInfo.IsFormatSupported(GraphicsFormat.R16_UNorm, GraphicsFormatUsage.Render | GraphicsFormatUsage.Sample))
                    shadowFmt = GraphicsFormat.R16_UNorm;
                else if (SystemInfo.IsFormatSupported(GraphicsFormat.R16_SFloat, GraphicsFormatUsage.Render | GraphicsFormatUsage.Sample))
                    shadowFmt = GraphicsFormat.R16_SFloat;

                m_ShadowAtlasColor = new RenderTexture(atlasSize, atlasSize, 0, shadowFmt)
                {
                    name = "_InteriorGI_ShadowAtlas",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
                m_ShadowAtlasColor.Create();
            }

            if (m_ShadowAtlasDepth == null || !m_ShadowAtlasDepth.IsCreated())
            {
                m_ShadowAtlasDepth = new RenderTexture(atlasSize, atlasSize, 24, GraphicsFormat.None)
                {
                    name = "_InteriorGI_ShadowAtlasDepth"
                };
                m_ShadowAtlasDepth.Create();
            }

            if (m_RsmFluxRT == null || !m_RsmFluxRT.IsCreated())
            {
                m_RsmFluxRT = new RenderTexture(RsmSize, RsmSize, 0, GraphicsFormat.R16G16B16A16_SFloat)
                {
                    name = "_InteriorGI_RSMFlux",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
                m_RsmFluxRT.Create();
            }

            if (m_RsmNormalRT == null || !m_RsmNormalRT.IsCreated())
            {
                m_RsmNormalRT = new RenderTexture(RsmSize, RsmSize, 0, GraphicsFormat.R16G16B16A16_SFloat)
                {
                    name = "_InteriorGI_RSMNormal",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
                m_RsmNormalRT.Create();
            }

            if (m_RsmPositionRT == null || !m_RsmPositionRT.IsCreated())
            {
                m_RsmPositionRT = new RenderTexture(RsmSize, RsmSize, 0, GraphicsFormat.R16G16B16A16_SFloat)
                {
                    name = "_InteriorGI_RSMPosition",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
                m_RsmPositionRT.Create();
            }

            if (m_RsmDepthRT == null || !m_RsmDepthRT.IsCreated())
            {
                m_RsmDepthRT = new RenderTexture(RsmSize, RsmSize, 16, GraphicsFormat.None)
                {
                    name = "_InteriorGI_RSMDepth"
                };
                m_RsmDepthRT.Create();
            }

            m_RsmMrts[0] = m_RsmFluxRT;
            m_RsmMrts[1] = m_RsmNormalRT;
            m_RsmMrts[2] = m_RsmPositionRT;

            if (m_FallbackTex3D == null)
            {
                m_FallbackTex3D = new Texture3D(1, 1, 1, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None);
                m_FallbackTex3D.SetPixel(0, 0, 0, Color.clear);
                m_FallbackTex3D.Apply(false, true);
            }

            if (m_FallbackWhiteAO == null || !m_FallbackWhiteAO.IsCreated())
            {
                m_FallbackWhiteAO = new RenderTexture(1, 1, 0, GraphicsFormat.R8_UNorm)
                {
                    name = "_InteriorGI_WhiteAO",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
                m_FallbackWhiteAO.Create();
                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = m_FallbackWhiteAO;
                GL.Clear(false, true, Color.white);
                RenderTexture.active = prev;

                m_FallbackWhiteAOH?.Release();
                m_FallbackWhiteAOH = RTHandles.Alloc(m_FallbackWhiteAO);
            }

            if (m_LightGpuBuffer == null || !m_LightGpuBuffer.IsValid())
            {
                m_LightGpuBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, InteriorGIManager.MaxShaderLights, Marshal.SizeOf<InteriorGILightGPU>());
            }

            if (m_VplBuffer == null || !m_VplBuffer.IsValid())
            {
                m_VplBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxVplCapacity, Marshal.SizeOf<BounceVPLGPU>());
                BounceVPLGPU[] zeroVpls = new BounceVPLGPU[MaxVplCapacity];
                m_VplBuffer.SetData(zeroVpls);
            }
        }

        public void Dispose()
        {
            ReleaseRT(ref m_ShadowAtlasColor);
            ReleaseRT(ref m_ShadowAtlasDepth);
            ReleaseRT(ref m_RsmFluxRT);
            ReleaseRT(ref m_RsmNormalRT);
            ReleaseRT(ref m_RsmPositionRT);
            ReleaseRT(ref m_RsmDepthRT);

            if (m_FallbackTex3D != null)
            {
                UnityEngine.Object.DestroyImmediate(m_FallbackTex3D);
                m_FallbackTex3D = null;
            }

            m_FallbackWhiteAOH?.Release();
            m_FallbackWhiteAOH = null;
            ReleaseRT(ref m_FallbackWhiteAO);

            m_LightGpuBuffer?.Release();
            m_LightGpuBuffer = null;

            m_VplBuffer?.Release();
            m_VplBuffer = null;
        }

        private static void ReleaseRT(ref RenderTexture rt)
        {
            if (rt != null)
            {
                if (rt.IsCreated())
                    rt.Release();
                UnityEngine.Object.DestroyImmediate(rt);
                rt = null;
            }
        }

        private void PrepareFrameData(Camera cam)
        {
            EnsurePersistentResources();

            GeometryUtility.CalculateFrustumPlanes(cam, m_FrustumPlanes);
            InteriorGIManager.GatherVisibleLights(m_FrustumPlanes, m_VisibleLights);
            InteriorGIManager.GatherVisibleVolumes(m_FrustumPlanes, m_VisibleVolumes);

            m_DirtyLights.Clear();
            m_DirtyVolumes.Clear();

            int maxUpdates = m_Settings.maxDirtyLightUpdatesPerFrame <= 0 ? int.MaxValue : m_Settings.maxDirtyLightUpdatesPerFrame;
            int maxVplEnd = 0;

            for (int i = 0; i < m_VisibleLights.Count; i++)
            {
                InteriorGILight l = m_VisibleLights[i];
                bool hasSlots = InteriorGIManager.EnsureAtlasSlots(l);
                if (hasSlots)
                {
                    int vplEnd = (l.atlasSlotBase + (l.lightType == InteriorLightType.Point ? 6 : 1)) * 64;
                    if (vplEnd > maxVplEnd)
                        maxVplEnd = vplEnd;
                }

                // Precompute view-projection matrices and GPU struct
                InteriorGILightGPU gpu = default;
                Vector3 pos = l.transform.position;
                Vector3 fwd = l.transform.forward;
                Vector3 right = l.transform.right;
                Vector3 up = l.transform.up;

                gpu.positionAndRange = new Vector4(pos.x, pos.y, pos.z, l.range);
                gpu.forwardAndType = new Vector4(fwd.x, fwd.y, fwd.z, (float)l.lightType);
                gpu.rightAndWidth = new Vector4(right.x, right.y, right.z, l.width);
                gpu.upAndHeight = new Vector4(up.x, up.y, up.z, l.height);
                Color linCol = l.color.linear;
                gpu.colorAndIntensity = new Vector4(linCol.r, linCol.g, linCol.b, l.intensity);
                float cosOuter = Mathf.Cos(l.spotAngle * 0.5f * Mathf.Deg2Rad);
                gpu.giParams = new Vector4(l.indirectIntensity, l.bounceIntensity, cosOuter, l.spotSoftness);
                gpu.shadowParams = new Vector4(hasSlots ? 1f : 0f, l.shadowBias, l.shadowNormalBias, l.shadowSoftness);
                bool isSmoothShadow = m_Settings.shadowEdgeMode == ShadowEdgeOverride.ForceSmooth ||
                                      (m_Settings.shadowEdgeMode == ShadowEdgeOverride.UsePerLight && l.shadowEdgeMode == ShadowEdgeMode.Smooth);
                float barnDoorSlope = Mathf.Tan(Mathf.Clamp(l.barnDoorAngle, 1f, 89f) * Mathf.Deg2Rad);
                gpu.shadowAtlasInfo = new Vector4(isSmoothShadow ? 1f : 0f, barnDoorSlope, l.doubleSided ? 1f : 0f, l.barnDoorLength);

                if (hasSlots)
                {
                    if (l.lightType == InteriorLightType.Directional)
                    {
                        // Safeguard #1, #2, #4: Tight ortho framing with upstream caster inclusion & dual-camera stability
                        int tileRes = Mathf.Max(1, InteriorGIManager.AtlasTileSize * l.atlasBlockDim);
                        Vector3 sunRayDir = fwd.normalized;
                        Vector3 sunRight = right.normalized;
                        Vector3 sunUp = up.normalized;

                        bool isCameraSnapped = l.directionalFramingMode == DirectionalFramingMode.CameraSnapped;
                        bool cameraRecenteredShadowOnly = false;

                        Vector3 anchorWS;
                        float halfWidth;

                        if (!isCameraSnapped)
                        {
                            // VolumeAnchored: tightly fit active InteriorGIRoomVolumes (0 ms idle when static)
                            bool hasVolBounds = false;
                            Bounds volBounds = default;
                            var allVols = InteriorGIManager.Volumes;
                            for (int vi = 0; vi < allVols.Count; vi++)
                            {
                                var vol = allVols[vi];
                                if (vol == null || !vol.isActiveAndEnabled) continue;
                                if (!hasVolBounds) { volBounds = vol.WorldBounds; hasVolBounds = true; }
                                else volBounds.Encapsulate(vol.WorldBounds);
                            }

                            if (!hasVolBounds)
                            {
                                volBounds = new Bounds(l.transform.position, Vector3.one * Mathf.Max(8f, l.directionalShadowDistance));
                            }

                            anchorWS = volBounds.center;
                            Vector3 e = volBounds.extents;
                            float ex = Mathf.Abs(sunRight.x) * e.x + Mathf.Abs(sunRight.y) * e.y + Mathf.Abs(sunRight.z) * e.z;
                            float ey = Mathf.Abs(sunUp.x) * e.x + Mathf.Abs(sunUp.y) * e.y + Mathf.Abs(sunUp.z) * e.z;
                            halfWidth = Mathf.Max(2f, Mathf.Max(ex, ey) + 0.5f);
                        }
                        else
                        {
                            // CameraSnapped: Guard against Editor Scene View vs Game View thrashing!
                            int camId = cam.GetInstanceID();
                            bool canOwn = !l.hasSnappedAnchor || l.lastOwnerCameraId == camId ||
                                          (Application.isPlaying && cam == Camera.main) ||
                                          (!Application.isPlaying && cam.cameraType == CameraType.SceneView);

                            halfWidth = Mathf.Max(3f, l.directionalShadowDistance * 0.5f);
                            float worldTexel = (halfWidth * 2f) / tileRes;
                            Vector3 targetFocus = cam.transform.position + cam.transform.forward * (halfWidth * 0.65f);

                            // Strict world-space texel snapping eliminates shadow swimming
                            float sx = Mathf.Round(Vector3.Dot(targetFocus, sunRight) / worldTexel) * worldTexel;
                            float sy = Mathf.Round(Vector3.Dot(targetFocus, sunUp) / worldTexel) * worldTexel;
                            float sz = Vector3.Dot(targetFocus, sunRayDir);
                            Vector3 snapped = sunRight * sx + sunUp * sy + sunRayDir * sz;

                            if (canOwn)
                            {
                                float moveThresh = Mathf.Max(worldTexel, l.directionalUpdateThreshold);
                                if (!l.hasSnappedAnchor || (snapped - l.lastSnappedAnchor).sqrMagnitude >= moveThresh * moveThresh)
                                {
                                    l.lastSnappedAnchor = snapped;
                                    l.hasSnappedAnchor = true;
                                    l.lastOwnerCameraId = camId;
                                    // ONLY re-render shadow tile — DO NOT dirty RSM or SurfaceBounceVolume on camera move!
                                    l.isShadowDirty = true;
                                    cameraRecenteredShadowOnly = !l.isDirectionalSettingsDirty;
                                }
                            }
                            anchorWS = l.hasSnappedAnchor ? l.lastSnappedAnchor : snapped;
                        }

                        // Compute tight ortho Z bounds pulling orthoMinZ back for upstream roofs/overhangs (Safeguard #2)
                        float receiverHalfZ = isCameraSnapped ? halfWidth : 8f;
                        if (!isCameraSnapped)
                        {
                            var allVols = InteriorGIManager.Volumes;
                            bool hasV = false;
                            Bounds vb = default;
                            for (int vi = 0; vi < allVols.Count; vi++)
                            {
                                var vol = allVols[vi];
                                if (vol == null || !vol.isActiveAndEnabled) continue;
                                if (!hasV) { vb = vol.WorldBounds; hasV = true; }
                                else vb.Encapsulate(vol.WorldBounds);
                            }
                            if (hasV)
                            {
                                Vector3 ve = vb.extents;
                                receiverHalfZ = Mathf.Abs(sunRayDir.x) * ve.x + Mathf.Abs(sunRayDir.y) * ve.y + Mathf.Abs(sunRayDir.z) * ve.z + 1.0f;
                            }
                        }

                        float casterMinZ, casterMaxZ;
                        InteriorGIManager.GatherDirectionalCasters(anchorWS, sunRight, sunUp, sunRayDir, halfWidth, out casterMinZ, out casterMaxZ, m_TempOccluders);

                        float minZ = float.IsInfinity(casterMinZ) ? -receiverHalfZ : Mathf.Min(-receiverHalfZ, casterMinZ - 1.0f);
                        float maxZ = float.IsNegativeInfinity(casterMaxZ) ? receiverHalfZ : Mathf.Max(receiverHalfZ, Mathf.Min(casterMaxZ + 0.5f, receiverHalfZ + 4.0f));
                        float depthSpan = Mathf.Max(1.0f, maxZ - minZ);
                        float texelSize = (halfWidth * 2f) / tileRes;

                        l.orthoCenterWS = anchorWS;
                        l.orthoHalfWidth = halfWidth;
                        l.orthoMinZ = minZ;
                        l.orthoDepthSpan = depthSpan;
                        l.orthoWorldTexelSize = texelSize;
                        if (cameraRecenteredShadowOnly)
                            l.isRsmDirty = false;
                        l.isDirectionalSettingsDirty = false;

                        // Small 0.5 m hardware clip padding guarantees upstream roofs/walls are never clipped at near=0
                        Vector3 camOrigin = anchorWS + sunRayDir * (minZ - 0.5f);
                        Matrix4x4 view = BuildViewMatrix(camOrigin, sunRayDir, sunUp);
                        Matrix4x4 proj = Matrix4x4.Ortho(-halfWidth, halfWidth, -halfWidth, halfWidth, 0.0f, depthSpan + 1.0f);
                        Matrix4x4 vp = proj * view;
                        l.shadowViewProjMatrices[0] = vp;
                        gpu.SetMatrix(0, vp);
                        gpu.SetTile(0, InteriorGIManager.GetTileUVScaleBias(l.atlasSlotBase, l.atlasBlockDim));

                        // Repurpose unused local-light struct fields cleanly (ZERO struct size change!)
                        gpu.positionAndRange = new Vector4(anchorWS.x, anchorWS.y, anchorWS.z, depthSpan);
                        gpu.rightAndWidth = new Vector4(sunRight.x, sunRight.y, sunRight.z, texelSize);
                        gpu.upAndHeight = new Vector4(sunUp.x, sunUp.y, sunUp.z, l.sunAngularSoftness);
                        gpu.giParams = new Vector4(l.indirectIntensity, l.bounceIntensity, l.enableContactShadows ? 1f : 0f, l.contactShadowLength);
                        gpu.shadowAtlasInfo = new Vector4(isSmoothShadow ? 1f : 0f, (float)l.directionalFramingMode, halfWidth, minZ);
                    }
                    else if (l.lightType == InteriorLightType.Point)
                    {
                        Matrix4x4 proj = Matrix4x4.Perspective(92f, 1f, 0.05f, l.range);
                        for (int f = 0; f < 6; f++)
                        {
                            Matrix4x4 view = BuildViewMatrix(pos, k_CubeDirs[f], k_CubeUps[f]);
                            Matrix4x4 vp = proj * view;
                            l.shadowViewProjMatrices[f] = vp;
                            gpu.SetMatrix(f, vp);
                            gpu.SetTile(f, InteriorGIManager.GetTileUVScaleBias(l.atlasSlotBase + f, 1));
                        }
                    }
                    else
                    {
                        float fov = l.lightType == InteriorLightType.AreaRect
                            ? Mathf.Clamp(l.barnDoorAngle * 2f + 16f, 45f, 165f)
                            : Mathf.Clamp(l.spotAngle + 4f, 15f, 155f);
                        Matrix4x4 proj = Matrix4x4.Perspective(fov, 1f, 0.05f, l.range);
                        Matrix4x4 view = BuildViewMatrix(pos, fwd, up);
                        Matrix4x4 vp = proj * view;
                        l.shadowViewProjMatrices[0] = vp;
                        gpu.SetMatrix(0, vp);
                        gpu.SetTile(0, InteriorGIManager.GetTileUVScaleBias(l.atlasSlotBase, l.atlasBlockDim));
                    }
                }

                m_GpuLightArray[i] = gpu;

                if (hasSlots && (l.isShadowDirty || l.isRsmDirty))
                {
                    m_DirtyLights.Add(l);
                }
            }

            // Camera-first dirty light prioritization: lights closest & near screen center update FIRST!
            if (m_DirtyLights.Count > maxUpdates && cam != null)
            {
                Vector3 camPos = cam.transform.position;
                Vector3 camFwd = cam.transform.forward;
                m_DirtyLights.Sort((a, b) =>
                {
                    Vector3 toA = a.transform.position - camPos;
                    Vector3 toB = b.transform.position - camPos;
                    float da = toA.magnitude;
                    float db = toB.magnitude;
                    float sa = da - Vector3.Dot(camFwd, da > 1e-4f ? toA / da : camFwd) * 6.0f;
                    float sb = db - Vector3.Dot(camFwd, db > 1e-4f ? toB / db : camFwd) * 6.0f;
                    return sa.CompareTo(sb);
                });
                m_DirtyLights.RemoveRange(maxUpdates, m_DirtyLights.Count - maxUpdates);
            }
            else if (m_DirtyLights.Count > maxUpdates)
            {
                m_DirtyLights.RemoveRange(maxUpdates, m_DirtyLights.Count - maxUpdates);
            }

            m_ActiveVplEnd = Mathf.Clamp(maxVplEnd, 0, MaxVplCapacity);

            if (m_VisibleLights.Count > 0)
            {
                m_LightGpuBuffer.SetData(m_GpuLightArray, 0, 0, m_VisibleLights.Count);
            }

            for (int i = 0; i < m_VisibleVolumes.Count; i++)
            {
                if (m_VisibleVolumes[i].isDirty || m_DirtyLights.Count > 0)
                    m_DirtyVolumes.Add(m_VisibleVolumes[i]);
            }
        }

        private static Matrix4x4 BuildViewMatrix(Vector3 pos, Vector3 forward, Vector3 up)
        {
            Quaternion rot = Quaternion.LookRotation(forward.normalized, up.normalized);
            Matrix4x4 worldToLocal = Matrix4x4.TRS(pos, rot, Vector3.one).inverse;
            // Unity view space looks down -Z
            return Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * worldToLocal;
        }

        // -----------------------------------------------------------------
        // Render Graph Pass Data Classes
        // -----------------------------------------------------------------
        private class CacheUpdatePassData
        {
            public List<InteriorGILight> dirtyLights;
            public List<InteriorGILight> visibleLights;
            public List<InteriorGIRoomVolume> dirtyVolumes;
            public List<InteriorGIManager.TrackedRendererData> tempOccluders;
            public RenderTexture shadowAtlasColor;
            public RenderTexture shadowAtlasDepth;
            public RenderTexture rsmFluxRT;
            public RenderTexture rsmNormalRT;
            public RenderTexture rsmPositionRT;
            public RenderTexture rsmDepthRT;
            public RenderTargetIdentifier[] rsmMrts;
            public Material shadowRsmMat;
            public ComputeShader volumeBakeCompute;
            public GraphicsBuffer lightGpuBuffer;
            public GraphicsBuffer vplBuffer;
            public int visibleLightCount;
            public int activeVplCount;
            public float indirectBounceIntensity;
            public float bounceColorSaturation;
            public float indirectRoomFill;
            public Matrix4x4 cameraView;
            public Matrix4x4 cameraProj;
            public int cameraPixelWidth;
            public int cameraPixelHeight;
        }

        private class EdgeAOPassData
        {
            public Material material;
            public TextureHandle cameraDepth;
            public TextureHandle cameraNormals;
            public Matrix4x4 invViewProj;
            public Vector4 ray00;
            public Vector4 rayDX;
            public Vector4 rayDY;
            public Vector4 aoParams;
            public Vector4 blurParams;
            public MaterialPropertyBlock mpb;
        }

        private class BlurPassData
        {
            public Material material;
            public int passIndex;
            public TextureHandle sourceAO;
            public TextureHandle cameraDepth;
            public Vector4 blurParams;
            public MaterialPropertyBlock mpb;
        }

        private class CompositePassData
        {
            public Material material;
            public TextureHandle colorCopy;
            public TextureHandle gBuffer0;
            public TextureHandle gBuffer1;
            public TextureHandle gBuffer2;
            public TextureHandle cameraDepth;
            public TextureHandle aoTexture;
            public RenderTexture shadowAtlas;
            public GraphicsBuffer lightsBuffer;
            public int lightCount;
            public Matrix4x4 invViewProj;
            public Matrix4x4 viewMat;
            public Matrix4x4 gpuProjMat;
            public Vector4 compositeParams;
            public Vector4 shadowAtlasTexel;
            public MaterialPropertyBlock mpb;

            public Texture vol0L0, vol0L1X, vol0L1Y, vol0L1Z;
            public Matrix4x4 vol0WorldToNorm;
            public Vector4 vol0Params;
            public Vector4 vol0Dims;

            public Texture vol1L0, vol1L1X, vol1L1Y, vol1L1Z;
            public Matrix4x4 vol1WorldToNorm;
            public Vector4 vol1Params;
            public Vector4 vol1Dims;

            public Vector4 sbFlags;
            public Vector4 sbNearParams;
            public Vector4 sbNearExtra;
            public SBVolSlotData[] sbSlots;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
            UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();

            if (resourceData.gBuffer == null || resourceData.gBuffer.Length < 3 ||
                !resourceData.gBuffer[0].IsValid() || !resourceData.gBuffer[1].IsValid() || !resourceData.gBuffer[2].IsValid() ||
                !resourceData.cameraDepthTexture.IsValid() || !resourceData.cameraNormalsTexture.IsValid() ||
                !resourceData.activeColorTexture.IsValid())
            {
                return;
            }

            PrepareFrameData(cameraData.camera);

            bool runAO = !m_IsProbeCapture && m_Settings.aoIntensity > 0.001f;

            // Gather visible unified SurfaceBounceVolumes (reusing camera frustum planes!)
            m_VisibleSBVolumes.Clear();
            bool useUnifiedSB = !m_IsProbeCapture && m_Settings.enableUnifiedSurfaceBounce;
            if (useUnifiedSB)
            {
                var allSB = FunGame.SurfaceBounceGI.SurfaceBounceVolume.ActiveVolumes;
                for (int i = 0; i < allSB.Count; i++)
                {
                    var v = allSB[i];
                    if (v == null || !v.isActiveAndEnabled || !v.HasBakedData || v.volumeL0 == null || !v.volumeL0.IsCreated())
                        continue;
                    if (GeometryUtility.TestPlanesAABB(m_FrustumPlanes, v.WorldBounds))
                    {
                        m_VisibleSBVolumes.Add(v);
                        if (m_VisibleSBVolumes.Count >= MaxSBVolumes)
                            break;
                    }
                }
            }

            // Zero-cost early-out when nothing is visible and AO is disabled
            if (!runAO && m_VisibleLights.Count == 0 && m_VisibleVolumes.Count == 0 && m_VisibleSBVolumes.Count == 0 && m_DirtyLights.Count == 0 && m_DirtyVolumes.Count == 0)
                return;

            // 1. Cache Update Pass (ONLY recorded when lights/objects/volumes actually moved, never recursively inside probe capture!)
            if (!m_IsProbeCapture && (m_DirtyLights.Count > 0 || m_DirtyVolumes.Count > 0 || InteriorGIManager.PendingClearedVplSlots.Count > 0))
            {
                using (IUnsafeRenderGraphBuilder builder = renderGraph.AddUnsafePass<CacheUpdatePassData>("InteriorGI_UpdateCache", out var cacheData, m_SamplerCache))
                {
                    builder.AllowPassCulling(false);

                    cacheData.dirtyLights = m_DirtyLights;
                    cacheData.visibleLights = m_VisibleLights;
                    cacheData.dirtyVolumes = m_DirtyVolumes;
                    cacheData.tempOccluders = m_TempOccluders;
                    cacheData.shadowAtlasColor = m_ShadowAtlasColor;
                    cacheData.shadowAtlasDepth = m_ShadowAtlasDepth;
                    cacheData.rsmFluxRT = m_RsmFluxRT;
                    cacheData.rsmNormalRT = m_RsmNormalRT;
                    cacheData.rsmPositionRT = m_RsmPositionRT;
                    cacheData.rsmDepthRT = m_RsmDepthRT;
                    cacheData.rsmMrts = m_RsmMrts;
                    cacheData.shadowRsmMat = m_ShadowRsmMat;
                    cacheData.volumeBakeCompute = m_VolumeBakeCompute;
                    cacheData.lightGpuBuffer = m_LightGpuBuffer;
                    cacheData.vplBuffer = m_VplBuffer;
                    cacheData.visibleLightCount = m_VisibleLights.Count;
                    cacheData.activeVplCount = m_ActiveVplEnd;
                    cacheData.indirectBounceIntensity = m_Settings.indirectBounceIntensity;
                    cacheData.bounceColorSaturation = m_Settings.bounceColorSaturation;
                    cacheData.indirectRoomFill = m_Settings.indirectRoomFill;
                    cacheData.cameraView = cameraData.GetViewMatrix();
                    cacheData.cameraProj = cameraData.GetProjectionMatrix();
                    cacheData.cameraPixelWidth = cameraData.cameraTargetDescriptor.width;
                    cacheData.cameraPixelHeight = cameraData.cameraTargetDescriptor.height;

                    builder.SetRenderFunc(static (CacheUpdatePassData data, UnsafeGraphContext rgContext) =>
                    {
                        CommandBuffer cmd = CommandBufferHelpers.GetNativeCommandBuffer(rgContext.cmd);
                        ExecuteCacheUpdate(cmd, data);
                    });
                }
            }

            // Compute accurate inverse View-Projection matching Blit.hlsl + ComputeWorldSpacePosition
            Matrix4x4 gpuProj = GL.GetGPUProjectionMatrix(cameraData.GetProjectionMatrix(), !resourceData.isActiveTargetBackBuffer);
            Matrix4x4 invViewProj = (gpuProj * cameraData.GetViewMatrix()).inverse;

            TextureHandle aoFinalTex;
            if (runAO)
            {
                // Precompute world-space corner rays per unit linear eye depth on CPU (replaces 28 float4x4 multiplies/pixel!)
                float nearRaw = SystemInfo.usesReversedZBuffer
                    ? 1f
                    : ((SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLCore || SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLES3) ? -1f : 0f);
                Vector3 camPos = cameraData.camera.transform.position;
                float invNear = 1f / Mathf.Max(cameraData.camera.nearClipPlane, 1e-4f);
                Vector3 p00 = invViewProj.MultiplyPoint(new Vector3(-1f, -1f, nearRaw));
                Vector3 p10 = invViewProj.MultiplyPoint(new Vector3( 1f, -1f, nearRaw));
                Vector3 p01 = invViewProj.MultiplyPoint(new Vector3(-1f,  1f, nearRaw));
                Vector3 ray00 = (p00 - camPos) * invNear;
                Vector3 rayDX = ((p10 - camPos) * invNear) - ray00;
                Vector3 rayDY = ((p01 - camPos) * invNear) - ray00;

                // Derive Render Graph descriptors from activeColorTexture
                TextureDesc aoDesc = resourceData.activeColorTexture.GetDescriptor(renderGraph);
                aoDesc.depthBufferBits = 0;
                aoDesc.msaaSamples = MSAASamples.None;
                aoDesc.clearBuffer = false;
                aoDesc.format = GraphicsFormat.R8G8B8A8_UNorm;
                if (m_Settings.downsampleAO)
                {
                    aoDesc.sizeMode = TextureSizeMode.Explicit;
                    aoDesc.width = Mathf.Max(1, cameraData.cameraTargetDescriptor.width / 2);
                    aoDesc.height = Mathf.Max(1, cameraData.cameraTargetDescriptor.height / 2);
                }

                aoDesc.name = "_InteriorGI_AORaw";
                TextureHandle aoTex0 = renderGraph.CreateTexture(aoDesc);

                aoDesc.name = "_InteriorGI_AOBlurH";
                TextureHandle aoTex1 = renderGraph.CreateTexture(aoDesc);

                TextureDesc aoFinalDesc = aoDesc;
                aoFinalDesc.format = GraphicsFormat.R8_UNorm;
                aoFinalDesc.name = "_InteriorGI_AOFinal";
                aoFinalTex = renderGraph.CreateTexture(aoFinalDesc);

                int aoW = m_Settings.downsampleAO ? Mathf.Max(1, cameraData.cameraTargetDescriptor.width / 2) : cameraData.cameraTargetDescriptor.width;
                int aoH = m_Settings.downsampleAO ? Mathf.Max(1, cameraData.cameraTargetDescriptor.height / 2) : cameraData.cameraTargetDescriptor.height;
                Vector4 aoParams = new Vector4(m_Settings.aoIntensity, m_Settings.aoWorldRadius, m_Settings.aoFalloff, m_Settings.edgeCreaseBoost);
                Vector4 blurParams = new Vector4(m_Settings.blurDepthSensitivity, m_Settings.blurNormalPower, 1f / Mathf.Max(1, aoW), 1f / Mathf.Max(1, aoH));

                // 2. Edge-Detected AO Pass
                using (IRasterRenderGraphBuilder builder = renderGraph.AddRasterRenderPass<EdgeAOPassData>("InteriorGI_EdgeAO", out var aoData, m_SamplerAO))
                {
                    aoData.material = m_EdgeAOMat;
                    aoData.cameraDepth = resourceData.cameraDepthTexture;
                    aoData.cameraNormals = resourceData.cameraNormalsTexture;
                    aoData.invViewProj = invViewProj;
                    aoData.ray00 = new Vector4(ray00.x, ray00.y, ray00.z, 0f);
                    aoData.rayDX = new Vector4(rayDX.x, rayDX.y, rayDX.z, 0f);
                    aoData.rayDY = new Vector4(rayDY.x, rayDY.y, rayDY.z, 0f);
                    aoData.aoParams = aoParams;
                    aoData.blurParams = blurParams;
                    aoData.mpb = m_PassMpb;

                    builder.UseTexture(aoData.cameraDepth, AccessFlags.Read);
                    builder.UseTexture(aoData.cameraNormals, AccessFlags.Read);
                    builder.SetRenderAttachment(aoTex0, 0, AccessFlags.Write);

                    builder.SetRenderFunc(static (EdgeAOPassData data, RasterGraphContext context) =>
                    {
                        data.mpb.Clear();
                        data.mpb.SetVector(s_BlitScaleBiasId, new Vector4(1f, 1f, 0f, 0f));
                        data.mpb.SetTexture(s_CameraDepthTexId, data.cameraDepth);
                        data.mpb.SetTexture(s_CameraNormalsTexId, data.cameraNormals);
                        data.mpb.SetMatrix(s_InvViewProjId, data.invViewProj);
                        data.mpb.SetVector(s_AORay00Id, data.ray00);
                        data.mpb.SetVector(s_AORayDXId, data.rayDX);
                        data.mpb.SetVector(s_AORayDYId, data.rayDY);
                        data.mpb.SetVector(s_AOParamsId, data.aoParams);
                        data.mpb.SetVector(s_AOBlurParamsId, data.blurParams);

                        context.cmd.DrawProcedural(Matrix4x4.identity, data.material, 0, MeshTopology.Triangles, 3, 1, data.mpb);
                    });
                }

                // 3. Separable Edge-Preserving Bilateral Blur H
                using (IRasterRenderGraphBuilder builder = renderGraph.AddRasterRenderPass<BlurPassData>("InteriorGI_BilateralBlurH", out var blurHData, m_SamplerBlurH))
                {
                    blurHData.material = m_EdgeAOMat;
                    blurHData.passIndex = 1;
                    blurHData.sourceAO = aoTex0;
                    blurHData.cameraDepth = resourceData.cameraDepthTexture;
                    blurHData.blurParams = blurParams;
                    blurHData.mpb = m_PassMpb;

                    builder.UseTexture(blurHData.sourceAO, AccessFlags.Read);
                    builder.UseTexture(blurHData.cameraDepth, AccessFlags.Read);
                    builder.SetRenderAttachment(aoTex1, 0, AccessFlags.Write);

                    builder.SetRenderFunc(static (BlurPassData data, RasterGraphContext context) =>
                    {
                        data.mpb.Clear();
                        data.mpb.SetVector(s_BlitScaleBiasId, new Vector4(1f, 1f, 0f, 0f));
                        data.mpb.SetTexture(s_BlitTextureId, data.sourceAO);
                        data.mpb.SetTexture(s_CameraDepthTexId, data.cameraDepth);
                        data.mpb.SetVector(s_AOBlurParamsId, data.blurParams);

                        context.cmd.DrawProcedural(Matrix4x4.identity, data.material, data.passIndex, MeshTopology.Triangles, 3, 1, data.mpb);
                    });
                }

                // 4. Separable Edge-Preserving Bilateral Blur V
                using (IRasterRenderGraphBuilder builder = renderGraph.AddRasterRenderPass<BlurPassData>("InteriorGI_BilateralBlurV", out var blurVData, m_SamplerBlurV))
                {
                    blurVData.material = m_EdgeAOMat;
                    blurVData.passIndex = 2;
                    blurVData.sourceAO = aoTex1;
                    blurVData.cameraDepth = resourceData.cameraDepthTexture;
                    blurVData.blurParams = blurParams;
                    blurVData.mpb = m_PassMpb;

                    builder.UseTexture(blurVData.sourceAO, AccessFlags.Read);
                    builder.UseTexture(blurVData.cameraDepth, AccessFlags.Read);
                    builder.SetRenderAttachment(aoFinalTex, 0, AccessFlags.Write);

                    builder.SetRenderFunc(static (BlurPassData data, RasterGraphContext context) =>
                    {
                        data.mpb.Clear();
                        data.mpb.SetVector(s_BlitScaleBiasId, new Vector4(1f, 1f, 0f, 0f));
                        data.mpb.SetTexture(s_BlitTextureId, data.sourceAO);
                        data.mpb.SetTexture(s_CameraDepthTexId, data.cameraDepth);
                        data.mpb.SetVector(s_AOBlurParamsId, data.blurParams);

                        context.cmd.DrawProcedural(Matrix4x4.identity, data.material, data.passIndex, MeshTopology.Triangles, 3, 1, data.mpb);
                    });
                }
            }
            else
            {
                aoFinalTex = renderGraph.ImportTexture(m_FallbackWhiteAOH);
            }

            // 5. Copy Active Color using built-in AddBlitPass before compositing
            TextureDesc copyDesc = resourceData.activeColorTexture.GetDescriptor(renderGraph);
            copyDesc.depthBufferBits = 0;
            copyDesc.clearBuffer = false;
            copyDesc.name = "_InteriorGI_ColorCopy";
            TextureHandle colorCopy = renderGraph.CreateTexture(copyDesc);
            renderGraph.AddBlitPass(resourceData.activeColorTexture, colorCopy, Vector2.one, Vector2.zero, passName: "InteriorGI_CopyColor");

            // 6. Final Direct + Cached Shadow + 3D Volume Bounce + Smooth AO Composite
            using (IRasterRenderGraphBuilder builder = renderGraph.AddRasterRenderPass<CompositePassData>("InteriorGI_Composite", out var compData, m_SamplerComp))
            {
                compData.material = m_CompositeMat;
                compData.colorCopy = colorCopy;
                compData.gBuffer0 = resourceData.gBuffer[0];
                compData.gBuffer1 = resourceData.gBuffer[1];
                compData.gBuffer2 = resourceData.gBuffer[2];
                compData.cameraDepth = resourceData.cameraDepthTexture;
                compData.aoTexture = aoFinalTex;
                compData.shadowAtlas = m_ShadowAtlasColor;
                compData.lightsBuffer = m_LightGpuBuffer;
                compData.lightCount = m_VisibleLights.Count;
                compData.invViewProj = invViewProj;
                compData.viewMat = cameraData.GetViewMatrix();
                compData.gpuProjMat = gpuProj;
                compData.compositeParams = new Vector4(m_Settings.directAOStrength, m_Settings.indirectAOStrength, m_Settings.skyAmbientKeep, m_Settings.specularBounceStrength);
                compData.shadowAtlasTexel = new Vector4(1f / InteriorGIManager.ShadowAtlasSize, 1f / InteriorGIManager.ShadowAtlasSize, InteriorGIManager.ShadowAtlasSize, InteriorGIManager.ShadowAtlasSize);
                compData.mpb = m_PassMpb;

                AssignVolumeData(0, compData);
                AssignVolumeData(1, compData);

                // Populate unified SurfaceBounceGI slots (zero extra fullscreen pass or color copy!)
                bool useNearDetail = m_VisibleSBVolumes.Count > 0 && m_Settings.enableNearCameraDetail && m_Settings.nearDetailIntensity > 0.001f;
                float sbGlobalMult = m_Settings.surfaceBounceMultiplier;
                for (int i = 0; i < MaxSBVolumes; i++)
                {
                    if (i < m_VisibleSBVolumes.Count)
                    {
                        var v = m_VisibleSBVolumes[i];
                        float minDim = Mathf.Max(0.25f, Mathf.Min(v.size.x, Mathf.Min(v.size.y, v.size.z)));
                        float edgeNorm = Mathf.Clamp(v.edgeBlendDistance / minDim, 0.02f, 0.5f);
                        Vector3Int gr = v.GridResolution;
                        m_SBSlotBuffer[i] = new SBVolSlotData
                        {
                            l0 = v.volumeL0,
                            l1x = v.volumeL1X,
                            l1y = v.volumeL1Y,
                            l1z = v.volumeL1Z,
                            worldToNorm = v.WorldToVolumeNormalized,
                            paramsVec = new Vector4(1f, edgeNorm, v.bounceIntensity * sbGlobalMult, v.directionalContrast),
                            extraVec = new Vector4(v.normalOffset, gr.x, gr.y, gr.z)
                        };
                    }
                    else
                    {
                        m_SBSlotBuffer[i] = new SBVolSlotData
                        {
                            l0 = m_FallbackTex3D,
                            l1x = m_FallbackTex3D,
                            l1y = m_FallbackTex3D,
                            l1z = m_FallbackTex3D,
                            worldToNorm = Matrix4x4.identity,
                            paramsVec = Vector4.zero,
                            extraVec = Vector4.zero
                        };
                    }
                }
                compData.sbFlags = new Vector4(m_VisibleSBVolumes.Count, useNearDetail ? 1f : 0f, sbGlobalMult, 0f);
                compData.sbNearParams = useNearDetail
                    ? new Vector4(m_Settings.nearDetailDistance, Mathf.Max(0.1f, m_Settings.nearDetailFadeWidth), m_Settings.nearDetailIntensity, m_Settings.nearDetailWorldRadius)
                    : Vector4.zero;
                compData.sbNearExtra = useNearDetail ? new Vector4(m_Settings.nearDetailSaturation, 0f, 0f, 0f) : Vector4.zero;
                compData.sbSlots = m_SBSlotBuffer;

                builder.UseTexture(compData.colorCopy, AccessFlags.Read);
                builder.UseTexture(compData.gBuffer0, AccessFlags.Read);
                builder.UseTexture(compData.gBuffer1, AccessFlags.Read);
                builder.UseTexture(compData.gBuffer2, AccessFlags.Read);
                builder.UseTexture(compData.cameraDepth, AccessFlags.Read);
                builder.UseTexture(compData.aoTexture, AccessFlags.Read);
                builder.SetRenderAttachment(resourceData.activeColorTexture, 0, AccessFlags.Write);

                builder.SetRenderFunc(static (CompositePassData data, RasterGraphContext context) =>
                {
                    data.mpb.Clear();
                    data.mpb.SetVector(s_BlitScaleBiasId, new Vector4(1f, 1f, 0f, 0f));
                    data.mpb.SetTexture(s_BlitTextureId, data.colorCopy);
                    data.mpb.SetTexture(s_GBuffer0Id, data.gBuffer0);
                    data.mpb.SetTexture(s_GBuffer1Id, data.gBuffer1);
                    data.mpb.SetTexture(s_GBuffer2Id, data.gBuffer2);
                    data.mpb.SetTexture(s_CameraDepthTexId, data.cameraDepth);
                    data.mpb.SetTexture(s_AOTextureId, data.aoTexture);
                    data.mpb.SetTexture(s_ShadowAtlasId, data.shadowAtlas);
                    data.mpb.SetBuffer(s_LightsBufferId, data.lightsBuffer);
                    data.mpb.SetInt(s_LightCountId, data.lightCount);
                    data.mpb.SetMatrix(s_InvViewProjId, data.invViewProj);
                    data.mpb.SetMatrix(s_ViewMatId, data.viewMat);
                    data.mpb.SetMatrix(s_GPUProjMatId, data.gpuProjMat);
                    data.mpb.SetVector(s_CompositeParamsId, data.compositeParams);
                    data.mpb.SetVector(s_ShadowAtlasTexelId, data.shadowAtlasTexel);

                    data.mpb.SetTexture(s_Vol0L0Id, data.vol0L0);
                    data.mpb.SetTexture(s_Vol0L1XId, data.vol0L1X);
                    data.mpb.SetTexture(s_Vol0L1YId, data.vol0L1Y);
                    data.mpb.SetTexture(s_Vol0L1ZId, data.vol0L1Z);
                    data.mpb.SetMatrix(s_Vol0WorldToNormId, data.vol0WorldToNorm);
                    data.mpb.SetVector(s_Vol0ParamsId, data.vol0Params);
                    data.mpb.SetVector(s_Vol0DimsId, data.vol0Dims);

                    data.mpb.SetTexture(s_Vol1L0Id, data.vol1L0);
                    data.mpb.SetTexture(s_Vol1L1XId, data.vol1L1X);
                    data.mpb.SetTexture(s_Vol1L1YId, data.vol1L1Y);
                    data.mpb.SetTexture(s_Vol1L1ZId, data.vol1L1Z);
                    data.mpb.SetMatrix(s_Vol1WorldToNormId, data.vol1WorldToNorm);
                    data.mpb.SetVector(s_Vol1ParamsId, data.vol1Params);
                    data.mpb.SetVector(s_Vol1DimsId, data.vol1Dims);

                    data.mpb.SetVector(s_SBFlagsId, data.sbFlags);
                    data.mpb.SetVector(s_SBNearDetailParamsId, data.sbNearParams);
                    data.mpb.SetVector(s_SBNearDetailExtraId, data.sbNearExtra);
                    for (int i = 0; i < MaxSBVolumes; i++)
                    {
                        var s = data.sbSlots[i];
                        data.mpb.SetTexture(s_SBVolL0[i], s.l0);
                        data.mpb.SetTexture(s_SBVolL1X[i], s.l1x);
                        data.mpb.SetTexture(s_SBVolL1Y[i], s.l1y);
                        data.mpb.SetTexture(s_SBVolL1Z[i], s.l1z);
                        data.mpb.SetMatrix(s_SBVolMat[i], s.worldToNorm);
                        data.mpb.SetVector(s_SBVolParams[i], s.paramsVec);
                        data.mpb.SetVector(s_SBVolExtra[i], s.extraVec);
                    }

                    context.cmd.DrawProcedural(Matrix4x4.identity, data.material, 0, MeshTopology.Triangles, 3, 1, data.mpb);
                });
            }
        }

        private void AssignVolumeData(int index, CompositePassData compData)
        {
            bool valid = index < m_VisibleVolumes.Count && m_VisibleVolumes[index] != null && m_VisibleVolumes[index].volumeL0 != null;
            if (!valid)
            {
                if (index == 0)
                {
                    compData.vol0L0 = m_FallbackTex3D;
                    compData.vol0L1X = m_FallbackTex3D;
                    compData.vol0L1Y = m_FallbackTex3D;
                    compData.vol0L1Z = m_FallbackTex3D;
                    compData.vol0WorldToNorm = Matrix4x4.identity;
                    compData.vol0Params = Vector4.zero;
                }
                else
                {
                    compData.vol1L0 = m_FallbackTex3D;
                    compData.vol1L1X = m_FallbackTex3D;
                    compData.vol1L1Y = m_FallbackTex3D;
                    compData.vol1L1Z = m_FallbackTex3D;
                    compData.vol1WorldToNorm = Matrix4x4.identity;
                    compData.vol1Params = Vector4.zero;
                }
                return;
            }

            InteriorGIRoomVolume v = m_VisibleVolumes[index];
            float minDim = Mathf.Max(0.1f, Mathf.Min(v.size.x, Mathf.Min(v.size.y, v.size.z)));
            float edgeBlendNorm = Mathf.Clamp(v.edgeBlendDistance / minDim, 0.02f, 0.5f);
            float contrast = m_Settings != null ? m_Settings.giDirectionalContrast : 1.35f;
            Vector4 volParams = new Vector4(1f, edgeBlendNorm, v.indirectBoost, contrast);

            Vector3Int gr = v.GridResolution;
            Vector4 volDims = new Vector4(gr.x, gr.y, gr.z, 0f);

            if (index == 0)
            {
                compData.vol0L0 = v.volumeL0;
                compData.vol0L1X = v.volumeL1X;
                compData.vol0L1Y = v.volumeL1Y;
                compData.vol0L1Z = v.volumeL1Z;
                compData.vol0WorldToNorm = v.WorldToVolumeNormalized;
                compData.vol0Params = volParams;
                compData.vol0Dims = volDims;
            }
            else
            {
                compData.vol1L0 = v.volumeL0;
                compData.vol1L1X = v.volumeL1X;
                compData.vol1L1Y = v.volumeL1Y;
                compData.vol1L1Z = v.volumeL1Z;
                compData.vol1WorldToNorm = v.WorldToVolumeNormalized;
                compData.vol1Params = volParams;
                compData.vol1Dims = volDims;
            }
        }

        private static void ExecuteCacheUpdate(CommandBuffer cmd, CacheUpdatePassData data)
        {
            // 0. Zero VPL slots freed by removed/disabled lights so no ghost bounce lingers!
            var clearedSlots = InteriorGIManager.PendingClearedVplSlots;
            if (clearedSlots.Count > 0)
            {
                cmd.SetComputeBufferParam(data.volumeBakeCompute, 0, "_VPLWriteBuffer", data.vplBuffer);
                cmd.SetComputeIntParam(data.volumeBakeCompute, "_RSMGridDim", RsmGridDimSpot);
                cmd.SetComputeIntParam(data.volumeBakeCompute, "_ClearVPL", 1);
                for (int ci = 0; ci < clearedSlots.Count; ci++)
                {
                    int slotIdx = clearedSlots[ci];
                    if (slotIdx >= 0 && slotIdx < InteriorGIManager.AtlasTilesPerRow * InteriorGIManager.AtlasTilesPerRow)
                    {
                        cmd.SetComputeIntParam(data.volumeBakeCompute, "_VPLWriteOffset", slotIdx * 64);
                        cmd.DispatchCompute(data.volumeBakeCompute, 0, 1, 1, 1);
                    }
                }
                clearedSlots.Clear();
            }

            // 1. Update dirty cached shadow tiles + RSM bounce VPLs
            for (int li = 0; li < data.dirtyLights.Count; li++)
            {
                InteriorGILight light = data.dirtyLights[li];
                if (light == null || light.atlasSlotBase < 0)
                    continue;

                Vector3 fwd = light.transform.forward;
                Vector3 right = light.transform.right;
                Vector3 up = light.transform.up;
                bool isDir = light.lightType == InteriorLightType.Directional;
                if (isDir)
                {
                    float dummyMinZ, dummyMaxZ;
                    InteriorGIManager.GatherDirectionalCasters(light.orthoCenterWS, right.normalized, up.normalized, fwd.normalized, light.orthoHalfWidth, out dummyMinZ, out dummyMaxZ, data.tempOccluders);
                }
                else
                {
                    InteriorGIManager.GatherRenderersInBounds(light.WorldBounds, data.tempOccluders);
                }

                int faceCount = light.lightType == InteriorLightType.Point ? 6 : 1;
                Vector3 pos = light.transform.position;
                Color linCol = light.color.linear;

                for (int face = 0; face < faceCount; face++)
                {
                    int slot = light.atlasSlotBase + face;
                    int blockDim = light.lightType == InteriorLightType.Point ? 1 : light.atlasBlockDim;
                    RectInt tileRect = InteriorGIManager.GetTilePixelRect(slot, blockDim);

                    // Compute face view/proj matching GPU struct
                    Matrix4x4 view, proj;
                    Vector3 renderOrigin = pos;
                    if (isDir)
                    {
                        Vector3 sunRayDir = fwd.normalized;
                        Vector3 camOrigin = light.orthoCenterWS + sunRayDir * (light.orthoMinZ - 0.5f);
                        proj = Matrix4x4.Ortho(-light.orthoHalfWidth, light.orthoHalfWidth, -light.orthoHalfWidth, light.orthoHalfWidth, 0.0f, light.orthoDepthSpan + 1.0f);
                        view = BuildViewMatrix(camOrigin, sunRayDir, up.normalized);
                    }
                    else if (light.lightType == InteriorLightType.Point)
                    {
                        proj = Matrix4x4.Perspective(92f, 1f, 0.05f, light.range);
                        view = BuildViewMatrix(pos, k_CubeDirs[face], k_CubeUps[face]);
                    }
                    else
                    {
                        float fov = light.lightType == InteriorLightType.AreaRect
                            ? Mathf.Clamp(light.barnDoorAngle * 2f + 16f, 45f, 165f)
                            : Mathf.Clamp(light.spotAngle + 4f, 15f, 155f);
                        proj = Matrix4x4.Perspective(fov, 1f, 0.05f, light.range);
                        view = BuildViewMatrix(pos, fwd, up);
                    }

                    // A) Render Shadow Tile into Persistent Shadow Atlas
                    cmd.SetRenderTarget(data.shadowAtlasColor, data.shadowAtlasDepth);
                    Rect vpRect = new Rect(tileRect.x, tileRect.y, tileRect.width, tileRect.height);
                    cmd.SetViewport(vpRect);
                    cmd.EnableScissorRect(vpRect);

                    // Tile-local clear (preserves all other cached light tiles!)
                    cmd.DrawProcedural(Matrix4x4.identity, data.shadowRsmMat, 0, MeshTopology.Triangles, 3, 1);

                    cmd.SetViewProjectionMatrices(view, proj);
                    if (isDir)
                    {
                        Vector3 sunRayDir = fwd.normalized;
                        cmd.SetGlobalFloat(s_IsDirectionalId, 1f);
                        cmd.SetGlobalVector(s_LightOriginRangeId, new Vector4(light.orthoCenterWS.x, light.orthoCenterWS.y, light.orthoCenterWS.z, light.orthoDepthSpan));
                        cmd.SetGlobalVector(s_LightForwardAngleId, new Vector4(sunRayDir.x, sunRayDir.y, sunRayDir.z, light.orthoMinZ));
                    }
                    else
                    {
                        cmd.SetGlobalFloat(s_IsDirectionalId, 0f);
                        cmd.SetGlobalVector(s_LightOriginRangeId, new Vector4(pos.x, pos.y, pos.z, light.range));
                    }
                    cmd.SetGlobalVector(s_ShadowBiasParamsId, new Vector4(light.shadowBias, light.shadowNormalBias, 0f, 0f));

                    DrawOccludersPass(cmd, data.tempOccluders, data.shadowRsmMat, 1, false);
                    cmd.DisableScissorRect();

                    // Step 1: Directional RSM bounce capture is added cleanly in Step 4
                    if (isDir)
                        continue;

                    // B) Render Reflective Shadow Map (RSM) & Extract VPLs if bounce > 0
                    if (light.bounceIntensity > 0.001f && light.intensity > 0.001f)
                    {
                        cmd.SetRenderTarget(data.rsmMrts, data.rsmDepthRT);
                        cmd.SetViewport(new Rect(0, 0, RsmSize, RsmSize));
                        cmd.ClearRenderTarget(true, true, Color.clear);
                        cmd.SetViewProjectionMatrices(view, proj);

                        float cosOuter = light.lightType == InteriorLightType.Point
                            ? -2f
                            : Mathf.Cos((light.lightType == InteriorLightType.AreaRect ? Mathf.Clamp(light.barnDoorAngle, 1f, 89f) : light.spotAngle * 0.5f) * Mathf.Deg2Rad);
                        cmd.SetGlobalVector(s_LightForwardAngleId, new Vector4(fwd.x, fwd.y, fwd.z, cosOuter));
                        cmd.SetGlobalVector(s_LightColorBounceId, new Vector4(
                            linCol.r * light.intensity * light.bounceIntensity,
                            linCol.g * light.intensity * light.bounceIntensity,
                            linCol.b * light.intensity * light.bounceIntensity,
                            light.lightType == InteriorLightType.AreaRect ? 1f : 0f));
                        cmd.SetGlobalVector(s_LightAreaRightId, new Vector4(right.x, right.y, right.z, light.width));
                        cmd.SetGlobalVector(s_LightAreaUpId, new Vector4(up.x, up.y, up.z, light.height));
                        float bdSlope = Mathf.Tan(Mathf.Clamp(light.barnDoorAngle, 1f, 89f) * Mathf.Deg2Rad);
                        cmd.SetGlobalVector(s_LightRsmShapeId, new Vector4(light.doubleSided ? 1f : 0f, bdSlope, light.spotSoftness, 0f));

                        DrawOccludersPass(cmd, data.tempOccluders, data.shadowRsmMat, 2, true);

                        int rsmGridDim = light.lightType == InteriorLightType.Point ? RsmGridDimPoint : RsmGridDimSpot;
                        int vplOffset = light.atlasSlotBase * 64 + (light.lightType == InteriorLightType.Point ? face * 16 : 0);

                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 0, "_RSMFluxTex", data.rsmFluxRT);
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 0, "_RSMNormalTex", data.rsmNormalRT);
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 0, "_RSMPositionTex", data.rsmPositionRT);
                        cmd.SetComputeBufferParam(data.volumeBakeCompute, 0, "_VPLWriteBuffer", data.vplBuffer);
                        cmd.SetComputeMatrixParam(data.volumeBakeCompute, "_RSMInvViewProj", (proj * view).inverse);
                        cmd.SetComputeVectorParam(data.volumeBakeCompute, "_RSMLightOriginRange", new Vector4(renderOrigin.x, renderOrigin.y, renderOrigin.z, light.range + (pos - renderOrigin).magnitude));
                        cmd.SetComputeIntParam(data.volumeBakeCompute, "_VPLWriteOffset", vplOffset);
                        cmd.SetComputeIntParam(data.volumeBakeCompute, "_RSMGridDim", rsmGridDim);
                        cmd.SetComputeIntParam(data.volumeBakeCompute, "_RSMTexSize", RsmSize);
                        cmd.SetComputeFloatParam(data.volumeBakeCompute, "_VPLRange", light.range * 1.25f);
                        cmd.SetComputeFloatParam(data.volumeBakeCompute, "_BounceColorSaturation", data.bounceColorSaturation);
                        cmd.SetComputeIntParam(data.volumeBakeCompute, "_ClearVPL", 0);
                        cmd.DispatchCompute(data.volumeBakeCompute, 0, 1, 1, 1);
                    }
                    else
                    {
                        int rsmGridDim = light.lightType == InteriorLightType.Point ? RsmGridDimPoint : RsmGridDimSpot;
                        int vplOffset = light.atlasSlotBase * 64 + (light.lightType == InteriorLightType.Point ? face * 16 : 0);
                        cmd.SetComputeBufferParam(data.volumeBakeCompute, 0, "_VPLWriteBuffer", data.vplBuffer);
                        cmd.SetComputeIntParam(data.volumeBakeCompute, "_VPLWriteOffset", vplOffset);
                        cmd.SetComputeIntParam(data.volumeBakeCompute, "_RSMGridDim", rsmGridDim);
                        cmd.SetComputeIntParam(data.volumeBakeCompute, "_ClearVPL", 1);
                        cmd.DispatchCompute(data.volumeBakeCompute, 0, 1, 1, 1);
                    }
                }

                if (!light.alwaysDynamic)
                {
                    light.isShadowDirty = false;
                    light.isRsmDirty = false;
                }
            }

            // 2. Update dirty 3D Room Irradiance Volumes
            if (data.visibleLightCount > 0 || data.dirtyVolumes.Count > 0)
            {
                for (int vi = 0; vi < data.dirtyVolumes.Count; vi++)
                {
                    InteriorGIRoomVolume vol = data.dirtyVolumes[vi];
                    if (vol == null || vol.volumeL0 == null)
                        continue;

                    Vector3Int res = vol.GridResolution;
                    int gx = Mathf.CeilToInt(res.x / 4f);
                    int gy = Mathf.CeilToInt(res.y / 4f);
                    int gz = Mathf.CeilToInt(res.z / 4f);

                    Color baseLin = vol.baseRoomAmbient.linear;
                    cmd.SetComputeMatrixParam(data.volumeBakeCompute, "_VolumeNormToWorld", vol.VolumeNormalizedToWorld);
                    cmd.SetComputeVectorParam(data.volumeBakeCompute, "_GridResolution", new Vector4(res.x, res.y, res.z, vol.indirectBoost));
                    cmd.SetComputeVectorParam(data.volumeBakeCompute, "_BaseRoomAmbient", new Vector4(baseLin.r, baseLin.g, baseLin.b, vol.bounceDiffusion));
                    cmd.SetComputeVectorParam(data.volumeBakeCompute, "_IndirectBounceParams", new Vector4(data.indirectBounceIntensity, data.indirectRoomFill, 0f, 0f));
                    cmd.SetComputeIntParam(data.volumeBakeCompute, "_VolumeLightCount", data.visibleLightCount);
                    cmd.SetComputeIntParam(data.volumeBakeCompute, "_VolumeVPLCount", data.activeVplCount);

                    cmd.SetComputeBufferParam(data.volumeBakeCompute, 1, "_VolumeLights", data.lightGpuBuffer);
                    cmd.SetComputeBufferParam(data.volumeBakeCompute, 1, "_VPLReadBuffer", data.vplBuffer);
                    cmd.SetComputeTextureParam(data.volumeBakeCompute, 1, "_VolumeShadowAtlas", data.shadowAtlasColor);
                    cmd.SetComputeTextureParam(data.volumeBakeCompute, 1, "_OutL0", vol.volumeL0);
                    cmd.SetComputeTextureParam(data.volumeBakeCompute, 1, "_OutL1X", vol.volumeL1X);
                    cmd.SetComputeTextureParam(data.volumeBakeCompute, 1, "_OutL1Y", vol.volumeL1Y);
                    cmd.SetComputeTextureParam(data.volumeBakeCompute, 1, "_OutL1Z", vol.volumeL1Z);
                    cmd.DispatchCompute(data.volumeBakeCompute, 1, gx, gy, gz);

                    // 2-step multi-bounce diffusion for BOTH L0 and L1X/Y/Z (keeps directionality consistent!)
                    if (vol.bounceDiffusion > 0.01f && vol.volumeTempL1X != null)
                    {
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 2, "_InL0", vol.volumeL0);
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 2, "_InL1X", vol.volumeL1X);
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 2, "_InL1Y", vol.volumeL1Y);
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 2, "_InL1Z", vol.volumeL1Z);
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 2, "_DiffOutL0", vol.volumeTemp);
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 2, "_DiffOutL1X", vol.volumeTempL1X);
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 2, "_DiffOutL1Y", vol.volumeTempL1Y);
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 2, "_DiffOutL1Z", vol.volumeTempL1Z);
                        cmd.DispatchCompute(data.volumeBakeCompute, 2, gx, gy, gz);

                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 2, "_InL0", vol.volumeTemp);
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 2, "_InL1X", vol.volumeTempL1X);
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 2, "_InL1Y", vol.volumeTempL1Y);
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 2, "_InL1Z", vol.volumeTempL1Z);
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 2, "_DiffOutL0", vol.volumeL0);
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 2, "_DiffOutL1X", vol.volumeL1X);
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 2, "_DiffOutL1Y", vol.volumeL1Y);
                        cmd.SetComputeTextureParam(data.volumeBakeCompute, 2, "_DiffOutL1Z", vol.volumeL1Z);
                        cmd.DispatchCompute(data.volumeBakeCompute, 2, gx, gy, gz);
                    }

                    vol.isDirty = false;
                    vol.RequestProbeDebugReadback();
                }
            }

            // Restore camera view/projection & viewport so downstream Render Graph passes see valid matrices
            cmd.SetViewProjectionMatrices(data.cameraView, data.cameraProj);
            cmd.SetViewport(new Rect(0, 0, data.cameraPixelWidth, data.cameraPixelHeight));
        }

        private static void DrawOccludersPass(CommandBuffer cmd, List<InteriorGIManager.TrackedRendererData> occluders, Material mat, int passIndex, bool setRsmGlobals)
        {
            Material lastMat = null;
            bool hasLastMat = false;
            for (int i = 0; i < occluders.Count; i++)
            {
                var td = occluders[i];
                MeshRenderer mr = td.renderer;
                if (mr == null)
                    continue;

                Mesh mesh = td.meshFilter != null ? td.meshFilter.sharedMesh : null;
                int subCount = mesh != null ? mesh.subMeshCount : 1;

                if (setRsmGlobals)
                {
                    Material[] mats = td.sharedMaterials;
                    for (int s = 0; s < subCount; s++)
                    {
                        Material srcMat = (mats != null && s < mats.Length) ? mats[s] : null;
                        // Deduplicate redundant global uploads when consecutive submeshes share the same Material!
                        if (!hasLastMat || srcMat != lastMat)
                        {
                            hasLastMat = true;
                            lastMat = srcMat;
                            Color baseCol = new Color(0.75f, 0.75f, 0.75f, 1f);
                            Texture baseTex = Texture2D.whiteTexture;
                            Vector4 st = new Vector4(1f, 1f, 0f, 0f);

                            if (srcMat != null)
                            {
                                if (srcMat.HasProperty(s_BaseColorId))
                                    baseCol = srcMat.GetColor(s_BaseColorId);
                                else if (srcMat.HasProperty(s_ColorId))
                                    baseCol = srcMat.GetColor(s_ColorId);

                                if (srcMat.HasProperty(s_BaseMapId))
                                {
                                    Texture t = srcMat.GetTexture(s_BaseMapId);
                                    if (t != null) baseTex = t;
                                    st = srcMat.GetVector(s_BaseMapSTId);
                                }
                                else if (srcMat.HasProperty(s_MainTexId))
                                {
                                    Texture t = srcMat.GetTexture(s_MainTexId);
                                    if (t != null) baseTex = t;
                                }
                            }

                            cmd.SetGlobalColor(s_RsmBaseColorId, baseCol.linear);
                            cmd.SetGlobalTexture(s_RsmBaseMapId, baseTex);
                            cmd.SetGlobalVector(s_RsmBaseMapSTId, st);
                        }
                        cmd.DrawRenderer(mr, mat, s, passIndex);
                    }
                }
                else
                {
                    for (int s = 0; s < subCount; s++)
                        cmd.DrawRenderer(mr, mat, s, passIndex);
                }
            }
        }
    }
}
