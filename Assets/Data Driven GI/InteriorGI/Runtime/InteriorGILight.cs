using UnityEngine;

namespace FunGame.InteriorGI
{
    public enum InteriorLightType
    {
        AreaRect = 0,
        Spot = 1,
        Point = 2,
        Directional = 3
    }

    public enum DirectionalFramingMode
    {
        VolumeAnchored = 0,
        CameraSnapped = 1
    }

    public enum ShadowResolutionTier
    {
        Low128 = 128,
        Medium256 = 256,
        High512 = 512,
        VeryHigh1024 = 1024,
        Ultra2048 = 2048,
        Max4096 = 4096
    }

    public enum ShadowEdgeMode
    {
        Hard = 0,
        Smooth = 1
    }

    /// <summary>
    /// Custom interior light proxy component that works on any empty GameObject.
    /// Provides direct lighting, cached shadow casting, indirect fill, and RSM bounce lighting.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Interior GI/Interior GI Light")]
    public class InteriorGILight : MonoBehaviour
    {
        [Header("Light Shape & Emission")]
        public InteriorLightType lightType = InteriorLightType.AreaRect;
        public Color color = new Color(1.0f, 0.94f, 0.84f, 1.0f);
        [Min(0f)] public float intensity = 4.0f;
        [Min(0.1f)] public float range = 10.0f;

        [Header("Area / Emitter Dimensions")]
        [Tooltip("Physical emitter width in meters. Controls AreaRect width, soft shadow penumbra size, and specular lobe size.")]
        [Min(0.05f)] public float width = 1.2f;
        [Tooltip("Physical emitter height in meters (used by AreaRect).")]
        [Min(0.05f)] public float height = 1.2f;
        [Tooltip("Cone spread angle in degrees (used by Spot).")]
        [Range(10f, 175f)] public float spotAngle = 95f;
        [Range(0.01f, 1f)] public float spotSoftness = 0.45f;

        [Header("Area Light Shaping (Unreal-Style)")]
        [Tooltip("Barn door opening angle in degrees (0 = tight straight beam, 88 = wide open).")]
        [Range(1f, 89f)] public float barnDoorAngle = 75f;
        [Tooltip("Visual/physical length of the barn door flaps in meters.")]
        [Range(0.05f, 1.5f)] public float barnDoorLength = 0.35f;
        [Tooltip("If false (default), AreaRect only emits light from its front (+Z) face.")]
        public bool doubleSided = false;

        [Header("Directional Sun / Moon Settings")]
        [Tooltip("VolumeAnchored tightly fits active InteriorGIRoomVolumes (0 ms idle). CameraSnapped follows the camera with world-space texel snapping.")]
        public DirectionalFramingMode directionalFramingMode = DirectionalFramingMode.VolumeAnchored;
        [Tooltip("Shadow coverage diameter (meters) used in CameraSnapped framing mode.")]
        [Range(6f, 120f)] public float directionalShadowDistance = 24f;
        [Tooltip("Minimum camera movement (meters) before CameraSnapped re-renders its shadow tile.")]
        [Range(0.05f, 4f)] public float directionalUpdateThreshold = 0.25f;
        [Tooltip("Angular softness multiplier for contact-hardening PCSS penumbra.")]
        [Range(0.1f, 4f)] public float sunAngularSoftness = 1.0f;
        [Tooltip("Short-range Screen-Space Contact Shadows for thin legs, frames, and small props.")]
        public bool enableContactShadows = true;
        [Tooltip("World-space reach (meters) for Directional Screen-Space Contact Shadows.")]
        [Range(0.08f, 1.0f)] public float contactShadowLength = 0.35f;

        [Header("Global Illumination & Bounce")]
        [Tooltip("Smooth omnidirectional room fill radiated into nearby irradiance volumes.")]
        [Min(0f)] public float indirectIntensity = 1.0f;
        [Tooltip("Color-bleed bounce intensity captured from surfaces hit by this light.")]
        [Min(0f)] public float bounceIntensity = 1.4f;

        [Header("Cached Shadow Settings")]
        public bool castShadows = true;
        public ShadowEdgeMode shadowEdgeMode = ShadowEdgeMode.Smooth;
        public ShadowResolutionTier shadowResolution = ShadowResolutionTier.Medium256;
        [Range(0.0005f, 0.1f)] public float shadowBias = 0.012f;
        [Range(0f, 0.2f)] public float shadowNormalBias = 0.035f;
        [Range(0.1f, 3f)] public float shadowSoftness = 1.0f;
        [Tooltip("If false (recommended), shadows and bounce light only re-render when this light or an object inside its range moves.")]
        public bool alwaysDynamic = false;

