using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace FunGame.InteriorGI
{
    /// <summary>
    /// 3D world-space Spherical Harmonics (L0 + L1) irradiance volume for an interior room.
    /// Stores smooth, UV-free indirect & bounce lighting and only updates when lights or room objects move.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Interior GI/Interior GI Room Volume")]
    public class InteriorGIRoomVolume : MonoBehaviour
    {
        [Header("Room Bounds")]
        public Vector3 size = new Vector3(12f, 5f, 12f);

        [Header("Voxel Resolution")]
        [Tooltip("When enabled, probe count automatically increases/decreases as you resize the volume based on Voxel Spacing (up to safe GPU limits).")]
        public bool autoScaleProbesWithSize = true;
        [Tooltip("Approximate distance between GI probes in meters. Lower = sharper bounce, higher = faster.")]
        [Range(0.25f, 4.0f)] public float voxelSpacing = 0.65f;
        [Tooltip("Maximum probes per axis when Auto-Scale is off, or safety cap per axis when Auto-Scale is on.")]
        [Range(4, 32)] public int maxResolutionPerAxis = 24;
        [Tooltip("Safety ceiling for total voxels inside one volume to prevent accidental GPU VRAM spikes on huge boxes.")]
        [Range(512, 32768)] public int maxTotalVoxels = 16384;

        [Header("Indirect & Bounce Quality")]
        [Min(0f)] public float indirectBoost = 1.0f;
        [Range(0f, 1f)] public float bounceDiffusion = 0.6f;
        [Range(0.05f, 2f)] public float edgeBlendDistance = 0.75f;
        [Tooltip("Minimum subtle ambient fill in completely occluded corners so interiors retain readable depth.")]
        public Color baseRoomAmbient = new Color(0.008f, 0.009f, 0.012f, 1f);

        [Header("Debug Probe Visualization")]
        [Tooltip("Draw 3D probe spheres inside the volume showing the stored indirect light and bounce color.")]
        public bool showProbeGizmos = true;
        [Range(0.04f, 0.45f)] public float probeGizmoRadius = 0.14f;
        public bool showProbesOnlyWhenSelected = true;
        [Range(0.5f, 4f)] public float probePreviewGain = 1.8f;

        // GPU 3D SH textures (L0 + L1X, L1Y, L1Z)
        public RenderTexture volumeL0 { get; private set; }
        public RenderTexture volumeL1X { get; private set; }
        public RenderTexture volumeL1Y { get; private set; }
        public RenderTexture volumeL1Z { get; private set; }
        public RenderTexture volumeTemp { get; private set; }
        public RenderTexture volumeTempL1X { get; private set; }
        public RenderTexture volumeTempL1Y { get; private set; }
        public RenderTexture volumeTempL1Z { get; private set; }

        public Vector3Int GridResolution { get; private set; }
        [System.NonSerialized] public bool isDirty = true;

        private Vector3 m_LastPos;
        private Quaternion m_LastRot;
        private Vector3 m_LastScale;

#if UNITY_EDITOR
        private Color[] m_ProbeColors;
        private Vector3Int m_ProbeColorRes;
        private bool m_ReadbackPending;
#endif

        public Bounds WorldBounds
        {
            get
            {
                Matrix4x4 trs = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
                Vector3 half = size * 0.5f;
                Vector3 right = trs.MultiplyVector(new Vector3(half.x, 0f, 0f));
                Vector3 up = trs.MultiplyVector(new Vector3(0f, half.y, 0f));
                Vector3 fwd = trs.MultiplyVector(new Vector3(0f, 0f, half.z));
                Vector3 absExtent = new Vector3(
                    Mathf.Abs(right.x) + Mathf.Abs(up.x) + Mathf.Abs(fwd.x),
                    Mathf.Abs(right.y) + Mathf.Abs(up.y) + Mathf.Abs(fwd.y),
                    Mathf.Abs(right.z) + Mathf.Abs(up.z) + Mathf.Abs(fwd.z)
                );
                return new Bounds(transform.position, absExtent * 2f);
            }
        }

        public Matrix4x4 WorldToVolumeNormalized
        {
            get
            {
                // Maps worldPos -> [0, 1]^3 inside this volume
                Matrix4x4 invTrs = Matrix4x4.TRS(transform.position, transform.rotation, size).inverse;
                Matrix4x4 shift = Matrix4x4.TRS(Vector3.one * 0.5f, Quaternion.identity, Vector3.one);
                return shift * invTrs;
            }
        }

        public Matrix4x4 VolumeNormalizedToWorld
        {
            get
            {
                Matrix4x4 trs = Matrix4x4.TRS(transform.position, transform.rotation, size);
                Matrix4x4 unshift = Matrix4x4.TRS(-Vector3.one * 0.5f, Quaternion.identity, Vector3.one);
                return trs * unshift;
            }
        }

        public void EnsureTextures()
        {
            Vector3Int res = ComputeGridResolution();
            if (GridResolution == res && volumeL0 != null && volumeL0.IsCreated())
                return;

            ReleaseTextures();
            GridResolution = res;

            volumeL0 = CreateVolumeRT("InteriorGI_L0", res);
            volumeL1X = CreateVolumeRT("InteriorGI_L1X", res);
            volumeL1Y = CreateVolumeRT("InteriorGI_L1Y", res);
            volumeL1Z = CreateVolumeRT("InteriorGI_L1Z", res);
            volumeTemp = CreateVolumeRT("InteriorGI_Temp", res);
            volumeTempL1X = CreateVolumeRT("InteriorGI_TempL1X", res);
            volumeTempL1Y = CreateVolumeRT("InteriorGI_TempL1Y", res);
            volumeTempL1Z = CreateVolumeRT("InteriorGI_TempL1Z", res);
            isDirty = true;
        }

        private Vector3Int ComputeGridResolution()
        {
            float step = Mathf.Max(0.25f, voxelSpacing);
            int axisCap = autoScaleProbesWithSize ? Mathf.Max(maxResolutionPerAxis, 24) : maxResolutionPerAxis;
            int rx = Mathf.Clamp(Mathf.CeilToInt(size.x / step), 4, axisCap);
            int ry = Mathf.Clamp(Mathf.CeilToInt(size.y / step), 4, axisCap);
            int rz = Mathf.Clamp(Mathf.CeilToInt(size.z / step), 4, axisCap);

            // Safety budget: if volume grows very large, gently scale axes proportionally instead of freezing the GPU
            long total = (long)rx * ry * rz;
            int budget = Mathf.Max(512, maxTotalVoxels);
            if (total > budget)
            {
                float scale = Mathf.Pow((float)budget / total, 1f / 3f);
                rx = Mathf.Max(4, Mathf.FloorToInt(rx * scale));
                ry = Mathf.Max(4, Mathf.FloorToInt(ry * scale));
                rz = Mathf.Max(4, Mathf.FloorToInt(rz * scale));
            }
            return new Vector3Int(rx, ry, rz);
        }

        private static RenderTexture CreateVolumeRT(string rtName, Vector3Int res)
        {
            RenderTextureDescriptor desc = new RenderTextureDescriptor(res.x, res.y, GraphicsFormat.R16G16B16A16_SFloat, 0);
            desc.dimension = UnityEngine.Rendering.TextureDimension.Tex3D;
            desc.volumeDepth = res.z;
            desc.enableRandomWrite = true;
            desc.msaaSamples = 1;
            desc.useMipMap = false;
            desc.autoGenerateMips = false;

            RenderTexture rt = new RenderTexture(desc);
            rt.name = rtName;
            rt.filterMode = FilterMode.Bilinear;
            rt.wrapMode = TextureWrapMode.Clamp;
            rt.Create();
            return rt;
        }

        public void ReleaseTextures()
        {
            ReleaseRT(volumeL0); volumeL0 = null;
            ReleaseRT(volumeL1X); volumeL1X = null;
            ReleaseRT(volumeL1Y); volumeL1Y = null;
            ReleaseRT(volumeL1Z); volumeL1Z = null;
            ReleaseRT(volumeTemp); volumeTemp = null;
            ReleaseRT(volumeTempL1X); volumeTempL1X = null;
            ReleaseRT(volumeTempL1Y); volumeTempL1Y = null;
            ReleaseRT(volumeTempL1Z); volumeTempL1Z = null;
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

        public void MarkDirty()
        {
            isDirty = true;
        }

        public bool CheckTransformMoved()
        {
            if (transform.hasChanged)
            {
                transform.hasChanged = false;
                if (transform.position != m_LastPos || transform.rotation != m_LastRot || transform.localScale != m_LastScale)
                {
                    m_LastPos = transform.position;
                    m_LastRot = transform.rotation;
                    m_LastScale = transform.localScale;
                    isDirty = true;
                    return true;
                }
            }
            return false;
        }

        private void OnEnable()
        {
            m_LastPos = transform.position;
            m_LastRot = transform.rotation;
            m_LastScale = transform.localScale;
            transform.hasChanged = false;
            isDirty = true;
            InteriorGIManager.RegisterVolume(this);
        }

        private void OnDisable()
        {
            InteriorGIManager.UnregisterVolume(this);
            ReleaseTextures();
        }

        private void OnValidate()
        {
            size = Vector3.Max(size, Vector3.one * 0.5f);
            isDirty = true;
#if UNITY_EDITOR
            UnityEditor.SceneView.RepaintAll();
#endif
        }

        public void RequestProbeDebugReadback()
        {
#if UNITY_EDITOR
            if (!showProbeGizmos || m_ReadbackPending || volumeL0 == null || !volumeL0.IsCreated())
                return;

            Vector3Int res = GridResolution;
            m_ReadbackPending = true;
            AsyncGPUReadback.Request(volumeL0, 0, TextureFormat.RGBAFloat, req =>
            {
                m_ReadbackPending = false;
                if (req.hasError || !req.done || this == null)
                    return;

                int count = res.x * res.y * res.z;
                if (m_ProbeColors == null || m_ProbeColors.Length != count)
                    m_ProbeColors = new Color[count];
                m_ProbeColorRes = res;

                int layers = Mathf.Min(req.layerCount, res.z);
                for (int z = 0; z < layers; z++)
                {
                    var slice = req.GetData<Color>(z);
                    int sliceOffset = z * res.x * res.y;
                    int copyLen = Mathf.Min(slice.Length, res.x * res.y);
                    for (int idx = 0; idx < copyLen; idx++)
                    {
                        m_ProbeColors[sliceOffset + idx] = slice[idx];
                    }
                }
                UnityEditor.SceneView.RepaintAll();
            });
#endif
        }

        private void OnDrawGizmos()
        {
            Matrix4x4 oldMat = Gizmos.matrix;
            Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
            Gizmos.color = new Color(0.25f, 0.85f, 1.0f, 0.25f);
            Gizmos.DrawWireCube(Vector3.zero, size);
            Gizmos.matrix = oldMat;

#if UNITY_EDITOR
            if (showProbeGizmos && !showProbesOnlyWhenSelected)
                DrawProbeGizmos();
#endif
        }

        private void OnDrawGizmosSelected()
        {
            Matrix4x4 oldMat = Gizmos.matrix;
            Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
            Gizmos.color = new Color(0.25f, 0.9f, 1.0f, 0.85f);
            Gizmos.DrawWireCube(Vector3.zero, size);
            Gizmos.matrix = oldMat;

#if UNITY_EDITOR
            if (showProbeGizmos && showProbesOnlyWhenSelected)
                DrawProbeGizmos();
#endif
        }

#if UNITY_EDITOR
        private void DrawProbeGizmos()
        {
            Vector3Int res = GridResolution;
            if (res.x <= 0 || res.y <= 0 || res.z <= 0)
                return;

            bool hasColors = m_ProbeColors != null && m_ProbeColorRes == res;
            Matrix4x4 normToWorld = VolumeNormalizedToWorld;
            float r = Mathf.Max(0.02f, probeGizmoRadius);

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
                            Color hdr = m_ProbeColors[idx] * probePreviewGain;
                            // Soft Reinhard tone-compress in Linear, then convert to sRGB for accurate Gizmo display
                            Color disp = new Color(
                                hdr.r / (1f + Mathf.Max(0f, hdr.r)),
                                hdr.g / (1f + Mathf.Max(0f, hdr.g)),
                                hdr.b / (1f + Mathf.Max(0f, hdr.b)),
                                1f
                            ).gamma;
                            Gizmos.color = disp;
                            Gizmos.DrawSphere(worldPos, r);
                        }
                        else
                        {
                            Gizmos.color = new Color(0.25f, 0.85f, 1.0f, 0.45f);
                            Gizmos.DrawWireSphere(worldPos, r * 0.65f);
                        }
                    }
                }
            }
        }
#endif
    }
}
