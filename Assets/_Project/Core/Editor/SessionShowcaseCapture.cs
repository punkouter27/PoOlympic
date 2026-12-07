using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;

namespace PoOlympic.Editor
{
    /// <summary>
    /// Batch-mode GPU showcase capture helper: renders real UI Toolkit portrait/landscape screenshots,
    /// real 3D stadium + URP shader gallery renders, an animated VerletClothRibbon snap sequence,
    /// and playable AnimalVoiceSynth WAV clips into Builds/SessionShowcase/raw/.
    /// </summary>
    public static class SessionShowcaseCapture
    {
        static string OutDir => Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Builds", "SessionShowcase", "raw"));

        public static void PlayMainMenu()
        {
            EditorApplication.delayCall += () =>
            {
                EditorSceneManager.OpenScene("Assets/_Project/Scenes/MainMenu.unity", OpenSceneMode.Single);
                EditorApplication.isPlaying = true;
            };
        }

        public static void CaptureAll()
        {
            Directory.CreateDirectory(OutDir);
            Directory.CreateDirectory(Path.Combine(OutDir, "cloth_frames"));
            Directory.CreateDirectory(Path.Combine(OutDir, "audio"));

            CaptureMainMenu("menu_portrait.png", 720, 1280);
            CaptureMainMenu("menu_landscape.png", 1440, 810);
            CaptureStadiumScene("stadium_arena.png", 1280, 720);
            CaptureShaderGalleryAndClothSequence();
            BakeAnimalVoiceWavs();
            Debug.Log($"[SessionShowcaseCapture] Done -> {OutDir}");
        }

