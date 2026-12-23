using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace FunGame.SurfaceBounceGI
{
    public enum BounceProbeResolution
    {
        Res16 = 16,
        Res32 = 32
    }

    /// <summary>
    /// Standalone localized surface-to-surface bounce light volume.
    /// Captures the REAL lit scene (works with Unity Lights, InteriorGILights, and Emissive)
    /// into a cached 3D L0+L1 Spherical Harmonics probe grid ONLY inside this box.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Surface Bounce GI/Surface Bounce Volume")]
    public class SurfaceBounceVolume : MonoBehaviour
    {
        public static readonly List<SurfaceBounceVolume> ActiveVolumes = new List<SurfaceBounceVolume>(16);

        private static readonly Vector3[] k_FaceDirs =
        {
            Vector3.right, Vector3.left,
            Vector3.up, Vector3.down,
            Vector3.forward, Vector3.back
        };

        private static readonly Vector3[] k_FaceUps =
        {
            Vector3.up, Vector3.up,
            Vector3.back, Vector3.forward,
            Vector3.up, Vector3.up
        };

        private static readonly string[] k_FaceTexNames =
        {
            "_FacePX", "_FaceNX", "_FacePY", "_FaceNY", "_FacePZ", "_FaceNZ"
        };

        [Header("Volume Bounds")]
        public Vector3 size = new Vector3(6f, 4f, 8f);

        [Header("Probe Grid Settings")]
        [Tooltip("Distance between bounce probes in meters. Lower = tighter color bleed, higher = faster bake.")]
        [Range(0.5f, 4.0f)] public float probeSpacing = 1.6f;
        [Range(2, 12)] public int maxProbesPerAxis = 8;
        [Tooltip("Resolution per cubemap face when capturing real scene bounce colors.")]
        public BounceProbeResolution probeResolution = BounceProbeResolution.Res16;
        [Tooltip("Layers captured by bounce probes (exclude UI / invisible triggers).")]
        public LayerMask captureLayers = ~0;
        [Tooltip("If enabled, clears sky background to black during probe capture so outdoor sky doesn't wash out interior bounce.")]
        public bool ignoreSky = true;
        [Tooltip("Maximum HDR radiance accepted per captured texel (prevents specular fireflies from blowing out a probe).")]
        [Range(1f, 32f)] public float maxRadianceClamp = 12f;

        [Header("Bounce Light Quality")]
        [Min(0f)] public float bounceIntensity = 1.8f;
        [Tooltip("Boosts color saturation of bounced light in Linear space so red/orange/blue surfaces bleed vividly.")]
        [Range(0f, 2.5f)] public float bounceSaturation = 1.4f;
        [Tooltip("Directional L1 contrast so ceilings facing down catch strong floor/wall bounce.")]
        [Range(0.5f, 2.5f)] public float directionalContrast = 1.45f;
        [Tooltip("Spreads bounced light smoothly to neighboring probes (2-pass L0+L1 diffusion).")]
        [Range(0f, 1f)] public float multiBounceDiffusion = 0.35f;
        [Tooltip("Fade distance in meters inside the box boundary. Outside this box = 0 bounce cost.")]
        [Range(0.05f, 2.5f)] public float edgeBlendDistance = 0.75f;
        [Tooltip("Offsets probe lookup slightly along surface normal to avoid dark self-wall sampling.")]
        [Range(0f, 0.6f)] public float normalOffset = 0.22f;

        [Header("Real-Time Updating")]
        [Tooltip("Continuously updates bounce probes over time (time-sliced) so moving lights and colors update in real time without frame spikes.")]
        public bool realtimeUpdate = true;
        [Tooltip("Number of probes captured per frame during real-time updates (lower = faster FPS, higher = faster response).")]
        [Range(1, 16)] public int probesUpdatedPerFrame = 4;
        [Tooltip("Also run real-time probe updates in Edit Mode (Scene View).")]
        public bool updateInEditMode = true;

        [Header("Baking")]
        public bool autoBakeOnPlayStart = false;
        [SerializeField] private ComputeShader m_IntegrateCompute;

        [Header("Debug Probe Gizmos")]
        public bool showProbeGizmos = true;
        public bool showDirectionArrows = true;
        public bool showProbesOnlyWhenSelected = false;
        [Range(0.04f, 0.45f)] public float probeGizmoRadius = 0.16f;
        [Range(0.5f, 4f)] public float probePreviewGain = 1.5f;

        // Cached GPU 3D SH textures
        public RenderTexture volumeL0 { get; private set; }
        public RenderTexture volumeL1X { get; private set; }
        public RenderTexture volumeL1Y { get; private set; }
        public RenderTexture volumeL1Z { get; private set; }
        public Vector3Int GridResolution { get; private set; }
        public bool HasBakedData { get; private set; }
        public float LastBakeMs { get; private set; }

        private Color[] m_ProbeColors;
        private Vector3[] m_ProbeDomDirs;
        private Vector3Int m_CachedGizmoRes;
        private bool m_ReadbackPending;

        // Real-time time-sliced capture state
        private int m_RtCursorIndex = 0;
        private int m_LastRealtimeFrame = -1;
        private GameObject m_RtCamGO;
        private Camera m_RtCam;
        private RenderTexture[] m_RtFaces;
        private int m_RtFaceRes;

        public Bounds WorldBounds
        {
            get
            {
                Matrix4x4 trs = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
                Vector3 half = size * 0.5f;
                Vector3 r = trs.MultiplyVector(new Vector3(half.x, 0f, 0f));
                Vector3 u = trs.MultiplyVector(new Vector3(0f, half.y, 0f));
                Vector3 f = trs.MultiplyVector(new Vector3(0f, 0f, half.z));
                Vector3 ext = new Vector3(
                    Mathf.Abs(r.x) + Mathf.Abs(u.x) + Mathf.Abs(f.x),
                    Mathf.Abs(r.y) + Mathf.Abs(u.y) + Mathf.Abs(f.y),
                    Mathf.Abs(r.z) + Mathf.Abs(u.z) + Mathf.Abs(f.z)
                );
                return new Bounds(transform.position, ext * 2f);
            }
        }

        public Matrix4x4 WorldToVolumeNormalized
        {
            get
            {
                Matrix4x4 invTrs = Matrix4x4.TRS(transform.position, transform.rotation, size).inverse;
                return Matrix4x4.TRS(Vector3.one * 0.5f, Quaternion.identity, Vector3.one) * invTrs;
            }
        }

        public Matrix4x4 VolumeNormalizedToWorld
        {
            get
            {
                Matrix4x4 trs = Matrix4x4.TRS(transform.position, transform.rotation, size);
                return trs * Matrix4x4.TRS(-Vector3.one * 0.5f, Quaternion.identity, Vector3.one);
            }
        }

        public Vector3Int ComputeGridResolution()
        {
            float step = Mathf.Max(0.5f, probeSpacing);
            return new Vector3Int(
                Mathf.Clamp(Mathf.CeilToInt(size.x / step), 2, maxProbesPerAxis),
                Mathf.Clamp(Mathf.CeilToInt(size.y / step), 2, maxProbesPerAxis),
                Mathf.Clamp(Mathf.CeilToInt(size.z / step), 2, maxProbesPerAxis)
            );
        }

        private void AssignComputeShader()
        {
#if UNITY_EDITOR
            if (m_IntegrateCompute == null)
            {
                string[] guids = UnityEditor.AssetDatabase.FindAssets("SurfaceBounceIntegrate t:ComputeShader");
                if (guids.Length > 0)
                {
                    m_IntegrateCompute = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(
                        UnityEditor.AssetDatabase.GUIDToAssetPath(guids[0]));
                }
            }
#endif
        }

        private void OnEnable()
        {
            AssignComputeShader();
            if (!ActiveVolumes.Contains(this))
                ActiveVolumes.Add(this);
        }

        private void Start()
        {
            if (Application.isPlaying && autoBakeOnPlayStart && !HasBakedData)
            {
                BakeVolume();
            }
        }

        private void OnDisable()
        {
            ActiveVolumes.Remove(this);
            ReleaseRealtimeResources();
            ReleaseTextures();
        }

        private void ReleaseRealtimeResources()
        {
            if (m_RtFaces != null)
            {
                for (int f = 0; f < m_RtFaces.Length; f++)
                {
                    if (m_RtFaces[f] != null)
                    {
                        if (m_RtFaces[f].IsCreated())
                            m_RtFaces[f].Release();
                        DestroyImmediate(m_RtFaces[f]);
                    }
                }
                m_RtFaces = null;
            }
            if (m_RtCamGO != null)
            {
                DestroyImmediate(m_RtCamGO);
                m_RtCamGO = null;
                m_RtCam = null;
            }
        }

        private void EnsureRealtimeResources(int faceRes, float maxDim)
        {
            if (m_RtCamGO == null)
            {
                m_RtCamGO = new GameObject("_SurfaceBounceRTCam") { hideFlags = HideFlags.HideAndDontSave };
                m_RtCam = m_RtCamGO.AddComponent<Camera>();
                m_RtCam.enabled = false;
                m_RtCam.allowHDR = true;
                m_RtCam.allowMSAA = false;
                m_RtCam.fieldOfView = 90f;
                m_RtCam.aspect = 1f;
                m_RtCam.nearClipPlane = 0.12f;
            }

            m_RtCam.farClipPlane = Mathf.Max(12f, maxDim * 2.5f);
            m_RtCam.cullingMask = captureLayers;
            m_RtCam.clearFlags = ignoreSky ? CameraClearFlags.SolidColor : CameraClearFlags.Skybox;
            m_RtCam.backgroundColor = Color.black;

            if (m_RtFaces == null || m_RtFaceRes != faceRes || m_RtFaces[0] == null || !m_RtFaces[0].IsCreated())
            {
                if (m_RtFaces != null)
                {
                    for (int f = 0; f < m_RtFaces.Length; f++)
                    {
                        if (m_RtFaces[f] != null)
                        {
                            if (m_RtFaces[f].IsCreated())
                                m_RtFaces[f].Release();
                            DestroyImmediate(m_RtFaces[f]);
                        }
                    }
                }
                m_RtFaceRes = faceRes;
                m_RtFaces = new RenderTexture[6];
                for (int f = 0; f < 6; f++)
                {
                    m_RtFaces[f] = new RenderTexture(faceRes, faceRes, 16, GraphicsFormat.R16G16B16A16_SFloat)
                    {
                        name = $"_SB_RTFace{f}",
                        filterMode = FilterMode.Point,
                        wrapMode = TextureWrapMode.Clamp
                    };
                    m_RtFaces[f].Create();
                }
            }
        }

        /// <summary>
        /// Time-sliced real-time update: captures a few probes per frame with zero frame hitch.
        /// Safe to call from Editor Scene View or Play Mode.
        /// </summary>
        public void TickRealtimeUpdate()
        {
            if (!realtimeUpdate || SurfaceBounceRendererFeature.IsCapturingProbes)
                return;
            if (!Application.isPlaying && !updateInEditMode)
                return;

            int frame = Time.frameCount;
            if (Application.isPlaying && m_LastRealtimeFrame == frame)
                return;
            m_LastRealtimeFrame = frame;

            AssignComputeShader();
            if (m_IntegrateCompute == null)
                return;

            EnsureTextures();
            Vector3Int res = GridResolution;
            int total = res.x * res.y * res.z;
            if (total <= 0)
                return;

            int faceRes = (int)probeResolution;
            float maxDim = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            EnsureRealtimeResources(faceRes, maxDim);

            Matrix4x4 normToWorld = VolumeNormalizedToWorld;
            float flipY = SystemInfo.graphicsUVStartsAtTop ? -1f : 1f;
            int budget = Mathf.Clamp(probesUpdatedPerFrame, 1, total);

            bool prevCap = SurfaceBounceRendererFeature.IsCapturingProbes;
            SurfaceBounceRendererFeature.IsCapturingProbes = true;

            try
            {
                int kIntegrate = 0;
                for (int f = 0; f < 6; f++)
                    m_IntegrateCompute.SetTexture(kIntegrate, k_FaceTexNames[f], m_RtFaces[f]);
                m_IntegrateCompute.SetTexture(kIntegrate, "_OutL0", volumeL0);
                m_IntegrateCompute.SetTexture(kIntegrate, "_OutL1X", volumeL1X);
                m_IntegrateCompute.SetTexture(kIntegrate, "_OutL1Y", volumeL1Y);
                m_IntegrateCompute.SetTexture(kIntegrate, "_OutL1Z", volumeL1Z);
                m_IntegrateCompute.SetInt("_FaceRes", faceRes);
                m_IntegrateCompute.SetFloat("_BounceSaturation", bounceSaturation);
                m_IntegrateCompute.SetFloat("_MaxRadianceClamp", maxRadianceClamp);
                m_IntegrateCompute.SetFloat("_FlipY", flipY);

                for (int p = 0; p < budget; p++)
                {
                    int idx = m_RtCursorIndex % total;
                    m_RtCursorIndex = (m_RtCursorIndex + 1) % total;

                    int x = idx % res.x;
                    int y = (idx / res.x) % res.y;
                    int z = idx / (res.x * res.y);

                    Vector3 uvw = new Vector3((x + 0.5f) / res.x, (y + 0.5f) / res.y, (z + 0.5f) / res.z);
                    m_RtCamGO.transform.position = normToWorld.MultiplyPoint3x4(uvw);

                    for (int f = 0; f < 6; f++)
                    {
                        m_RtCamGO.transform.rotation = Quaternion.LookRotation(k_FaceDirs[f], k_FaceUps[f]);
                        m_RtCam.targetTexture = m_RtFaces[f];
                        m_RtCam.Render();
                    }
                    m_RtCam.targetTexture = null;

                    m_IntegrateCompute.SetInts("_ProbeCoord", x, y, z);
                    m_IntegrateCompute.Dispatch(kIntegrate, 1, 1, 1);

                    // Once a full cycle completes, run smoothing pass & update debug gizmo colors
                    if (m_RtCursorIndex == 0)
                    {
                        RunDiffusionPass(res);
                        RequestProbeReadback();
                    }
                }

                HasBakedData = true;
            }
            finally
            {
                SurfaceBounceRendererFeature.IsCapturingProbes = prevCap;
            }
        }

        private void RunDiffusionPass(Vector3Int res)
        {
            if (multiBounceDiffusion <= 0.01f || m_IntegrateCompute == null)
                return;

            RenderTexture tL0 = CreateVolumeRT("SB_TmpL0", res);
            RenderTexture tL1X = CreateVolumeRT("SB_TmpL1X", res);
            RenderTexture tL1Y = CreateVolumeRT("SB_TmpL1Y", res);
            RenderTexture tL1Z = CreateVolumeRT("SB_TmpL1Z", res);

            int kDiffuse = 1;
            int gx = Mathf.CeilToInt(res.x / 4f);
            int gy = Mathf.CeilToInt(res.y / 4f);
            int gz = Mathf.CeilToInt(res.z / 4f);
            m_IntegrateCompute.SetInts("_GridResolution", res.x, res.y, res.z);
            m_IntegrateCompute.SetFloat("_DiffuseStrength", multiBounceDiffusion);

            m_IntegrateCompute.SetTexture(kDiffuse, "_InL0", volumeL0);
            m_IntegrateCompute.SetTexture(kDiffuse, "_InL1X", volumeL1X);
            m_IntegrateCompute.SetTexture(kDiffuse, "_InL1Y", volumeL1Y);
            m_IntegrateCompute.SetTexture(kDiffuse, "_InL1Z", volumeL1Z);
            m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL0", tL0);
            m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1X", tL1X);
            m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1Y", tL1Y);
            m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1Z", tL1Z);
            m_IntegrateCompute.Dispatch(kDiffuse, gx, gy, gz);

            m_IntegrateCompute.SetTexture(kDiffuse, "_InL0", tL0);
            m_IntegrateCompute.SetTexture(kDiffuse, "_InL1X", tL1X);
            m_IntegrateCompute.SetTexture(kDiffuse, "_InL1Y", tL1Y);
            m_IntegrateCompute.SetTexture(kDiffuse, "_InL1Z", tL1Z);
            m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL0", volumeL0);
            m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1X", volumeL1X);
            m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1Y", volumeL1Y);
            m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1Z", volumeL1Z);
            m_IntegrateCompute.Dispatch(kDiffuse, gx, gy, gz);

            ReleaseRT(tL0); ReleaseRT(tL1X); ReleaseRT(tL1Y); ReleaseRT(tL1Z);
        }

        private void OnValidate()
        {
            size = Vector3.Max(size, Vector3.one * 0.5f);
            AssignComputeShader();
        }

        public void EnsureTextures()
        {
            Vector3Int res = ComputeGridResolution();
            if (GridResolution == res && volumeL0 != null && volumeL0.IsCreated())
                return;

            ReleaseTextures();
            GridResolution = res;

            volumeL0 = CreateVolumeRT("SB_L0", res);
            volumeL1X = CreateVolumeRT("SB_L1X", res);
            volumeL1Y = CreateVolumeRT("SB_L1Y", res);
            volumeL1Z = CreateVolumeRT("SB_L1Z", res);
        }

        private static RenderTexture CreateVolumeRT(string rtName, Vector3Int res)
        {
            var desc = new RenderTextureDescriptor(res.x, res.y, GraphicsFormat.R16G16B16A16_SFloat, 0)
            {
                dimension = TextureDimension.Tex3D,
                volumeDepth = res.z,
                enableRandomWrite = true,
                msaaSamples = 1,
                useMipMap = false,
                autoGenerateMips = false
            };

            var rt = new RenderTexture(desc)
            {
                name = rtName,
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            rt.Create();
            return rt;
        }

        public void ClearCache()
        {
            HasBakedData = false;
            m_ProbeColors = null;
            m_ProbeDomDirs = null;
            ReleaseTextures();
#if UNITY_EDITOR
            UnityEditor.SceneView.RepaintAll();
#endif
        }

        public void ReleaseTextures()
        {
            ReleaseRT(volumeL0); volumeL0 = null;
            ReleaseRT(volumeL1X); volumeL1X = null;
            ReleaseRT(volumeL1Y); volumeL1Y = null;
            ReleaseRT(volumeL1Z); volumeL1Z = null;
            HasBakedData = false;
        }

        private static void ReleaseRT(RenderTexture rt)
        {
            if (rt != null)
            {
                if (rt.IsCreated())
                    rt.Release();
                DestroyImmediate(rt);
            }
        }

        /// <summary>
        /// Captures the REAL lit scene (all Unity lights, InteriorGILights, shadows, textures, emissive)
        /// at every probe inside this volume and integrates cosine-weighted L0+L1 SH on the GPU.
        /// </summary>
        public void BakeVolume()
        {
            AssignComputeShader();
            if (m_IntegrateCompute == null)
            {
                Debug.LogError("[SurfaceBounceGI] Missing SurfaceBounceIntegrate.compute shader!", this);
                return;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            EnsureTextures();

            Vector3Int res = GridResolution;
            int faceRes = (int)probeResolution;
            float maxDim = Mathf.Max(size.x, Mathf.Max(size.y, size.z));

            // Create temporary probe capture camera
            GameObject camGO = new GameObject("_SurfaceBounceProbeCam") { hideFlags = HideFlags.HideAndDontSave };
            Camera probeCam = camGO.AddComponent<Camera>();
            probeCam.enabled = false;
            probeCam.allowHDR = true;
            probeCam.allowMSAA = false;
            probeCam.fieldOfView = 90f;
            probeCam.aspect = 1f;
            probeCam.nearClipPlane = 0.12f;
            probeCam.farClipPlane = Mathf.Max(12f, maxDim * 2.5f);
            probeCam.cullingMask = captureLayers;
            probeCam.clearFlags = ignoreSky ? CameraClearFlags.SolidColor : CameraClearFlags.Skybox;
            probeCam.backgroundColor = Color.black;

            // Allocate 6 tiny face RTs
            RenderTexture[] faces = new RenderTexture[6];
            for (int f = 0; f < 6; f++)
            {
                faces[f] = RenderTexture.GetTemporary(faceRes, faceRes, 16, GraphicsFormat.R16G16B16A16_SFloat);
                faces[f].filterMode = FilterMode.Point;
                faces[f].wrapMode = TextureWrapMode.Clamp;
            }

            Matrix4x4 normToWorld = VolumeNormalizedToWorld;
            float flipY = SystemInfo.graphicsUVStartsAtTop ? -1f : 1f;

            // Disable our own bounce composite while capturing to avoid exponential self-feedback!
            bool prevCapturing = SurfaceBounceRendererFeature.IsCapturingProbes;
            SurfaceBounceRendererFeature.IsCapturingProbes = true;

            try
            {
                int kIntegrate = 0;
                for (int f = 0; f < 6; f++)
                    m_IntegrateCompute.SetTexture(kIntegrate, k_FaceTexNames[f], faces[f]);
                m_IntegrateCompute.SetTexture(kIntegrate, "_OutL0", volumeL0);
                m_IntegrateCompute.SetTexture(kIntegrate, "_OutL1X", volumeL1X);
                m_IntegrateCompute.SetTexture(kIntegrate, "_OutL1Y", volumeL1Y);
                m_IntegrateCompute.SetTexture(kIntegrate, "_OutL1Z", volumeL1Z);
                m_IntegrateCompute.SetInt("_FaceRes", faceRes);
                m_IntegrateCompute.SetFloat("_BounceSaturation", bounceSaturation);
                m_IntegrateCompute.SetFloat("_MaxRadianceClamp", maxRadianceClamp);
                m_IntegrateCompute.SetFloat("_FlipY", flipY);

                for (int z = 0; z < res.z; z++)
                {
                    float wz = (z + 0.5f) / res.z;
                    for (int y = 0; y < res.y; y++)
                    {
                        float wy = (y + 0.5f) / res.y;
                        for (int x = 0; x < res.x; x++)
                        {
                            float wx = (x + 0.5f) / res.x;
                            Vector3 worldPos = normToWorld.MultiplyPoint3x4(new Vector3(wx, wy, wz));
                            camGO.transform.position = worldPos;

                            for (int f = 0; f < 6; f++)
                            {
                                camGO.transform.rotation = Quaternion.LookRotation(k_FaceDirs[f], k_FaceUps[f]);
                                probeCam.targetTexture = faces[f];
                                probeCam.Render();
                            }
                            probeCam.targetTexture = null;

                            m_IntegrateCompute.SetInts("_ProbeCoord", x, y, z);
                            m_IntegrateCompute.Dispatch(kIntegrate, 1, 1, 1);
                        }
                    }
                }

                // 2-pass multi-bounce L0+L1 diffusion for silky-smooth surface transitions
                if (multiBounceDiffusion > 0.01f)
                {
                    RenderTexture tL0 = CreateVolumeRT("SB_TmpL0", res);
                    RenderTexture tL1X = CreateVolumeRT("SB_TmpL1X", res);
                    RenderTexture tL1Y = CreateVolumeRT("SB_TmpL1Y", res);
                    RenderTexture tL1Z = CreateVolumeRT("SB_TmpL1Z", res);

                    int kDiffuse = 1;
                    int gx = Mathf.CeilToInt(res.x / 4f);
                    int gy = Mathf.CeilToInt(res.y / 4f);
                    int gz = Mathf.CeilToInt(res.z / 4f);
                    m_IntegrateCompute.SetInts("_GridResolution", res.x, res.y, res.z);
                    m_IntegrateCompute.SetFloat("_DiffuseStrength", multiBounceDiffusion);

                    // Pass 1: volume -> temp
                    m_IntegrateCompute.SetTexture(kDiffuse, "_InL0", volumeL0);
                    m_IntegrateCompute.SetTexture(kDiffuse, "_InL1X", volumeL1X);
                    m_IntegrateCompute.SetTexture(kDiffuse, "_InL1Y", volumeL1Y);
                    m_IntegrateCompute.SetTexture(kDiffuse, "_InL1Z", volumeL1Z);
                    m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL0", tL0);
                    m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1X", tL1X);
                    m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1Y", tL1Y);
                    m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1Z", tL1Z);
                    m_IntegrateCompute.Dispatch(kDiffuse, gx, gy, gz);

                    // Pass 2: temp -> volume
                    m_IntegrateCompute.SetTexture(kDiffuse, "_InL0", tL0);
                    m_IntegrateCompute.SetTexture(kDiffuse, "_InL1X", tL1X);
                    m_IntegrateCompute.SetTexture(kDiffuse, "_InL1Y", tL1Y);
                    m_IntegrateCompute.SetTexture(kDiffuse, "_InL1Z", tL1Z);
                    m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL0", volumeL0);
                    m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1X", volumeL1X);
                    m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1Y", volumeL1Y);
                    m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1Z", volumeL1Z);
                    m_IntegrateCompute.Dispatch(kDiffuse, gx, gy, gz);

                    ReleaseRT(tL0); ReleaseRT(tL1X); ReleaseRT(tL1Y); ReleaseRT(tL1Z);
                }

                HasBakedData = true;
            }
            finally
            {
                SurfaceBounceRendererFeature.IsCapturingProbes = prevCapturing;
                for (int f = 0; f < 6; f++)
                    RenderTexture.ReleaseTemporary(faces[f]);
                DestroyImmediate(camGO);
            }

            sw.Stop();
            LastBakeMs = (float)sw.Elapsed.TotalMilliseconds;
            RequestProbeReadback();
        }

        public void RequestProbeReadback()
        {
            if (m_ReadbackPending || volumeL0 == null || !volumeL0.IsCreated())
                return;

            Vector3Int res = GridResolution;
            int total = res.x * res.y * res.z;
            m_ReadbackPending = true;

            AsyncGPUReadback.Request(volumeL0, 0, TextureFormat.RGBAFloat, req =>
            {
                m_ReadbackPending = false;
                if (req.hasError || !req.done || this == null)
                    return;

                if (m_ProbeColors == null || m_ProbeColors.Length != total)
                    m_ProbeColors = new Color[total];
                m_CachedGizmoRes = res;

                int layers = Mathf.Min(req.layerCount, res.z);
                for (int z = 0; z < layers; z++)
                {
                    var slice = req.GetData<Color>(z);
                    int zOff = z * res.x * res.y;
                    int len = Mathf.Min(slice.Length, res.x * res.y);
                    for (int i = 0; i < len; i++)
                        m_ProbeColors[zOff + i] = slice[i];
                }

#if UNITY_EDITOR
                UnityEditor.SceneView.RepaintAll();
#endif
            });

            // Also read L1 dominant directions for debug arrows
            if (showDirectionArrows && volumeL1X != null && volumeL1Y != null && volumeL1Z != null)
            {
                if (m_ProbeDomDirs == null || m_ProbeDomDirs.Length != total)
                    m_ProbeDomDirs = new Vector3[total];

                ReadL1Channel(volumeL1X, res, 0);
                ReadL1Channel(volumeL1Y, res, 1);
                ReadL1Channel(volumeL1Z, res, 2);
            }
        }

        private void ReadL1Channel(RenderTexture tex, Vector3Int res, int axis)
        {
            AsyncGPUReadback.Request(tex, 0, TextureFormat.RGBAFloat, req =>
            {
                if (req.hasError || !req.done || this == null || m_ProbeDomDirs == null)
                    return;

                int layers = Mathf.Min(req.layerCount, res.z);
                for (int z = 0; z < layers; z++)
                {
                    var slice = req.GetData<Color>(z);
                    int zOff = z * res.x * res.y;
                    int len = Mathf.Min(slice.Length, res.x * res.y);
                    for (int i = 0; i < len; i++)
                    {
                        Color c = slice[i];
                        float avg = (c.r + c.g + c.b) * 0.3333f;
                        int idx = zOff + i;
                        if (idx >= m_ProbeDomDirs.Length) continue;
                        Vector3 v = m_ProbeDomDirs[idx];
                        if (axis == 0) v.x = avg;
                        else if (axis == 1) v.y = avg;
                        else v.z = avg;
                        m_ProbeDomDirs[idx] = v;
                    }
                }
            });
        }

        private void OnDrawGizmos()
        {
            DrawBoxGizmo(0.32f);
            if (showProbeGizmos && !showProbesOnlyWhenSelected)
                DrawProbes();
        }

        private void OnDrawGizmosSelected()
        {
            DrawBoxGizmo(0.95f);
            if (showProbeGizmos && showProbesOnlyWhenSelected)
                DrawProbes();
        }

        private void DrawBoxGizmo(float alpha)
        {
            Matrix4x4 oldMat = Gizmos.matrix;
            Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
            Gizmos.color = new Color(1.0f, 0.55f, 0.15f, alpha);
            Gizmos.DrawWireCube(Vector3.zero, size);
            Gizmos.matrix = oldMat;
        }

        private void DrawProbes()
        {
            Vector3Int res = HasBakedData && GridResolution.x > 0 ? GridResolution : ComputeGridResolution();
            bool hasColors = HasBakedData && m_ProbeColors != null && m_CachedGizmoRes == res;
            bool hasDirs = hasColors && showDirectionArrows && m_ProbeDomDirs != null && m_ProbeDomDirs.Length == res.x * res.y * res.z;
            Matrix4x4 normToWorld = VolumeNormalizedToWorld;
            float r = Mathf.Max(0.03f, probeGizmoRadius);

            for (int z = 0; z < res.z; z++)
            {
                float wz = (z + 0.5f) / res.z;
                for (int y = 0; y < res.y; y++)
                {
                    float wy = (y + 0.5f) / res.y;
                    for (int x = 0; x < res.x; x++)
                    {
                        float wx = (x + 0.5f) / res.x;
                        Vector3 worldPos = normToWorld.MultiplyPoint3x4(new Vector3(wx, wy, wz));

                        if (hasColors)
                        {
                            int idx = z * (res.x * res.y) + y * res.x + x;
                            Color hdr = m_ProbeColors[idx] * (probePreviewGain * bounceIntensity);
                            Color disp = new Color(
                                hdr.r / (1f + Mathf.Max(0f, hdr.r)),
                                hdr.g / (1f + Mathf.Max(0f, hdr.g)),
                                hdr.b / (1f + Mathf.Max(0f, hdr.b)),
                                1f
                            ).gamma;

                            Gizmos.color = disp;
                            Gizmos.DrawSphere(worldPos, r);

                            if (hasDirs)
                            {
                                Vector3 dom = m_ProbeDomDirs[idx];
                                if (dom.sqrMagnitude > 1e-6f)
                                {
                                    Gizmos.color = new Color(disp.r, disp.g, disp.b, 0.9f);
                                    Gizmos.DrawLine(worldPos, worldPos + dom.normalized * (r * 2.6f));
                                }
                            }
                        }
                        else
                        {
                            Gizmos.color = new Color(1.0f, 0.55f, 0.15f, 0.4f);
                            Gizmos.DrawWireSphere(worldPos, r * 0.65f);
                        }
                    }
                }
            }
        }
    }
}
