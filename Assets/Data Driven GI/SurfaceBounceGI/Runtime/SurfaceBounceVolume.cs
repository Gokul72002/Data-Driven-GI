using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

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

        // Shared cached Unity Light list (eliminates FindObjectsByType GC/CPU scans every 0.2s!)
        private static Light[] s_CachedLights = Array.Empty<Light>();
        private static double s_LastLightScanTime = -10.0;
        private static bool s_LightHooksRegistered = false;

        private static void EnsureLightHooks()
        {
            if (s_LightHooksRegistered)
                return;
            s_LightHooksRegistered = true;
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += (_, __) => InvalidateLightCache();
            UnityEngine.SceneManagement.SceneManager.sceneUnloaded += _ => InvalidateLightCache();
#if UNITY_EDITOR
            UnityEditor.EditorApplication.hierarchyChanged += InvalidateLightCache;
#endif
        }

        public static void InvalidateLightCache()
        {
            s_LastLightScanTime = -10.0;
        }

        private static Light[] GetCachedLights(double now)
        {
            EnsureLightHooks();
            if (s_LastLightScanTime < 0.0 || (now - s_LastLightScanTime) > 3.0)
            {
                s_CachedLights = FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
                s_LastLightScanTime = now;
            }
            return s_CachedLights;
        }

        [Header("Volume Bounds")]
        public Vector3 size = new Vector3(6f, 4f, 8f);

        [Header("Probe Grid Settings")]
        [Tooltip("When enabled, bounce probe count automatically increases/decreases as you resize the volume based on Probe Spacing (up to safe GPU limits).")]
        public bool autoScaleProbesWithSize = true;
        [Tooltip("Distance between bounce probes in meters. Lower = tighter color bleed, higher = faster bake.")]
        [Range(0.5f, 4.0f)] public float probeSpacing = 1.6f;
        [Tooltip("Maximum probes per axis when Auto-Scale is off, or safety cap per axis when Auto-Scale is on.")]
        [Range(2, 16)] public int maxProbesPerAxis = 12;
        [Tooltip("Safety ceiling for total real-time bounce probes inside one volume.")]
        [Range(64, 4096)] public int maxTotalProbes = 1728;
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

        [Header("Real-Time Updating (Smart Event-Driven)")]
        [Tooltip("Updates bounce probes automatically whenever a light, object, or this volume moves. Costs 0 ms when the scene is still!")]
        public bool realtimeUpdate = true;
        [Tooltip("If false (recommended), probes sleep at 0 ms until something moves. If true, probes re-capture endlessly every frame.")]
        public bool continuousUpdate = false;
        [Tooltip("Minimum probes captured per update step while updating (also expands dynamically within the frame budget for fast response).")]
        [Range(1, 16)] public int probesUpdatedPerFrame = 4;
        [Tooltip("Target frame budget (ms) spent updating dirty probes per tick. Higher = faster bounce catch-up, lower = smoother FPS.")]
        [Range(1f, 16f)] public float updateTimeBudgetMs = 4.0f;
        [Tooltip("Also run smart real-time probe updates in Edit Mode (Scene View).")]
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

        // Real-time time-sliced capture state (camera-first priority + dual-buffer raw/diffused SH)
        private struct ProbePriority
        {
            public int flatIndex;
            public float score; // lower = updated sooner
        }

        private readonly List<ProbePriority> m_ProbeOrder = new List<ProbePriority>(512);
        private readonly Plane[] m_CamPlanes = new Plane[6];
        private Vector3 m_LastSortCamPos;
        private Vector3 m_LastSortCamFwd;
        private bool m_NeedsPriorityResort = true;
        private bool m_FirstBurstAfterDirty = false;
        private bool m_HasInitialFill = false;
        private double m_NextReadbackTime = 0.0;
        private double m_LastRepaintTime = 0.0;
        private double m_LastTickDurationMs = 0.0;

        private int m_RtCursorIndex = 0;
        private int m_RemainingDirtyProbes = 0;
        private int m_LastRealtimeFrame = -1;
        private int m_LastSceneHash = 0;
        private bool m_HasSceneHash = false;
        private double m_NextSceneCheckTime = 0.0;
        private double m_PendingSyncUntilTime = 0.0;
        private bool m_HasPendingSyncDeadline = false;
        private GameObject m_RtCamGO;
        private Camera m_RtCam;
        private RenderTexture[] m_RtFaces;
        private int m_RtFaceRes;
        // Clean raw capture buffer (never overwritten by diffusion!) -> prevents raw/diffused seams
        private RenderTexture m_RawL0, m_RawL1X, m_RawL1Y, m_RawL1Z;
        private RenderTexture m_TmpL0, m_TmpL1X, m_TmpL1Y, m_TmpL1Z;
        private Vector3Int m_TmpRes;

        public bool IsUpdating => m_RemainingDirtyProbes > 0;
        public int RemainingDirtyProbes => m_RemainingDirtyProbes;

        private static bool s_InteriorGIHooked = false;
        private static void EnsureInteriorGIHook()
        {
            if (s_InteriorGIHooked)
                return;
            s_InteriorGIHooked = true;
            FunGame.InteriorGI.InteriorGIManager.OnSceneBoundsOrLightChanged += OnExternalSceneChanged;
        }

        private static void OnExternalSceneChanged(Bounds changedBounds)
        {
            for (int i = 0; i < ActiveVolumes.Count; i++)
            {
                var v = ActiveVolumes[i];
                if (v == null || !v.isActiveAndEnabled || !v.realtimeUpdate)
                    continue;
                Bounds expanded = v.WorldBounds;
                expanded.Expand(1.0f);
                if (expanded.Intersects(changedBounds))
                {
                    v.MarkDirtyForUpdate(deferForSync: true);
                }
            }
        }

        public static void MarkAllVolumesDirty()
        {
            for (int i = 0; i < ActiveVolumes.Count; i++)
            {
                if (ActiveVolumes[i] != null && ActiveVolumes[i].isActiveAndEnabled)
                    ActiveVolumes[i].MarkDirtyForUpdate(deferForSync: true);
            }
        }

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
            int axisCap = autoScaleProbesWithSize ? Mathf.Max(maxProbesPerAxis, 12) : maxProbesPerAxis;
            int rx = Mathf.Clamp(Mathf.CeilToInt(size.x / step), 2, axisCap);
            int ry = Mathf.Clamp(Mathf.CeilToInt(size.y / step), 2, axisCap);
            int rz = Mathf.Clamp(Mathf.CeilToInt(size.z / step), 2, axisCap);

            long total = (long)rx * ry * rz;
            int budget = Mathf.Max(64, maxTotalProbes);
            if (total > budget)
            {
                float scale = Mathf.Pow((float)budget / total, 1f / 3f);
                rx = Mathf.Max(2, Mathf.FloorToInt(rx * scale));
                ry = Mathf.Max(2, Mathf.FloorToInt(ry * scale));
                rz = Mathf.Max(2, Mathf.FloorToInt(rz * scale));
            }
            return new Vector3Int(rx, ry, rz);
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
            EnsureInteriorGIHook();
            if (!ActiveVolumes.Contains(this))
                ActiveVolumes.Add(this);
            // Queue one initial smooth fill so probes populate automatically if not yet baked
            if (!HasBakedData)
                MarkDirtyForUpdate();
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= OnEditorUpdate;
            UnityEditor.EditorApplication.update += OnEditorUpdate;
