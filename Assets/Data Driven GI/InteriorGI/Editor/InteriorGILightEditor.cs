using UnityEditor;
using UnityEngine;

namespace FunGame.InteriorGI.Editor
{
    [CustomEditor(typeof(InteriorGILight))]
    [CanEditMultipleObjects]
    public class InteriorGILightEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();

            InteriorGILight light = (InteriorGILight)target;
            EditorGUILayout.Space(6);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                string cacheState = light.alwaysDynamic
                    ? "Always Dynamic (updates every frame)"
                    : (light.isShadowDirty ? "Pending Cache Update" : "Cached (0 shadow draw calls when static)");
                EditorGUILayout.LabelField("Cache Status", cacheState);

                if (GUILayout.Button("Rebuild Light Cache"))
                {
                    foreach (Object t in targets)
                    {
                        if (t is InteriorGILight l)
                        {
                            l.MarkDirty();
                            InteriorGIManager.MarkVolumesIntersectingDirty(l.WorldBounds);
                        }
                    }
                    SceneView.RepaintAll();
                }
            }
        }

        private void OnSceneGUI()
        {
            InteriorGILight light = (InteriorGILight)target;
            Transform tr = light.transform;
            Color col = light.color;
            col.a = 0.9f;
            Handles.color = col;

            if (light.lightType == InteriorLightType.Point)
            {
                EditorGUI.BeginChangeCheck();
                float newRange = Handles.RadiusHandle(Quaternion.identity, tr.position, light.range);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(light, "Change Interior GI Light Range");
                    light.range = Mathf.Max(0.1f, newRange);
                    light.MarkDirty();
                    InteriorGIManager.MarkVolumesIntersectingDirty(light.WorldBounds);
                }
                return;
            }

            Matrix4x4 oldMat = Handles.matrix;
            Handles.matrix = Matrix4x4.TRS(tr.position, tr.rotation, Vector3.one);

            float handleSize = HandleUtility.GetHandleSize(Vector3.zero) * 0.06f;

            // Range handle along +Z
            EditorGUI.BeginChangeCheck();
            Vector3 rangePos = Handles.Slider(new Vector3(0f, 0f, light.range), Vector3.forward, handleSize, Handles.DotHandleCap, 0.05f);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(light, "Change Interior GI Light Range");
                light.range = Mathf.Max(0.2f, rangePos.z);
                light.MarkDirty();
                InteriorGIManager.MarkVolumesIntersectingDirty(light.WorldBounds);
            }

            // Width handles along +X and -X
            EditorGUI.BeginChangeCheck();
            Vector3 widthPosR = Handles.Slider(new Vector3(light.width * 0.5f, 0f, 0f), Vector3.right, handleSize, Handles.DotHandleCap, 0.05f);
            Vector3 widthPosL = Handles.Slider(new Vector3(-light.width * 0.5f, 0f, 0f), Vector3.left, handleSize, Handles.DotHandleCap, 0.05f);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(light, "Change Interior GI Light Width");
                float newHalfW = Mathf.Abs(widthPosR.x - light.width * 0.5f) > Mathf.Abs(-widthPosL.x - light.width * 0.5f)
                    ? widthPosR.x
                    : -widthPosL.x;
                light.width = Mathf.Max(0.05f, newHalfW * 2f);
                light.MarkDirty();
                InteriorGIManager.MarkVolumesIntersectingDirty(light.WorldBounds);
            }

            if (light.lightType == InteriorLightType.AreaRect)
            {
                // Height handles along +Y and -Y
                EditorGUI.BeginChangeCheck();
                Vector3 heightPosT = Handles.Slider(new Vector3(0f, light.height * 0.5f, 0f), Vector3.up, handleSize, Handles.DotHandleCap, 0.05f);
                Vector3 heightPosB = Handles.Slider(new Vector3(0f, -light.height * 0.5f, 0f), Vector3.down, handleSize, Handles.DotHandleCap, 0.05f);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(light, "Change Interior GI Light Height");
                    float newHalfH = Mathf.Abs(heightPosT.y - light.height * 0.5f) > Mathf.Abs(-heightPosB.y - light.height * 0.5f)
                        ? heightPosT.y
                        : -heightPosB.y;
                    light.height = Mathf.Max(0.05f, newHalfH * 2f);
                    light.MarkDirty();
                    InteriorGIManager.MarkVolumesIntersectingDirty(light.WorldBounds);
                }
            }
            else if (light.lightType == InteriorLightType.Spot)
            {
                // Spot angle handle at range distance
                float coneR = light.range * Mathf.Tan(light.spotAngle * 0.5f * Mathf.Deg2Rad);
                EditorGUI.BeginChangeCheck();
                Vector3 conePos = Handles.Slider(new Vector3(coneR, 0f, light.range), Vector3.right, handleSize, Handles.DotHandleCap, 0.05f);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(light, "Change Interior GI Light Spot Angle");
                    float newAngle = Mathf.Atan2(Mathf.Max(0.05f, conePos.x), light.range) * Mathf.Rad2Deg * 2f;
                    light.spotAngle = Mathf.Clamp(newAngle, 10f, 175f);
                    light.MarkDirty();
                    InteriorGIManager.MarkVolumesIntersectingDirty(light.WorldBounds);
                }
            }

            Handles.matrix = oldMat;
        }
    }
}
