using System.IO;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using TrackedPoseDriver = UnityEngine.InputSystem.XR.TrackedPoseDriver;

namespace VRDanceManiax.EditorTools
{
    /// <summary>The play scene's main parts, handed to each PlaySceneStep method.</summary>
    public class PlaySceneParts
    {
        public GameObject origin;          // XR Origin
        public Transform cameraOffset;     // Camera Offset (tracking space)
        public Camera camera;              // the player's head camera
        public Transform leftHandProbe, rightHandProbe;   // children of the two controllers
        public MameLink link;
        public MameScreen screenFeed;
        public DesktopTester tester;
    }

    /// <summary>
    /// Marks a static method void M(PlaySceneParts) that adds an optional feature to the play scene while
    /// PlaySceneBuilder builds it. Found by attribute, so the builder does not depend on the feature's code.
    /// </summary>
    [System.AttributeUsage(System.AttributeTargets.Method)]
    public class PlaySceneStepAttribute : System.Attribute { }

    /// <summary>
    /// Builds Assets/Scenes/Play.unity: the cabinet, an XR rig (head + both controllers with hand probes),
    /// the sensor judgment boxes, and the desktop tester. Re-run it to rebuild the scene from scratch.
    ///   Unity.exe -batchmode -projectPath ... -executeMethod VRDanceManiax.EditorTools.PlaySceneBuilder.BuildAll
    /// BuildAll also turns on OpenXR, checks that a hand in a box presses that sensor, and renders preview images.
    /// </summary>
    public static class PlaySceneBuilder
    {
        const string ScenePath = "Assets/Scenes/Play.unity";
        const string MatDir = "Assets/Art/Materials";
        static readonly Vector3 StandPosition = new Vector3(0f, 0f, -1.25f);

        public static void BuildAll()
        {
            try
            {
                OpenXRSetup.Run();
                BuildScene();
                VerifySensors();
                RenderPreviews();
                Debug.Log("PLAYSCENE_ALL_OK");
                EditorApplication.Exit(0);
            }
            catch (System.Exception e)
            {
                Debug.LogError("PLAYSCENE_FAIL " + e);
                EditorApplication.Exit(1);
            }
        }

        [MenuItem("VRDanceManiax/Build Play Scene")]
        public static void BuildScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // the room (dim cyber-style indoor arcade) is built further down, once the player camera exists

            // cabinet, with the tuned materials and SSAO
            CabinetLook.Apply();
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(CabinetImportCheck.ModelPath);
            if (model == null) throw new FileNotFoundException(CabinetImportCheck.ModelPath);
            var cabinet = (GameObject)PrefabUtility.InstantiatePrefab(model);
            cabinet.name = "Cabinet";
            var screen = FindChild(cabinet.transform, "Screen");
            if (screen != null)
                screen.GetComponent<Renderer>().sharedMaterial = UnlitMaterial("ScreenPlaceholder", new Color(0.05f, 0.07f, 0.12f), false);

            // reflection probe around the cabinet, so its metal and gloss reflect the stage lights.
            // Captured once when play starts (the surroundings do not move).
            var reflections = new GameObject("Cabinet Reflections").AddComponent<ReflectionProbe>();
            reflections.transform.position = new Vector3(0f, 1.3f, -0.9f);
            reflections.size = new Vector3(6f, 4f, 6f);
            reflections.boxProjection = true;
            reflections.mode = UnityEngine.Rendering.ReflectionProbeMode.Realtime;
            reflections.refreshMode = UnityEngine.Rendering.ReflectionProbeRefreshMode.OnAwake;
            reflections.timeSlicingMode = UnityEngine.Rendering.ReflectionProbeTimeSlicingMode.AllFacesAtOnce;
            reflections.resolution = 256;
            reflections.hdr = true;

            // sensors
            var rigGo = new GameObject("Sensors");
            var rig = rigGo.AddComponent<SensorRig>();
            rig.cabinet = cabinet.transform;
            rig.zoneMaterial = UnlitMaterial("SensorZone", new Color(1f, 1f, 1f, 0.12f), true);
            var link = rigGo.AddComponent<MameLink>();
            link.rig = rig;
            var buttons = rigGo.AddComponent<PlayerButtons>();
            buttons.link = link;
            buttons.player = 1;
            buttons.cabinet = cabinet.transform;
            // player 2: same button look and lights; keys only, no controllers bound
            var buttons2 = rigGo.AddComponent<PlayerButtons>();
            buttons2.link = link;
            buttons2.player = 2;
            buttons2.cabinet = cabinet.transform;
            buttons2.ClearInputs();
            buttons2.selectLeftKey = UnityEngine.InputSystem.Key.C;
            buttons2.selectRightKey = UnityEngine.InputSystem.Key.V;
            buttons2.startKey = UnityEngine.InputSystem.Key.Digit2;
            // the game's own lamp outputs (sent back by the vrdmx plugin) light the sensors, spotlights and buttons
            var lamps = rigGo.AddComponent<CabinetLamps>();
            lamps.link = link;
            lamps.rig = rig;
            lamps.cabinet = cabinet.transform;
            lamps.player1Buttons = buttons;
            lamps.player2Buttons = buttons2;
            lamps.spotTarget = StandPosition + new Vector3(0f, 1.0f, 0f);