#endif
        }

        public void MarkDirtyForUpdate(bool deferForSync = false)
        {
            Vector3Int res = ComputeGridResolution();
            int total = res.x * res.y * res.z;
            bool wasIdle = m_RemainingDirtyProbes <= 0;

            if (wasIdle)
            {
                m_RemainingDirtyProbes = total;
                m_RtCursorIndex = 0;
                m_NeedsPriorityResort = true;
                m_FirstBurstAfterDirty = true;
            }
            else if (m_RemainingDirtyProbes < total)
            {
                // Already updating: extend remaining count without starving progress or spamming first-bursts
                m_RemainingDirtyProbes = total;
            }

            if (deferForSync && wasIdle && !m_HasPendingSyncDeadline)
            {
                double now = Time.realtimeSinceStartupAsDouble;
#if UNITY_EDITOR
                if (!Application.isPlaying)
                    now = UnityEditor.EditorApplication.timeSinceStartup;
#endif
                // Coalesced single-frame grace (16 ms) so InteriorGI updates first — NEVER stalls continuous dragging!
                m_PendingSyncUntilTime = now + 0.016;
                m_HasPendingSyncDeadline = true;
            }
        }

        private static Camera GetPriorityCamera()
        {
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                var sv = UnityEditor.SceneView.lastActiveSceneView;
                if (sv != null && sv.camera != null)
                    return sv.camera;
            }
