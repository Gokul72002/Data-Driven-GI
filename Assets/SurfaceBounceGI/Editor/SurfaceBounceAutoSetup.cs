using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace FunGame.SurfaceBounceGI.Editor
{
    [InitializeOnLoad]
    public static class SurfaceBounceAutoSetup
    {
        static SurfaceBounceAutoSetup()
        {
            EditorApplication.delayCall += EnsureSetup;
        }

        private static void EnsureSetup()
        {
            string[] guids = AssetDatabase.FindAssets("t:UniversalRendererData", new[] { "Assets/Settings" });
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(path);
                if (rendererData != null && !HasFeature(rendererData))
                {
                    AddFeature(rendererData, logResult: false);
                }
            }
        }

        [MenuItem("Tools/Surface Bounce GI/Verify & Setup URP Renderer", false, 110)]
        public static void SetupMenu()
        {
            string[] guids = AssetDatabase.FindAssets("t:UniversalRendererData");
            int count = 0;
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (!path.StartsWith("Assets/", StringComparison.Ordinal))
                    continue;
                var rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(path);
                if (rendererData != null)
                {
                    AddFeature(rendererData, logResult: true);
                    count++;
                }
            }
            if (count == 0)
                Debug.LogWarning("[SurfaceBounceGI] No UniversalRendererData asset found under Assets/.");
        }

        private static bool HasFeature(UniversalRendererData rendererData)
        {
            var features = rendererData.rendererFeatures;
            for (int i = 0; i < features.Count; i++)
            {
                if (features[i] is SurfaceBounceRendererFeature)
                    return true;
            }
            return false;
        }

        private static void AddFeature(UniversalRendererData rendererData, bool logResult)
        {
            if (HasFeature(rendererData))
            {
                if (logResult)
                    Debug.Log($"[SurfaceBounceGI] '{rendererData.name}' already has SurfaceBounceRendererFeature.", rendererData);
                return;
            }

            SerializedObject so = new SerializedObject(rendererData);
            so.Update();
            SerializedProperty featuresProp = so.FindProperty("m_RendererFeatures");
            SerializedProperty mapProp = so.FindProperty("m_RendererFeatureMap");

            SurfaceBounceRendererFeature feature = ScriptableObject.CreateInstance<SurfaceBounceRendererFeature>();
            feature.name = nameof(SurfaceBounceRendererFeature);
            feature.Create();

            if (EditorUtility.IsPersistent(rendererData))
                AssetDatabase.AddObjectToAsset(feature, rendererData);

            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out _, out long localId);

            featuresProp.arraySize++;
            featuresProp.GetArrayElementAtIndex(featuresProp.arraySize - 1).objectReferenceValue = feature;

            mapProp.arraySize++;
            mapProp.GetArrayElementAtIndex(mapProp.arraySize - 1).longValue = localId;

            so.ApplyModifiedProperties();
            rendererData.SetDirty();
            EditorUtility.SetDirty(rendererData);
            AssetDatabase.SaveAssets();

            if (logResult)
                Debug.Log($"[SurfaceBounceGI] Added SurfaceBounceRendererFeature to '{rendererData.name}'.", rendererData);
        }
    }
}
