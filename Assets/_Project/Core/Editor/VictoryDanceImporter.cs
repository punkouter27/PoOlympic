using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace PoOlympic.Editor
{
    /// <summary>
    /// Converts any Mixamo-rigged dance FBX (Rokoko Video, DeepMotion, Mixamo Library, QuickMagic, Plask, or local GVHMR)
    /// into a canonical cross-rig JSON clip under Assets/_Project/Data/Resources/VictoryDances/ so all 6 PoOlympic
    /// athletes (Matt, Kim, Grandma, Zombie, Tong, Grandpa) can perform it automatically on victories.
    /// </summary>
    public static class VictoryDanceImporter
    {
        public const string FbxFolder = "Assets/_Project/Animations/VictoryDances";
        public const string JsonFolder = "Assets/_Project/Data/Resources/VictoryDances";
        public const string ReferenceGlb = "Assets/_Project/Agents/Characters/Matt.glb";

        public static readonly string[] MixamoBones =
        {
            "Hips", "Spine", "Spine2", "Neck",
            "LeftArm", "LeftForeArm", "RightArm", "RightForeArm",
            "LeftUpLeg", "LeftLeg", "LeftFoot", "RightUpLeg", "RightLeg", "RightFoot"
        };

        [MenuItem("PoOlympic/Animations/Import Dance FBX to VictoryDances...")]
        public static void ImportFbxDialog()
        {
            string picked = EditorUtility.OpenFilePanel("Select Mixamo Dance FBX", "", "fbx");
            if (string.IsNullOrEmpty(picked)) return;

            Directory.CreateDirectory(FbxFolder);
            Directory.CreateDirectory(JsonFolder);
            string baseName = Path.GetFileNameWithoutExtension(picked).Replace(" ", "_").ToLowerInvariant();
            string destAssetPath = $"{FbxFolder}/{baseName}.fbx";
            File.Copy(picked, destAssetPath, overwrite: true);
            AssetDatabase.ImportAsset(destAssetPath, ImportAssetOptions.ForceUpdate);

            ConfigureHumanoidLoop(destAssetPath);
            string jsonPath = ConvertFbxAssetToJson(destAssetPath, baseName);
            AssetDatabase.Refresh();
            Debug.Log($"[VictoryDanceImporter] Imported '{baseName}' -> {jsonPath}");
        }

        [MenuItem("PoOlympic/Animations/Reimport All Dance FBXs")]
        public static void ReimportAll()
        {
            if (!Directory.Exists(FbxFolder))
            {
                Debug.Log("[VictoryDanceImporter] No FBX folder yet: " + FbxFolder);
                return;
            }
            Directory.CreateDirectory(JsonFolder);
            int count = 0;
            foreach (var f in Directory.GetFiles(FbxFolder, "*.fbx"))
            {
                string assetPath = f.Replace('\\', '/');
                ConfigureHumanoidLoop(assetPath);
                string baseName = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                ConvertFbxAssetToJson(assetPath, baseName);
                count++;
            }
            AssetDatabase.Refresh();
            Debug.Log($"[VictoryDanceImporter] Reimported {count} dance FBX(s) into {JsonFolder}");
        }

        static void ConfigureHumanoidLoop(string assetPath)
        {
            if (AssetImporter.GetAtPath(assetPath) is ModelImporter mi)
            {
                mi.animationType = ModelImporterAnimationType.Human;
                mi.importAnimation = true;
                var clips = mi.defaultClipAnimations;
                if (clips != null && clips.Length > 0)
                {
                    for (int i = 0; i < clips.Length; i++) clips[i].loopTime = true;
                    mi.clipAnimations = clips;
                }
                mi.SaveAndReimport();
            }
        }

        public static string ConvertFbxAssetToJson(string fbxAssetPath, string clipName, float sampleFps = 30f)
        {
            var clip = AssetDatabase.LoadAllAssetsAtPath(fbxAssetPath)
                .OfType<AnimationClip>()
                .FirstOrDefault(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal));
            if (clip == null)
                throw new InvalidOperationException($"No AnimationClip found inside {fbxAssetPath}");

            var fbxPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(fbxAssetPath);
            if (fbxPrefab == null)
                throw new InvalidOperationException($"Could not load FBX prefab {fbxAssetPath}");

            var tempGo = UnityEngine.Object.Instantiate(fbxPrefab);
            tempGo.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                var boneMap = new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);
                foreach (var t in tempGo.GetComponentsInChildren<Transform>(true))
                {
                    string shortName = StripMixamoPrefix(t.name);
                    if (MixamoBones.Contains(shortName) && !boneMap.ContainsKey(shortName))
                        boneMap[shortName] = t;
                }

                // Capture rest-pose world rotations (frame 0 T-pose reference)
                var restRot = new Dictionary<string, Quaternion>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in boneMap) restRot[kv.Key] = kv.Value.rotation;
                float restHipY = boneMap.TryGetValue("Hips", out var hipT) ? hipT.position.y : 0f;

                var vClip = ExtractCanonicalFrames(tempGo, clip, boneMap, restRot, restHipY, clipName, sampleFps);
                Directory.CreateDirectory(JsonFolder);
                string outPath = $"{JsonFolder}/{clipName}.json";
                File.WriteAllText(outPath, JsonUtility.ToJson(vClip));
                return outPath;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tempGo);
            }
        }

        public static VictoryDanceClip ExtractCanonicalFrames(
            GameObject target,
            AnimationClip clip,
            Dictionary<string, Transform> boneMap,
            Dictionary<string, Quaternion> restRot,
            float restHipY,
            string clipName,
            float sampleFps = 30f)
        {
            int frameCount = Mathf.Max(2, Mathf.RoundToInt(clip.length * sampleFps));
            var frames = new VictoryDanceFrame[frameCount];
            boneMap.TryGetValue("Hips", out var hipT);

            for (int f = 0; f < frameCount; f++)
            {
                float t = Mathf.Clamp((f / sampleFps), 0f, clip.length);
                clip.SampleAnimation(target, t);
                var rots = new List<VictoryDanceBoneRot>(MixamoBones.Length);
                foreach (var name in MixamoBones)
                {
                    if (!boneMap.TryGetValue(name, out var bt)) continue;
                    var delta = bt.rotation * Quaternion.Inverse(restRot[name]);
                    rots.Add(new VictoryDanceBoneRot { bone = name, x = delta.x, y = delta.y, z = delta.z, w = delta.w });
                }
                frames[f] = new VictoryDanceFrame
                {
                    hipY = hipT != null ? Mathf.Clamp(hipT.position.y - restHipY, -0.06f, 0.08f) : 0f,
                    bones = rots.ToArray(),
                };
            }
            return new VictoryDanceClip { name = clipName, fps = sampleFps, loop = true, frames = frames };
        }

        static string StripMixamoPrefix(string name)
        {
            int colon = name.IndexOf(':');
            return colon >= 0 ? name.Substring(colon + 1) : name;
        }
    }
}
