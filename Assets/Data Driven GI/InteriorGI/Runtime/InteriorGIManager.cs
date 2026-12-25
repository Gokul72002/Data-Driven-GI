using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FunGame.InteriorGI
{
    /// <summary>
    /// Tracks active InteriorGILights, InteriorGIRoomVolumes, and scene renderers.
    /// Handles dirty propagation when lights or meshes move, plus camera-frustum culling.
    /// </summary>
    public static class InteriorGIManager
    {
        public const int MaxShaderLights = 16;
        public const int MaxShaderVolumes = 4;
        public const int AtlasTilesPerRow = 8; // 8x8 -> 64 tiles total
        public static int ShadowAtlasSize { get; private set; } = 2048;
        public static int AtlasTileSize => ShadowAtlasSize / AtlasTilesPerRow;

        public static void SetShadowAtlasSize(int atlasSize)
        {
            int clamped = Mathf.Clamp(Mathf.ClosestPowerOfTwo(atlasSize), 1024, 4096);
            if (ShadowAtlasSize != clamped)
            {
                ShadowAtlasSize = clamped;
                ClearAtlasOwnership();
            }
        }

        private static readonly List<InteriorGILight> s_Lights = new List<InteriorGILight>(32);
        private static readonly List<InteriorGIRoomVolume> s_Volumes = new List<InteriorGIRoomVolume>(8);
        private static readonly List<InteriorGIOccluder> s_Occluders = new List<InteriorGIOccluder>(64);

        public struct TrackedRendererData
        {
            public MeshRenderer renderer;
            public MeshFilter meshFilter;
            public Material[] sharedMaterials;
        }

        private struct TrackedRenderer
        {
            public MeshRenderer renderer;
            public MeshFilter meshFilter;
            public Bounds lastBounds;
            public bool wasEnabled;
        }

        private static readonly List<TrackedRenderer> s_TrackedRenderers = new List<TrackedRenderer>(256);
        private static int s_LastProcessedFrame = -1;
        private static int s_LastRendererScanFrame = -999;
        private static bool s_SceneHooksRegistered = false;

        // Persistent 64-tile occupancy map for cached shadows
        private static readonly InteriorGILight[] s_AtlasSlotOwners = new InteriorGILight[AtlasTilesPerRow * AtlasTilesPerRow];

        public static IReadOnlyList<InteriorGILight> Lights => s_Lights;
        public static IReadOnlyList<InteriorGIRoomVolume> Volumes => s_Volumes;

        /// <summary>
        /// Fired whenever a light, volume, or scene mesh changes so decoupled bounce systems (e.g. SurfaceBounceGI) update immediately.
        /// </summary>
        public static event System.Action<Bounds> OnSceneBoundsOrLightChanged;

        // Freed VPL slots queued for zeroing on the GPU so removed lights never leave ghost bounce behind
        public static readonly List<int> PendingClearedVplSlots = new List<int>(16);

        private static void EnsureSceneHooks()
        {
            if (s_SceneHooksRegistered)
                return;
            s_SceneHooksRegistered = true;
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.hierarchyChanged += OnHierarchyChanged;
#endif
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            RefreshSceneRenderers(forceDirtyAll: true);
        }

        private static void OnSceneUnloaded(Scene scene)
        {
            s_TrackedRenderers.Clear();
            ClearAtlasOwnership();
        }

        private static bool s_NeedRendererRescan = true;

#if UNITY_EDITOR
        private static void OnHierarchyChanged()
        {
            s_NeedRendererRescan = true;
        }
#endif

        public static void RegisterLight(InteriorGILight light)
        {
            EnsureSceneHooks();
            if (light != null && !s_Lights.Contains(light))
            {
                s_Lights.Add(light);
                MarkVolumesIntersectingDirty(light.WorldBounds);
            }
        }

        public static void UnregisterLight(InteriorGILight light)
        {
            if (light == null)
                return;

            ReleaseAtlasSlots(light);
            s_Lights.Remove(light);
            MarkVolumesIntersectingDirty(light.WorldBounds);
        }

        public static void RegisterVolume(InteriorGIRoomVolume volume)
        {
            EnsureSceneHooks();
            if (volume != null && !s_Volumes.Contains(volume))
                s_Volumes.Add(volume);
        }

        public static void UnregisterVolume(InteriorGIRoomVolume volume)
        {
            if (volume != null)
                s_Volumes.Remove(volume);
        }

        public static void RegisterOccluder(InteriorGIOccluder occluder)
        {
            EnsureSceneHooks();
            if (occluder != null && !s_Occluders.Contains(occluder))
                s_Occluders.Add(occluder);
        }

        public static void UnregisterOccluder(InteriorGIOccluder occluder)
        {
            if (occluder != null)
                s_Occluders.Remove(occluder);
        }

        public static void MarkAllDirty()
        {
            for (int i = 0; i < s_Lights.Count; i++)
            {
                if (s_Lights[i] != null)
                    s_Lights[i].MarkDirty();
            }
            for (int i = 0; i < s_Volumes.Count; i++)
            {
                if (s_Volumes[i] != null)
                    s_Volumes[i].MarkDirty();
            }
        }

        public static void MarkVolumesIntersectingDirty(Bounds bounds, bool notifyExternal = true)
        {
            for (int i = 0; i < s_Volumes.Count; i++)
            {
                InteriorGIRoomVolume vol = s_Volumes[i];
                if (vol != null && vol.isActiveAndEnabled && vol.WorldBounds.Intersects(bounds))
                {
                    vol.MarkDirty();
                }
            }
            if (notifyExternal)
                OnSceneBoundsOrLightChanged?.Invoke(bounds);
        }

        public static void NotifyBoundsChanged(Bounds oldBounds, Bounds newBounds)
        {
            Bounds union = oldBounds;
            union.Encapsulate(newBounds);
            // Small padding so objects resting right on light edges still trigger updates
            union.Expand(0.15f);

            for (int i = 0; i < s_Lights.Count; i++)
            {
                InteriorGILight light = s_Lights[i];
                if (light != null && light.isActiveAndEnabled && light.WorldBounds.Intersects(union))
                {
                    light.MarkDirty();
                }
            }

            MarkVolumesIntersectingDirty(union);
        }

        public static void RefreshSceneRenderers(bool forceDirtyAll = false)
        {
            MeshRenderer[] found = Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            s_TrackedRenderers.Clear();
            if (s_TrackedRenderers.Capacity < found.Length)
                s_TrackedRenderers.Capacity = found.Length;

            for (int i = 0; i < found.Length; i++)
            {
                MeshRenderer mr = found[i];
                if (mr == null)
                    continue;
                s_TrackedRenderers.Add(new TrackedRenderer
                {
                    renderer = mr,
                    meshFilter = mr.GetComponent<MeshFilter>(),
                    lastBounds = mr.bounds,
                    wasEnabled = mr.enabled
                });
            }

            s_LastRendererScanFrame = Time.frameCount;
            s_NeedRendererRescan = false;
            if (forceDirtyAll)
                MarkAllDirty();
        }

        /// <summary>
        /// Runs once per frame to detect moved lights, moved volumes, or moved scene meshes.
        /// Only overlapping lights/volumes are marked dirty for cache regeneration.
        /// </summary>
        public static void UpdateDirtyTracking()
        {
            EnsureSceneHooks();
            int frame = Time.frameCount;
            if (s_LastProcessedFrame == frame && Application.isPlaying)
                return;
            s_LastProcessedFrame = frame;

            // Rescan scene renderers only when empty or hierarchy actually changed (avoids FindObjectsByType spikes!)
            if (s_TrackedRenderers.Count == 0 || s_NeedRendererRescan)
            {
                RefreshSceneRenderers(forceDirtyAll: false);
            }

            // 1. Check lights
            for (int i = 0; i < s_Lights.Count; i++)
            {
                InteriorGILight light = s_Lights[i];
                if (light == null || !light.isActiveAndEnabled)
                    continue;

                if (light.alwaysDynamic)
                {
                    // Update InteriorGI cache every frame, but DO NOT spam external SurfaceBounceVolume into an infinite loop!
                    light.MarkDirty();
                    bool actuallyMoved = light.CheckTransformMoved();
                    MarkVolumesIntersectingDirty(light.WorldBounds, notifyExternal: actuallyMoved);
                    if (actuallyMoved)
                    {
                        Bounds newBounds = light.WorldBounds;
                        MarkVolumesIntersectingDirty(light.lastWorldBounds, notifyExternal: true);
                        light.lastWorldBounds = newBounds;
                    }
                }
                else if (light.CheckTransformMoved())
                {
                    Bounds newBounds = light.WorldBounds;
                    MarkVolumesIntersectingDirty(light.lastWorldBounds);
                    MarkVolumesIntersectingDirty(newBounds);
                    light.lastWorldBounds = newBounds;
                }
            }

            // 2. Check volumes
            for (int i = 0; i < s_Volumes.Count; i++)
            {
                InteriorGIRoomVolume vol = s_Volumes[i];
                if (vol != null && vol.isActiveAndEnabled)
                    vol.CheckTransformMoved();
            }

            // 3. Check explicitly tagged occluders
            for (int i = 0; i < s_Occluders.Count; i++)
            {
                InteriorGIOccluder occ = s_Occluders[i];
                if (occ == null || !occ.isActiveAndEnabled)
                    continue;
                if (occ.transform.hasChanged)
                {
                    occ.transform.hasChanged = false;
                    Bounds newB = occ.ComputeCombinedBounds();
                    NotifyBoundsChanged(occ.lastWorldBounds, newB);
                    occ.lastWorldBounds = newB;
                }
            }

            // 4. Check standard scene MeshRenderers automatically (no component required on props)
            for (int i = s_TrackedRenderers.Count - 1; i >= 0; i--)
            {
                TrackedRenderer tr = s_TrackedRenderers[i];
                MeshRenderer mr = tr.renderer;
                if (mr == null)
                {
                    NotifyBoundsChanged(tr.lastBounds, tr.lastBounds);
                    s_TrackedRenderers.RemoveAt(i);
                    continue;
                }

                bool enabledNow = mr.enabled && mr.gameObject.activeInHierarchy;
                if (enabledNow != tr.wasEnabled)
                {
                    tr.wasEnabled = enabledNow;
                    Bounds curB = mr.bounds;
                    NotifyBoundsChanged(tr.lastBounds, curB);
                    tr.lastBounds = curB;
                    s_TrackedRenderers[i] = tr;
                    continue;
                }

                if (!mr.isPartOfStaticBatch && mr.transform.hasChanged)
                {
                    mr.transform.hasChanged = false;
                    Bounds curB = mr.bounds;
                    NotifyBoundsChanged(tr.lastBounds, curB);
                    tr.lastBounds = curB;
                    s_TrackedRenderers[i] = tr;
                }
            }
        }

        public static void GatherVisibleLights(Plane[] frustumPlanes, List<InteriorGILight> outLights)
        {
            outLights.Clear();
            for (int i = 0; i < s_Lights.Count; i++)
            {
                InteriorGILight l = s_Lights[i];
                if (l == null || !l.isActiveAndEnabled || l.intensity <= 0.0001f && l.indirectIntensity <= 0.0001f)
                    continue;

                if (l.lightType == InteriorLightType.Directional || GeometryUtility.TestPlanesAABB(frustumPlanes, l.WorldBounds))
                {
                    outLights.Add(l);
                    if (outLights.Count >= MaxShaderLights)
                        break;
                }
            }
        }

        public static void GatherVisibleVolumes(Plane[] frustumPlanes, List<InteriorGIRoomVolume> outVolumes)
        {
            outVolumes.Clear();
            for (int i = 0; i < s_Volumes.Count; i++)
            {
                InteriorGIRoomVolume v = s_Volumes[i];
                if (v == null || !v.isActiveAndEnabled)
                    continue;

                if (GeometryUtility.TestPlanesAABB(frustumPlanes, v.WorldBounds))
                {
                    v.EnsureTextures();
                    outVolumes.Add(v);
                    if (outVolumes.Count >= MaxShaderVolumes)
                        break;
                }
            }
        }

        public static void GatherRenderersInBounds(Bounds bounds, List<TrackedRendererData> outRenderers)
        {
            outRenderers.Clear();
            for (int i = 0; i < s_TrackedRenderers.Count; i++)
            {
                TrackedRenderer tr = s_TrackedRenderers[i];
                MeshRenderer mr = tr.renderer;
                if (mr == null || !mr.enabled || !mr.gameObject.activeInHierarchy)
                    continue;
                if (mr.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.Off)
                    continue;
                if (tr.lastBounds.Intersects(bounds))
                {
                    outRenderers.Add(new TrackedRendererData
                    {
                        renderer = mr,
                        meshFilter = tr.meshFilter,
                        sharedMaterials = mr.sharedMaterials
                    });
                }
            }
        }

        public static void GatherAllShadowCasters(List<TrackedRendererData> outRenderers)
        {
            outRenderers.Clear();
            for (int i = 0; i < s_TrackedRenderers.Count; i++)
            {
                TrackedRenderer tr = s_TrackedRenderers[i];
                MeshRenderer mr = tr.renderer;
                if (mr == null || !mr.enabled || !mr.gameObject.activeInHierarchy)
                    continue;
                if (mr.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.Off)
                    continue;
                outRenderers.Add(new TrackedRendererData
                {
                    renderer = mr,
                    meshFilter = tr.meshFilter,
                    sharedMaterials = mr.sharedMaterials
                });
            }
        }

        public static void GatherDirectionalCasters(Vector3 orthoCenterWS, Vector3 sunRight, Vector3 sunUp, Vector3 sunRayDir, float orthoHalfWidth, out float outMinZ, out float outMaxZ, List<TrackedRendererData> outRenderers)
        {
            outRenderers.Clear();
            float minZ = float.PositiveInfinity;
            float maxZ = float.NegativeInfinity;
            float pad = Mathf.Max(0.5f, orthoHalfWidth * 0.05f);
            float limitXY = orthoHalfWidth + pad;

            for (int i = 0; i < s_TrackedRenderers.Count; i++)
            {
                TrackedRenderer tr = s_TrackedRenderers[i];
                MeshRenderer mr = tr.renderer;
                if (mr == null || !mr.enabled || !mr.gameObject.activeInHierarchy)
                    continue;
                if (mr.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.Off)
                    continue;

                Bounds b = tr.lastBounds;
                Vector3 c = b.center - orthoCenterWS;
                Vector3 e = b.extents;

                // Project AABB onto light basis (exact conservative separating-axis bounds)
                float cx = Vector3.Dot(c, sunRight);
                float cy = Vector3.Dot(c, sunUp);
                float cz = Vector3.Dot(c, sunRayDir);

                float ex = Mathf.Abs(sunRight.x) * e.x + Mathf.Abs(sunRight.y) * e.y + Mathf.Abs(sunRight.z) * e.z;
                float ey = Mathf.Abs(sunUp.x) * e.x + Mathf.Abs(sunUp.y) * e.y + Mathf.Abs(sunUp.z) * e.z;
                float ez = Mathf.Abs(sunRayDir.x) * e.x + Mathf.Abs(sunRayDir.y) * e.y + Mathf.Abs(sunRayDir.z) * e.z;

                // Include ANY caster overlapping the lateral ortho footprint (pulls orthoMinZ back for roofs/overhangs!)
                if (Mathf.Abs(cx) - ex > limitXY || Mathf.Abs(cy) - ey > limitXY)
                    continue;

                float bMinZ = cz - ez;
                float bMaxZ = cz + ez;
                if (bMinZ < minZ) minZ = bMinZ;
                if (bMaxZ > maxZ) maxZ = bMaxZ;

                outRenderers.Add(new TrackedRendererData
                {
                    renderer = mr,
                    meshFilter = tr.meshFilter,
                    sharedMaterials = mr.sharedMaterials
                });
            }

            outMinZ = minZ;
            outMaxZ = maxZ;
        }

        public static bool EnsureAtlasSlots(InteriorGILight light)
        {
            if (!light.castShadows)
            {
                ReleaseAtlasSlots(light);
                return false;
            }

            if (light.lightType == InteriorLightType.Point)
            {
                // Point lights require 6 consecutive 1x1 tiles
                if (light.atlasSlotBase >= 0 && light.atlasTileSpan == 6 && ValidateOwnedSlots(light, light.atlasSlotBase, 6))
                    return true;

                ReleaseAtlasSlots(light);
                int slot = FindContiguousFreeSlots(6);
                if (slot < 0)
                    return false;

                for (int i = 0; i < 6; i++)
                    s_AtlasSlotOwners[slot + i] = light;
                light.atlasSlotBase = slot;
                light.atlasTileSpan = 6;
                light.atlasBlockDim = 1;
                light.isShadowDirty = true;
                return true;
            }
            else if (light.lightType == InteriorLightType.Directional)
            {
                // Directional Sun/Moon prefers a 4x4 block (or 2x2 for lower tiers) with automatic step-down fallback
                int wantBlock = light.shadowResolution <= ShadowResolutionTier.High512 ? 2 : 4;
                wantBlock = Mathf.Clamp(wantBlock, 1, AtlasTilesPerRow / 2);
                int wantSpan = wantBlock * wantBlock;

                if (light.atlasSlotBase >= 0 && light.atlasBlockDim == wantBlock && light.atlasTileSpan == wantSpan)
                {
                    if (ValidateBlockOwned(light, light.atlasSlotBase, wantBlock))
                        return true;
                }

                ReleaseAtlasSlots(light);

                int allocatedBlock = wantBlock;
                int slot = -1;
                while (allocatedBlock >= 1)
                {
                    slot = allocatedBlock == 1 ? FindContiguousFreeSlots(1) : FindFreeBlock(allocatedBlock);
                    if (slot >= 0)
                        break;
                    allocatedBlock /= 2;
                }

                if (slot < 0)
                    return false;

                for (int by = 0; by < allocatedBlock; by++)
                {
                    for (int bx = 0; bx < allocatedBlock; bx++)
                    {
                        s_AtlasSlotOwners[slot + by * AtlasTilesPerRow + bx] = light;
                    }
                }

                light.atlasSlotBase = slot;
                light.atlasTileSpan = allocatedBlock * allocatedBlock;
                light.atlasBlockDim = allocatedBlock;
                light.isShadowDirty = true;
                return true;
            }
            else
            {
                // Spot / AreaRect: 1x1, 2x2, 4x4, or 8x8 block depending on requested shadowResolution & atlas size
                int desiredRes = Mathf.Min((int)light.shadowResolution, ShadowAtlasSize);
                int wantBlock = Mathf.Clamp(Mathf.NextPowerOfTwo(Mathf.CeilToInt((float)desiredRes / AtlasTileSize)), 1, AtlasTilesPerRow);
                int wantSpan = wantBlock * wantBlock;

                if (light.atlasSlotBase >= 0 && light.atlasBlockDim == wantBlock && light.atlasTileSpan == wantSpan)
                {
                    if (ValidateBlockOwned(light, light.atlasSlotBase, wantBlock))
                        return true;
                }

                ReleaseAtlasSlots(light);

                int allocatedBlock = wantBlock;
                int slot = -1;
                while (allocatedBlock >= 1)
                {
                    slot = allocatedBlock == 1 ? FindContiguousFreeSlots(1) : FindFreeBlock(allocatedBlock);
                    if (slot >= 0)
                        break;
                    allocatedBlock /= 2;
                }

                if (slot < 0)
                    return false;

                for (int by = 0; by < allocatedBlock; by++)
                {
                    for (int bx = 0; bx < allocatedBlock; bx++)
                    {
                        s_AtlasSlotOwners[slot + by * AtlasTilesPerRow + bx] = light;
                    }
                }

                light.atlasSlotBase = slot;
                light.atlasTileSpan = allocatedBlock * allocatedBlock;
                light.atlasBlockDim = allocatedBlock;
                light.isShadowDirty = true;
                return true;
            }
        }

        public static RectInt GetTilePixelRect(int slotIndex, int blockDim)
        {
            int tx = slotIndex % AtlasTilesPerRow;
            int ty = slotIndex / AtlasTilesPerRow;
            int size = AtlasTileSize * Mathf.Max(1, blockDim);
            return new RectInt(tx * AtlasTileSize, ty * AtlasTileSize, size, size);
        }

        public static Vector4 GetTileUVScaleBias(int slotIndex, int blockDim)
        {
            float tileNorm = 1.0f / AtlasTilesPerRow;
            int tx = slotIndex % AtlasTilesPerRow;
            int ty = slotIndex / AtlasTilesPerRow;
            float sizeNorm = tileNorm * Mathf.Max(1, blockDim);
            return new Vector4(sizeNorm, sizeNorm, tx * tileNorm, ty * tileNorm);
        }

        public static void ReleaseAtlasSlots(InteriorGILight light)
        {
            if (light == null)
                return;
            if (light.atlasSlotBase >= 0)
            {
                int slotEnd = light.atlasSlotBase + (light.lightType == InteriorLightType.Point ? 6 : 1);
                for (int s = light.atlasSlotBase; s < slotEnd; s++)
                {
                    if (!PendingClearedVplSlots.Contains(s))
                        PendingClearedVplSlots.Add(s);
                }
            }
            for (int i = 0; i < s_AtlasSlotOwners.Length; i++)
            {
                if (s_AtlasSlotOwners[i] == light)
                    s_AtlasSlotOwners[i] = null;
            }
            light.atlasSlotBase = -1;
            light.atlasTileSpan = 1;
            light.atlasBlockDim = 1;
        }

        public static void ClearAtlasOwnership()
        {
            for (int i = 0; i < s_AtlasSlotOwners.Length; i++)
                s_AtlasSlotOwners[i] = null;
            for (int i = 0; i < s_Lights.Count; i++)
            {
                if (s_Lights[i] != null)
                {
                    s_Lights[i].atlasSlotBase = -1;
                    s_Lights[i].MarkDirty();
                }
            }
        }

        private static bool ValidateOwnedSlots(InteriorGILight light, int start, int count)
        {
            if (start < 0 || start + count > s_AtlasSlotOwners.Length)
                return false;
            for (int i = 0; i < count; i++)
            {
                if (s_AtlasSlotOwners[start + i] != light)
                    return false;
            }
            return true;
        }

        private static bool ValidateBlockOwned(InteriorGILight light, int topLeftSlot, int blockDim)
        {
            if (topLeftSlot < 0)
                return false;
            int tx = topLeftSlot % AtlasTilesPerRow;
            int ty = topLeftSlot / AtlasTilesPerRow;
            if (tx + blockDim > AtlasTilesPerRow || ty + blockDim > AtlasTilesPerRow)
                return false;
            for (int by = 0; by < blockDim; by++)
            {
                for (int bx = 0; bx < blockDim; bx++)
                {
                    if (s_AtlasSlotOwners[topLeftSlot + by * AtlasTilesPerRow + bx] != light)
                        return false;
                }
            }
            return true;
        }

        private static int FindContiguousFreeSlots(int count)
        {
            for (int i = 0; i <= s_AtlasSlotOwners.Length - count; i++)
            {
                bool free = true;
                for (int j = 0; j < count; j++)
                {
                    if (s_AtlasSlotOwners[i + j] != null)
                    {
                        free = false;
                        break;
                    }
                }
                if (free)
                    return i;
            }
            return -1;
        }

        private static int FindFreeBlock(int blockDim)
        {
            int limit = AtlasTilesPerRow - blockDim;
            // Prefer grid-aligned blocks first, then any unaligned block
            for (int pass = 0; pass < 2; pass++)
            {
                int step = pass == 0 ? blockDim : 1;
                for (int y = 0; y <= limit; y += step)
                {
                    for (int x = 0; x <= limit; x += step)
                    {
                        int idx = y * AtlasTilesPerRow + x;
                        if (IsBlockFree(idx, blockDim))
                            return idx;
                    }
                }
            }
            return -1;
        }

        private static bool IsBlockFree(int topLeftSlot, int blockDim)
        {
            for (int by = 0; by < blockDim; by++)
            {
                for (int bx = 0; bx < blockDim; bx++)
                {
                    if (s_AtlasSlotOwners[topLeftSlot + by * AtlasTilesPerRow + bx] != null)
                        return false;
                }
            }
            return true;
        }
    }
}
