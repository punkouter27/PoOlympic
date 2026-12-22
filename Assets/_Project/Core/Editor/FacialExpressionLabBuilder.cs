using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;

namespace PoOlympic.Editor
{
    /// <summary>
    /// Builds the standalone, zero-PhysX Facial Expression Lab scene (Assets/_Project/Scenes/FacialExpressionLab.unity)
    /// and renders URP studio close-ups + 5-athlete lineups across all 6 moods into docs/face_captures/.
    /// Intentionally NOT added to EditorBuildSettings so player builds and SceneIntegrityTests remain untouched.
    /// </summary>
    public static class FacialExpressionLabBuilder
    {
        public const string ScenePath = "Assets/_Project/Scenes/FacialExpressionLab.unity";
        public const string OutputDir = "docs/face_captures";
        const float TargetHeadY = 1.58f;
        static readonly Color StudioBg = new(0.09f, 0.11f, 0.16f, 1f);

        static readonly (string id, string glb, float x, float camDist, float centerOffsetY)[] Lineup =
        {
            ("MATT",    "Assets/_Project/Agents/Characters/Matt.glb",    -1.90f, 0.74f, 0.07f),
            ("ZOMBIE",  "Assets/_Project/Agents/Characters/Zombie.glb",  -0.95f, 0.68f, 0.06f),
            ("GRANDMA", "Assets/_Project/Agents/Characters/Grandma.glb",  0.00f, 0.80f, 0.08f),
            ("KIM",     "Assets/_Project/Agents/Characters/Kim.glb",      0.95f, 0.72f, 0.06f),
            ("TONG",    "Assets/_Project/Agents/Characters/Tong.glb",     1.90f, 1.15f, 0.06f),
        };

        static readonly FaceMood[] AllMoods =
        {
            FaceMood.Neutral, FaceMood.Happy, FaceMood.Sad, FaceMood.Angry, FaceMood.Hurt, FaceMood.Celebrate
        };

        [MenuItem("PoOlympic/Tools/Build Facial Expression Lab Scene")]
        public static string BuildScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Clean studio ambient & fog off
            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.45f, 0.50f, 0.62f);
            RenderSettings.ambientEquatorColor = new Color(0.30f, 0.32f, 0.38f);
            RenderSettings.ambientGroundColor = new Color(0.18f, 0.18f, 0.22f);
            RenderSettings.fog = false;

            // 3-point portrait studio lighting shining ONTO +Z-facing faces (rays travel toward -Z)
            var lightRoot = new GameObject("StudioLights");
            AddDirLight(lightRoot.transform, "KeyLight",
                Quaternion.LookRotation(new Vector3(0.35f, -0.45f, -0.82f)),
                new Color(1.00f, 0.96f, 0.90f), 2.3f, LightShadows.Soft);
            AddDirLight(lightRoot.transform, "FillLight",
                Quaternion.LookRotation(new Vector3(-0.60f, -0.25f, -0.76f)),
                new Color(0.76f, 0.86f, 1.00f), 1.05f, LightShadows.None);
            AddDirLight(lightRoot.transform, "RimLight",
                Quaternion.LookRotation(new Vector3(0.00f, -0.35f, 0.94f)),
                new Color(1.00f, 0.92f, 0.80f), 1.15f, LightShadows.None);

            // Post-processing volume
            var volGo = new GameObject("StudioVolume");
            var vol = volGo.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.sharedProfile = AssetDatabase.LoadAssetAtPath<VolumeProfile>("Assets/_Project/Data/Settings/StadiumLook_Volume.asset");

            // Visual-only studio floor (zero PhysX colliders)
            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "StudioFloor";
            floor.transform.position = Vector3.zero;
            floor.transform.localScale = new Vector3(1.5f, 1f, 1.5f);
            StripColliders(floor);
            var urpLit = Shader.Find("Universal Render Pipeline/Lit");
            if (urpLit != null)
            {
                var floorMat = new Material(urpLit) { name = "StudioFloorMat" };
                floorMat.SetColor("_BaseColor", new Color(0.11f, 0.13f, 0.18f, 1f));
                floorMat.SetFloat("_Smoothness", 0.35f);
                floor.GetComponent<MeshRenderer>().sharedMaterial = floorMat;
            }