        // Runtime cache state (managed by InteriorGIManager)
        [System.NonSerialized] public bool isShadowDirty = true;
        [System.NonSerialized] public bool isRsmDirty = true;
        [System.NonSerialized] public int atlasSlotBase = -1;
        [System.NonSerialized] public int atlasTileSpan = 1;
        [System.NonSerialized] public int atlasBlockDim = 1;
        [System.NonSerialized] public Bounds lastWorldBounds;
        [System.NonSerialized] public Matrix4x4[] shadowViewProjMatrices = new Matrix4x4[6];

        // Cached orthographic projection state for Directional lights (populated by InteriorGIRendererFeature)
        [System.NonSerialized] public Vector3 orthoCenterWS;
        [System.NonSerialized] public float orthoHalfWidth = 10f;
        [System.NonSerialized] public float orthoMinZ = -20f;
        [System.NonSerialized] public float orthoDepthSpan = 40f;
        [System.NonSerialized] public float orthoWorldTexelSize = 0.01f;
        [System.NonSerialized] public Vector3 lastSnappedAnchor;
        [System.NonSerialized] public bool hasSnappedAnchor;
        [System.NonSerialized] public int lastOwnerCameraId;
        [System.NonSerialized] public bool isDirectionalSettingsDirty = true;

        private Vector3 m_LastPosition;
        private Quaternion m_LastRotation;
        private Vector3 m_LastScale;

        public Bounds WorldBounds
        {
            get
            {
                Vector3 center = transform.position;
                if (lightType == InteriorLightType.Directional)
                {
                    return new Bounds(center, Vector3.one * 2000f);
                }
                if (lightType == InteriorLightType.Point)
                {
                    return new Bounds(center, Vector3.one * (range * 2f));
                }

                // Conservative bounding box enclosing cone/area range and emitter extents
                float halfW = width * 0.5f;
                float halfH = height * 0.5f;
                float emitterPad = Mathf.Max(halfW, halfH);
                Vector3 fwd = transform.forward;

                if (lightType == InteriorLightType.AreaRect)
                {
                    float spreadRad = Mathf.Min(85f, barnDoorAngle) * Mathf.Deg2Rad;
                    float beamRadius = range * Mathf.Tan(spreadRad) + emitterPad;
                    Vector3 boxCenter = doubleSided ? center : center + fwd * (range * 0.5f);
                    float fwdHalf = doubleSided ? range : range * 0.5f;
                    Vector3 extents = new Vector3(
                        Mathf.Abs(fwd.x) * fwdHalf + (1f - Mathf.Abs(fwd.x) * 0.25f) * beamRadius,
                        Mathf.Abs(fwd.y) * fwdHalf + (1f - Mathf.Abs(fwd.y) * 0.25f) * beamRadius,
                        Mathf.Abs(fwd.z) * fwdHalf + (1f - Mathf.Abs(fwd.z) * 0.25f) * beamRadius
                    );
                    extents = Vector3.Max(extents, Vector3.one * (emitterPad + 0.5f));
                    return new Bounds(boxCenter, extents * 2f);
                }

                Vector3 spotCenter = center + fwd * (range * 0.5f);
                float coneRadius = range * Mathf.Tan(Mathf.Min(85f, spotAngle * 0.5f) * Mathf.Deg2Rad) + emitterPad;
                Vector3 spotExtents = new Vector3(
                    Mathf.Abs(fwd.x) * (range * 0.5f) + (1f - Mathf.Abs(fwd.x) * 0.25f) * coneRadius,
                    Mathf.Abs(fwd.y) * (range * 0.5f) + (1f - Mathf.Abs(fwd.y) * 0.25f) * coneRadius,
                    Mathf.Abs(fwd.z) * (range * 0.5f) + (1f - Mathf.Abs(fwd.z) * 0.25f) * coneRadius
                );
                spotExtents = Vector3.Max(spotExtents, Vector3.one * (emitterPad + 0.5f));
                return new Bounds(spotCenter, spotExtents * 2f);
            }
        }

        public void MarkDirty()
        {
            isShadowDirty = true;
            isRsmDirty = true;
            isDirectionalSettingsDirty = true;
        }

