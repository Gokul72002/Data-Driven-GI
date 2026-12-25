using System;
using System.Collections.Generic;
using System.IO;
using FunGame.SurfaceBounceGI;
using FunGame.SurfaceBounceGI.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace FunGame.InteriorGI.Editor
{
    /// <summary>
    /// Master Control Editor window for the full InteriorGI + SurfaceBounceGI lighting system.
    /// Lists all URP Renderer Data assets, lets you assign missing Renderer Features in one click,
    /// edits every feature setting live, manages scene lights/volumes, and exports a .unitypackage.
    /// </summary>
    public class InteriorGIMasterWindow : EditorWindow
    {
        private Vector2 m_Scroll;
        private readonly List<UniversalRendererData> m_Renderers = new List<UniversalRendererData>(4);
        private int m_SelectedRendererIndex = 0;

        private bool m_FoldRenderers = true;
        private bool m_FoldInteriorSettings = true;
        private bool m_FoldBounceSettings = true;
        private bool m_FoldLights = true;
        private bool m_FoldRoomVolumes = true;
        private bool m_FoldBounceVolumes = true;

        private GUIStyle m_HeaderStyle;
        private GUIStyle m_BadgeOk;
        private GUIStyle m_BadgeWarn;
        private GUIStyle m_BadgeErr;

        private double m_LastRefreshTime;

        [MenuItem("Tools/DDGI/Master Control", false, 0)]
        [MenuItem("Window/Rendering/DDGI Master Control", false, 100)]
        public static void OpenWindow()
        {
            var win = GetWindow<InteriorGIMasterWindow>("DDGI Master Control");
            win.minSize = new Vector2(460f, 560f);
            win.RefreshRendererList();
            win.Show();
        }

        private void OnEnable()
        {
            RefreshRendererList();
            EditorApplication.hierarchyChanged += Repaint;
        }

        private void OnDisable()
        {
            EditorApplication.hierarchyChanged -= Repaint;
        }

        private void OnInspectorUpdate()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now - m_LastRefreshTime > 0.25)
            {
                m_LastRefreshTime = now;
                Repaint();
            }
        }

        private void EnsureStyles()
        {
            if (m_HeaderStyle != null)
                return;

            m_HeaderStyle = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize = 14,
                alignment = TextAnchor.MiddleLeft
            };

            m_BadgeOk = new GUIStyle(EditorStyles.miniLabel)
            {
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };
            m_BadgeOk.normal.textColor = new Color(0.25f, 0.85f, 0.40f);

            m_BadgeWarn = new GUIStyle(EditorStyles.miniLabel)
            {
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };
            m_BadgeWarn.normal.textColor = new Color(0.95f, 0.72f, 0.20f);

            m_BadgeErr = new GUIStyle(EditorStyles.miniLabel)
            {
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };
            m_BadgeErr.normal.textColor = new Color(0.95f, 0.35f, 0.30f);
        }

        private void RefreshRendererList()
        {
            m_Renderers.Clear();
            string[] guids = AssetDatabase.FindAssets("t:UniversalRendererData");
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (!path.StartsWith("Assets/", StringComparison.Ordinal))
                    continue;
                var rd = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(path);
                if (rd != null)
                    m_Renderers.Add(rd);
            }
            if (m_SelectedRendererIndex >= m_Renderers.Count)
                m_SelectedRendererIndex = 0;
        }

        private void OnGUI()
        {
            EnsureStyles();

            DrawTopBanner();

            m_Scroll = EditorGUILayout.BeginScrollView(m_Scroll);

            DrawPipelineSummary();
            EditorGUILayout.Space(4);

            DrawRenderersSection();
            EditorGUILayout.Space(4);

            DrawActiveFeatureSettings();
            EditorGUILayout.Space(4);

            DrawQuickActionsBar();
            EditorGUILayout.Space(4);

            DrawSceneLightsSection();
            EditorGUILayout.Space(4);

            DrawRoomVolumesSection();
            EditorGUILayout.Space(4);

            DrawBounceVolumesSection();

            EditorGUILayout.Space(12);
            EditorGUILayout.EndScrollView();
        }

        private void DrawTopBanner()
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("DDGI Master Control (Indirect + Bounce)", m_HeaderStyle);
            if (GUILayout.Button("Refresh", GUILayout.Width(68)))
                RefreshRendererList();
            EditorGUILayout.EndHorizontal();

            bool allReady = AreAllRenderersReady();
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(
                allReady ? "Status: All URP renderers are configured and ready." : "Status: One or more URP renderers need feature assignment or Deferred setup.",
                allReady ? m_BadgeOk : m_BadgeWarn);
            if (!allReady)
            {
                if (GUILayout.Button("Auto-Fix All", GUILayout.Width(100)))
                {
                    FixAllRenderers();
                }
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();
        }

        private void DrawPipelineSummary()
        {
            var rp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (rp == null)
            {
                EditorGUILayout.HelpBox("Active Render Pipeline is not a URP Asset! Assign a UniversalRenderPipelineAsset in Project Settings > Graphics.", MessageType.Error);
                return;
            }

            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUILayout.Label($"URP Asset: {rp.name}", EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            GUILayout.Label($"HDR: {(rp.supportsHDR ? "On" : "Off")}", rp.supportsHDR ? m_BadgeOk : m_BadgeWarn, GUILayout.Width(64));
            if (GUILayout.Button("Select", EditorStyles.toolbarButton, GUILayout.Width(52)))
                Selection.activeObject = rp;
            EditorGUILayout.EndHorizontal();
        }

        private bool AreAllRenderersReady()
        {
            if (m_Renderers.Count == 0)
                return false;

            for (int i = 0; i < m_Renderers.Count; i++)
            {
                var r = m_Renderers[i];
                if (r == null) continue;
                if (r.renderingMode != RenderingMode.Deferred || !r.accurateGbufferNormals)
                    return false;
                if (FindFeature<InteriorGIRendererFeature>(r) == null)
                    return false;
                if (FindFeature<SurfaceBounceRendererFeature>(r) == null)
                    return false;
            }
            return true;
        }

        private void FixAllRenderers()
        {
            for (int i = 0; i < m_Renderers.Count; i++)
            {
                var r = m_Renderers[i];
                if (r == null) continue;
                EnsureDeferredAndNormals(r);
                if (FindFeature<InteriorGIRendererFeature>(r) == null)
                    AddFeatureToRenderer<InteriorGIRendererFeature>(r);
                if (FindFeature<SurfaceBounceRendererFeature>(r) == null)
                    AddFeatureToRenderer<SurfaceBounceRendererFeature>(r);
            }
            AssetDatabase.SaveAssets();
            SceneView.RepaintAll();
        }

        private void DrawRenderersSection()
        {
            m_FoldRenderers = EditorGUILayout.BeginFoldoutHeaderGroup(m_FoldRenderers, $"URP Renderer Assignments ({m_Renderers.Count})");
            if (!m_FoldRenderers)
            {
                EditorGUILayout.EndFoldoutHeaderGroup();
                return;
            }

            if (m_Renderers.Count == 0)
            {
                EditorGUILayout.HelpBox("No UniversalRendererData assets found under Assets/.", MessageType.Warning);
                EditorGUILayout.EndFoldoutHeaderGroup();
                return;
            }

            for (int i = 0; i < m_Renderers.Count; i++)
            {
                var rd = m_Renderers[i];
                if (rd == null) continue;

                EditorGUILayout.BeginVertical(EditorStyles.helpBox);

                // Row 1: Renderer header + Select / Edit Settings
                EditorGUILayout.BeginHorizontal();
                bool isSelected = (i == m_SelectedRendererIndex);
                if (GUILayout.Toggle(isSelected, new GUIContent($"  {rd.name}"), EditorStyles.radioButton) && !isSelected)
                    m_SelectedRendererIndex = i;
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Ping", EditorStyles.miniButtonLeft, GUILayout.Width(42)))
                    EditorGUIUtility.PingObject(rd);
                if (GUILayout.Button("Select", EditorStyles.miniButtonRight, GUILayout.Width(52)))
                    Selection.activeObject = rd;
                EditorGUILayout.EndHorizontal();

                // Row 2: Deferred & Accurate Normals
                EditorGUILayout.BeginHorizontal();
                bool isDeferred = rd.renderingMode == RenderingMode.Deferred;
                bool accNorm = rd.accurateGbufferNormals;
                GUILayout.Label($"Deferred: {(isDeferred ? "OK" : "OFF")}", isDeferred ? m_BadgeOk : m_BadgeErr, GUILayout.Width(95));
                GUILayout.Label($"Accurate Normals: {(accNorm ? "OK" : "OFF")}", accNorm ? m_BadgeOk : m_BadgeWarn, GUILayout.Width(145));
                GUILayout.FlexibleSpace();
                if (!isDeferred || !accNorm)
                {
                    if (GUILayout.Button("Fix Mode", GUILayout.Width(76)))
                    {
                        EnsureDeferredAndNormals(rd);
                        AssetDatabase.SaveAssets();
                    }
                }
                EditorGUILayout.EndHorizontal();

                // Row 3: InteriorGI Renderer Feature
                DrawFeatureRow<InteriorGIRendererFeature>(rd, "DDGI Feature (Indirect + Bounce)");

                // Row 4: SurfaceBounceGI Renderer Feature
                DrawFeatureRow<SurfaceBounceRendererFeature>(rd, "Surface Bounce GI Feature");

                EditorGUILayout.EndVertical();
            }

            EditorGUILayout.EndFoldoutHeaderGroup();
        }

        private void DrawFeatureRow<T>(UniversalRendererData rd, string label) where T : ScriptableRendererFeature
        {
            T feat = FindFeature<T>(rd);
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(label, GUILayout.Width(165));

            if (feat == null)
            {
                EditorGUILayout.LabelField("MISSING", m_BadgeErr, GUILayout.Width(70));
                GUILayout.FlexibleSpace();
                Color prevBg = GUI.backgroundColor;
                GUI.backgroundColor = new Color(0.45f, 0.85f, 0.50f);
                if (GUILayout.Button("Assign / Add", GUILayout.Width(100)))
                {
                    AddFeatureToRenderer<T>(rd);
                    AssetDatabase.SaveAssets();
                    SceneView.RepaintAll();
                }
                GUI.backgroundColor = prevBg;
            }
            else
            {
                bool active = feat.isActive;
                EditorGUILayout.LabelField(active ? "ASSIGNED" : "DISABLED", active ? m_BadgeOk : m_BadgeWarn, GUILayout.Width(70));
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(active ? "Disable" : "Enable", GUILayout.Width(68)))
                {
                    Undo.RecordObject(feat, "Toggle Renderer Feature");
                    feat.SetActive(!active);
                    EditorUtility.SetDirty(feat);
                    rd.SetDirty();
                    EditorUtility.SetDirty(rd);
                    AssetDatabase.SaveAssets();
                    SceneView.RepaintAll();
                }
                if (GUILayout.Button("Select", GUILayout.Width(52)))
                    Selection.activeObject = feat;
            }

            EditorGUILayout.EndHorizontal();
        }

        private void DrawActiveFeatureSettings()
        {
            if (m_Renderers.Count == 0)
                return;

            var rd = m_Renderers[Mathf.Clamp(m_SelectedRendererIndex, 0, m_Renderers.Count - 1)];
            if (rd == null) return;

            var interiorFeat = FindFeature<InteriorGIRendererFeature>(rd);
            var bounceFeat = FindFeature<SurfaceBounceRendererFeature>(rd);

            // DDGI Settings (Indirect + Unified Bounce)
            m_FoldInteriorSettings = EditorGUILayout.BeginFoldoutHeaderGroup(m_FoldInteriorSettings, $"DDGI Settings ({rd.name})");
            if (m_FoldInteriorSettings)
            {
                if (interiorFeat == null)
                {
                    EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
                    EditorGUILayout.LabelField("InteriorGIRendererFeature is not assigned on this renderer.");
                    if (GUILayout.Button("Assign Now", GUILayout.Width(95)))
                    {
                        AddFeatureToRenderer<InteriorGIRendererFeature>(rd);
                        AssetDatabase.SaveAssets();
                    }
                    EditorGUILayout.EndHorizontal();
                }
                else
                {
                    var s = interiorFeat.Settings;
                    EditorGUI.BeginChangeCheck();
                    EditorGUILayout.BeginVertical(EditorStyles.helpBox);

                    EditorGUILayout.LabelField("Indirect & Color Bounce", EditorStyles.boldLabel);
                    s.indirectBounceIntensity = EditorGUILayout.Slider("Bounce Intensity", s.indirectBounceIntensity, 0f, 5f);
                    s.bounceColorSaturation = EditorGUILayout.Slider("Bounce Saturation", s.bounceColorSaturation, 0f, 2.5f);
                    s.indirectRoomFill = EditorGUILayout.Slider("Room Fill", s.indirectRoomFill, 0f, 2f);
                    s.giDirectionalContrast = EditorGUILayout.Slider("Directional Contrast (L1)", s.giDirectionalContrast, 0.5f, 2.5f);
                    s.specularBounceStrength = EditorGUILayout.Slider("Specular Bounce", s.specularBounceStrength, 0f, 2f);
                    s.skyAmbientKeep = EditorGUILayout.Slider("Sky Ambient Keep", s.skyAmbientKeep, 0f, 1f);

                    EditorGUILayout.Space(3);
                    EditorGUILayout.LabelField("Edge-Detected Smooth AO", EditorStyles.boldLabel);
                    s.aoIntensity = EditorGUILayout.Slider("AO Intensity", s.aoIntensity, 0f, 3f);
                    s.aoWorldRadius = EditorGUILayout.Slider("AO World Radius", s.aoWorldRadius, 0.1f, 2.5f);
                    s.aoFalloff = EditorGUILayout.Slider("AO Falloff", s.aoFalloff, 0.5f, 4f);
                    s.edgeCreaseBoost = EditorGUILayout.Slider("Edge Crease Boost", s.edgeCreaseBoost, 0f, 3f);
                    s.directAOStrength = EditorGUILayout.Slider("Direct AO Strength", s.directAOStrength, 0f, 1f);
                    s.indirectAOStrength = EditorGUILayout.Slider("Indirect AO Strength", s.indirectAOStrength, 0f, 1.5f);
                    s.downsampleAO = EditorGUILayout.Toggle("Half-Res AO (Mobile Faster)", s.downsampleAO);
                    s.blurDepthSensitivity = EditorGUILayout.Slider("Blur Depth Sensitivity", s.blurDepthSensitivity, 1f, 20f);
                    s.blurNormalPower = EditorGUILayout.Slider("Blur Normal Power", s.blurNormalPower, 1f, 32f);

                    EditorGUILayout.Space(3);
                    EditorGUILayout.LabelField("Cached Shadows & Budget", EditorStyles.boldLabel);
                    s.shadowAtlasResolution = (ShadowAtlasResolution)EditorGUILayout.EnumPopup("Shadow Atlas Resolution", s.shadowAtlasResolution);
                    s.shadowEdgeMode = (ShadowEdgeOverride)EditorGUILayout.EnumPopup("Shadow Edge Mode", s.shadowEdgeMode);
                    s.maxDirtyLightUpdatesPerFrame = EditorGUILayout.IntSlider("Dirty Lights / Frame (0=All)", s.maxDirtyLightUpdatesPerFrame, 0, 8);

                    EditorGUILayout.Space(3);
                    EditorGUILayout.LabelField("Unified Bounce Light (Single-Pass)", EditorStyles.boldLabel);
                    s.enableUnifiedSurfaceBounce = EditorGUILayout.Toggle("Enable Unified Bounce", s.enableUnifiedSurfaceBounce);
                    s.surfaceBounceMultiplier = EditorGUILayout.Slider("Bounce Volume Multiplier", s.surfaceBounceMultiplier, 0f, 4f);
                    s.enableNearCameraDetail = EditorGUILayout.Toggle("Near-Camera Detail Bounce", s.enableNearCameraDetail);
                    if (s.enableNearCameraDetail)
                    {
                        s.nearDetailDistance = EditorGUILayout.Slider("Near Detail Distance", s.nearDetailDistance, 1f, 30f);
                        s.nearDetailFadeWidth = EditorGUILayout.Slider("Near Detail Fade Width", s.nearDetailFadeWidth, 0.5f, 10f);
                        s.nearDetailIntensity = EditorGUILayout.Slider("Near Detail Intensity", s.nearDetailIntensity, 0f, 3f);
                        s.nearDetailWorldRadius = EditorGUILayout.Slider("Near Detail World Radius", s.nearDetailWorldRadius, 0.2f, 2.5f);
                        s.nearDetailSaturation = EditorGUILayout.Slider("Near Detail Saturation", s.nearDetailSaturation, 0f, 2.5f);
                    }

                    EditorGUILayout.EndVertical();
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(interiorFeat, "Edit DDGI Settings");
                        EditorUtility.SetDirty(interiorFeat);
                        EditorUtility.SetDirty(rd);
                        InteriorGIManager.MarkAllDirty();
                        SurfaceBounceVolume.MarkAllVolumesDirty();
                        SceneView.RepaintAll();
                    }
                }
            }
            EditorGUILayout.EndFoldoutHeaderGroup();

            EditorGUILayout.Space(4);

            // Surface Bounce GI Settings
            m_FoldBounceSettings = EditorGUILayout.BeginFoldoutHeaderGroup(m_FoldBounceSettings, $"Surface Bounce GI Settings ({rd.name})");
            if (m_FoldBounceSettings)
            {
                if (bounceFeat == null)
                {
                    EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
                    EditorGUILayout.LabelField("SurfaceBounceRendererFeature is not assigned on this renderer.");
                    if (GUILayout.Button("Assign Now", GUILayout.Width(95)))
                    {
                        AddFeatureToRenderer<SurfaceBounceRendererFeature>(rd);
                        AssetDatabase.SaveAssets();
                    }
                    EditorGUILayout.EndHorizontal();
                }
                else
                {
                    var bs = bounceFeat.Settings;
                    EditorGUI.BeginChangeCheck();
                    EditorGUILayout.BeginVertical(EditorStyles.helpBox);

                    bs.globalBounceMultiplier = EditorGUILayout.Slider("Global Bounce Multiplier", bs.globalBounceMultiplier, 0f, 4f);
                    EditorGUILayout.Space(3);
                    EditorGUILayout.LabelField("Near-Camera High-Detail Bounce", EditorStyles.boldLabel);
                    bs.enableNearCameraDetail = EditorGUILayout.Toggle("Enable Near-Camera Detail", bs.enableNearCameraDetail);
                    using (new EditorGUI.DisabledScope(!bs.enableNearCameraDetail))
                    {
                        bs.nearDetailDistance = EditorGUILayout.Slider("Detail Distance (m)", bs.nearDetailDistance, 1f, 30f);
                        bs.nearDetailFadeWidth = EditorGUILayout.Slider("Fade Width (m)", bs.nearDetailFadeWidth, 0.5f, 10f);
                        bs.nearDetailIntensity = EditorGUILayout.Slider("Detail Intensity", bs.nearDetailIntensity, 0f, 3f);
                        bs.nearDetailWorldRadius = EditorGUILayout.Slider("World Radius (m)", bs.nearDetailWorldRadius, 0.2f, 2.5f);
                        bs.nearDetailSaturation = EditorGUILayout.Slider("Detail Saturation", bs.nearDetailSaturation, 0f, 2.5f);
                    }

                    EditorGUILayout.EndVertical();
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(bounceFeat, "Edit Surface Bounce GI Settings");
                        EditorUtility.SetDirty(bounceFeat);
                        EditorUtility.SetDirty(rd);
                        SceneView.RepaintAll();
                    }
                }
            }
            EditorGUILayout.EndFoldoutHeaderGroup();
        }

        private void DrawQuickActionsBar()
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("Quick Create & Actions", EditorStyles.boldLabel);

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("+ Area Light")) InteriorGIMenuItems.CreateAreaLight(new MenuCommand(null));
            if (GUILayout.Button("+ Spot Light")) InteriorGIMenuItems.CreateSpotLight(new MenuCommand(null));
            if (GUILayout.Button("+ Point Light")) InteriorGIMenuItems.CreatePointLight(new MenuCommand(null));
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("+ Room Volume")) InteriorGIMenuItems.CreateRoomVolume(new MenuCommand(null));
            if (GUILayout.Button("+ Bounce Volume")) SurfaceBounceMenuItems.CreateBounceVolume(new MenuCommand(null));
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(2);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Rebuild All GI & Bounce"))
            {
                InteriorGIMenuItems.RebuildAllCachedGI();
                SurfaceBounceVolume.MarkAllVolumesDirty();
                SceneView.RepaintAll();
            }
            if (GUILayout.Button("Bake All Bounce Volumes"))
            {
                SurfaceBounceMenuItems.BakeAllVolumes();
            }
            if (GUILayout.Button("Export Package"))
            {
                ExportSystemPackageWithDialog();
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();
        }

        private void DrawSceneLightsSection()
        {
            var lights = FindObjectsByType<InteriorGILight>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            m_FoldLights = EditorGUILayout.BeginFoldoutHeaderGroup(m_FoldLights, $"DDGI Lights ({lights.Length})");
            if (!m_FoldLights)
            {
                EditorGUILayout.EndFoldoutHeaderGroup();
                return;
            }

            if (lights.Length == 0)
            {
                EditorGUILayout.LabelField("No InteriorGILight objects in scene.", EditorStyles.miniLabel);
            }
            else
            {
                for (int i = 0; i < lights.Length; i++)
                {
                    var l = lights[i];
                    if (l == null) continue;
                    EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);

                    bool enabled = l.gameObject.activeSelf && l.enabled;
                    bool newEnabled = EditorGUILayout.Toggle(enabled, GUILayout.Width(18));
                    if (newEnabled != enabled)
                    {
                        Undo.RecordObject(l, "Toggle GI Light");
                        l.enabled = newEnabled;
                        if (newEnabled && !l.gameObject.activeSelf) l.gameObject.SetActive(true);
                        SurfaceBounceVolume.MarkAllVolumesDirty();
                    }

                    if (GUILayout.Button($"{l.name}", EditorStyles.label, GUILayout.Width(145)))
                        Selection.activeGameObject = l.gameObject;

                    GUILayout.Label(l.lightType.ToString(), EditorStyles.miniLabel, GUILayout.Width(58));

                    EditorGUI.BeginChangeCheck();
                    l.color = EditorGUILayout.ColorField(GUIContent.none, l.color, false, false, false, GUILayout.Width(36));
                    l.intensity = EditorGUILayout.FloatField(l.intensity, GUILayout.Width(42));
                    GUILayout.Label("B:", EditorStyles.miniLabel, GUILayout.Width(14));
                    l.bounceIntensity = EditorGUILayout.FloatField(l.bounceIntensity, GUILayout.Width(38));
                    if (EditorGUI.EndChangeCheck())
                    {
                        l.MarkDirty();
                        InteriorGIManager.MarkVolumesIntersectingDirty(l.WorldBounds);
                        EditorUtility.SetDirty(l);
                        SceneView.RepaintAll();
                    }

                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("Sel", EditorStyles.miniButton, GUILayout.Width(34)))
                        Selection.activeGameObject = l.gameObject;
                    EditorGUILayout.EndHorizontal();
                }
            }

            EditorGUILayout.EndFoldoutHeaderGroup();
        }

        private void DrawRoomVolumesSection()
        {
            var vols = FindObjectsByType<InteriorGIRoomVolume>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            m_FoldRoomVolumes = EditorGUILayout.BeginFoldoutHeaderGroup(m_FoldRoomVolumes, $"Indirect Light Volumes ({vols.Length})");
            if (!m_FoldRoomVolumes)
            {
                EditorGUILayout.EndFoldoutHeaderGroup();
                return;
            }

            if (vols.Length == 0)
            {
                EditorGUILayout.LabelField("No InteriorGIRoomVolume objects in scene.", EditorStyles.miniLabel);
            }
            else
            {
                for (int i = 0; i < vols.Length; i++)
                {
                    var v = vols[i];
                    if (v == null) continue;
                    EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);

                    if (GUILayout.Button(v.name, EditorStyles.label, GUILayout.Width(155)))
                        Selection.activeGameObject = v.gameObject;

                    GUILayout.Label($"{v.GridResolution.x}x{v.GridResolution.y}x{v.GridResolution.z}", EditorStyles.miniLabel, GUILayout.Width(64));

                    EditorGUI.BeginChangeCheck();
                    v.indirectBoost = EditorGUILayout.FloatField(v.indirectBoost, GUILayout.Width(40));
                    v.showProbeGizmos = GUILayout.Toggle(v.showProbeGizmos, "Gizmos", GUILayout.Width(62));
                    if (EditorGUI.EndChangeCheck())
                    {
                        EditorUtility.SetDirty(v);
                        SceneView.RepaintAll();
                    }

                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("Rebuild", EditorStyles.miniButtonLeft, GUILayout.Width(58)))
                    {
                        v.MarkDirty();
                        SceneView.RepaintAll();
                    }
                    if (GUILayout.Button("Sel", EditorStyles.miniButtonRight, GUILayout.Width(34)))
                        Selection.activeGameObject = v.gameObject;

                    EditorGUILayout.EndHorizontal();
                }
            }

            EditorGUILayout.EndFoldoutHeaderGroup();
        }

        private void DrawBounceVolumesSection()
        {
            var vols = FindObjectsByType<SurfaceBounceVolume>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            m_FoldBounceVolumes = EditorGUILayout.BeginFoldoutHeaderGroup(m_FoldBounceVolumes, $"Surface Bounce Volumes ({vols.Length})");
            if (!m_FoldBounceVolumes)
            {
                EditorGUILayout.EndFoldoutHeaderGroup();
                return;
            }

            if (vols.Length == 0)
            {
                EditorGUILayout.LabelField("No SurfaceBounceVolume objects in scene.", EditorStyles.miniLabel);
            }
            else
            {
                for (int i = 0; i < vols.Length; i++)
                {
                    var v = vols[i];
                    if (v == null) continue;
                    EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);

                    if (GUILayout.Button(v.name, EditorStyles.label, GUILayout.Width(135)))
                        Selection.activeGameObject = v.gameObject;

                    string status = v.IsUpdating
                        ? $"Updating ({v.RemainingDirtyProbes})"
                        : (v.HasBakedData ? "Ready" : "Empty");
                    GUIStyle badge = v.IsUpdating ? m_BadgeWarn : (v.HasBakedData ? m_BadgeOk : m_BadgeErr);
                    GUILayout.Label(status, badge, GUILayout.Width(82));

                    EditorGUI.BeginChangeCheck();
                    v.realtimeUpdate = GUILayout.Toggle(v.realtimeUpdate, "RT", GUILayout.Width(38));
                    v.showProbeGizmos = GUILayout.Toggle(v.showProbeGizmos, "Giz", GUILayout.Width(42));
                    if (EditorGUI.EndChangeCheck())
                    {
                        EditorUtility.SetDirty(v);
                        SceneView.RepaintAll();
                    }

                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("Bake", EditorStyles.miniButtonLeft, GUILayout.Width(44)))
                    {
                        v.BakeVolume();
                        SceneView.RepaintAll();
                    }
                    if (GUILayout.Button("Clr", EditorStyles.miniButtonMid, GUILayout.Width(30)))
                        v.ClearCache();
                    if (GUILayout.Button("Sel", EditorStyles.miniButtonRight, GUILayout.Width(32)))
                        Selection.activeGameObject = v.gameObject;

                    EditorGUILayout.EndHorizontal();
                }
            }

            EditorGUILayout.EndFoldoutHeaderGroup();
        }

        private static T FindFeature<T>(UniversalRendererData rendererData) where T : ScriptableRendererFeature
        {
            var features = rendererData.rendererFeatures;
            for (int i = 0; i < features.Count; i++)
            {
                if (features[i] is T match)
                    return match;
            }
            return null;
        }

        private static void EnsureDeferredAndNormals(UniversalRendererData rendererData)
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
            if (changed)
            {
                rendererData.SetDirty();
                EditorUtility.SetDirty(rendererData);
            }
        }

        private static void AddFeatureToRenderer<T>(UniversalRendererData rendererData) where T : ScriptableRendererFeature
        {
            if (FindFeature<T>(rendererData) != null)
                return;

            SerializedObject so = new SerializedObject(rendererData);
            so.Update();
            SerializedProperty featuresProp = so.FindProperty("m_RendererFeatures");
            SerializedProperty mapProp = so.FindProperty("m_RendererFeatureMap");

            T feature = ScriptableObject.CreateInstance<T>();
            feature.name = typeof(T).Name;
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
        }

        [MenuItem("Tools/DDGI/Export System Package...", false, 200)]
        public static void ExportSystemPackageWithDialog()
        {
            string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            string defaultPath = Path.Combine(downloads, "DDGI_Package.unitypackage");
            string savePath = EditorUtility.SaveFilePanel("Export DDGI Package", downloads, "DDGI_Package", "unitypackage");
            if (string.IsNullOrEmpty(savePath))
                return;

            AssetDatabase.ExportPackage(
                new[] { "Assets/Data Driven GI" },
                savePath,
                ExportPackageOptions.Recurse);

            Debug.Log($"[DDGI] Exported package to: {savePath}");
            EditorUtility.RevealInFinder(savePath);
        }
    }
}
