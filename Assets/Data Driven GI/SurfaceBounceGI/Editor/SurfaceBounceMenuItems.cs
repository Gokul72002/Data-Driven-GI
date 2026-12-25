using UnityEditor;
using UnityEngine;

namespace FunGame.SurfaceBounceGI.Editor
{
    public static class SurfaceBounceMenuItems
    {
        [MenuItem("GameObject/Light/Surface Bounce GI/Surface Bounce Volume", false, 30)]
        public static void CreateBounceVolume(MenuCommand cmd)
        {
            GameObject go = new GameObject("Surface Bounce Volume");
            GameObjectUtility.SetParentAndAlign(go, cmd.context as GameObject);
            go.AddComponent<SurfaceBounceVolume>();

            if (SceneView.lastActiveSceneView != null)
                go.transform.position = SceneView.lastActiveSceneView.pivot;

            Undo.RegisterCreatedObjectUndo(go, "Create Surface Bounce Volume");
            Selection.activeGameObject = go;
        }

        [MenuItem("Tools/Surface Bounce GI/Bake All Bounce Volumes", false, 100)]
        public static void BakeAllVolumes()
        {
            SurfaceBounceVolume[] volumes = Object.FindObjectsByType<SurfaceBounceVolume>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            if (volumes.Length == 0)
            {
                Debug.LogWarning("[SurfaceBounceGI] No SurfaceBounceVolume found in scene. Add one via GameObject > Light > Surface Bounce GI > Surface Bounce Volume.");
                return;
            }

            for (int i = 0; i < volumes.Length; i++)
            {
                volumes[i].BakeVolume();
            }
            SceneView.RepaintAll();
            Debug.Log($"[SurfaceBounceGI] Baked {volumes.Length} Surface Bounce Volume(s).");
        }
    }
}
