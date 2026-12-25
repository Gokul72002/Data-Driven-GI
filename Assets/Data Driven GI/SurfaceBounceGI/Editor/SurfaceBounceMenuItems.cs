using UnityEditor;
using UnityEngine;

namespace FunGame.SurfaceBounceGI.Editor
{
    public static class SurfaceBounceMenuItems
    {
        [MenuItem("GameObject/Light/DDGI/Bounce Light Volume", false, 30)]
        public static void CreateBounceVolume(MenuCommand cmd)
        {
            GameObject go = new GameObject("Bounce Light Volume");
            GameObjectUtility.SetParentAndAlign(go, cmd.context as GameObject);
            go.AddComponent<SurfaceBounceVolume>();

            if (SceneView.lastActiveSceneView != null)
                go.transform.position = SceneView.lastActiveSceneView.pivot;

            Undo.RegisterCreatedObjectUndo(go, "Create Bounce Light Volume");
            Selection.activeGameObject = go;
        }

        [MenuItem("Tools/DDGI/Bake All Bounce Volumes", false, 100)]
        public static void BakeAllVolumes()
        {
            SurfaceBounceVolume[] volumes = Object.FindObjectsByType<SurfaceBounceVolume>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            if (volumes.Length == 0)
            {
                Debug.LogWarning("[DDGI] No SurfaceBounceVolume found in scene. Add one via GameObject > Light > DDGI > Bounce Light Volume.");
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