            // Spawn all 5 athletes eye-level facing +Z
            var athleteRoot = new GameObject("Athletes");
            var ids = new List<string>();
            var faces = new List<FaceExpressionController>();
            var heads = new List<Transform>();

            for (int i = 0; i < Lineup.Length; i++)
            {
                var (id, glb, x, _, _) = Lineup[i];
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(glb);
                if (prefab == null) throw new FileNotFoundException($"Missing athlete GLB: {glb}", glb);
                var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                go.name = $"Athlete_{id}";
                go.transform.SetParent(athleteRoot.transform, false);
                go.transform.SetPositionAndRotation(new Vector3(x, 0f, 0f), Quaternion.identity);
                StripColliders(go);
                RelaxArms(go.transform);

                var head = FaceExpressionController.FindHead(go.transform);
                float liftY = head != null ? TargetHeadY - head.position.y : 0f;
                if (Mathf.Abs(liftY) > 0.005f)
                {
                    go.transform.position += Vector3.up * liftY;
                    if (liftY > 0.02f)
                    {
                        var ped = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                        ped.name = $"Pedestal_{id}";
                        ped.transform.SetParent(athleteRoot.transform, false);
                        ped.transform.position = new Vector3(x, liftY * 0.5f, 0f);
                        ped.transform.localScale = new Vector3(0.55f, liftY * 0.5f, 0.55f);
                        StripColliders(ped);
                        if (urpLit != null)
                        {
                            var pm = new Material(urpLit) { name = $"PedestalMat_{id}" };
                            pm.SetColor("_BaseColor", new Color(0.16f, 0.19f, 0.27f, 1f));
                            pm.SetFloat("_Smoothness", 0.5f);
                            ped.GetComponent<MeshRenderer>().sharedMaterial = pm;
                        }
                    }
                }

                var face = go.GetComponent<FaceExpressionController>() ?? go.AddComponent<FaceExpressionController>();
                face.athleteId = id;
                face.BindBlendShapes();
                face.ApplyExpressionNow(FaceMood.Neutral, 0f);

                ids.Add(id);
                faces.Add(face);
                heads.Add(head != null ? head : go.transform);
            }

            // Studio portrait camera
            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = StudioBg;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 100f;
            cam.fieldOfView = 25f;
            cam.allowHDR = true;
            cam.transform.position = new Vector3(0f, TargetHeadY + 0.06f, 4.75f);
            cam.transform.LookAt(new Vector3(0f, TargetHeadY + 0.03f, 0f));
            var camData = cam.GetUniversalAdditionalCameraData();
            camData.renderPostProcessing = true;
            camData.antialiasing = AntialiasingMode.TemporalAntiAliasing;
            camData.antialiasingQuality = AntialiasingQuality.High;
            camData.taaSettings.contrastAdaptiveSharpening = 0.25f;

            // Runtime UI Toolkit Lab controller
            var ctrlGo = new GameObject("LabController");
            var uiDoc = ctrlGo.AddComponent<UIDocument>();
            uiDoc.panelSettings = AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/_Project/UI/PoOlympicPanelSettings.asset");
            var ctrl = ctrlGo.AddComponent<FacialExpressionLabController>();
            ctrl.athleteIds = ids.ToArray();
            ctrl.faces = faces.ToArray();
            ctrl.headTargets = heads.ToArray();
            ctrl.labCamera = cam;
            ctrl.uiDocument = uiDoc;

            // Verify zero PhysX components in the Lab scene
            foreach (var r in scene.GetRootGameObjects())
            {
                if (r.GetComponentInChildren<Collider>(true) != null || r.GetComponentInChildren<Rigidbody>(true) != null)
                    throw new InvalidOperationException($"PhysX component leaked into {ScenePath} under {r.name}");
            }

