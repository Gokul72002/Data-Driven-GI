using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace FunGame.SurfaceBounceGI.Editor
{
    [CustomEditor(typeof(SurfaceBounceVolume))]
    public class SurfaceBounceVolumeEditor : UnityEditor.Editor
    {
        private readonly BoxBoundsHandle m_BoundsHandle = new BoxBoundsHandle();

        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();

            SurfaceBounceVolume vol = (SurfaceBounceVolume)target;
            EditorGUILayout.Space(8);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                Vector3Int res = vol.HasBakedData && vol.GridResolution.x > 0
                    ? vol.GridResolution
                    : vol.ComputeGridResolution();
                int totalProbes = res.x * res.y * res.z;
                float kb = totalProbes * 8f * 4f / 1024f; // 4 x RGBA16F 3D textures

                EditorGUILayout.LabelField("Bounce Probe Grid", $"{res.x} × {res.y} × {res.z} ({totalProbes} probes, ~{kb:F0} KB)");
                string status = vol.IsUpdating
                    ? "Updating probes (time-sliced)..."
                    : (vol.HasBakedData
                        ? $"Cached & Idle (0 ms/frame — auto-updates on move)"
                        : "Waiting for initial capture...");
                EditorGUILayout.LabelField("Status", status);

                EditorGUILayout.Space(4);
                using (new EditorGUILayout.HorizontalScope())
                {
                    Color prevBg = GUI.backgroundColor;
                    GUI.backgroundColor = new Color(1.0f, 0.72f, 0.35f);
                    if (GUILayout.Button("Bake Bounce Volume", GUILayout.Height(28)))
                    {
                        vol.BakeVolume();
                        SceneView.RepaintAll();
                    }
                    GUI.backgroundColor = prevBg;

                    if (GUILayout.Button("Clear", GUILayout.Width(64), GUILayout.Height(28)))
                    {
                        vol.ClearCache();
                    }
                }
            }
        }

        private void OnSceneGUI()
        {
            SurfaceBounceVolume vol = (SurfaceBounceVolume)target;
            Matrix4x4 oldMat = Handles.matrix;
            Handles.matrix = Matrix4x4.TRS(vol.transform.position, vol.transform.rotation, Vector3.one);

            m_BoundsHandle.center = Vector3.zero;
            m_BoundsHandle.size = vol.size;
            m_BoundsHandle.SetColor(new Color(1.0f, 0.55f, 0.15f, 0.95f));

            EditorGUI.BeginChangeCheck();
            m_BoundsHandle.DrawHandle();
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(vol, "Resize Surface Bounce Volume");
                Undo.RecordObject(vol.transform, "Move Surface Bounce Volume");
                Vector3 worldOffset = vol.transform.rotation * m_BoundsHandle.center;
                vol.transform.position += worldOffset;
                vol.size = Vector3.Max(m_BoundsHandle.size, Vector3.one * 0.5f);
            }

            Handles.matrix = oldMat;
        }
    }
}