#endif
            Camera main = Camera.main;
            if (main != null && main.isActiveAndEnabled)
                return main;
            if (Camera.current != null)
                return Camera.current;
            return null;
        }

        /// <summary>
        /// Sorts all probes so visible camera-view probes update FIRST (with a coarse 3D spread inside
        /// the frustum for instant full-frame convergence), near-frustum shell second, behind-camera last.
        /// </summary>
        private void RebuildProbePriorityOrder(Vector3Int res, Matrix4x4 normToWorld)
        {
            int total = res.x * res.y * res.z;
            m_ProbeOrder.Clear();
            if (m_ProbeOrder.Capacity < total)
                m_ProbeOrder.Capacity = total;

            Camera cam = GetPriorityCamera();
            bool hasCam = cam != null;
            Vector3 camPos = Vector3.zero;
            Vector3 camFwd = Vector3.forward;
            float maxExtent = Mathf.Max(1f, size.magnitude);
            float nearPad = Mathf.Max(1.5f, probeSpacing * 1.5f);

            if (hasCam)
            {
                camPos = cam.transform.position;
                camFwd = cam.transform.forward;
                m_LastSortCamPos = camPos;
                m_LastSortCamFwd = camFwd;
                GeometryUtility.CalculateFrustumPlanes(cam, m_CamPlanes);
            }

            for (int z = 0; z < res.z; z++)
            {
                float wz = (z + 0.5f) / res.z;
                for (int y = 0; y < res.y; y++)
                {
                    float wy = (y + 0.5f) / res.y;
                    for (int x = 0; x < res.x; x++)
                    {
                        float wx = (x + 0.5f) / res.x;
                        int flatIdx = z * (res.x * res.y) + y * res.x + x;

                        float score = flatIdx;
                        if (hasCam)
                        {
                            Vector3 wp = normToWorld.MultiplyPoint3x4(new Vector3(wx, wy, wz));
                            Vector3 toP = wp - camPos;
                            float dist = toP.magnitude;
                            Vector3 dir = dist > 1e-4f ? (toP / dist) : camFwd;
                            float dotFwd = Vector3.Dot(camFwd, dir);

                            bool inFrustum = true;
                            bool nearFrustum = true;
                            for (int pi = 0; pi < 6; pi++)
                            {
                                float sd = m_CamPlanes[pi].GetDistanceToPoint(wp);
                                if (sd < 0f)
                                    inFrustum = false;
                                if (sd < -nearPad)
                                    nearFrustum = false;
                            }

                            // Tier 0: Inside camera view, Tier 1: Near-frustum bounce contributors, Tier 2: Offscreen
                            float tier = inFrustum ? 0f : (nearFrustum ? 1000f : 2500f);
                            // Coarse checkerboard parity gives an instant whole-room spread on the very first burst!
                            bool isCoarse = ((x & 1) == 0) && ((y & 1) == 0) && ((z & 1) == 0);
                            float coarseBonus = (inFrustum && isCoarse) ? -120f : 0f;
                            // Prefer closer + closer-to-screen-center probes
                            float distNorm = (dist / maxExtent) * 40f;
                            float centerBias = (1f - Mathf.Clamp01(dotFwd)) * 28f;
                            score = tier + coarseBonus + distNorm + centerBias;
                        }

                        m_ProbeOrder.Add(new ProbePriority { flatIndex = flatIdx, score = score });
                    }
                }
            }

            m_ProbeOrder.Sort((a, b) => a.score.CompareTo(b.score));
            m_NeedsPriorityResort = false;
            m_RtCursorIndex = 0;
        }

        private void Start()
        {
            if (Application.isPlaying && autoBakeOnPlayStart && !HasBakedData)
            {
                BakeVolume();
            }
        }

        private void Update()
        {
            if (!Application.isPlaying || !realtimeUpdate)
                return;

            CheckForSceneChanges();
            if (continuousUpdate || m_RemainingDirtyProbes > 0)
            {
                if (!m_HasPendingSyncDeadline || Time.realtimeSinceStartupAsDouble >= m_PendingSyncUntilTime)
                {
                    m_HasPendingSyncDeadline = false;
                    TickRealtimeUpdate();
                }
            }
        }