            EditorSceneManager.SaveScene(scene, ScenePath);
            Debug.Log($"[FacialExpressionLab] Saved {ScenePath} ({ids.Count} athletes, zero PhysX)");
            return ScenePath;
        }

        [MenuItem("PoOlympic/Tools/Capture Facial Expression Screenshots")]
        public static void CaptureAllScreenshotsCli()
        {
            BuildScene();
            var ctrl = UnityEngine.Object.FindAnyObjectByType<FacialExpressionLabController>();
            if (ctrl == null) throw new InvalidOperationException("FacialExpressionLabController missing");

            string root = Path.GetDirectoryName(Application.dataPath);
            string outFull = Path.Combine(root, OutputDir);
            Directory.CreateDirectory(outFull);

            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine($"  \"scene\": \"{ScenePath}\",");
            sb.AppendLine("  \"captures\": [");
            bool first = true;

            foreach (var mood in AllMoods)
            {
                float speech = mood == FaceMood.Celebrate ? 0.55f : 0f;
                for (int i = 0; i < ctrl.faces.Length; i++)
                    ctrl.faces[i].ApplyExpressionNow(mood, speech);

                if (mood == FaceMood.Celebrate && ctrl.faces.Length > 0 && ctrl.faces[0] != null)
                {
                    var smr0 = ctrl.faces[0].GetComponentInChildren<SkinnedMeshRenderer>(true);
                    if (smr0 != null && smr0.sharedMesh != null && smr0.sharedMesh.blendShapeCount > 0)
                        Debug.Log($"[FacialExpressionLab] Verified native frameWeight={smr0.sharedMesh.GetBlendShapeFrameWeight(0, 0):0.###}, applied={smr0.GetBlendShapeWeight(0):0.###}");
                }

                // Wide 5-athlete lineup (bake live blendshapes into temp meshes for synchronous EditMode URP render)
                string lineupRel = $"{OutputDir}/lineup_{mood}.png";
                RenderStudioShotWithBakedShapes(ctrl.faces,
                    new Vector3(0f, TargetHeadY + 0.06f, 4.75f),
                    new Vector3(0f, TargetHeadY + 0.03f, 0f),
                    25f, Path.Combine(root, lineupRel), 1600, 640);
                AppendManifest(sb, ref first, "LINEUP", mood, lineupRel, 5, (0, 0, 0, 0, 0, 0));

                // Tight portrait close-up per athlete
                for (int i = 0; i < ctrl.athleteIds.Length; i++)
                {
                    string id = ctrl.athleteIds[i];
                    var face = ctrl.faces[i];
                    var ht = ctrl.headTargets[i];
                    float dist = Lineup[i].camDist;
                    float yOff = Lineup[i].centerOffsetY;
                    Vector3 center = ht.position + Vector3.up * yOff;
                    string rel = $"{OutputDir}/{id}_{mood}.png";
                    RenderStudioShotWithBakedShapes(new[] { face },
                        center + new Vector3(0f, 0.01f, dist),
                        center,
                        25f, Path.Combine(root, rel), 512, 512);
                    AppendManifest(sb, ref first, id, mood, rel, face.BlendShapeCount, face.AppliedWeights);
                }
            }

            sb.AppendLine();
            sb.AppendLine("  ]");
            sb.AppendLine("}");
            File.WriteAllText(Path.Combine(outFull, "manifest.json"), sb.ToString());

            // Reset to Neutral and save clean scene
            for (int i = 0; i < ctrl.faces.Length; i++)
                ctrl.faces[i].ApplyExpressionNow(FaceMood.Neutral, 0f);
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), ScenePath);
            Debug.Log($"[FacialExpressionLab] Captured 36 screenshots into {outFull}");
        }

        static void AppendManifest(StringBuilder sb, ref bool first, string who, FaceMood mood, string rel, int bsCount,
            (float smile, float frown, float jaw, float browDown, float browUp, float blink) w)
        {
            if (!first) sb.AppendLine(",");
            first = false;
            sb.Append($"    {{\"athlete\":\"{who}\",\"mood\":\"{mood}\",\"path\":\"{rel}\",\"blendShapes\":{bsCount},\"weights\":{{\"smile\":{w.smile:0},\"frown\":{w.frown:0},\"jaw\":{w.jaw:0},\"browDown\":{w.browDown:0},\"browUp\":{w.browUp:0},\"blink\":{w.blink:0}}}}}");
        }

        static void RenderStudioShotWithBakedShapes(FaceExpressionController[] faces, Vector3 pos, Vector3 lookAt, float fov, string fullPath, int width, int height)
        {
            var hidden = new List<SkinnedMeshRenderer>();
            var temps = new List<GameObject>();
            var meshes = new List<Mesh>();
            try
            {
                foreach (var f in faces)
                {
                    if (f == null) continue;
                    foreach (var smr in f.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    {
                        if (!smr.enabled || smr.sharedMesh == null) continue;
                        var baked = new Mesh { name = smr.sharedMesh.name + "_BakedPreview" };
                        smr.BakeMesh(baked, true);
                        var tmp = new GameObject("BakedShot_" + smr.name) { hideFlags = HideFlags.HideAndDontSave };
                        tmp.transform.SetPositionAndRotation(smr.transform.position, smr.transform.rotation);
                        tmp.AddComponent<MeshFilter>().sharedMesh = baked;
                        var mr = tmp.AddComponent<MeshRenderer>();
                        mr.sharedMaterials = smr.sharedMaterials;
                        mr.shadowCastingMode = smr.shadowCastingMode;
                        mr.receiveShadows = smr.receiveShadows;
                        smr.enabled = false;
                        hidden.Add(smr);
                        temps.Add(tmp);
                        meshes.Add(baked);
                    }
                }
                RenderStudioShot(pos, lookAt, fov, fullPath, width, height);
            }
            finally
            {
                foreach (var smr in hidden) if (smr != null) smr.enabled = true;
                foreach (var go in temps) if (go != null) UnityEngine.Object.DestroyImmediate(go);
                foreach (var m in meshes) if (m != null) UnityEngine.Object.DestroyImmediate(m);
            }
        }

        static void RelaxArms(Transform root)
        {
            // Gently lower T-pose arms so portraits don't overlap in the 5-athlete lineup
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name.Equals("LeftArm", StringComparison.OrdinalIgnoreCase) || t.name.EndsWith("LeftArm", StringComparison.OrdinalIgnoreCase))
                    t.Rotate(root.forward, 62f, Space.World);
                else if (t.name.Equals("RightArm", StringComparison.OrdinalIgnoreCase) || t.name.EndsWith("RightArm", StringComparison.OrdinalIgnoreCase))
                    t.Rotate(root.forward, -62f, Space.World);
            }
        }

        static void RenderStudioShot(Vector3 pos, Vector3 lookAt, float fov, string fullPath, int width, int height)
        {
            var go = new GameObject("FaceCaptureCam_tmp") { hideFlags = HideFlags.HideAndDontSave };
            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            try
            {
                var cam = go.AddComponent<Camera>();
                cam.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(lookAt - pos, Vector3.up));
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = StudioBg;
                cam.fieldOfView = fov;
                cam.nearClipPlane = 0.05f;
                cam.farClipPlane = 100f;
                cam.allowHDR = true;
                cam.targetTexture = rt;
                var data = cam.GetUniversalAdditionalCameraData();
                data.renderPostProcessing = true;
                data.antialiasing = AntialiasingMode.FastApproximateAntialiasing;
                cam.Render();

                var prev = RenderTexture.active;
                RenderTexture.active = rt;
                var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                RenderTexture.active = prev;
                File.WriteAllBytes(fullPath, tex.EncodeToPNG());
                UnityEngine.Object.DestroyImmediate(tex);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                rt.Release();
                UnityEngine.Object.DestroyImmediate(rt);
            }
        }

        static void AddDirLight(Transform parent, string name, Quaternion rot, Color color, float intensity, LightShadows shadows)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.rotation = rot;
            var l = go.AddComponent<Light>();
            l.type = LightType.Directional;
            l.color = color;
            l.intensity = intensity;
            l.shadows = shadows;
            l.shadowStrength = 0.7f;
        }

        static void StripColliders(GameObject go)
        {
            foreach (var c in go.GetComponentsInChildren<Collider>(true))
                UnityEngine.Object.DestroyImmediate(c);
            foreach (var rb in go.GetComponentsInChildren<Rigidbody>(true))
                UnityEngine.Object.DestroyImmediate(rb);
        }
    }
}