            // XR rig: origin on the floor where the player stands, looking at the cabinet (+Z)
            var originGo = new GameObject("XR Origin");
            originGo.transform.position = StandPosition;
            var offset = new GameObject("Camera Offset");
            offset.transform.SetParent(originGo.transform, false);
            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            camGo.transform.SetParent(offset.transform, false);
            camGo.transform.localPosition = new Vector3(0f, 1.6f, 0f);
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.03f;
            camGo.AddComponent<AudioListener>();
            var head = camGo.AddComponent<TrackedPoseDriver>();
            head.positionInput = Action("HeadPosition", "<XRHMD>/centerEyePosition", "Vector3");
            head.rotationInput = Action("HeadRotation", "<XRHMD>/centerEyeRotation", "Quaternion");

            var origin = originGo.AddComponent<XROrigin>();
            origin.Origin = originGo;
            origin.CameraFloorOffsetObject = offset;
            origin.Camera = cam;
            origin.RequestedTrackingOriginMode = XROrigin.TrackingOriginMode.Floor;

            var handMat = LitMaterial("Hand", new Color(0.85f, 0.85f, 0.9f));
            var probes = new System.Collections.Generic.Dictionary<string, Transform>();
            foreach (var (name, hand) in new[] { ("Left Controller", "LeftHand"), ("Right Controller", "RightHand") })
            {
                var ctrl = new GameObject(name);
                ctrl.transform.SetParent(offset.transform, false);
                var tpd = ctrl.AddComponent<TrackedPoseDriver>();
                tpd.positionInput = Action(name + " Position", $"<XRController>{{{hand}}}/devicePosition", "Vector3");
                tpd.rotationInput = Action(name + " Rotation", $"<XRController>{{{hand}}}/deviceRotation", "Quaternion");
                tpd.trackingType = TrackedPoseDriver.TrackingType.RotationAndPosition;

                var probe = new GameObject("HandProbe");
                probe.transform.SetParent(ctrl.transform, false);
                probe.AddComponent<SphereCollider>();
                probe.AddComponent<HandProbe>();
                probes[hand] = probe.transform;
                var ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                ball.name = "HandVisual";
                Object.DestroyImmediate(ball.GetComponent<Collider>());
                ball.transform.SetParent(probe.transform, false);
                ball.transform.localScale = Vector3.one * 0.07f;
                ball.GetComponent<Renderer>().sharedMaterial = handMat;
            }

            // hold X (left controller) to stand in front of the cabinet facing it; also once when VR starts
            var stand = originGo.AddComponent<StandInFront>();
            stand.standPosition = StandPosition;

            // arms estimated from head and hands, so an arm in a sensor column blocks it too
            var arms = new GameObject("Estimated Arms").AddComponent<ArmEstimator>();
            arms.transform.SetParent(originGo.transform, false);
            arms.head = cam.transform;
            arms.leftHand = probes["LeftHand"];
            arms.rightHand = probes["RightHand"];
            arms.armMaterial = handMat;

            // surroundings: an octagonal stage in an open dark space
            PolygonStageBuilder.Build(null, cam);

            var tester = originGo.AddComponent<DesktopTester>();
            tester.rig = rig;
            tester.viewCamera = cam;
            tester.link = link;
            tester.buttons = buttons;

            // game screen: capture the MAME window onto the cabinet Screen
            var feedGo = new GameObject("MAME Screen");
            var feed = feedGo.AddComponent<MameScreen>();
            if (screen != null) feed.screen = screen.GetComponent<Renderer>();
            tester.screenFeed = feed;
            tester.standPosition = StandPosition;

            // optional features (avatar, recording, replay) add their parts here when their code is in the project
            var parts = new PlaySceneParts
            {
                origin = originGo, cameraOffset = offset.transform, camera = cam,
                leftHandProbe = probes["LeftHand"], rightHandProbe = probes["RightHand"],
                link = link, screenFeed = feed, tester = tester,
            };
            foreach (var step in TypeCache.GetMethodsWithAttribute<PlaySceneStepAttribute>())
            {
                if (!step.IsStatic) continue;
                Debug.Log($"PLAYSCENE step {step.DeclaringType.Name}.{step.Name}");
                step.Invoke(null, new object[] { parts });
            }

            Directory.CreateDirectory("Assets/Scenes");
            EditorSceneManager.SaveScene(scene, ScenePath);
            var list = new System.Collections.Generic.List<EditorBuildSettingsScene> { new EditorBuildSettingsScene(ScenePath, true) };
            foreach (var s in EditorBuildSettings.scenes) if (s.path != ScenePath) list.Add(s);
            EditorBuildSettings.scenes = list.ToArray();
            Debug.Log("PLAYSCENE saved " + ScenePath);
        }

