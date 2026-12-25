using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace FunGame.InteriorGI.Editor
{
    [InitializeOnLoad]
    public static class InteriorGIAutoSetup
    {
        static InteriorGIAutoSetup()
        {
            EditorApplication.delayCall += EnsureSetupIfNeeded;
        }

        private static void EnsureSetupIfNeeded()
        {
            // Only auto-wire if no renderer in Assets/Settings already has InteriorGIRendererFeature
            string[] guids = AssetDatabase.FindAssets("t:UniversalRendererData", new[] { "Assets/Settings" });
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                UniversalRendererData rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(path);
                if (rendererData == null)
                    continue;

                bool hasFeature = HasInteriorGIFeature(rendererData);
                if (!hasFeature || rendererData.renderingMode != RenderingMode.Deferred || !rendererData.accurateGbufferNormals)
                {
                    ConfigureRendererAsset(rendererData, logResult: false);
                }
            }
        }

        [MenuItem("Tools/Interior GI/Verify & Setup URP Renderer", false, 90)]
        public static void SetupAllRenderersMenu()
        {
            string[] guids = AssetDatabase.FindAssets("t:UniversalRendererData");
            int configured = 0;
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (!path.StartsWith("Assets/", StringComparison.Ordinal))
                    continue;
                UniversalRendererData rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(path);
                if (rendererData != null)
                {
                    ConfigureRendererAsset(rendererData, logResult: true);
                    configured++;
                }
            }

            if (configured == 0)
            {
                Debug.LogWarning("[InteriorGI] No UniversalRendererData asset found under Assets/.");
            }
        }

        private static bool HasInteriorGIFeature(UniversalRendererData rendererData)
        {
            var features = rendererData.rendererFeatures;
            for (int i = 0; i < features.Count; i++)
            {
                if (features[i] is InteriorGIRendererFeature)
                    return true;
            }
            return false;
        }

        private static void ConfigureRendererAsset(UniversalRendererData rendererData, bool logResult)
        {
            bool changed = false;

            if (rendererData.renderingMode != RenderingMode.Deferred)
            {
                rendererData.renderingMode = RenderingMode.Deferred;
                changed = true;
            }

            if (!rendererData.accurateGbufferNormals)
            {
                rendererData.accurateGbufferNormals = true;
                changed = true;
            }

            if (!HasInteriorGIFeature(rendererData))
            {
                SerializedObject so = new SerializedObject(rendererData);
                so.Update();

                SerializedProperty featuresProp = so.FindProperty("m_RendererFeatures");
                SerializedProperty mapProp = so.FindProperty("m_RendererFeatureMap");

                InteriorGIRendererFeature feature = ScriptableObject.CreateInstance<InteriorGIRendererFeature>();
                feature.name = nameof(InteriorGIRendererFeature);
                feature.Create();

                if (EditorUtility.IsPersistent(rendererData))
                {
                    AssetDatabase.AddObjectToAsset(feature, rendererData);
                }

                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out _, out long localId);

                featuresProp.arraySize++;
                featuresProp.GetArrayElementAtIndex(featuresProp.arraySize - 1).objectReferenceValue = feature;

                mapProp.arraySize++;
                mapProp.GetArrayElementAtIndex(mapProp.arraySize - 1).longValue = localId;

                so.ApplyModifiedProperties();
                changed = true;
            }

            if (changed)
            {
                rendererData.SetDirty();
                EditorUtility.SetDirty(rendererData);
                AssetDatabase.SaveAssets();
                if (logResult)
                {
                    Debug.Log($"[InteriorGI] Configured '{rendererData.name}' for Deferred + Accurate Normals + InteriorGIRendererFeature.", rendererData);
                }
            }
            else if (logResult)
            {
                Debug.Log($"[InteriorGI] '{rendererData.name}' is already properly configured.", rendererData);
            }
        }
    }
}