        public bool CheckTransformMoved()
        {
            if (transform.hasChanged)
            {
                transform.hasChanged = false;
                if (lightType == InteriorLightType.Directional)
                {
                    // Only rotation changes affect a Directional light; translation does NOT rebuild shadows or GI!
                    if (transform.rotation != m_LastRotation)
                    {
                        m_LastRotation = transform.rotation;
                        m_LastPosition = transform.position;
                        m_LastScale = transform.lossyScale;
                        hasSnappedAnchor = false;
                        MarkDirty();
                        return true;
                    }
                    m_LastPosition = transform.position;
                    m_LastScale = transform.lossyScale;
                    return false;
                }
                if (transform.position != m_LastPosition ||
                    transform.rotation != m_LastRotation ||
                    transform.lossyScale != m_LastScale)
                {
                    m_LastPosition = transform.position;
                    m_LastRotation = transform.rotation;
                    m_LastScale = transform.lossyScale;
                    MarkDirty();
                    return true;
                }
            }
            return false;
        }

        private void OnEnable()
        {
            m_LastPosition = transform.position;
            m_LastRotation = transform.rotation;
            m_LastScale = transform.lossyScale;
            transform.hasChanged = false;
            lastWorldBounds = WorldBounds;
            MarkDirty();
            InteriorGIManager.RegisterLight(this);
        }

        private void OnDisable()
        {
            InteriorGIManager.UnregisterLight(this);
        }

        private void OnValidate()
        {
            intensity = Mathf.Max(0f, intensity);
            range = Mathf.Max(0.1f, range);
            width = Mathf.Max(0.05f, width);
            height = Mathf.Max(0.05f, height);
            indirectIntensity = Mathf.Max(0f, indirectIntensity);
            bounceIntensity = Mathf.Max(0f, bounceIntensity);
            directionalShadowDistance = Mathf.Clamp(directionalShadowDistance, 6f, 120f);
            directionalUpdateThreshold = Mathf.Clamp(directionalUpdateThreshold, 0.05f, 4f);
            sunAngularSoftness = Mathf.Clamp(sunAngularSoftness, 0.1f, 4f);
            contactShadowLength = Mathf.Clamp(contactShadowLength, 0.08f, 1.0f);
            hasSnappedAnchor = false;
            MarkDirty();
            Bounds newB = WorldBounds;
            Bounds union = lastWorldBounds.size.sqrMagnitude > 0.0001f ? lastWorldBounds : newB;
            union.Encapsulate(newB);
            lastWorldBounds = newB;
            InteriorGIManager.MarkVolumesIntersectingDirty(union);
#if UNITY_EDITOR
            UnityEditor.SceneView.RepaintAll();
#endif
        }

        private void OnDrawGizmos()
        {
            Color gizmoCol = color;
            gizmoCol.a = 0.85f;
            Gizmos.color = gizmoCol;

            Vector3 pos = transform.position;
            if (lightType == InteriorLightType.Directional)
            {
                Matrix4x4 oldMat = Gizmos.matrix;
                Gizmos.matrix = Matrix4x4.TRS(pos, transform.rotation, Vector3.one);
                DrawWireCircleZ(Vector3.zero, 0.35f, 24);
                Gizmos.DrawLine(Vector3.zero, Vector3.forward * 1.4f);
                Gizmos.DrawLine(new Vector3(0.2f, 0f, 0f), new Vector3(0.2f, 0f, 1.1f));
                Gizmos.DrawLine(new Vector3(-0.2f, 0f, 0f), new Vector3(-0.2f, 0f, 1.1f));
                Gizmos.DrawLine(new Vector3(0f, 0.2f, 0f), new Vector3(0f, 0.2f, 1.1f));
                Gizmos.DrawLine(new Vector3(0f, -0.2f, 0f), new Vector3(0f, -0.2f, 1.1f));
                Gizmos.matrix = oldMat;
                return;
            }
            if (lightType == InteriorLightType.AreaRect)
            {
                Matrix4x4 oldMat = Gizmos.matrix;
                Gizmos.matrix = Matrix4x4.TRS(pos, transform.rotation, Vector3.one);
                float hw = width * 0.5f;
                float hh = height * 0.5f;
                Vector3 c0 = new Vector3(-hw, -hh, 0f);
                Vector3 c1 = new Vector3(hw, -hh, 0f);
                Vector3 c2 = new Vector3(hw, hh, 0f);
                Vector3 c3 = new Vector3(-hw, hh, 0f);
                Gizmos.DrawLine(c0, c1);
                Gizmos.DrawLine(c1, c2);
                Gizmos.DrawLine(c2, c3);
                Gizmos.DrawLine(c3, c0);
                Gizmos.DrawLine(Vector3.zero, Vector3.forward * Mathf.Min(1.0f, range * 0.25f));
                Gizmos.matrix = oldMat;
            }
            else if (lightType == InteriorLightType.Spot)
            {
                float r = Mathf.Max(0.08f, width * 0.5f);
                Gizmos.DrawWireSphere(pos, r * 0.35f);
                Gizmos.DrawLine(pos, pos + transform.forward * Mathf.Min(1.2f, range * 0.25f));
            }
            else
            {
                Gizmos.DrawWireSphere(pos, Mathf.Max(0.08f, width * 0.35f));
            }
        }

