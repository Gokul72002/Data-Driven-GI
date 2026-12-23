using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace FunGame.SurfaceBounceGI
{
    [Serializable]
    public class SurfaceBounceSettings
    {
        [Header("Volume Bounce Balance")]
        [Range(0f, 4f)] public float globalBounceMultiplier = 1.0f;

        [Header("Near-Camera High-Detail Bounce")]
        [Tooltip("Adds real-time per-pixel screen-space color bounce & surface detail to objects near the camera.")]
        public bool enableNearCameraDetail = true;
        [Tooltip("Maximum distance from the camera (in meters) where high-detail bounce is calculated.")]
        [Range(1f, 30f)] public float nearDetailDistance = 8.0f;
        [Tooltip("Smooth fade width (in meters) before near-camera detail reaches 0.")]
        [Range(0.5f, 10f)] public float nearDetailFadeWidth = 3.0f;
        [Tooltip("Strength of near-camera surface-to-surface color bounce.")]
        [Range(0f, 3f)] public float nearDetailIntensity = 1.2f;
        [Tooltip("World-space reach (meters) of near-camera bounce sampling around each surface.")]
        [Range(0.2f, 2.5f)] public float nearDetailWorldRadius = 1.0f;
        [Tooltip("Color saturation boost for near-camera bounce bleeding.")]
        [Range(0f, 2.5f)] public float nearDetailSaturation = 1.35f;
    }

    /// <summary>
    /// Standalone URP Render Graph Renderer Feature for SurfaceBounceVolume.
    /// Supports time-sliced real-time 3D SH bounce updates + near-camera high-detail screen-space bounce.
    /// Strictly applies ONLY inside active SurfaceBounceVolume boxes.
    /// </summary>
    [DisallowMultipleRendererFeature("Surface Bounce GI")]
    [SupportedOnRenderer(typeof(UniversalRendererData))]
    public class SurfaceBounceRendererFeature : ScriptableRendererFeature
    {
        public static bool IsCapturingProbes = false;

        [SerializeField] private SurfaceBounceSettings m_Settings = new SurfaceBounceSettings();
        [SerializeField] private Shader m_CompositeShader;

        private SurfaceBouncePass m_Pass;
        private Material m_CompositeMat;
        private int m_LastRtTickFrame = -1;

        public SurfaceBounceSettings Settings => m_Settings;

        public override void Create()
        {
            AssignDefaultShader();
            if (m_CompositeMat == null && m_CompositeShader != null)
                m_CompositeMat = CoreUtils.CreateEngineMaterial(m_CompositeShader);
            if (m_Pass == null)
                m_Pass = new SurfaceBouncePass(name);
        }

        private void OnValidate()
        {
            AssignDefaultShader();
        }

        private void AssignDefaultShader()
        {
            if (m_CompositeShader == null)
                m_CompositeShader = Shader.Find("Hidden/SurfaceBounceGI/Composite");
#if UNITY_EDITOR
            if (m_CompositeShader == null)
                m_CompositeShader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>("Assets/SurfaceBounceGI/Shaders/SurfaceBounceComposite.shader");
#endif
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (IsCapturingProbes)
                return;

            CameraType camType = renderingData.cameraData.cameraType;
            if (camType == CameraType.Preview || camType == CameraType.Reflection || UniversalRenderer.IsOffscreenDepthTexture(ref renderingData.cameraData))
                return;

            var volumes = SurfaceBounceVolume.ActiveVolumes;
            if (volumes.Count == 0)
                return;

            // Tick time-sliced real-time probe updates safely BEFORE Render Graph starts
            int frame = Time.frameCount;
            if (!Application.isPlaying || m_LastRtTickFrame != frame)
            {
                m_LastRtTickFrame = frame;
                for (int i = 0; i < volumes.Count; i++)
                {
                    var v = volumes[i];
                    if (v != null && v.isActiveAndEnabled && v.realtimeUpdate)
                    {
                        v.TickRealtimeUpdate();
                    }
                }
            }

            AssignDefaultShader();
            if (m_CompositeMat == null && m_CompositeShader != null)
                m_CompositeMat = CoreUtils.CreateEngineMaterial(m_CompositeShader);
            if (m_CompositeMat == null)
                return;

            m_Pass.renderPassEvent = RenderPassEvent.AfterRenderingOpaques;
            m_Pass.ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal);
            m_Pass.Setup(m_CompositeMat, m_Settings);
            renderer.EnqueuePass(m_Pass);
        }

        protected override void Dispose(bool disposing)
        {
            m_Pass?.Dispose();
            m_Pass = null;
            CoreUtils.Destroy(m_CompositeMat);
            m_CompositeMat = null;
        }
    }

    internal class SurfaceBouncePass : ScriptableRenderPass
    {
        private const int MaxVolumes = 4;

        private static readonly int s_BlitScaleBiasId = Shader.PropertyToID("_BlitScaleBias");
        private static readonly int s_BlitTextureId = Shader.PropertyToID("_BlitTexture");
        private static readonly int s_CameraDepthTexId = Shader.PropertyToID("_CameraDepthTexture");
        private static readonly int s_CameraNormalsTexId = Shader.PropertyToID("_CameraNormalsTexture");
        private static readonly int s_GBuffer0Id = Shader.PropertyToID("_GBuffer0");
        private static readonly int s_FlagsId = Shader.PropertyToID("_SurfaceBounceFlags");
        private static readonly int s_NearParamsId = Shader.PropertyToID("_NearDetailParams");
        private static readonly int s_NearExtraId = Shader.PropertyToID("_NearDetailExtra");
        private static readonly int s_InvViewProjId = Shader.PropertyToID("_SurfaceBounce_InvViewProj");
        private static readonly int s_ProjMatrixId = Shader.PropertyToID("_SurfaceBounce_Proj");

        private static readonly int[] s_VolL0 = { Shader.PropertyToID("_SBVol0_L0"), Shader.PropertyToID("_SBVol1_L0"), Shader.PropertyToID("_SBVol2_L0"), Shader.PropertyToID("_SBVol3_L0") };
        private static readonly int[] s_VolL1X = { Shader.PropertyToID("_SBVol0_L1X"), Shader.PropertyToID("_SBVol1_L1X"), Shader.PropertyToID("_SBVol2_L1X"), Shader.PropertyToID("_SBVol3_L1X") };
        private static readonly int[] s_VolL1Y = { Shader.PropertyToID("_SBVol0_L1Y"), Shader.PropertyToID("_SBVol1_L1Y"), Shader.PropertyToID("_SBVol2_L1Y"), Shader.PropertyToID("_SBVol3_L1Y") };
        private static readonly int[] s_VolL1Z = { Shader.PropertyToID("_SBVol0_L1Z"), Shader.PropertyToID("_SBVol1_L1Z"), Shader.PropertyToID("_SBVol2_L1Z"), Shader.PropertyToID("_SBVol3_L1Z") };
        private static readonly int[] s_VolMat = { Shader.PropertyToID("_SBVol0_WorldToNorm"), Shader.PropertyToID("_SBVol1_WorldToNorm"), Shader.PropertyToID("_SBVol2_WorldToNorm"), Shader.PropertyToID("_SBVol3_WorldToNorm") };
        private static readonly int[] s_VolParams = { Shader.PropertyToID("_SBVol0_Params"), Shader.PropertyToID("_SBVol1_Params"), Shader.PropertyToID("_SBVol2_Params"), Shader.PropertyToID("_SBVol3_Params") };
        private static readonly int[] s_VolExtra = { Shader.PropertyToID("_SBVol0_Extra"), Shader.PropertyToID("_SBVol1_Extra"), Shader.PropertyToID("_SBVol2_Extra"), Shader.PropertyToID("_SBVol3_Extra") };

        private Material m_Mat;
        private SurfaceBounceSettings m_Settings;
        private Texture3D m_FallbackTex3D;
        private readonly Plane[] m_FrustumPlanes = new Plane[6];
        private readonly List<SurfaceBounceVolume> m_Visible = new List<SurfaceBounceVolume>(MaxVolumes);
        private readonly MaterialPropertyBlock m_Mpb = new MaterialPropertyBlock();

        private struct VolSlotData
        {
            public Texture l0, l1x, l1y, l1z;
            public Matrix4x4 worldToNorm;
            public Vector4 paramsVec;
            public Vector4 extraVec;
        }

        private class PassData
        {
            public Material material;
            public MaterialPropertyBlock mpb;
            public TextureHandle nearColor;
            public bool useNearDetail;
            public TextureHandle cameraDepth;
            public TextureHandle cameraNormals;
            public TextureHandle gBuffer0;
            public bool hasGBuffer0;
            public Matrix4x4 invViewProj;
            public Matrix4x4 proj;
            public Vector4 nearParams;
            public Vector4 nearExtra;
            public VolSlotData[] slots;
        }

        private readonly VolSlotData[] m_SlotBuffer = new VolSlotData[MaxVolumes];

        public SurfaceBouncePass(string featureName)
        {
            profilingSampler = new ProfilingSampler(featureName);
        }

        public void Setup(Material mat, SurfaceBounceSettings settings)
        {
            m_Mat = mat;
            m_Settings = settings;
        }

        public void Dispose()
        {
            if (m_FallbackTex3D != null)
            {
                UnityEngine.Object.DestroyImmediate(m_FallbackTex3D);
                m_FallbackTex3D = null;
            }
        }

        private void EnsureFallback()
        {
            if (m_FallbackTex3D == null)
            {
                m_FallbackTex3D = new Texture3D(1, 1, 1, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None);
                m_FallbackTex3D.SetPixel(0, 0, 0, Color.clear);
                m_FallbackTex3D.Apply(false, true);
            }
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
            UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();

            if (!resourceData.activeColorTexture.IsValid() ||
                !resourceData.cameraDepthTexture.IsValid() ||
                !resourceData.cameraNormalsTexture.IsValid())
            {
                return;
            }

            // Frustum-cull baked/active volumes
            GeometryUtility.CalculateFrustumPlanes(cameraData.camera, m_FrustumPlanes);
            m_Visible.Clear();
            var all = SurfaceBounceVolume.ActiveVolumes;
            for (int i = 0; i < all.Count; i++)
            {
                var v = all[i];
                if (v == null || !v.isActiveAndEnabled || !v.HasBakedData || v.volumeL0 == null || !v.volumeL0.IsCreated())
                    continue;
                if (GeometryUtility.TestPlanesAABB(m_FrustumPlanes, v.WorldBounds))
                {
                    m_Visible.Add(v);
                    if (m_Visible.Count >= MaxVolumes)
                        break;
                }
            }

            if (m_Visible.Count == 0)
                return;

            EnsureFallback();

            float globalMult = m_Settings != null ? m_Settings.globalBounceMultiplier : 1f;
            for (int i = 0; i < MaxVolumes; i++)
            {
                if (i < m_Visible.Count)
                {
                    var v = m_Visible[i];
                    float minDim = Mathf.Max(0.25f, Mathf.Min(v.size.x, Mathf.Min(v.size.y, v.size.z)));
                    float edgeNorm = Mathf.Clamp(v.edgeBlendDistance / minDim, 0.02f, 0.5f);
                    m_SlotBuffer[i] = new VolSlotData
                    {
                        l0 = v.volumeL0,
                        l1x = v.volumeL1X,
                        l1y = v.volumeL1Y,
                        l1z = v.volumeL1Z,
                        worldToNorm = v.WorldToVolumeNormalized,
                        paramsVec = new Vector4(1f, edgeNorm, v.bounceIntensity * globalMult, v.directionalContrast),
                        extraVec = new Vector4(v.normalOffset, 0f, 0f, 0f)
                    };
                }
                else
                {
                    m_SlotBuffer[i] = new VolSlotData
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

            // Optional half-res color snapshot ONLY when Near-Camera High-Detail Bounce is enabled
            bool useNearDetail = m_Settings != null && m_Settings.enableNearCameraDetail && m_Settings.nearDetailIntensity > 0.001f;
            TextureHandle nearColor = TextureHandle.nullHandle;
            if (useNearDetail)
            {
                TextureDesc nearDesc = resourceData.activeColorTexture.GetDescriptor(renderGraph);
                nearDesc.depthBufferBits = 0;
                nearDesc.msaaSamples = MSAASamples.None;
                nearDesc.clearBuffer = false;
                nearDesc.sizeMode = TextureSizeMode.Explicit;
                nearDesc.width = Mathf.Max(1, cameraData.cameraTargetDescriptor.width / 2);
                nearDesc.height = Mathf.Max(1, cameraData.cameraTargetDescriptor.height / 2);
                nearDesc.name = "_SurfaceBounce_NearColor";
                nearColor = renderGraph.CreateTexture(nearDesc);
                renderGraph.AddBlitPass(resourceData.activeColorTexture, nearColor, Vector2.one, Vector2.zero, passName: "SurfaceBounce_NearColorCopy");
            }

            bool hasGBuffer0 = resourceData.gBuffer != null && resourceData.gBuffer.Length > 0 && resourceData.gBuffer[0].IsValid();
            Matrix4x4 projMat = cameraData.GetProjectionMatrix();
            Matrix4x4 gpuProj = GL.GetGPUProjectionMatrix(projMat, !resourceData.isActiveTargetBackBuffer);
            Matrix4x4 invViewProj = (gpuProj * cameraData.GetViewMatrix()).inverse;

            Vector4 nearParams = useNearDetail
                ? new Vector4(m_Settings.nearDetailDistance, Mathf.Max(0.1f, m_Settings.nearDetailFadeWidth), m_Settings.nearDetailIntensity, m_Settings.nearDetailWorldRadius)
                : Vector4.zero;
            Vector4 nearExtra = useNearDetail
                ? new Vector4(m_Settings.nearDetailSaturation, 1f, 0f, 0f)
                : Vector4.zero;

            using (var builder = renderGraph.AddRasterRenderPass<PassData>("SurfaceBounceGI_Composite", out var data, profilingSampler))
            {
                data.material = m_Mat;
                data.mpb = m_Mpb;
                data.useNearDetail = useNearDetail;
                data.nearColor = nearColor;
                data.cameraDepth = resourceData.cameraDepthTexture;
                data.cameraNormals = resourceData.cameraNormalsTexture;
                data.hasGBuffer0 = hasGBuffer0;
                data.invViewProj = invViewProj;
                data.proj = projMat;
                data.nearParams = nearParams;
                data.nearExtra = nearExtra;
                data.slots = m_SlotBuffer;

                if (useNearDetail)
                    builder.UseTexture(data.nearColor, AccessFlags.Read);
                builder.UseTexture(data.cameraDepth, AccessFlags.Read);
                builder.UseTexture(data.cameraNormals, AccessFlags.Read);
                if (hasGBuffer0)
                {
                    data.gBuffer0 = resourceData.gBuffer[0];
                    builder.UseTexture(data.gBuffer0, AccessFlags.Read);
                }

                // Additive blend directly onto active HDR color buffer (preserves existing lighting!)
                builder.SetRenderAttachment(resourceData.activeColorTexture, 0, AccessFlags.ReadWrite);

                builder.SetRenderFunc(static (PassData d, RasterGraphContext ctx) =>
                {
                    d.mpb.Clear();
                    d.mpb.SetVector(s_BlitScaleBiasId, new Vector4(1f, 1f, 0f, 0f));
                    if (d.useNearDetail)
                        d.mpb.SetTexture(s_BlitTextureId, d.nearColor);
                    d.mpb.SetTexture(s_CameraDepthTexId, d.cameraDepth);
                    d.mpb.SetTexture(s_CameraNormalsTexId, d.cameraNormals);
                    if (d.hasGBuffer0)
                        d.mpb.SetTexture(s_GBuffer0Id, d.gBuffer0);
                    d.mpb.SetVector(s_FlagsId, new Vector4(d.hasGBuffer0 ? 1f : 0f, d.useNearDetail ? 1f : 0f, 0f, 0f));
                    d.mpb.SetVector(s_NearParamsId, d.nearParams);
                    d.mpb.SetVector(s_NearExtraId, d.nearExtra);
                    d.mpb.SetMatrix(s_InvViewProjId, d.invViewProj);
                    d.mpb.SetMatrix(s_ProjMatrixId, d.proj);

                    for (int i = 0; i < MaxVolumes; i++)
                    {
                        var s = d.slots[i];
                        d.mpb.SetTexture(s_VolL0[i], s.l0);
                        d.mpb.SetTexture(s_VolL1X[i], s.l1x);
                        d.mpb.SetTexture(s_VolL1Y[i], s.l1y);
                        d.mpb.SetTexture(s_VolL1Z[i], s.l1z);
                        d.mpb.SetMatrix(s_VolMat[i], s.worldToNorm);
                        d.mpb.SetVector(s_VolParams[i], s.paramsVec);
                        d.mpb.SetVector(s_VolExtra[i], s.extraVec);
                    }

                    ctx.cmd.DrawProcedural(Matrix4x4.identity, d.material, 0, MeshTopology.Triangles, 3, 1, d.mpb);
                });
            }
        }
    }
}
