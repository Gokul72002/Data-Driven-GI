using UnityEngine;
using UnityEngine.Experimental.Rendering;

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
        [Tooltip("Approximate distance between GI probes in meters. Lower = sharper bounce, higher = faster.")]
        [Range(0.25f, 2.0f)] public float voxelSpacing = 0.65f;
        [Range(4, 24)] public int maxResolutionPerAxis = 20;

        [Header("Indirect & Bounce Quality")]
        [Min(0f)] public float indirectBoost = 1.0f;
        [Range(0f, 1f)] public float bounceDiffusion = 0.6f;
        [Range(0.05f, 2f)] public float edgeBlendDistance = 0.75f;
        [Tooltip("Minimum subtle ambient fill in completely occluded corners so interiors retain readable depth.")]
        public Color baseRoomAmbient = new Color(0.008f, 0.009f, 0.012f, 1f);

        // GPU 3D SH textures (L0 + L1X, L1Y, L1Z)
        public RenderTexture volumeL0 { get; private set; }
        public RenderTexture volumeL1X { get; private set; }
        public RenderTexture volumeL1Y { get; private set; }
        public RenderTexture volumeL1Z { get; private set; }
        public RenderTexture volumeTemp { get; private set; }

        public Vector3Int GridResolution { get; private set; }
        [System.NonSerialized] public bool isDirty = true;

        private Vector3 m_LastPos;
        private Quaternion m_LastRot;
        private Vector3 m_LastScale;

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
            isDirty = true;
        }

        private Vector3Int ComputeGridResolution()
        {
            float step = Mathf.Max(0.25f, voxelSpacing);
            int rx = Mathf.Clamp(Mathf.CeilToInt(size.x / step), 4, maxResolutionPerAxis);
            int ry = Mathf.Clamp(Mathf.CeilToInt(size.y / step), 4, maxResolutionPerAxis);
            int rz = Mathf.Clamp(Mathf.CeilToInt(size.z / step), 4, maxResolutionPerAxis);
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
        }

        private void OnDrawGizmos()
        {
            Matrix4x4 oldMat = Gizmos.matrix;
            Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
            Gizmos.color = new Color(0.25f, 0.85f, 1.0f, 0.25f);
            Gizmos.DrawWireCube(Vector3.zero, size);
            Gizmos.matrix = oldMat;
        }

        private void OnDrawGizmosSelected()
        {
            Matrix4x4 oldMat = Gizmos.matrix;
            Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
            Gizmos.color = new Color(0.25f, 0.9f, 1.0f, 0.85f);
            Gizmos.DrawWireCube(Vector3.zero, size);
            Gizmos.matrix = oldMat;
        }
    }
}
