using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace FunGame.InteriorGI.Editor
{
    [CustomEditor(typeof(InteriorGIRoomVolume))]
    public class InteriorGIRoomVolumeEditor : UnityEditor.Editor
    {
        private readonly BoxBoundsHandle m_BoundsHandle = new BoxBoundsHandle();

        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();

            InteriorGIRoomVolume vol = (InteriorGIRoomVolume)target;
            EditorGUILayout.Space(6);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                Vector3Int res = vol.GridResolution;
                if (res == Vector3Int.zero)
                {
                    float step = Mathf.Max(0.25f, vol.voxelSpacing);
                    res = new Vector3Int(
                        Mathf.Clamp(Mathf.CeilToInt(vol.size.x / step), 4, vol.maxResolutionPerAxis),
                        Mathf.Clamp(Mathf.CeilToInt(vol.size.y / step), 4, vol.maxResolutionPerAxis),
                        Mathf.Clamp(Mathf.CeilToInt(vol.size.z / step), 4, vol.maxResolutionPerAxis)
                    );
                }

                int totalProbes = res.x * res.y * res.z;
                float kb = totalProbes * 8f * 4f / 1024f; // 4 x RGBA16F 3D textures
                EditorGUILayout.LabelField("Probe Grid", $"{res.x} x {res.y} x {res.z} ({totalProbes} probes, ~{kb:F0} KB)");
                EditorGUILayout.LabelField("Cache Status", vol.isDirty ? "Pending Bounce Update" : "Cached (0 ms/frame)");

                if (GUILayout.Button("Rebuild Room Bounce Cache"))
                {
                    vol.MarkDirty();
                    SceneView.RepaintAll();
                }
            }
        }

        private void OnSceneGUI()
        {
            InteriorGIRoomVolume vol = (InteriorGIRoomVolume)target;
            Matrix4x4 oldMat = Handles.matrix;
            Handles.matrix = Matrix4x4.TRS(vol.transform.position, vol.transform.rotation, Vector3.one);

            m_BoundsHandle.center = Vector3.zero;
            m_BoundsHandle.size = vol.size;
            m_BoundsHandle.SetColor(new Color(0.25f, 0.9f, 1.0f, 0.9f));

            EditorGUI.BeginChangeCheck();
            m_BoundsHandle.DrawHandle();
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(vol, "Resize Interior GI Room Volume");
                Undo.RecordObject(vol.transform, "Move Interior GI Room Volume");
                Vector3 worldCenterOffset = vol.transform.rotation * m_BoundsHandle.center;
                vol.transform.position += worldCenterOffset;
                vol.size = Vector3.Max(m_BoundsHandle.size, Vector3.one * 0.5f);
                vol.MarkDirty();
            }

            Handles.matrix = oldMat;
        }
    }
}