        private void OnDrawGizmosSelected()
        {
            Color col = color;
            col.a = 0.65f;
            Gizmos.color = col;

            Vector3 pos = transform.position;
            if (lightType == InteriorLightType.Directional)
            {
                Matrix4x4 oldDirMat = Gizmos.matrix;
                Gizmos.matrix = Matrix4x4.TRS(pos, transform.rotation, Vector3.one);
                Gizmos.color = new Color(col.r, col.g, col.b, 0.95f);
                DrawWireCircleZ(Vector3.zero, 0.55f, 32);
                const int rays = 8;
                for (int r = 0; r < rays; r++)
                {
                    float a = (r / (float)rays) * Mathf.PI * 2f;
                    Vector3 p = new Vector3(Mathf.Cos(a) * 0.55f, Mathf.Sin(a) * 0.55f, 0f);
                    Gizmos.DrawLine(p, p + Vector3.forward * 2.2f);
                }
                Gizmos.DrawLine(Vector3.zero, Vector3.forward * 2.6f);
                Gizmos.matrix = oldDirMat;
                return;
            }
            if (lightType == InteriorLightType.Point)
            {
                Gizmos.DrawWireSphere(pos, range);
                Gizmos.color = new Color(col.r, col.g, col.b, 0.95f);
                Gizmos.DrawWireSphere(pos, width * 0.5f);
                return;
            }

            Matrix4x4 oldMat = Gizmos.matrix;
            Gizmos.matrix = Matrix4x4.TRS(pos, transform.rotation, Vector3.one);

            float halfAngleRad = spotAngle * 0.5f * Mathf.Deg2Rad;
            float farRadius = range * Mathf.Tan(halfAngleRad);

            if (lightType == InteriorLightType.AreaRect)
            {
                float hw = width * 0.5f;
                float hh = height * 0.5f;

                // Clean Unity-style rectangle emitter
                Gizmos.color = new Color(col.r, col.g, col.b, 0.95f);
                Vector3 c0 = new Vector3(-hw, -hh, 0f);
                Vector3 c1 = new Vector3(hw, -hh, 0f);
                Vector3 c2 = new Vector3(hw, hh, 0f);
                Vector3 c3 = new Vector3(-hw, hh, 0f);
                Gizmos.DrawLine(c0, c1);
                Gizmos.DrawLine(c1, c2);
                Gizmos.DrawLine(c2, c3);
                Gizmos.DrawLine(c3, c0);

                // Simple forward range line & subtle range indicator
                Gizmos.color = new Color(col.r, col.g, col.b, 0.45f);
                Gizmos.DrawLine(Vector3.zero, Vector3.forward * range);
                Gizmos.matrix = oldMat;
                Gizmos.color = new Color(col.r, col.g, col.b, 0.22f);
                Gizmos.DrawWireSphere(pos, range);
                return;
            }
            else if (lightType == InteriorLightType.Spot)
            {
                DrawWireCircleZ(Vector3.forward * range, farRadius, 32);
                Gizmos.DrawLine(Vector3.zero, new Vector3(farRadius, 0f, range));
                Gizmos.DrawLine(Vector3.zero, new Vector3(-farRadius, 0f, range));
                Gizmos.DrawLine(Vector3.zero, new Vector3(0f, farRadius, range));
                Gizmos.DrawLine(Vector3.zero, new Vector3(0f, -farRadius, range));

                float innerRadius = range * Mathf.Tan(halfAngleRad * Mathf.Clamp01(1f - spotSoftness));
                Gizmos.color = new Color(col.r, col.g, col.b, 0.3f);
                DrawWireCircleZ(Vector3.forward * range, innerRadius, 24);
            }

            Gizmos.matrix = oldMat;
        }

        private static void DrawWireCircleZ(Vector3 center, float radius, int segments)
        {
            Vector3 prev = center + new Vector3(radius, 0f, 0f);
            float step = Mathf.PI * 2f / segments;
            for (int i = 1; i <= segments; i++)
            {
                float a = i * step;
                Vector3 next = center + new Vector3(Mathf.Cos(a) * radius, Mathf.Sin(a) * radius, 0f);
                Gizmos.DrawLine(prev, next);
                prev = next;
            }
        }
    }
}