#if UNITY_EDITOR
        private double m_NextEditorTickTime;
        private void OnEditorUpdate()
        {
            if (Application.isPlaying || !this || !isActiveAndEnabled || !realtimeUpdate || !updateInEditMode)
                return;

            double now = UnityEditor.EditorApplication.timeSinceStartup;
            if (now < m_NextEditorTickTime)
                return;

            CheckForSceneChanges();

            if (!continuousUpdate && m_RemainingDirtyProbes <= 0)
            {
                // Idle: sleep cleanly (0 camera renders!) and re-check scene changes at ~10 Hz
                m_NextEditorTickTime = now + 0.1;
                return;
            }

            if (m_HasPendingSyncDeadline && now < m_PendingSyncUntilTime)
            {
                m_NextEditorTickTime = m_PendingSyncUntilTime;
                return;
            }
            m_HasPendingSyncDeadline = false;

            // Adaptive editor throttling: if last probe tick was heavy on this scene, leave generous breathing room for UI/orbit!
            double cooldown = m_LastTickDurationMs > 12.0 ? 0.20 : (m_LastTickDurationMs > 6.0 ? 0.10 : 0.05);
            m_NextEditorTickTime = now + cooldown;
            TickRealtimeUpdate();
        }
#endif

        /// <summary>
        /// Lightweight change hash: detects moved/changed volume, lights, or InteriorGILights
        /// without rendering a single camera frame when nothing moved!
        /// </summary>
        private void CheckForSceneChanges()
        {
            double now = Time.realtimeSinceStartupAsDouble;
#if UNITY_EDITOR
            if (!Application.isPlaying)
                now = UnityEditor.EditorApplication.timeSinceStartup;
#endif
            if (m_HasSceneHash && now < m_NextSceneCheckTime)
                return;
            m_NextSceneCheckTime = now + 0.05;

            unchecked
            {
                int h = 17;
                h = h * 31 + transform.position.GetHashCode();
                h = h * 31 + transform.rotation.GetHashCode();
                h = h * 31 + size.GetHashCode();
                h = h * 31 + probeSpacing.GetHashCode();
                h = h * 31 + maxProbesPerAxis;
                h = h * 31 + (int)probeResolution;
                h = h * 31 + bounceSaturation.GetHashCode();
                h = h * 31 + (ignoreSky ? 1 : 0);

                // Hash cached Unity Lights intersecting/near this volume (zero FindObjectsByType spam!)
                Bounds b = WorldBounds;
                b.Expand(4f);
                Light[] unityLights = GetCachedLights(now);
                for (int i = 0; i < unityLights.Length; i++)
                {
                    var l = unityLights[i];
                    if (l == null || !l.isActiveAndEnabled) continue;
                    if (l.type != LightType.Directional && !b.Contains(l.transform.position) && Vector3.Distance(b.ClosestPoint(l.transform.position), l.transform.position) > l.range)
                        continue;
                    h = h * 31 + l.transform.position.GetHashCode();
                    h = h * 31 + l.transform.rotation.GetHashCode();
                    h = h * 31 + l.color.GetHashCode();
                    h = h * 31 + l.intensity.GetHashCode();
                    h = h * 31 + l.range.GetHashCode();
                    h = h * 31 + (int)l.type;
                    h = h * 31 + l.spotAngle.GetHashCode();
                }

                // Hash InteriorGILights (including shaping/bounce parameters!)
                var giLights = FunGame.InteriorGI.InteriorGIManager.Lights;
                for (int i = 0; i < giLights.Count; i++)
                {
                    var gl = giLights[i];
                    if (gl == null || !gl.isActiveAndEnabled) continue;
                    if (!b.Intersects(gl.WorldBounds)) continue;
                    h = h * 31 + gl.transform.position.GetHashCode();
                    h = h * 31 + gl.transform.rotation.GetHashCode();
                    h = h * 31 + gl.color.GetHashCode();
                    h = h * 31 + gl.intensity.GetHashCode();
                    h = h * 31 + gl.range.GetHashCode();
                    h = h * 31 + gl.bounceIntensity.GetHashCode();
                    h = h * 31 + gl.indirectIntensity.GetHashCode();
                    h = h * 31 + gl.width.GetHashCode();
                    h = h * 31 + gl.height.GetHashCode();
                    h = h * 31 + gl.barnDoorAngle.GetHashCode();
                    h = h * 31 + gl.spotAngle.GetHashCode();
                    h = h * 31 + (gl.doubleSided ? 1 : 0);
                    h = h * 31 + (int)gl.lightType;
                }

                if (!m_HasSceneHash)
                {
                    m_LastSceneHash = h;
                    m_HasSceneHash = true;
                }
                else if (h != m_LastSceneHash)
                {
                    m_LastSceneHash = h;
                    MarkDirtyForUpdate(deferForSync: true);
                }
            }
        }

        private void OnDisable()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= OnEditorUpdate;
