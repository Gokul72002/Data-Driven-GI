using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Atrio.EditorTools
{
    /// <summary>
    /// Applies the project-level settings the Atrio demo expects.
    ///
    /// A .unitypackage carries assets, never Project Settings, so importing Atrio into a
    /// fresh project leaves the layers, quality levels, render pipeline and input bindings
    /// at their template defaults. Run this once after importing.
    /// </summary>
    internal static class AtrioProjectSetup
    {
        private const string PlayerLayerName = "Player";
        private const int PlayerLayerIndex = 8;

        private static readonly (int Index, string Name)[] RenderingLayers =
        {
            (6, "FlashlightGeometry"),
            (7, "NoSCGIContribution"),
        };

        // Quality level name -> name of the URP asset that drives it.
        private static readonly (string Level, string RenderPipelineAsset)[] QualityLevels =
        {
            ("Desktop_High", "RPAsset_Desktop_High"),
            ("Desktop_Low", "RPAsset_Desktop_Low"),
            ("Mobile_High", "RPAsset_Mobile_High"),
            ("Mobile_Low", "RPAsset_Mobile_Low"),
        };

        private const string DefaultRenderPipelineAsset = "RPAsset_Mobile_High";
        private const string UrpGlobalSettingsAsset = "URPGlobalSettings_Common";

        /// <summary>
        /// Values every Atrio quality level shares. A fresh quality level inherits the template's
        /// defaults, and a few of these are visible: with realtimeReflectionProbes off the
        /// reflections disappear, and skinWeights 2 changes how the characters deform.
        /// </summary>
        private static readonly (string Property, float Value)[] QualityBaseline =
        {
            ("pixelLightCount", 2),
            ("shadows", 2),
            ("shadowResolution", 1),
            ("shadowProjection", 1),
            ("shadowCascades", 2),
            ("shadowDistance", 40),
            ("shadowNearPlaneOffset", 3),
            ("shadowmaskMode", 1),
            ("skinWeights", 4),
            ("globalTextureMipmapLimit", 0),
            ("anisotropicTextures", 1),
            ("antiAliasing", 0),
            ("softParticles", 0),
            ("softVegetation", 1),
            ("realtimeReflectionProbes", 1),
            ("billboardsFaceCameraPosition", 1),
            ("vSyncCount", 1),
            ("lodBias", 1.2f),
            ("maximumLODLevel", 0),
            ("enableLODCrossFade", 0),
            ("streamingMipmapsActive", 1),
            ("streamingMipmapsAddAllCameras", 1),
            ("streamingMipmapsMemoryBudget", 1024),
            ("particleRaycastBudget", 256),
            ("asyncUploadTimeSlice", 2),
            ("asyncUploadBufferSize", 16),
            ("asyncUploadPersistentBuffer", 1),
            ("resolutionScalingFixedDPIFactor", 1),
        };

        /// <summary>
        /// Which build targets each quality level is hidden from. This is what decides which level
        /// the Editor and the player actually pick, so leaving it at the template's defaults means
        /// rendering through the wrong URP asset.
        /// </summary>
        private static readonly Dictionary<string, string[]> QualityExcludedPlatforms =
            new Dictionary<string, string[]>
            {
                ["Desktop_High"] = new[] { "Android", "iPhone", "WebGL" },
                ["Desktop_Low"] = new[] { "Android", "iPhone", "WebGL" },
                ["Mobile_High"] = new[] { "Standalone" },
                ["Mobile_Low"] = new[] { "Standalone", "WebGL" },
            };

        /// <summary>Default quality level index per build target.</summary>
        private static readonly Dictionary<string, int> PerPlatformDefaultQuality =
            new Dictionary<string, int>
            {
                ["Standalone"] = 1,
                ["Android"] = 3,
                ["iPhone"] = 3,
                ["Nintendo Switch 2"] = 3,
            };

        /// <summary>Quality level the Editor starts on, by index into <see cref="QualityLevels"/>.</summary>
        private const int EditorQualityLevel = 0;

        /// <summary>Per-level values that differ from <see cref="QualityBaseline"/>.</summary>
        private static readonly Dictionary<string, (string Property, float Value)[]> QualityOverrides =
            new Dictionary<string, (string, float)[]>
            {
                ["Mobile_High"] = new (string, float)[]
                {
                    ("lodBias", 2f),
                    ("streamingMipmapsActive", 0),
                    ("streamingMipmapsMemoryBudget", 512),
                },
            };
        private const string InputActionsAsset = "AtrioFirstPersonControls";
        private const string SceneAsset = "Atrio";

        private const float FixedTimestep = 1f / 30f;
        private const float MaximumAllowedTimestep = 1f;
        private const float MaximumParticleTimestep = 1f;

        [MenuItem("Tools/Atrio/Apply Project Settings", false, 0)]
        private static void Apply()
        {
            var report = new List<string>();
            var warnings = new List<string>();

            ApplyLayers(report, warnings);
            ApplyRenderingLayers(report, warnings);
            ApplyQualityLevels(report, warnings);
            ApplyDefaultRenderPipeline(report, warnings);
            ApplyUrpGlobalSettings(report, warnings);
            ApplyMeshBufferTarget(report, warnings);
            ApplyBatchRendererGroupVariants(report, warnings);
            ApplyTimeSettings(report, warnings);
            ApplyInputActions(report, warnings);
            ApplyBuildScene(report, warnings);

            AssetDatabase.SaveAssets();

            var message = "Atrio project setup\n\n" + string.Join("\n", report);
            if (warnings.Count > 0)
            {
                message += "\n\nNeeds your attention:\n" + string.Join("\n", warnings);
                Debug.LogWarning(message);
            }
            else
            {
                Debug.Log(message);
            }

            EditorUtility.DisplayDialog(
                "Atrio",
                warnings.Count > 0
                    ? $"Applied with {warnings.Count} item(s) needing attention. See the Console."
                    : "Project settings applied. See the Console for details.",
                "OK");
        }

        [MenuItem("Tools/Atrio/Apply Project Settings", true)]
        private static bool ApplyValidate() => !Application.isPlaying;

        // ----------------------------------------------------------------- layers

        private static void ApplyLayers(List<string> report, List<string> warnings)
        {
            var tagManager = LoadSettingsObject("ProjectSettings/TagManager.asset", warnings);
            if (tagManager == null)
                return;

            var layers = tagManager.FindProperty("layers");
            if (layers == null)
            {
                warnings.Add("- Could not read the layer list. Add a 'Player' layer by hand.");
                return;
            }

            for (var i = 0; i < layers.arraySize; i++)
            {
                if (layers.GetArrayElementAtIndex(i).stringValue == PlayerLayerName)
                {
                    report.Add($"Layer '{PlayerLayerName}' already present (index {i}).");
                    return;
                }
            }

            if (PlayerLayerIndex >= layers.arraySize)
            {
                warnings.Add($"- Layer list is shorter than {PlayerLayerIndex + 1}. Add '{PlayerLayerName}' by hand.");
                return;
            }

            var slot = layers.GetArrayElementAtIndex(PlayerLayerIndex);
            if (!string.IsNullOrEmpty(slot.stringValue))
            {
                warnings.Add($"- Layer {PlayerLayerIndex} is taken by '{slot.stringValue}'. " +
                             $"Add '{PlayerLayerName}' to a free slot by hand.");
                return;
            }

            slot.stringValue = PlayerLayerName;
            tagManager.ApplyModifiedProperties();
            report.Add($"Layer '{PlayerLayerName}' added at index {PlayerLayerIndex}.");
        }

        private static void ApplyRenderingLayers(List<string> report, List<string> warnings)
        {
            var tagManager = LoadSettingsObject("ProjectSettings/TagManager.asset", warnings);
            if (tagManager == null)
                return;

            var renderingLayers = tagManager.FindProperty("m_RenderingLayers");
            if (renderingLayers == null)
            {
                warnings.Add("- Could not read the rendering layer list. Add " +
                             string.Join(" and ", RenderingLayers.Select(l => $"'{l.Name}'")) + " by hand.");
                return;
            }

            var changed = false;
            foreach (var (index, name) in RenderingLayers)
            {
                if (Enumerable.Range(0, renderingLayers.arraySize)
                    .Any(i => renderingLayers.GetArrayElementAtIndex(i).stringValue == name))
                {
                    report.Add($"Rendering layer '{name}' already present.");
                    continue;
                }

                if (index >= renderingLayers.arraySize)
                    renderingLayers.arraySize = index + 1;

                renderingLayers.GetArrayElementAtIndex(index).stringValue = name;
                changed = true;
                report.Add($"Rendering layer '{name}' set at index {index}.");
            }

            if (changed)
                tagManager.ApplyModifiedProperties();
        }

        // ---------------------------------------------------------------- quality

        private static void ApplyQualityLevels(List<string> report, List<string> warnings)
        {
            var quality = LoadSettingsObject("ProjectSettings/QualitySettings.asset", warnings);
            if (quality == null)
                return;

            var levels = quality.FindProperty("m_QualitySettings");
            if (levels == null)
            {
                warnings.Add("- Could not read the quality levels. Create them by hand: " +
                             string.Join(", ", QualityLevels.Select(l => l.Level)) + ".");
                return;
            }

            if (levels.arraySize < QualityLevels.Length)
                levels.arraySize = QualityLevels.Length;

            for (var i = 0; i < QualityLevels.Length; i++)
            {
                var (levelName, rpAssetName) = QualityLevels[i];
                var level = levels.GetArrayElementAtIndex(i);

                var nameProperty = level.FindPropertyRelative("name");
                if (nameProperty != null)
                    nameProperty.stringValue = levelName;

                var rpProperty = level.FindPropertyRelative("customRenderPipeline");
                var rpAsset = FindAsset<RenderPipelineAsset>(rpAssetName);
                if (rpProperty != null && rpAsset != null)
                    rpProperty.objectReferenceValue = rpAsset;
                else if (rpAsset == null)
                    warnings.Add($"- Could not find the URP asset '{rpAssetName}'. " +
                                 $"Assign it to the '{levelName}' quality level by hand.");

                var values = QualityBaseline.ToDictionary(v => v.Property, v => v.Value);
                if (QualityOverrides.TryGetValue(levelName, out var overrides))
                {
                    foreach (var (property, value) in overrides)
                        values[property] = value;
                }

                var unknown = values.Keys.Where(key => !TrySetNumeric(level, key, values[key])).ToArray();
                if (unknown.Length > 0)
                {
                    warnings.Add($"- Could not set these on the '{levelName}' quality level: " +
                                 $"{string.Join(", ", unknown)}. Set them by hand.");
                }

                if (!TrySetExcludedPlatforms(level, QualityExcludedPlatforms[levelName]))
                {
                    warnings.Add($"- Could not set the excluded platforms on '{levelName}'. " +
                                 "Set them by hand in Project Settings > Quality.");
                }
            }

            ApplyPerPlatformDefaults(quality, report, warnings);

            quality.ApplyModifiedProperties();
            report.Add($"Quality levels set: {string.Join(", ", QualityLevels.Select(l => l.Level))}.");

            QualitySettings.SetQualityLevel(EditorQualityLevel, true);
            report.Add($"Editor quality level set to '{QualityLevels[EditorQualityLevel].Level}'.");
        }

        private static bool TrySetExcludedPlatforms(SerializedProperty level, string[] platforms)
        {
            var excluded = level.FindPropertyRelative("excludedTargetPlatforms");
            if (excluded == null || !excluded.isArray)
                return false;

            excluded.arraySize = platforms.Length;
            for (var i = 0; i < platforms.Length; i++)
                excluded.GetArrayElementAtIndex(i).stringValue = platforms[i];

            return true;
        }

        private static void ApplyPerPlatformDefaults(SerializedObject quality, List<string> report,
            List<string> warnings)
        {
            var map = quality.FindProperty("m_PerPlatformDefaultQuality");
            if (map == null)
            {
                warnings.Add("- Could not read the per-platform default quality map. " +
                             "Set the default level per platform by hand.");
                return;
            }

            // The map is serialized as a list of key/value pairs.
            var missing = new List<string>();
            foreach (var (platform, levelIndex) in PerPlatformDefaultQuality)
            {
                var found = false;
                for (var i = 0; i < map.arraySize; i++)
                {
                    var entry = map.GetArrayElementAtIndex(i);
                    var key = entry.FindPropertyRelative("first");
                    var value = entry.FindPropertyRelative("second");
                    if (key == null || value == null || key.stringValue != platform)
                        continue;

                    value.intValue = levelIndex;
                    found = true;
                    break;
                }

                if (!found)
                    missing.Add(platform);
            }

            if (missing.Count > 0)
            {
                warnings.Add($"- Could not set the default quality level for: {string.Join(", ", missing)}. " +
                             "Set them by hand in Project Settings > Quality.");
            }
            else
            {
                report.Add("Per-platform default quality levels set.");
            }
        }

        private static void ApplyDefaultRenderPipeline(List<string> report, List<string> warnings)
        {
            var rpAsset = FindAsset<RenderPipelineAsset>(DefaultRenderPipelineAsset);
            if (rpAsset == null)
            {
                warnings.Add($"- Could not find '{DefaultRenderPipelineAsset}'. " +
                             "Set Graphics > Default Render Pipeline by hand.");
                return;
            }

            GraphicsSettings.defaultRenderPipeline = rpAsset;
            report.Add($"Default Render Pipeline set to '{DefaultRenderPipelineAsset}'.");
        }

        /// <summary>
        /// The URP Global Settings asset holds the pipeline-wide defaults — the default volume
        /// profile among them — so leaving the template's asset in place changes how the demo looks
        /// even when every quality level points at the right URP asset.
        /// </summary>
        private static void ApplyUrpGlobalSettings(List<string> report, List<string> warnings)
        {
            // The concrete UniversalRenderPipelineGlobalSettings type is internal to URP,
            // so work through the public RenderPipelineGlobalSettings base.
            var settings = FindAsset<RenderPipelineGlobalSettings>(UrpGlobalSettingsAsset);
            if (settings == null)
            {
                warnings.Add($"- Could not find '{UrpGlobalSettingsAsset}'. Set it in " +
                             "Project Settings > Graphics > URP Global Settings by hand.");
                return;
            }

            var current = EditorGraphicsSettings.GetRenderPipelineGlobalSettingsAsset<UniversalRenderPipeline>();
            if (current == settings)
            {
                report.Add($"URP Global Settings already '{UrpGlobalSettingsAsset}'.");
                return;
            }

            EditorGraphicsSettings.SetRenderPipelineGlobalSettingsAsset<UniversalRenderPipeline>(settings);
            report.Add($"URP Global Settings set to '{UrpGlobalSettingsAsset}'.");
        }

        /// <summary>
        /// Atrio's renderer uses the Surface Cache GI feature, which reads raw mesh buffers.
        /// With the default target the feature refuses to run and the scene renders unlit:
        /// "Surface Cache GI requires access to raw mesh buffers."
        /// </summary>
        private static void ApplyMeshBufferTarget(List<string> report, List<string> warnings)
        {
            const int raw = 1;

            var graphics = LoadSettingsObject("ProjectSettings/GraphicsSettings.asset", warnings);
            if (graphics == null)
                return;

            var target = graphics.FindProperty("m_DefaultMeshBufferTarget");
            if (target == null)
            {
                warnings.Add("- Could not set Default Mesh Buffer Target. Set it to 'Raw' in " +
                             "Project Settings > Graphics by hand, or the global illumination will not run.");
                return;
            }

            if (target.intValue == raw)
            {
                report.Add("Default Mesh Buffer Target already 'Raw'.");
                return;
            }

            target.intValue = raw;
            graphics.ApplyModifiedProperties();
            report.Add("Default Mesh Buffer Target set to 'Raw' (needed by Surface Cache GI).");
        }

        /// <summary>
        /// Atrio's URP assets all enable the GPU Resident Drawer, and URP refuses to run it unless
        /// BatchRendererGroup Variants is "Keep All". Left at the default the drawer silently turns
        /// itself off, which shows up as heavy screen tearing rather than as an error.
        /// </summary>
        private static void ApplyBatchRendererGroupVariants(List<string> report, List<string> warnings)
        {
            // EditorGraphicsSettings exposes this read-only, so go through the serialized asset.
            var keepAll = (int)BatchRendererGroupStrippingMode.KeepAll;

            var graphics = LoadSettingsObject("ProjectSettings/GraphicsSettings.asset", warnings);
            if (graphics == null)
                return;

            var stripping = graphics.FindProperty("m_BrgStripping");
            if (stripping == null)
            {
                warnings.Add("- Could not set BatchRendererGroup Variants. Set it to 'Keep All' in " +
                             "Project Settings > Graphics by hand, or the GPU Resident Drawer stays off.");
                return;
            }

            if (stripping.intValue == keepAll)
            {
                report.Add("BatchRendererGroup Variants already 'Keep All'.");
                return;
            }

            stripping.intValue = keepAll;
            graphics.ApplyModifiedProperties();
            report.Add("BatchRendererGroup Variants set to 'Keep All' (needed by the GPU Resident Drawer).");
        }

        // ------------------------------------------------------------------- time

        private static void ApplyTimeSettings(List<string> report, List<string> warnings)
        {
            var time = LoadSettingsObject("ProjectSettings/TimeManager.asset", warnings);
            if (time == null)
                return;

            if (!TrySetTimestep(time.FindProperty("Fixed Timestep"), FixedTimestep))
            {
                warnings.Add($"- Could not set Fixed Timestep. Set it to {FixedTimestep:0.######} " +
                             "(1/30) in Project Settings > Time by hand.");
            }
            else
            {
                report.Add($"Fixed Timestep set to 1/30 ({FixedTimestep:0.######}).");
            }

            TrySetTimestep(time.FindProperty("Maximum Allowed Timestep"), MaximumAllowedTimestep);
            TrySetTimestep(time.FindProperty("Maximum Particle Timestep"), MaximumParticleTimestep);

            time.ApplyModifiedProperties();
        }

        /// <summary>
        /// Unity 6.7 stores timesteps as a rational (count / rate) instead of a float,
        /// so handle both shapes.
        /// </summary>
        private static bool TrySetTimestep(SerializedProperty property, float seconds)
        {
            if (property == null)
                return false;

            if (property.propertyType == SerializedPropertyType.Float)
            {
                property.floatValue = seconds;
                return true;
            }

            var count = property.FindPropertyRelative("m_Count");
            var rate = property.FindPropertyRelative("m_Rate");
            if (count == null || rate == null)
                return false;

            var numerator = rate.FindPropertyRelative("m_Numerator");
            var denominator = rate.FindPropertyRelative("m_Denominator");
            if (numerator == null || denominator == null)
                return false;

            // seconds = count / (numerator / denominator)
            count.intValue = 1;
            numerator.intValue = Mathf.RoundToInt(1f / seconds);
            denominator.intValue = 1;
            return true;
        }

        // ------------------------------------------------------------------ input

        private static void ApplyInputActions(List<string> report, List<string> warnings)
        {
            var guids = AssetDatabase.FindAssets($"{InputActionsAsset} t:Object")
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => p.EndsWith(".inputactions", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (guids.Length == 0)
            {
                warnings.Add($"- Could not find '{InputActionsAsset}.inputactions'. " +
                             "Set it as the project-wide actions asset by hand.");
                return;
            }

            var asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(guids[0]);

#if ENABLE_INPUT_SYSTEM
            if (asset is InputActionAsset actions)
            {
                InputSystem.actions = actions;
                report.Add($"Project-wide Input Actions set to '{InputActionsAsset}'.");
            }
            else
            {
                warnings.Add($"- '{guids[0]}' did not load as an InputActionAsset.");
            }
#else
            warnings.Add("- The Input System package is not active. Set Active Input Handling to " +
                         "'Input System Package (New)' in Player Settings, restart, and run this again.");
#endif

            var preloaded = PlayerSettings.GetPreloadedAssets().Where(a => a != null).ToList();
            if (!preloaded.Contains(asset))
            {
                preloaded.Add(asset);
                PlayerSettings.SetPreloadedAssets(preloaded.ToArray());
                report.Add($"'{InputActionsAsset}' added to Preloaded Assets.");
            }
        }

        private static void ApplyBuildScene(List<string> report, List<string> warnings)
        {
            var path = AssetDatabase.FindAssets($"{SceneAsset} t:Scene")
                .Select(AssetDatabase.GUIDToAssetPath)
                .FirstOrDefault(p => p.EndsWith($"/{SceneAsset}.unity", StringComparison.OrdinalIgnoreCase));

            if (path == null)
            {
                warnings.Add($"- Could not find '{SceneAsset}.unity'. Add it to Build Settings by hand.");
                return;
            }

            if (EditorBuildSettings.scenes.Any(s => s.path == path && s.enabled))
            {
                report.Add($"Scene '{path}' already in Build Settings.");
                return;
            }

            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(path, true) }
                .Concat(EditorBuildSettings.scenes.Where(s => s.path != path))
                .ToArray();
            report.Add($"Scene '{path}' added to Build Settings as the first entry.");
        }

        // ----------------------------------------------------------------- helpers

        /// <summary>
        /// Writes a numeric value onto a serialized property whatever its underlying type,
        /// so the same table can drive ints, floats, bools and enums.
        /// </summary>
        private static bool TrySetNumeric(SerializedProperty parent, string propertyName, float value)
        {
            var property = parent.FindPropertyRelative(propertyName);
            if (property == null)
                return false;

            switch (property.propertyType)
            {
                case SerializedPropertyType.Integer:
                case SerializedPropertyType.Enum:
                    property.intValue = Mathf.RoundToInt(value);
                    return true;
                case SerializedPropertyType.Float:
                    property.floatValue = value;
                    return true;
                case SerializedPropertyType.Boolean:
                    property.boolValue = value != 0f;
                    return true;
                default:
                    return false;
            }
        }

        private static SerializedObject LoadSettingsObject(string path, List<string> warnings)
        {
            var assets = AssetDatabase.LoadAllAssetsAtPath(path);
            if (assets == null || assets.Length == 0 || assets[0] == null)
            {
                warnings.Add($"- Could not open {path}.");
                return null;
            }

            return new SerializedObject(assets[0]);
        }

        private static T FindAsset<T>(string assetName) where T : UnityEngine.Object
        {
            return AssetDatabase.FindAssets($"{assetName} t:{typeof(T).Name}")
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => System.IO.Path.GetFileNameWithoutExtension(p) == assetName)
                .Select(AssetDatabase.LoadAssetAtPath<T>)
                .FirstOrDefault(a => a != null);
        }
    }
}