        /// <summary>Edit-mode check: a hand probe inside a box presses exactly that sensor.</summary>
        static void VerifySensors()
        {
            var rig = Object.FindFirstObjectByType<SensorRig>();
            rig.Build();
            Debug.Log($"PLAYSCENE zones: {rig.Zones.Count}");
            var probe = new GameObject("TestProbe");
            probe.AddComponent<SphereCollider>();
            probe.AddComponent<HandProbe>().radius = 0.05f;
            int failures = 0;
            foreach (var target in rig.Zones)
            {
                probe.transform.position = target.transform.TransformPoint(target.Box.center);
                Physics.SyncTransforms();
                foreach (var z in rig.Zones) z.Evaluate();
                foreach (var z in rig.Zones)
                {
                    bool expect = z == target;
                    if (z.IsPressed != expect) { failures++; Debug.LogError($"PLAYSCENE {target.Id}: {z.Id} pressed={z.IsPressed}"); }
                }
                var c = target.transform.TransformPoint(target.Box.center);
                Debug.Log($"PLAYSCENE zone {target.Id,-14} center x={c.x,6:F3} y={c.y,5:F3} z={c.z,6:F3}");
            }
            probe.transform.position = new Vector3(0f, 0.3f, -2f);
            Physics.SyncTransforms();
            foreach (var z in rig.Zones) { z.Evaluate(); if (z.IsPressed) failures++; }
            Object.DestroyImmediate(probe);
            Debug.Log(failures == 0 ? "PLAYSCENE sensors OK" : $"PLAYSCENE sensors FAILED ({failures})");
            if (failures > 0) throw new System.Exception("sensor check failed");
        }

        /// <summary>Renders the player's view and a side view to Logs/Preview/*.png (GPU needed, not -nographics).</summary>
        static void RenderPreviews()
        {
            var rig = Object.FindFirstObjectByType<SensorRig>();
            rig.Build();
            var p1 = rig.Find(1, SensorRow.Upper, SensorSide.Left);
            var p2 = rig.Find(2, SensorRow.Lower, SensorSide.Right);
            p1.forcePressed = true; p1.Evaluate();
            p2.forcePressed = true; p2.Evaluate();

            Directory.CreateDirectory("Logs/Preview");
            var camGo = new GameObject("PreviewCam");
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.08f, 0.08f, 0.10f);
            cam.fieldOfView = 70f;
            cam.nearClipPlane = 0.03f;
            Shoot(cam, "player_view", StandPosition + new Vector3(0f, 1.6f, 0f), Quaternion.Euler(12f, 0f, 0f));
            Shoot(cam, "three_quarter", new Vector3(-2.2f, 1.9f, -2.8f), Quaternion.LookRotation(new Vector3(2.2f, -0.6f, 2.0f)));
            Object.DestroyImmediate(camGo);
            p1.forcePressed = false; p2.forcePressed = false;
        }

        static void Shoot(Camera cam, string name, Vector3 pos, Quaternion rot)
        {
            cam.transform.SetPositionAndRotation(pos, rot);
            var rt = new RenderTexture(1280, 960, 24);
            cam.targetTexture = rt;
            cam.Render();
            RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            File.WriteAllBytes($"Logs/Preview/{name}.png", tex.EncodeToPNG());
            RenderTexture.active = null;
            cam.targetTexture = null;
            Object.DestroyImmediate(rt);
            Object.DestroyImmediate(tex);
            Debug.Log($"PLAYSCENE preview Logs/Preview/{name}.png");
        }

        static InputActionProperty Action(string name, string binding, string controlType) =>
            new InputActionProperty(new InputAction(name, InputActionType.Value, binding, expectedControlType: controlType));

        static Transform FindChild(Transform root, string name)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) if (t.name == name) return t;
            return null;
        }

        static Material LitMaterial(string name, Color color)
        {
            var m = LoadOrCreate(name, "Universal Render Pipeline/Lit");
            m.SetColor("_BaseColor", color);
            EditorUtility.SetDirty(m);
            return m;
        }

        static Material UnlitMaterial(string name, Color color, bool transparent)
        {
            var m = LoadOrCreate(name, "Universal Render Pipeline/Unlit");
            m.SetColor("_BaseColor", color);
            if (transparent)
            {
                m.SetFloat("_Surface", 1f);
                m.SetFloat("_Blend", 0f);
                m.SetOverrideTag("RenderType", "Transparent");
                m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
                m.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_ZWrite", 0f);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = (int)RenderQueue.Transparent;
            }
            EditorUtility.SetDirty(m);
            return m;
        }

        static Material LoadOrCreate(string name, string shader)
        {
            if (!AssetDatabase.IsValidFolder("Assets/Art")) AssetDatabase.CreateFolder("Assets", "Art");
            if (!AssetDatabase.IsValidFolder(MatDir)) AssetDatabase.CreateFolder("Assets/Art", "Materials");
            string path = $"{MatDir}/{name}.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null)
            {
                m = new Material(Shader.Find(shader));
                AssetDatabase.CreateAsset(m, path);
            }
            return m;
        }
    }
}