#endif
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
            ReleaseRT(m_RawL0); m_RawL0 = null;
            ReleaseRT(m_RawL1X); m_RawL1X = null;
            ReleaseRT(m_RawL1Y); m_RawL1Y = null;
            ReleaseRT(m_RawL1Z); m_RawL1Z = null;
            ReleaseRT(m_TmpL0); m_TmpL0 = null;
            ReleaseRT(m_TmpL1X); m_TmpL1X = null;
            ReleaseRT(m_TmpL1Y); m_TmpL1Y = null;
            ReleaseRT(m_TmpL1Z); m_TmpL1Z = null;
            if (m_RtCamGO != null)
            {
                DestroyImmediate(m_RtCamGO);
                m_RtCamGO = null;
                m_RtCam = null;
            }
        }

        private static void ConfigureFastProbeCamera(Camera cam)
        {
            cam.enabled = false;
            cam.allowHDR = true;
            cam.allowMSAA = false;
            cam.useOcclusionCulling = false;
            cam.fieldOfView = 90f;
            cam.aspect = 1f;
            cam.nearClipPlane = 0.12f;

            var uac = cam.GetComponent<UniversalAdditionalCameraData>();
            if (uac == null)
                uac = cam.gameObject.AddComponent<UniversalAdditionalCameraData>();
            uac.renderPostProcessing = false;
            uac.antialiasing = AntialiasingMode.None;
            uac.volumeLayerMask = 0;
            uac.requiresColorOption = CameraOverrideOption.Off;
            uac.requiresDepthOption = CameraOverrideOption.Off;
            uac.stopNaN = false;
            uac.dithering = false;
            uac.renderShadows = true;
        }

        private void EnsureRealtimeResources(int faceRes, float maxDim)
        {
            if (m_RtCamGO == null)
            {
                m_RtCamGO = new GameObject("_SurfaceBounceRTCam") { hideFlags = HideFlags.HideAndDontSave };
                m_RtCam = m_RtCamGO.AddComponent<Camera>();
                ConfigureFastProbeCamera(m_RtCam);
            }

            m_RtCam.farClipPlane = Mathf.Max(8f, maxDim * 1.4f);
            m_RtCam.cullingMask = captureLayers;
            m_RtCam.clearFlags = ignoreSky ? CameraClearFlags.SolidColor : CameraClearFlags.Skybox;
            m_RtCam.backgroundColor = Color.black;

            if (m_RtFaces == null || m_RtFaces.Length != 6 || m_RtFaceRes != faceRes || m_RtFaces[0] == null || !m_RtFaces[0].IsCreated())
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

            // Re-sort probe queue whenever dirty or camera turned/moved significantly while updating!
            Camera prioCam = GetPriorityCamera();
            if (prioCam != null && !m_NeedsPriorityResort)
            {
                if ((prioCam.transform.position - m_LastSortCamPos).sqrMagnitude > 1.0f ||
                    Vector3.Dot(prioCam.transform.forward, m_LastSortCamFwd) < 0.90f)
                {
                    m_NeedsPriorityResort = true;
                }
            }
            if (m_NeedsPriorityResort || m_ProbeOrder.Count != total)
            {
                RebuildProbePriorityOrder(res, normToWorld);
            }

            bool prevCap = SurfaceBounceRendererFeature.IsCapturingProbes;
            SurfaceBounceRendererFeature.IsCapturingProbes = true;

            try
            {
                int kIntegrate = 0;
                for (int f = 0; f < 6; f++)
                    m_IntegrateCompute.SetTexture(kIntegrate, k_FaceTexNames[f], m_RtFaces[f]);
                // Write into CLEAN raw buffer so diffusion never corrupts temporal history or creates seams!
                m_IntegrateCompute.SetTexture(kIntegrate, "_OutL0", m_RawL0);
                m_IntegrateCompute.SetTexture(kIntegrate, "_OutL1X", m_RawL1X);
                m_IntegrateCompute.SetTexture(kIntegrate, "_OutL1Y", m_RawL1Y);
                m_IntegrateCompute.SetTexture(kIntegrate, "_OutL1Z", m_RawL1Z);
                m_IntegrateCompute.SetInt("_FaceRes", faceRes);
                m_IntegrateCompute.SetFloat("_BounceSaturation", bounceSaturation);
                m_IntegrateCompute.SetFloat("_MaxRadianceClamp", maxRadianceClamp);
                m_IntegrateCompute.SetFloat("_FlipY", flipY);
                // First fill overwrites immediately (1.0); live updates use adaptive DDGI temporal blend (0.55..1.0)
                m_IntegrateCompute.SetFloat("_TemporalBlend", m_HasInitialFill ? 0.55f : 1.0f);

                var sw = System.Diagnostics.Stopwatch.StartNew();
                bool isFirstBurst = m_FirstBurstAfterDirty;
                m_FirstBurstAfterDirty = false;

                // Adaptive burst: snappy on fast scenes, gentle on heavy scenes so Scene View navigation never locks up!
                float budgetMs = isFirstBurst ? Mathf.Clamp(updateTimeBudgetMs * 1.5f, 2.0f, 6.0f) : Mathf.Clamp(updateTimeBudgetMs, 1.0f, 4.0f);
                int minBurst = Application.isPlaying
                    ? (isFirstBurst ? Mathf.Min(total, Mathf.Max(budget, 4)) : Mathf.Max(1, budget / 2))
                    : 1; // In Editor, stop immediately as soon as stopwatch hits budgetMs!
                int maxProbesThisTick = Mathf.Min(total, isFirstBurst ? Mathf.Max(budget, 4) : budget);
                int updatedCount = 0;

                for (int p = 0; p < maxProbesThisTick; p++)
                {
                    int orderIdx = m_RtCursorIndex % total;
                    m_RtCursorIndex = (m_RtCursorIndex + 1) % total;
                    int idx = m_ProbeOrder[orderIdx].flatIndex;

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

                    if (m_RemainingDirtyProbes > 0)
                        m_RemainingDirtyProbes--;

                    updatedCount++;

                    if (!continuousUpdate && m_RemainingDirtyProbes == 0)
                        break;
                    if (updatedCount >= minBurst && sw.Elapsed.TotalMilliseconds >= budgetMs)
                        break;
                }

                sw.Stop();
                m_LastTickDurationMs = sw.Elapsed.TotalMilliseconds;

                // Run clean Raw -> Volume diffusion after EVERY burst (<0.02 ms GPU!) so ALL probes blend smoothly with zero seams!
                if (updatedCount > 0)
                {
                    RunDiffusionPass(res);
                    bool finished = !continuousUpdate && m_RemainingDirtyProbes == 0;
                    if (finished)
                        m_HasInitialFill = true;

                    double nowClock = Time.realtimeSinceStartupAsDouble;
#if UNITY_EDITOR
                    if (!Application.isPlaying)
                        nowClock = UnityEditor.EditorApplication.timeSinceStartup;
#endif
                    // Throttle GPU->CPU probe gizmo readback (4 async reads) to at most ~2.5 Hz or on completion
                    if (showProbeGizmos && (finished || nowClock >= m_NextReadbackTime))
                    {
                        m_NextReadbackTime = nowClock + 0.4;
                        RequestProbeReadback();
                    }
#if UNITY_EDITOR
                    if (!Application.isPlaying && (finished || (nowClock - m_LastRepaintTime) >= 0.10))
                    {
                        m_LastRepaintTime = nowClock;
                        UnityEditor.SceneView.RepaintAll();
                    }
#endif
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
            if (m_IntegrateCompute == null || m_RawL0 == null || !m_RawL0.IsCreated())
                return;

            // If diffusion is effectively off, copy raw -> display volume cleanly via pass with d=0
            float diffStrength = multiBounceDiffusion <= 0.01f ? 0f : multiBounceDiffusion;

            // Reuse cached temp 3D RTs (zero per-cycle GPU allocation/free churn!)
            if (m_TmpL0 == null || !m_TmpL0.IsCreated() || m_TmpRes != res)
            {
                ReleaseRT(m_TmpL0); ReleaseRT(m_TmpL1X); ReleaseRT(m_TmpL1Y); ReleaseRT(m_TmpL1Z);
                m_TmpRes = res;
                m_TmpL0 = CreateVolumeRT("SB_TmpL0", res);
                m_TmpL1X = CreateVolumeRT("SB_TmpL1X", res);
                m_TmpL1Y = CreateVolumeRT("SB_TmpL1Y", res);
                m_TmpL1Z = CreateVolumeRT("SB_TmpL1Z", res);
            }

            int kDiffuse = 1;
            int gx = Mathf.CeilToInt(res.x / 4f);
            int gy = Mathf.CeilToInt(res.y / 4f);
            int gz = Mathf.CeilToInt(res.z / 4f);
            m_IntegrateCompute.SetInts("_GridResolution", res.x, res.y, res.z);
            m_IntegrateCompute.SetFloat("_DiffuseStrength", diffStrength);

            // Pass 1: clean Raw -> Temp
            m_IntegrateCompute.SetTexture(kDiffuse, "_InL0", m_RawL0);
            m_IntegrateCompute.SetTexture(kDiffuse, "_InL1X", m_RawL1X);
            m_IntegrateCompute.SetTexture(kDiffuse, "_InL1Y", m_RawL1Y);
            m_IntegrateCompute.SetTexture(kDiffuse, "_InL1Z", m_RawL1Z);
            m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL0", m_TmpL0);
            m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1X", m_TmpL1X);
            m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1Y", m_TmpL1Y);
            m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1Z", m_TmpL1Z);
            m_IntegrateCompute.Dispatch(kDiffuse, gx, gy, gz);

            // Pass 2: Temp -> Display Volume (Raw stays untouched!)
            m_IntegrateCompute.SetTexture(kDiffuse, "_InL0", m_TmpL0);
            m_IntegrateCompute.SetTexture(kDiffuse, "_InL1X", m_TmpL1X);
            m_IntegrateCompute.SetTexture(kDiffuse, "_InL1Y", m_TmpL1Y);
            m_IntegrateCompute.SetTexture(kDiffuse, "_InL1Z", m_TmpL1Z);
            m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL0", volumeL0);
            m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1X", volumeL1X);
            m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1Y", volumeL1Y);
            m_IntegrateCompute.SetTexture(kDiffuse, "_DiffOutL1Z", volumeL1Z);
            m_IntegrateCompute.Dispatch(kDiffuse, gx, gy, gz);
        }

        private void OnValidate()
        {
            size = Vector3.Max(size, Vector3.one * 0.5f);
            AssignComputeShader();
        }

        public void EnsureTextures()
        {
            Vector3Int res = ComputeGridResolution();
            if (GridResolution == res && volumeL0 != null && volumeL0.IsCreated() && m_RawL0 != null && m_RawL0.IsCreated())
                return;

            ReleaseTextures();
            GridResolution = res;

            volumeL0 = CreateVolumeRT("SB_L0", res);
            volumeL1X = CreateVolumeRT("SB_L1X", res);
            volumeL1Y = CreateVolumeRT("SB_L1Y", res);
            volumeL1Z = CreateVolumeRT("SB_L1Z", res);

            m_RawL0 = CreateVolumeRT("SB_RawL0", res);
            m_RawL1X = CreateVolumeRT("SB_RawL1X", res);
            m_RawL1Y = CreateVolumeRT("SB_RawL1Y", res);
            m_RawL1Z = CreateVolumeRT("SB_RawL1Z", res);

            m_HasInitialFill = false;
            m_NeedsPriorityResort = true;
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
            ReleaseRT(m_RawL0); m_RawL0 = null;
            ReleaseRT(m_RawL1X); m_RawL1X = null;
            ReleaseRT(m_RawL1Y); m_RawL1Y = null;
            ReleaseRT(m_RawL1Z); m_RawL1Z = null;
            HasBakedData = false;
            m_HasInitialFill = false;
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

            // Create temporary probe capture camera (URP post-processing stripped for speed & accuracy)
            GameObject camGO = new GameObject("_SurfaceBounceProbeCam") { hideFlags = HideFlags.HideAndDontSave };
            Camera probeCam = camGO.AddComponent<Camera>();
            ConfigureFastProbeCamera(probeCam);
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
                m_IntegrateCompute.SetTexture(kIntegrate, "_OutL0", m_RawL0);
                m_IntegrateCompute.SetTexture(kIntegrate, "_OutL1X", m_RawL1X);
                m_IntegrateCompute.SetTexture(kIntegrate, "_OutL1Y", m_RawL1Y);
                m_IntegrateCompute.SetTexture(kIntegrate, "_OutL1Z", m_RawL1Z);
                m_IntegrateCompute.SetInt("_FaceRes", faceRes);
                m_IntegrateCompute.SetFloat("_BounceSaturation", bounceSaturation);
                m_IntegrateCompute.SetFloat("_MaxRadianceClamp", maxRadianceClamp);
                m_IntegrateCompute.SetFloat("_FlipY", flipY);
                m_IntegrateCompute.SetFloat("_TemporalBlend", 1.0f);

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

                // 2-pass multi-bounce L0+L1 diffusion (clean Raw -> Volume)
                RunDiffusionPass(res);

                m_HasInitialFill = true;
                m_RemainingDirtyProbes = 0;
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
            if (!showProbeGizmos || m_ReadbackPending || volumeL0 == null || !volumeL0.IsCreated())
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
