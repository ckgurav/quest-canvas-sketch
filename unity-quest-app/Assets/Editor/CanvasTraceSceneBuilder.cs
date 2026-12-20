#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using CanvasTrace.Core;
using CanvasTrace.Networking;
using CanvasTrace.UI;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace CanvasTrace.Editor
{
    /// <summary>
    /// Builds the v2 CanvasTrace Passthrough Mixed-Reality Scene for Meta Quest 3S:
    ///   - Stage/Floor-level OVRCameraRig + OVRPassthroughLayer Underlay
    ///   - Free 6DoF Grabbable + Floor-Slidable Sketch Quad with 4 Corner Handles
    ///   - Grabbable & [Y]-Summonable High-Contrast Studio Palette UI
    ///   - Dual-Mode Lock (Room OVRSpatialAnchor + Moving-Canvas Left Controller Tracker)
    /// </summary>
    public static class CanvasTraceSceneBuilder
    {
        public const string SceneOutputPath = "Assets/Scenes/CanvasTraceMain.unity";

        [MenuItem("CanvasTrace/1. Configure Quest 3S Project Settings", priority = 10)]
        public static void ConfigureQuestProjectSettings()
        {
            ApplyQuestSettingsInternal();
            EditorUtility.DisplayDialog(
                "CanvasTrace Quest 3S Settings",
                "Configured Quest 3S Android ARM64, GameActivity, Local Wi-Fi HTTP Sync (InsecureHttpOption.AlwaysAllowed), Passthrough, and Spatial Anchors!",
                "OK");
        }

        public static void ApplyQuestSettingsInternal()
        {
            PlayerSettings.companyName = "CanvasTrace";
            PlayerSettings.productName = "CanvasTrace";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "com.canvastrace.quest3s");
            PlayerSettings.macOS.microphoneUsageDescription = "Microphone is not used by CanvasTrace.";

            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.insecureHttpOption = InsecureHttpOption.AlwaysAllowed; // Essential for local Wi-Fi http://192.168.x.x:8787!
            PlayerSettings.Android.minSdkVersion = (AndroidSdkVersions)32;
            PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevelAuto;
            PlayerSettings.Android.androidTVCompatibility = false;
            PlayerSettings.Android.applicationEntry = AndroidApplicationEntry.GameActivity;
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;

            BakeCurrentMacWifiIpIntoResources();
            EnsureShaderIncludedInBuild("CanvasTrace/SketchContourOverlay");
            AssetDatabase.SaveAssets();
        }

        public static void BakeCurrentMacWifiIpIntoResources()
        {
            string bestIp = DetectMacWifiIpv4();
            if (string.IsNullOrEmpty(bestIp)) return;

            Directory.CreateDirectory("Assets/Resources");
            string json = "{\n  \"defaultServerUrl\": \"http://" + bestIp + ":8787\"\n}\n";
            File.WriteAllText("Assets/Resources/CompanionBuildInfo.json", json);
            AssetDatabase.ImportAsset("Assets/Resources/CompanionBuildInfo.json");
            Debug.Log($"[CanvasTrace] Baked Mac Wi-Fi URL into APK: http://{bestIp}:8787");
        }

        private static string DetectMacWifiIpv4()
        {
            string fallback = null;
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    string name = ni.Name ?? string.Empty;
                    if (name.StartsWith("utun", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("tun", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("lo", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("awdl", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("llw", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("bridge", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    foreach (UnicastIPAddressInformation addr in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (addr.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string ip = addr.Address.ToString();
                        if (ip.StartsWith("127.") || ip.StartsWith("169.254.")) continue;
                        if (addr.IPv4Mask != null && addr.IPv4Mask.ToString() == "255.255.255.255") continue;

                        if (name.Equals("en0", StringComparison.OrdinalIgnoreCase))
                        {
                            return ip;
                        }
                        if (fallback == null) fallback = ip;
                    }
                }
            }
            catch { /* ignore */ }
            return fallback;
        }

        [MenuItem("CanvasTrace/2. Build Complete Passthrough Scene", priority = 20)]
        public static void BuildCompletePassthroughScene()
        {
            BuildSceneInternal(showCompletionDialog: true);
        }

        public static void BuildSceneInternal(bool showCompletionDialog)
        {
            BakeCurrentMacWifiIpIntoResources();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            RenderSettings.skybox = null;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = Color.white;

            // 1. Instantiate OVRCameraRig configured for Floor/Stage Tracking & Passthrough Underlay
            InstantiateOvrCameraRig(
                out Transform centerEye,
                out Transform leftHandAnchor,
                out Transform rightHandAnchor);

            Camera mainCam = centerEye.GetComponent<Camera>();
            if (mainCam == null) mainCam = centerEye.gameObject.AddComponent<Camera>();
            mainCam.tag = "MainCamera";
            mainCam.clearFlags = CameraClearFlags.SolidColor;
            mainCam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            mainCam.nearClipPlane = 0.02f;

            var tipGo = new GameObject("RightControllerCalibrationTip");
            tipGo.transform.SetParent(rightHandAnchor, false);
            tipGo.transform.localPosition = new Vector3(0f, -0.01f, 0.045f);

            // 2. Create Floor-Ready Sketch Canvas Overlay Quad (with BoxCollider for 6DoF Grip grabbing)
            var quadGo = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quadGo.name = "SketchCanvasOverlayQuad";
            quadGo.transform.position = new Vector3(0f, 0.012f, 0.50f);
            quadGo.transform.rotation = Quaternion.LookRotation(Vector3.down, Vector3.forward); // Flat on floor by default!
            quadGo.transform.localScale = new Vector3(0.44f, 0.55f, 1f);
            UnityEngine.Object.DestroyImmediate(quadGo.GetComponent<Collider>());
            var quadBox = quadGo.AddComponent<BoxCollider>();
            quadBox.size = new Vector3(1.04f, 1.04f, 0.04f);

            var quadRenderer = quadGo.GetComponent<MeshRenderer>();
            Shader contourShader = Shader.Find("CanvasTrace/SketchContourOverlay");
            if (contourShader != null)
            {
                var mat = new Material(contourShader);
                Directory.CreateDirectory("Assets/Materials");
                AssetDatabase.DeleteAsset("Assets/Materials/SketchContourOverlay.mat");
                AssetDatabase.CreateAsset(mat, "Assets/Materials/SketchContourOverlay.mat");
                quadRenderer.sharedMaterial = mat;
            }

            // 3. Create Core Systems
            var systemsGo = new GameObject("CanvasTraceSystems");
            var mapper = systemsGo.AddComponent<CanvasSurfaceMapper>();
            mapper.ConfigureAnchors(quadGo.transform, leftHandAnchor, rightHandAnchor, tipGo.transform);

            var locker = systemsGo.AddComponent<CanvasLockController>();
            var syncClient = systemsGo.AddComponent<CompanionSyncClient>();
            var localLoader = systemsGo.AddComponent<QuestLocalImageLoader>();
            var appManager = systemsGo.AddComponent<CanvasTraceAppManager>();

            // 4. Build Grabbable High-Contrast Studio Palette UI & Overhead Lock Status Banner
            GameObject paletteRoot = BuildWorldSpaceStudioPalette(
                appManager,
                out Canvas paletteCanvas,
                out BoxCollider dragHeaderCollider,
                out Text statusLabel,
                out Text calibLabel,
                out Text modeBtnLabel,
                out Text passthroughBtnLabel,
                out Slider opacitySlider,
                out Slider thicknessSlider,
                out Slider noiseSlider,
                out Slider detailSlider);

            GameObject lockedBannerRoot = BuildOverheadLockedBanner(out Text lockedBannerText);
            lockedBannerRoot.SetActive(false);

            // 5. Add Laser UI Interactor with Reticle & Header Drag Support
            var laserGo = new GameObject("RightControllerLaserUI");
            laserGo.transform.SetParent(rightHandAnchor, false);
            var laser = laserGo.AddComponent<QuestLaserUIInteractor>();
            laser.Configure(rightHandAnchor, paletteCanvas, dragHeaderCollider);

            var allPaletteColliders = paletteRoot.GetComponentsInChildren<Collider>(includeInactive: true);
            locker.ConfigureReferences(
                quadGo.transform,
                leftHandAnchor,
                tipGo.transform,
                mapper,
                paletteRoot,
                allPaletteColliders);

            appManager.AssignSceneReferences(
                centerEye,
                quadRenderer,
                mapper,
                locker,
                syncClient,
                localLoader,
                laser,
                paletteRoot,
                lockedBannerRoot,
                statusLabel,
                calibLabel,
                modeBtnLabel,
                passthroughBtnLabel,
                lockedBannerText,
                opacitySlider,
                thicknessSlider,
                noiseSlider,
                detailSlider);

            Directory.CreateDirectory("Assets/Scenes");
            EditorSceneManager.SaveScene(scene, SceneOutputPath);

            EditorBuildSettings.scenes = new[]
            {
                new EditorBuildSettingsScene(SceneOutputPath, true)
            };

            AssetDatabase.SaveAssets();
            Debug.Log("[CanvasTrace] v2 Passthrough Scene built and saved to " + SceneOutputPath);

            if (showCompletionDialog)
            {
                EditorUtility.DisplayDialog(
                    "CanvasTrace v2 Scene Ready",
                    $"Built '{SceneOutputPath}' with 6DoF Floor/Free Grab, Two-Hand Zoom/Spin, Moving-Canvas Tracker, and Fixed Wi-Fi Sync!",
                    "Awesome");
            }
        }

        private static GameObject InstantiateOvrCameraRig(
            out Transform centerEye,
            out Transform leftHand,
            out Transform rightHand)
        {
            string[] guids = AssetDatabase.FindAssets("OVRCameraRig t:Prefab");
            if (guids.Length > 0)
            {
                string prefabPath = AssetDatabase.GUIDToAssetPath(guids[0]);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                if (prefab != null)
                {
                    var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                    instance.name = "OVRCameraRig";

                    var ovrManager = instance.GetComponent<OVRManager>();
                    if (ovrManager != null)
                    {
                        ovrManager.isInsightPassthroughEnabled = true;
                        ovrManager.trackingOriginType = OVRManager.TrackingOrigin.Stage; // True physical floor height y=0!
                        ovrManager.AllowRecenter = false;
                        ovrManager.shouldBoundaryVisibilityBeSuppressed = true;
                        ovrManager.launchSimultaneousHandsControllersOnStartup = true;
                    }

                    var ptLayer = instance.GetComponent<OVRPassthroughLayer>();
                    if (ptLayer == null) ptLayer = instance.AddComponent<OVRPassthroughLayer>();
                    ptLayer.overlayType = OVROverlay.OverlayType.Underlay;

                    centerEye = instance.transform.Find("TrackingSpace/CenterEyeAnchor") ?? instance.transform;
                    leftHand = instance.transform.Find("TrackingSpace/LeftHandAnchor/LeftControllerAnchor")
                               ?? instance.transform.Find("TrackingSpace/LeftHandAnchor")
                               ?? instance.transform;
                    rightHand = instance.transform.Find("TrackingSpace/RightHandAnchor/RightControllerAnchor")
                                ?? instance.transform.Find("TrackingSpace/RightHandAnchor")
                                ?? instance.transform;
                    return instance;
                }
            }

            var root = new GameObject("XRCameraRig_Fallback");
            var eyeGo = new GameObject("CenterEyeAnchor");
            eyeGo.transform.SetParent(root.transform, false);
            var lGo = new GameObject("LeftHandAnchor");
            lGo.transform.SetParent(root.transform, false);
            var rGo = new GameObject("RightHandAnchor");
            rGo.transform.SetParent(root.transform, false);
            centerEye = eyeGo.transform;
            leftHand = lGo.transform;
            rightHand = rGo.transform;
            return root;
        }

        private static GameObject BuildWorldSpaceStudioPalette(
            CanvasTraceAppManager appManager,
            out Canvas canvas,
            out BoxCollider dragHeaderCollider,
            out Text statusText,
            out Text calibText,
            out Text modeBtnLabel,
            out Text passthroughBtnLabel,
            out Slider opacitySlider,
            out Slider thicknessSlider,
            out Slider noiseSlider,
            out Slider detailSlider)
        {
            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf")
                        ?? Resources.GetBuiltinResource<Font>("Arial.ttf");

            var root = new GameObject("CanvasTraceStudioPalette");
            root.transform.position = new Vector3(-0.28f, 0.95f, 0.55f);
            root.transform.rotation = Quaternion.Euler(18f, -18f, 0f);
            root.transform.localScale = Vector3.one * 0.00064f;

            canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            var scaler = root.AddComponent<CanvasScaler>();
            scaler.dynamicPixelsPerUnit = 2.5f;
            root.AddComponent<GraphicRaycaster>();

            var rootRect = root.GetComponent<RectTransform>();
            rootRect.sizeDelta = new Vector2(620f, 940f);

            var bg = root.AddComponent<Image>();
            bg.color = new Color(0.06f, 0.09f, 0.14f, 0.95f);

            // Top Grabbable Header Bar (Point + Hold Trigger to drag menu anywhere!)
            var headerGo = new GameObject("GrabHeaderBar");
            headerGo.transform.SetParent(root.transform, false);
            var headerRt = headerGo.AddComponent<RectTransform>();
            headerRt.anchoredPosition = new Vector2(0f, 434f);
            headerRt.sizeDelta = new Vector2(596f, 50f);
            var headerImg = headerGo.AddComponent<Image>();
            headerImg.color = new Color(0.11f, 0.22f, 0.34f, 1f);
            dragHeaderCollider = headerGo.AddComponent<BoxCollider>();
            dragHeaderCollider.size = new Vector3(596f, 50f, 14f);

            CreateLabel(
                headerGo.transform,
                font,
                ":::  CANVASTRACE STUDIO  •  DRAG BAR TO MOVE  •  [Y] SUMMON  :::",
                Vector2.zero,
                new Vector2(580f, 44f),
                16,
                FontStyle.Bold,
                new Color(0.35f, 0.94f, 1f));

            statusText = CreateLabel(
                root.transform,
                font,
                "Connecting to Web Portal on Wi-Fi...",
                new Vector2(0f, 386f),
                new Vector2(580f, 28f),
                15,
                FontStyle.Bold,
                new Color(0.55f, 1f, 0.78f));

            calibText = CreateLabel(
                root.transform,
                font,
                "1-Click [A] or Pinch Free Hand = Pure Passthrough  •  GRIP = Move  •  2 GRIPS = Zoom",
                new Vector2(0f, 354f),
                new Vector2(580f, 30f),
                13,
                FontStyle.Normal,
                new Color(1f, 0.88f, 0.50f));

            // Row 0: Prominent 1-Click Pure Passthrough Peek Button!
            var peekBtn = CreateButton(
                root.transform,
                font,
                "PEEK REAL CANVAS: Pure Passthrough ([A] or Free-Hand Pinch)",
                new Vector2(0f, 304f),
                new Vector2(566f, 48f),
                new Color(0.08f, 0.62f, 0.54f),
                out passthroughBtnLabel);
            UnityEventTools.AddPersistentListener(peekBtn.onClick, appManager.OnClickTogglePurePassthrough);

            // Row 1: Photo Transfer & Source
            var syncBtn = CreateButton(root.transform, font, "Sync Web Portal Photo", new Vector2(-145f, 242f), new Vector2(276f, 46f), new Color(0.0f, 0.52f, 0.88f), out _);
            UnityEventTools.AddPersistentListener(syncBtn.onClick, appManager.OnClickSyncCompanion);

            var localBtn = CreateButton(root.transform, font, "Load Quest Photo", new Vector2(145f, 242f), new Vector2(276f, 46f), new Color(0.18f, 0.26f, 0.38f), out _);
            UnityEventTools.AddPersistentListener(localBtn.onClick, appManager.OnClickCycleQuestLocalPhoto);

            // Row 2: Floor vs Upright Quick Placement
            var floorBtn = CreateButton(root.transform, font, "Place Flat on Floor [X]", new Vector2(-145f, 184f), new Vector2(276f, 46f), new Color(0.14f, 0.48f, 0.38f), out _);
            UnityEventTools.AddPersistentListener(floorBtn.onClick, appManager.OnClickPlaceFlatOnFloor);

            var uprightBtn = CreateButton(root.transform, font, "Place Upright (Easel)", new Vector2(145f, 184f), new Vector2(276f, 46f), new Color(0.18f, 0.26f, 0.38f), out _);
            UnityEventTools.AddPersistentListener(uprightBtn.onClick, appManager.OnClickSummonUpright);

            // Row 3: Drag Mode Toggle & 3-Corner Touch Snap
            var modeBtn = CreateButton(root.transform, font, "Drag Mode: FLOOR SLIDE", new Vector2(-145f, 126f), new Vector2(276f, 46f), new Color(0.24f, 0.32f, 0.48f), out modeBtnLabel);
            UnityEventTools.AddPersistentListener(modeBtn.onClick, appManager.OnClickToggleFloorOrFree3D);

            var map3Btn = CreateButton(root.transform, font, "3-Corner Touch Snap", new Vector2(145f, 126f), new Vector2(276f, 46f), new Color(0.24f, 0.32f, 0.48f), out _);
            UnityEventTools.AddPersistentListener(map3Btn.onClick, appManager.OnClickStartThreeCornerMap);

            // Sliders (including new Razor Hairline Thickness!)
            opacitySlider = CreateLabeledSlider(root.transform, font, "Sketch Opacity", new Vector2(0f, 60f), 0.08f, 1.0f, 0.85f);
            thicknessSlider = CreateLabeledSlider(root.transform, font, "Projected Line Thickness (Left = Razor Hairline)", new Vector2(0f, -2f), 0.15f, 1.4f, 0.45f);
            noiseSlider = CreateLabeledSlider(root.transform, font, "Noise Smoothing (Quest Photo)", new Vector2(0f, -64f), 0.3f, 4.5f, 1.6f);
            detailSlider = CreateLabeledSlider(root.transform, font, "Edge Detail Sensitivity", new Vector2(0f, -126f), 0.05f, 0.95f, 0.55f);

            // Row 4: Line Color, Grid, Mirror, Auto-Blink
            var colorBtn = CreateButton(root.transform, font, "Line Color", new Vector2(-214f, -196f), new Vector2(134f, 42f), new Color(0.18f, 0.24f, 0.35f), out _);
            UnityEventTools.AddPersistentListener(colorBtn.onClick, appManager.OnClickCycleLineColor);

            var gridBtn = CreateButton(root.transform, font, "Grid 3x3/4x4", new Vector2(-71f, -196f), new Vector2(134f, 42f), new Color(0.18f, 0.24f, 0.35f), out _);
            UnityEventTools.AddPersistentListener(gridBtn.onClick, appManager.OnClickCycleGrid);

            var flipBtn = CreateButton(root.transform, font, "Mirror X", new Vector2(71f, -196f), new Vector2(134f, 42f), new Color(0.18f, 0.24f, 0.35f), out _);
            UnityEventTools.AddPersistentListener(flipBtn.onClick, appManager.OnClickFlipHorizontal);

            var blinkBtn = CreateButton(root.transform, font, "Auto-Blink", new Vector2(214f, -196f), new Vector2(134f, 42f), new Color(0.18f, 0.24f, 0.35f), out _);
            UnityEventTools.AddPersistentListener(blinkBtn.onClick, appManager.OnClickToggleBlinkCheck);

            // Row 5: Dual Lock Modes!
            var lockRoomBtn = CreateButton(
                root.transform,
                font,
                "LOCK TO FLOOR / ROOM (Walk Around Freely)",
                new Vector2(0f, -268f),
                new Vector2(566f, 54f),
                new Color(0.88f, 0.26f, 0.40f),
                out _);
            UnityEventTools.AddPersistentListener(lockRoomBtn.onClick, appManager.OnClickLockRoomSpace);

            var lockMovingBtn = CreateButton(
                root.transform,
                font,
                "LOCK + FOLLOW MOVING CANVAS (Rest L-Controller on Canvas)",
                new Vector2(0f, -334f),
                new Vector2(566f, 54f),
                new Color(0.55f, 0.26f, 0.86f),
                out _);
            UnityEventTools.AddPersistentListener(lockMovingBtn.onClick, appManager.OnClickLockMovingCanvasTracker);

            return root;
        }

        private static GameObject BuildOverheadLockedBanner(out Text bannerText)
        {
            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf")
                        ?? Resources.GetBuiltinResource<Font>("Arial.ttf");

            var root = new GameObject("LockedOverheadBanner");
            root.transform.localScale = Vector3.one * 0.00052f;
            var canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;

            var rt = root.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(820f, 56f);

            var bg = root.AddComponent<Image>();
            bg.color = new Color(0.05f, 0.08f, 0.13f, 0.88f);

            bannerText = CreateLabel(
                root.transform,
                font,
                "LOCKED  •  Hold [B]/[Y] Unlock  •  [A] Blink  •  Moved Canvas? R-Grip + Trigger Top Corners",
                Vector2.zero,
                new Vector2(800f, 48f),
                17,
                FontStyle.Bold,
                new Color(0.25f, 1f, 0.68f));

            return root;
        }

        private static Text CreateLabel(
            Transform parent,
            Font font,
            string content,
            Vector2 anchoredPos,
            Vector2 size,
            int fontSize,
            FontStyle style,
            Color color)
        {
            var go = new GameObject("Label");
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            var txt = go.AddComponent<Text>();
            txt.font = font;
            txt.text = content;
            txt.fontSize = fontSize;
            txt.fontStyle = style;
            txt.color = color;
            txt.alignment = TextAnchor.MiddleCenter;
            return txt;
        }

        private static Button CreateButton(
            Transform parent,
            Font font,
            string caption,
            Vector2 anchoredPos,
            Vector2 size,
            Color bgColor,
            out Text buttonLabel)
        {
            var go = new GameObject("Btn_" + caption);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;

            var img = go.AddComponent<Image>();
            img.color = bgColor;

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;

            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3(size.x, size.y, 12f);

            buttonLabel = CreateLabel(go.transform, font, caption, Vector2.zero, size - new Vector2(12f, 4f), 16, FontStyle.Bold, Color.white);
            return btn;
        }

        private static Slider CreateLabeledSlider(
            Transform parent,
            Font font,
            string title,
            Vector2 anchoredPos,
            float min,
            float max,
            float initial)
        {
            var container = new GameObject("Slider_" + title);
            container.transform.SetParent(parent, false);
            var rt = container.AddComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = new Vector2(560f, 52f);

            CreateLabel(container.transform, font, title, new Vector2(0f, 15f), new Vector2(560f, 22f), 15, FontStyle.Normal, new Color(0.85f, 0.90f, 0.98f));

            var trackGo = new GameObject("Track");
            trackGo.transform.SetParent(container.transform, false);
            var trackRt = trackGo.AddComponent<RectTransform>();
            trackRt.anchoredPosition = new Vector2(0f, -10f);
            trackRt.sizeDelta = new Vector2(540f, 22f);
            var trackImg = trackGo.AddComponent<Image>();
            trackImg.color = new Color(0.15f, 0.22f, 0.33f, 1f);

            var fillArea = new GameObject("FillArea");
            fillArea.transform.SetParent(trackGo.transform, false);
            var fillAreaRt = fillArea.AddComponent<RectTransform>();
            fillAreaRt.anchorMin = Vector2.zero;
            fillAreaRt.anchorMax = Vector2.one;
            fillAreaRt.sizeDelta = Vector2.zero;

            var fill = new GameObject("Fill");
            fill.transform.SetParent(fillArea.transform, false);
            var fillRt = fill.AddComponent<RectTransform>();
            fillRt.sizeDelta = Vector2.zero;
            var fillImg = fill.AddComponent<Image>();
            fillImg.color = new Color(0f, 0.84f, 1f, 1f);

            var slider = trackGo.AddComponent<Slider>();
            slider.fillRect = fillRt;
            slider.minValue = min;
            slider.maxValue = max;
            slider.value = initial;

            var col = trackGo.AddComponent<BoxCollider>();
            col.size = new Vector3(540f, 32f, 12f);

            return slider;
        }

        private static void EnsureShaderIncludedInBuild(string shaderName)
        {
            Shader shader = Shader.Find(shaderName);
            if (shader == null) return;

            var graphicsSettingsObj = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset").FirstOrDefault();
            if (graphicsSettingsObj == null) return;

            var so = new SerializedObject(graphicsSettingsObj);
            var arrayProp = so.FindProperty("m_AlwaysIncludedShaders");
            if (arrayProp == null) return;

            for (int i = 0; i < arrayProp.arraySize; i++)
            {
                if (arrayProp.GetArrayElementAtIndex(i).objectReferenceValue == shader)
                {
                    return;
                }
            }

            int idx = arrayProp.arraySize;
            arrayProp.InsertArrayElementAtIndex(idx);
            arrayProp.GetArrayElementAtIndex(idx).objectReferenceValue = shader;
            so.ApplyModifiedProperties();
        }
    }
}
#endif