        static void CaptureMainMenu(string fileName, int width, int height)
        {
            var psAsset = AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/_Project/UI/PoOlympicPanelSettings.asset");
            var uxml = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/_Project/UI/MainMenu.uxml");
            var ps = UnityEngine.Object.Instantiate(psAsset);
            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            ps.targetTexture = rt;

            var go = new GameObject("ShowcaseMenuCapture") { hideFlags = HideFlags.HideAndDontSave };
            go.SetActive(false);
            var doc = go.AddComponent<UIDocument>();
            doc.panelSettings = ps;
            doc.visualTreeAsset = uxml;
            var menu = go.AddComponent<MainMenuController>();
            menu.events = new List<MainMenuController.MenuEvent>
            {
                new() { number = 1, name = "The Iron Pedestal", rules = "8 athletes balance on a narrow iron beam while wind gusts try to knock them off.", brain = "rung0", scene = "Event_IronPedestal_Heat", lineup = Array.Empty<string>() },
                new() { number = 5, name = "The Gust Gauntlet", rules = "Lateral wind bursts and floor jolts test every athlete's recovery speed.", brain = "rung2", scene = "Event_GustGauntlet", lineup = Array.Empty<string>() },
                new() { number = 8, name = "30m All Fours", rules = "30 m race on hands and feet — bumping allowed, standing up is a DQ.", brain = "crawl", scene = "Event_30mAllFours", lineup = Array.Empty<string>() },
                new() { number = 9, name = "The Inverted Sprint", rules = "20 m backwards dash — stay inside your lane without tumbling.", brain = "rung2", scene = "Event_InvertedSprint", lineup = Array.Empty<string>() },
                new() { number = 10, name = "Crab Shuffle Relay", rules = "Side-step 20 m between narrow parallel rails.", brain = "rung2", scene = "Event_CrabShuffle", lineup = Array.Empty<string>() },
                new() { number = 11, name = "Slalom Sprint", rules = "Weave through mirror slalom gates without clipping poles.", brain = "rung2", scene = "Event_SlalomSprint", lineup = Array.Empty<string>() },
                new() { number = 12, name = "The 360 Turntable", rules = "Spin 3 full rotations on a tight ring without drifting off.", brain = "rung2", scene = "Event_360Turntable", lineup = Array.Empty<string>() },
                new() { number = 13, name = "Steeplechase Jog", rules = "50 m flight-phase sprint scored on minimal ground contact time.", brain = "flight", scene = "Event_SteeplechaseJog", lineup = Array.Empty<string>() },
                new() { number = 14, name = "The Alpine Ramp", rules = "Climb a steep 15-degree incline straight to the finish sensor.", brain = "rung4", scene = "Event_AlpineRamp", lineup = Array.Empty<string>() },
                new() { number = 19, name = "Terminal Velocity", rules = "All-out sprint with a tight pack merge past the break line.", brain = "rung2", scene = "Event_TerminalVelocity", lineup = Array.Empty<string>() },
                new() { number = 27, name = "Resurrection Dash", rules = "Start flat on your back, scramble up, and dash 5 m to victory.", brain = "rung3", scene = "Event_ResurrectionDash", lineup = Array.Empty<string>() },
            };

            var safeBefore = HudAnchors.SafeArea;
            HudAnchors.SafeArea = () => new Rect(0f, 0f, 1f, 1f);
            try
            {
                go.SetActive(true);
                var panel = doc.rootVisualElement.panel;
                typeof(PanelSettings).GetMethod("ApplyPanelSettings", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(ps, null);
                var validate = panel.GetType().GetMethod("ValidateLayout", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                validate?.Invoke(panel, null);
                menu.Populate();
                validate?.Invoke(panel, null);
                menu.FitSafeArea();
                validate?.Invoke(panel, null);

                // Export exact Unity-computed UI Toolkit visual tree (worldBound, resolved styles, text) for crisp rendering
                DumpUiTree(doc.rootVisualElement, width, height, Path.Combine(OutDir, Path.ChangeExtension(fileName, ".json")));
                SaveRt(rt, Path.Combine(OutDir, fileName));
            }
            finally
            {
                HudAnchors.SafeArea = safeBefore;
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(ps);
                UnityEngine.Object.DestroyImmediate(rt);
            }
        }

        static void CaptureStadiumScene(string fileName, int width, int height)
        {
            string scenePath = "Assets/_Project/Scenes/Event_SlalomSprint.unity";
            if (!File.Exists(Path.Combine(Application.dataPath, "..", scenePath)))
                scenePath = "Assets/_Project/Scenes/Event_IronPedestal_Heat.unity";

            var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            // Elevated stadium broadcast vantage point overlooking track, poles, athletes, and crowd stands
            CaptureTools.RenderView(new Vector3(14f, 9.5f, -18f), new Vector3(11f, 1.2f, 2f), 42f,
                "Builds/SessionShowcase/raw/" + fileName, width, height);
        }

        static void CaptureShaderGalleryAndClothSequence()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var trash = new List<UnityEngine.Object>();

            var camGo = new GameObject("ShowcaseCam");
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.06f, 0.09f, 0.15f, 1f);
            cam.fieldOfView = 36f;
            var uac = cam.GetUniversalAdditionalCameraData();
            uac.renderPostProcessing = true;
            uac.requiresColorOption = CameraOverrideOption.On;
            uac.requiresDepthOption = CameraOverrideOption.On;

            var sunGo = new GameObject("KeyLight");
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.6f;
            sun.color = new Color(1f, 0.96f, 0.90f);
            sunGo.transform.rotation = Quaternion.Euler(42f, -30f, 0f);

            var fillGo = new GameObject("FillLight");
            var fill = fillGo.AddComponent<Light>();
            fill.type = LightType.Point;
            fillGo.transform.position = new Vector3(-4f, 4f, -4f);
            fill.range = 25f;
            fill.intensity = 12f;
            fill.color = new Color(0.45f, 0.78f, 1f);

            var cubeMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            var sphereMesh = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
            var quadMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");

            // Checkered red-clay stadium floor + striped backdrop so glass refraction is clearly visible!
            var floorTex = MakeCheckerTex(new Color(0.68f, 0.28f, 0.20f), new Color(0.55f, 0.22f, 0.16f));
            var backTex = MakeCheckerTex(new Color(0.14f, 0.22f, 0.36f), new Color(0.95f, 0.78f, 0.24f));
            trash.Add(floorTex);
            trash.Add(backTex);

            var litShader = Shader.Find("Universal Render Pipeline/Lit");
            var floorMat = new Material(litShader) { mainTexture = floorTex };
            var backMat = new Material(litShader) { mainTexture = backTex };
            trash.Add(floorMat); trash.Add(backMat);

            MakeObj("Floor", cubeMesh, floorMat, new Vector3(0f, -0.5f, 0f), Vector3.zero, new Vector3(24f, 1f, 14f));
            MakeObj("Backdrop", quadMesh, backMat, new Vector3(0f, 3.2f, 4.5f), Vector3.zero, new Vector3(18f, 7f, 1f));

            // 1. Fresnel Glass Refraction Pane (Item #11) — far left
            var glassShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/_Project/Environments/Shaders/TrenchGlassRefract.shader");
            var glassMat = new Material(glassShader);
            glassMat.SetFloat("_RefractStrength", 0.055f);
            glassMat.SetFloat("_ChromaticSplit", 0.010f);
            trash.Add(glassMat);
            MakeObj("GlassPane", cubeMesh, glassMat, new Vector3(-4.8f, 1.55f, 0.0f), new Vector3(0f, 16f, 0f), new Vector3(2.0f, 2.3f, 0.14f));

            // 2. Advected Rain Fluid Surface (Item #12) — left-center floor
            var fluidShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/_Project/Environments/Shaders/TrackFluidAdvect.shader");
            var fluidMat = new Material(fluidShader);
            trash.Add(fluidMat);
            MakeObj("FluidPuddle", quadMesh, fluidMat, new Vector3(-2.1f, 0.05f, -0.5f), new Vector3(90f, 0f, 0f), new Vector3(2.7f, 2.7f, 1f));

            // 3. Athletic Rim, Sweat & Strain Sphere (Item #14) — center
            var rimShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/_Project/Environments/Shaders/AthleteRimFatigue.shader");
            var rimMat = new Material(rimShader);
            rimMat.SetColor("_BaseColor", new Color(0.18f, 0.46f, 0.88f, 1f));
            rimMat.SetFloat("_Fatigue", 0.90f);
            rimMat.SetFloat("_Strain", 0.85f);
            trash.Add(rimMat);
            MakeObj("AthleteRim", sphereMesh, rimMat, new Vector3(0.4f, 1.2f, 0.1f), Vector3.zero, Vector3.one * 1.65f);

            // 4. Soft Volumetric Smoke Plume (Item #13) — right-center
            var smokeShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/_Project/Environments/Shaders/VolumetricSmokeBillboard.shader");
            var smokeMat = new Material(smokeShader);
            smokeMat.SetColor("_BaseColor", new Color(0.80f, 0.85f, 0.95f, 0.92f));
            smokeMat.SetColor("_LitColor", new Color(1.0f, 0.98f, 0.94f, 1.0f));
            smokeMat.SetFloat("_SoftDepth", 0.35f);
            trash.Add(smokeMat);
            MakeObj("VolSmoke1", quadMesh, smokeMat, new Vector3(2.7f, 1.35f, 0.3f), Vector3.zero, new Vector3(2.4f, 2.4f, 1f));
            MakeObj("VolSmoke2", quadMesh, smokeMat, new Vector3(3.0f, 1.85f, -0.1f), Vector3.zero, new Vector3(1.9f, 1.9f, 1f));

            // 5. Photo-Finish Laser Curtain (Item #15) — far right (no overlap with other shaders!)
            var laserShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/_Project/Environments/Shaders/FinishLaserBeam.shader");
            var laserMat = new Material(laserShader);
            trash.Add(laserMat);
            MakeObj("FinishLaser", quadMesh, laserMat, new Vector3(4.9f, 1.55f, -0.2f), new Vector3(0f, -16f, 0f), new Vector3(1.9f, 2.5f, 1f));

            Shader.SetGlobalFloat("_PoRainLevel", 0.95f);
            Shader.SetGlobalVector("_PoWindDir", new Vector4(0.85f, 0.4f, 8f, 0f));
            Shader.SetGlobalFloat("_PoSmokeDensity", 1.35f);
            Shader.SetGlobalFloat("_PoTensionGlow", 0.95f);

            // Render Shader Gallery screenshot (wide framing capturing all 5 clearly separated)
            camGo.transform.position = new Vector3(0.0f, 2.4f, -10.8f);
            camGo.transform.LookAt(new Vector3(0.0f, 1.25f, 0f));
            var rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            cam.targetTexture = rt;
            cam.Render();
            SaveRt(rt, Path.Combine(OutDir, "shaders_gallery.png"));
            UnityEngine.Object.DestroyImmediate(rt);

            // Now build clean Finish-Line Cloth Tape Snap Animation (24 frames)
            foreach (var name in new[] { "GlassPane", "AthleteRim", "VolSmoke1", "VolSmoke2", "FinishLaser" })
            {
                var found = GameObject.Find(name);
                if (found != null) UnityEngine.Object.DestroyImmediate(found);
            }

            // Finish posts + laser + wet puddle + VerletClothRibbon + sprinting runner proxy
            var postMat = new Material(litShader) { color = new Color(0.85f, 0.88f, 0.92f) };
            var runnerMat = new Material(rimShader);
            runnerMat.SetColor("_BaseColor", new Color(0.95f, 0.56f, 0.18f, 1f));
            runnerMat.SetFloat("_Fatigue", 0.7f);
            runnerMat.SetFloat("_Strain", 0.5f);
            trash.Add(postMat); trash.Add(runnerMat);

            MakeObj("PostL", cubeMesh, postMat, new Vector3(0f, 1.0f, -3.2f), Vector3.zero, new Vector3(0.14f, 2.0f, 0.14f));
            MakeObj("PostR", cubeMesh, postMat, new Vector3(0f, 1.0f, 3.2f), Vector3.zero, new Vector3(0.14f, 2.0f, 0.14f));
            MakeObj("FinishLaserStrip", quadMesh, laserMat, new Vector3(0.05f, 1.0f, 0f), new Vector3(0f, 90f, 0f), new Vector3(6.4f, 2.0f, 1f));
            var runner = MakeObj("RunnerProxy", sphereMesh, runnerMat, new Vector3(-3.0f, 1.05f, 0f), Vector3.zero, new Vector3(0.55f, 0.95f, 0.55f));

            var tapeGo = new GameObject("FinishTape");
            tapeGo.transform.position = new Vector3(0f, 1.12f, 0f);
            var cloth = tapeGo.AddComponent<VerletClothRibbon>();
            cloth.mode = VerletClothRibbon.RibbonMode.FinishTape;
            cloth.segmentsX = 22;
            cloth.segmentsY = 3;
            cloth.length = 6.4f;
            cloth.height = 0.24f;
            cloth.collisionRadius = 0.45f;
            cloth.ribbonColor = new Color(0.98f, 0.22f, 0.22f, 1f);
            cloth.InitializeGrid();

            camGo.transform.position = new Vector3(4.2f, 2.6f, -5.6f);
            camGo.transform.LookAt(new Vector3(0f, 1.0f, 0f));

            var rtGif = new RenderTexture(800, 450, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            cam.targetTexture = rtGif;

            for (int f = 0; f < 24; f++)
            {
                float x = Mathf.Lerp(-2.6f, 2.8f, f / 23f);
                runner.transform.position = new Vector3(x, 1.02f + Mathf.Abs(Mathf.Sin(f * 0.9f)) * 0.10f, 0f);
                Vector3 wind = new Vector3(3.2f + Mathf.Sin(f * 0.6f) * 1.4f, 0.4f, 0.6f);
                for (int sub = 0; sub < 3; sub++)
                {
                    cloth.StepSimulation(0.016f, wind);
                    cloth.PushAndMaybeSnap(runner.transform.position, 0.46f, 0.46f * 0.46f);
                }
                // Force mesh rebuild via reflection on private UpdateMesh
                typeof(VerletClothRibbon).GetMethod("UpdateMesh", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(cloth, null);
                cam.Render();
                SaveRt(rtGif, Path.Combine(OutDir, "cloth_frames", $"frame_{f:00}.png"));
            }

            UnityEngine.Object.DestroyImmediate(rtGif);
            foreach (var o in trash) if (o != null) UnityEngine.Object.DestroyImmediate(o);
        }

        static void BakeAnimalVoiceWavs()
        {
            string[] agents = { "MATT", "ZOMBIE", "GRANDMA", "KIM", "TONG" };
            foreach (var a in agents)
            {
                var state = new AnimalVoiceSynth.SimAudioState(intensity: 0.92f, fatigue: 0.25f, speedMps: 4.0f, danger: 0.35f);
                var pcm = AnimalVoiceSynth.SynthesizeSamples(a, AnimalVoiceSynth.CallKind.VictoryCall, state, variant: 1);
                CharacterVoiceSynth.WriteWavFile(Path.Combine(OutDir, "audio", $"{a.ToLowerInvariant()}_animal.wav"), pcm, AnimalVoiceSynth.SampleRate);
            }
        }

        static GameObject MakeObj(string name, Mesh mesh, Material mat, Vector3 pos, Vector3 euler, Vector3 scale)
        {
            var go = new GameObject(name);
            go.transform.position = pos;
            go.transform.eulerAngles = euler;
            go.transform.localScale = scale;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            return go;
        }

        static Texture2D MakeCheckerTex(Color a, Color b)
        {
            var tex = new Texture2D(128, 128, TextureFormat.RGBA32, false);
            for (int y = 0; y < 128; y++)
            for (int x = 0; x < 128; x++)
                tex.SetPixel(x, y, (((x / 16) + (y / 16)) % 2 == 0) ? a : b);
            tex.Apply();
            return tex;
        }

        [Serializable]
        class UiNodeDump
        {
            public string name, text;
            public float x, y, w, h, fontSize, radius, borderW, borderBottomW, borderLeftW, opacity;
            public Color bg, fg, borderCol, borderBottomCol, borderLeftCol;
        }
        [Serializable]
        class UiTreeDump
        {
            public float panelW, panelH;
            public int outW, outH;
            public List<UiNodeDump> nodes = new();
        }

        static void DumpUiTree(VisualElement root, int outW, int outH, string path)
        {
            var dump = new UiTreeDump { panelW = root.panel.visualTree.layout.width, panelH = root.panel.visualTree.layout.height, outW = outW, outH = outH };
            void Walk(VisualElement el)
            {
                var st = el.resolvedStyle;
                if (st.display == DisplayStyle.None || st.visibility == Visibility.Hidden || st.opacity <= 0.01f) return;
                var wb = el.worldBound;
                if (wb.width > 0.5f && wb.height > 0.5f)
                {
                    string txt = el is TextElement te ? te.text : "";
                    dump.nodes.Add(new UiNodeDump
                    {
                        name = el.name ?? "",
                        text = txt ?? "",
                        x = wb.x, y = wb.y, w = wb.width, h = wb.height,
                        fontSize = st.fontSize,
                        radius = st.borderTopLeftRadius,
                        borderW = st.borderTopWidth,
                        borderBottomW = st.borderBottomWidth,
                        borderLeftW = st.borderLeftWidth,
                        opacity = st.opacity,
                        bg = st.backgroundColor,
                        fg = st.color,
                        borderCol = st.borderTopColor,
                        borderBottomCol = st.borderBottomColor,
                        borderLeftCol = st.borderLeftColor,
                    });
                }
                foreach (var c in el.Children()) Walk(c);
            }
            Walk(root);
            File.WriteAllText(path, JsonUtility.ToJson(dump));
        }

        static void SaveRt(RenderTexture rt, string fullPath)
        {
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            File.WriteAllBytes(fullPath, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
        }
    }
}
