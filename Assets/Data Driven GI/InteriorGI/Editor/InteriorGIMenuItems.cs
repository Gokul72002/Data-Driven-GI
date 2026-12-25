using UnityEditor;
using UnityEngine;

namespace FunGame.InteriorGI.Editor
{
    public static class InteriorGIMenuItems
    {
        [MenuItem("GameObject/Light/Interior GI/Area Rect Light", false, 10)]
        public static void CreateAreaLight(MenuCommand cmd)
        {
            CreateLight("Interior Area Light", InteriorLightType.AreaRect, cmd);
        }

        [MenuItem("GameObject/Light/Interior GI/Spot Light", false, 11)]
        public static void CreateSpotLight(MenuCommand cmd)
        {
            CreateLight("Interior Spot Light", InteriorLightType.Spot, cmd);
        }

        [MenuItem("GameObject/Light/Interior GI/Point Light", false, 12)]
        public static void CreatePointLight(MenuCommand cmd)
        {
            CreateLight("Interior Point Light", InteriorLightType.Point, cmd);
        }

        [MenuItem("GameObject/Light/Interior GI/Room Irradiance Volume", false, 20)]
        public static void CreateRoomVolume(MenuCommand cmd)
        {
            GameObject go = new GameObject("Interior GI Room Volume");
            GameObjectUtility.SetParentAndAlign(go, cmd.context as GameObject);
            go.AddComponent<InteriorGIRoomVolume>();
            if (SceneView.lastActiveSceneView != null)
                go.transform.position = SceneView.lastActiveSceneView.pivot;
            Undo.RegisterCreatedObjectUndo(go, "Create Interior GI Room Volume");
            Selection.activeGameObject = go;
        }

        [MenuItem("Tools/Interior GI/Rebuild All Cached GI", false, 100)]
        public static void RebuildAllCachedGI()
        {
            InteriorGIManager.RefreshSceneRenderers(forceDirtyAll: true);
            InteriorGIManager.ClearAtlasOwnership();
            SceneView.RepaintAll();
        }

        private static void CreateLight(string name, InteriorLightType type, MenuCommand cmd)
        {
            GameObject go = new GameObject(name);
            GameObjectUtility.SetParentAndAlign(go, cmd.context as GameObject);
            InteriorGILight light = go.AddComponent<InteriorGILight>();
            light.lightType = type;

            if (type == InteriorLightType.AreaRect)
            {
                go.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
                light.width = 1.4f;
                light.height = 1.4f;
                light.spotAngle = 120f;
            }
            else if (type == InteriorLightType.Spot)
            {
                go.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
                light.width = 0.25f;
                light.spotAngle = 75f;
            }
            else
            {
                light.width = 0.2f;
            }

            if (SceneView.lastActiveSceneView != null)
                go.transform.position = SceneView.lastActiveSceneView.pivot;

            Undo.RegisterCreatedObjectUndo(go, $"Create {name}");
            Selection.activeGameObject = go;
        }
    }
}
