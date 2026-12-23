using UnityEngine;

namespace FunGame.InteriorGI
{
    /// <summary>
    /// Optional component to explicitly tag dynamic/movable props or adjust shadow/bounce behavior.
    /// Note: InteriorGIManager also tracks standard MeshRenderers automatically even without this component.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Interior GI/Interior GI Occluder")]
    public class InteriorGIOccluder : MonoBehaviour
    {
        public bool castShadow = true;
        public bool contributeBounce = true;

        [System.NonSerialized] public Bounds lastWorldBounds;
        private Renderer[] m_CachedRenderers;

        public Renderer[] Renderers
        {
            get
            {
                if (m_CachedRenderers == null)
                    m_CachedRenderers = GetComponentsInChildren<Renderer>(true);
                return m_CachedRenderers;
            }
        }

        private void OnEnable()
        {
            m_CachedRenderers = GetComponentsInChildren<Renderer>(true);
            transform.hasChanged = false;
            lastWorldBounds = ComputeCombinedBounds();
            InteriorGIManager.RegisterOccluder(this);
            InteriorGIManager.NotifyBoundsChanged(lastWorldBounds, lastWorldBounds);
        }

        private void OnDisable()
        {
            InteriorGIManager.NotifyBoundsChanged(lastWorldBounds, lastWorldBounds);
            InteriorGIManager.UnregisterOccluder(this);
        }

        public Bounds ComputeCombinedBounds()
        {
            Renderer[] rends = Renderers;
            Bounds b = new Bounds(transform.position, Vector3.zero);
            bool hasBounds = false;
            for (int i = 0; i < rends.Length; i++)
            {
                if (rends[i] != null && rends[i].enabled)
                {
                    if (!hasBounds)
                    {
                        b = rends[i].bounds;
                        hasBounds = true;
                    }
                    else
                    {
                        b.Encapsulate(rends[i].bounds);
                    }
                }
            }
            return b;
        }
    }
}
