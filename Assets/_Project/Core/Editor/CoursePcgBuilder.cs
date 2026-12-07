using System.IO;
using UnityEditor;
using UnityEngine;

namespace PoOlympic.Editor
{
    /// <summary>
    /// Item #18 (PCG Editor Builder):
    /// Generates synchronized Unity visual meshes (zero PhysX Colliders!) and matching MuJoCo MJCF obstacle/heightfield
    /// XML from any <see cref="CoursePcgAsset"/> rule asset.
    /// </summary>
    public static class CoursePcgBuilder
    {
        const string PreviewRootName = "PCG_CoursePreview";

        [MenuItem("PoOlympic/PCG/Preview Selected Course Rule in Scene")]
        public static void PreviewSelected()
        {
            var asset = Selection.activeObject as CoursePcgAsset;
            if (asset == null)
            {
                Debug.LogWarning("[CoursePcgBuilder] Select a CoursePcgAsset in the Project window first.");
                return;
            }
            BuildPreviewInActiveScene(asset);
        }

        [MenuItem("PoOlympic/PCG/Export Selected Course MJCF Snippet")]
        public static void ExportSelectedMjcf()
        {
            var asset = Selection.activeObject as CoursePcgAsset;
            if (asset == null)
            {
                Debug.LogWarning("[CoursePcgBuilder] Select a CoursePcgAsset first.");
                return;
            }
            string outDir = Path.Combine(Application.dataPath, "..", "Training", "assets", "pcg");
            Directory.CreateDirectory(outDir);
            string outFile = Path.Combine(outDir, $"{asset.name}.xml");
            File.WriteAllText(outFile, asset.EmitMjcfObstaclesXml());
            Debug.Log($"[CoursePcgBuilder] Exported MJCF snippet to {outFile}");
        }

        /// <summary>Instantiates render-only Unity visual geometry matching the CoursePcgAsset (100% PhysX-free).</summary>
        public static GameObject BuildPreviewInActiveScene(CoursePcgAsset asset)
        {
            var old = GameObject.Find(PreviewRootName);
            if (old != null) Object.DestroyImmediate(old);
            var root = new GameObject(PreviewRootName);
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Sprites/Default");
            var mat = shader != null ? new Material(shader) { color = new Color(0.68f, 0.44f, 0.32f, 1f) } : null;

            if (asset.courseKind == ProceduralCourseKernel.CourseKind.RubbleField)
            {
                var hdata = ProceduralCourseKernel.GenerateRubbleHeightfield(
                    asset.hfieldRows, asset.hfieldCols, asset.seed, asset.roughness);
                var mesh = ProceduralCourseKernel.BuildHeightfieldMesh(
                    hdata, asset.hfieldRows, asset.hfieldCols,
                    asset.lengthMeters * 0.5f, asset.widthMeters * 0.5f, asset.maxElevationMeters,
                    new Vector3(asset.lengthMeters * 0.5f, 0f, 0f));
                var mf = root.AddComponent<MeshFilter>();
                var mr = root.AddComponent<MeshRenderer>();
                mf.sharedMesh = mesh;
                if (mat != null) mr.sharedMaterial = mat;
            }
            else
            {
                var obstacles = ProceduralCourseKernel.GenerateObstacles(
                    asset.courseKind, asset.obstacleCount, asset.obstacleStartX,
                    asset.obstacleSpacing, asset.widthMeters, asset.obstacleHeight);
                var cubeMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");

                foreach (var o in obstacles)
                {
                    var child = new GameObject(o.Name);
                    child.transform.SetParent(root.transform, false);
                    // MuJoCo (x, y, z) -> Unity (x, z, y)
                    child.transform.localPosition = new Vector3(o.Center.x, o.Center.z, o.Center.y);
                    child.transform.localScale = new Vector3(o.HalfSize.x * 2f, o.HalfSize.z * 2f, o.HalfSize.y * 2f);
                    child.AddComponent<MeshFilter>().sharedMesh = cubeMesh;
                    var mr = child.AddComponent<MeshRenderer>();
                    if (mat != null) mr.sharedMaterial = mat;
                }
            }
            return root;
        }
    }
}
