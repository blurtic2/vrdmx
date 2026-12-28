using System.Linq;
using UnityEditor;
using UnityEngine;

namespace VRDanceManiax.EditorTools
{
    /// <summary>
    /// Sets the import options for the cabinet model and prints where its named points end up, to confirm
    /// axes and scale after the Blender -> FBX -> Unity trip.
    ///   Unity.exe -batchmode -projectPath ... -executeMethod VRDanceManiax.EditorTools.CabinetImportCheck.Run -quit
    /// Expected (meters): player 1 sensors on the left when facing the cabinet from the front (+Z side),
    /// upper sensors at y ~1.88, lower at y ~0.98, screen center at y ~1.27.
    /// </summary>
    public static class CabinetImportCheck
    {
        public const string ModelPath = "Assets/Art/Cabinet/cabinet.fbx";

        [MenuItem("VRDanceManiax/Check Cabinet Import")]
        public static void Run()
        {
            AssetDatabase.Refresh();
            var importer = AssetImporter.GetAtPath(ModelPath) as ModelImporter;
            if (importer == null)
            {
                Debug.LogError($"CABCHECK no model at {ModelPath}");
                return;
            }
            importer.importCameras = false;
            importer.importLights = false;
            importer.globalScale = 1f;
            importer.useFileScale = true;
            importer.bakeAxisConversion = true;
            importer.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            importer.SaveAndReimport();

            var root = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
            var all = root.GetComponentsInChildren<Transform>(true);
            foreach (var t in all.Where(t => t.name.StartsWith("Sensor_") || t.name == "ScreenCenter" || t.name.StartsWith("ButtonPos_P1"))
                                 .OrderBy(t => t.name))
            {
                Vector3 p = t.position;
                Debug.Log($"CABCHECK {t.name,-26} x={p.x,7:F3} y={p.y,6:F3} z={p.z,6:F3}");
            }
            var bounds = new Bounds(root.transform.position, Vector3.zero);
            foreach (var r in root.GetComponentsInChildren<Renderer>(true)) bounds.Encapsulate(r.bounds);
            Debug.Log($"CABCHECK bounds min={bounds.min:F3} max={bounds.max:F3}");
            Debug.Log("CABCHECK_OK");
        }
    }
}
