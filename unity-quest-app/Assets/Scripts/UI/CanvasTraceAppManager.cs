using System.Collections;
using CanvasTrace.Core;
using CanvasTrace.Networking;
using UnityEngine;
using UnityEngine.UI;

namespace CanvasTrace.UI
{
    /// <summary>
    /// Orchestrates the Quest 3S Passthrough Sketch Overlay, Hairline Thickness Control,
    /// One-Click + One-Gesture Pure Passthrough Peek, Wi-Fi Companion Sync, and Dual-Mode Lock.
    /// </summary>
    public class CanvasTraceAppManager : MonoBehaviour
    {
        private static readonly int PropMainTex = Shader.PropertyToID("_MainTex");
        private static readonly int PropLineTint = Shader.PropertyToID("_LineTint");
        private static readonly int PropOpacity = Shader.PropertyToID("_Opacity");
        private static readonly int PropLineThickness = Shader.PropertyToID("_LineThickness");
        private static readonly int PropUseOnDevice = Shader.PropertyToID("_UseOnDeviceFilter");
        private static readonly int PropNoiseSmoothing = Shader.PropertyToID("_NoiseSmoothing");
        private static readonly int PropEdgeThreshold = Shader.PropertyToID("_EdgeThreshold");
        private static readonly int PropFlipX = Shader.PropertyToID("_FlipX");
        private static readonly int PropGridDivisions = Shader.PropertyToID("_GridDivisions");

        [Header("Scene Components")]
        [SerializeField] private Transform centerEyeAnchor;
        [SerializeField] private MeshRenderer sketchQuadRenderer;
        [SerializeField] private CanvasSurfaceMapper surfaceMapper;
        [SerializeField] private CanvasLockController lockController;
        [SerializeField] private CompanionSyncClient syncClient;
        [SerializeField] private QuestLocalImageLoader localImageLoader;
        [SerializeField] private QuestLaserUIInteractor laserInteractor;

        [Header("World-Space UI Bindings")]
        [SerializeField] private GameObject unlockedPaletteRoot;
        [SerializeField] private GameObject lockedStatusBannerRoot;
        [SerializeField] private Text statusLabel;
        [SerializeField] private Text calibrationInstructionLabel;
        [SerializeField] private Text placementModeBtnLabel;
        [SerializeField] private Text passthroughBtnLabel;
        [SerializeField] private Text lockedBannerLabel;
        [SerializeField] private Slider opacitySlider;
        [SerializeField] private Slider lineThicknessSlider;
        [SerializeField] private Slider noiseSmoothingSlider;
        [SerializeField] private Slider detailSlider;

        private Material _sketchMaterial;
        private int _colorPresetIndex;
        private int _gridPresetIndex = 0; // Default Grid Off so canvas lines stay ultra-clean!
        private bool _flipX;
        private string _lockedBaseText = "LOCKED";

        private readonly Color[] _passthroughLineColors =
        {
            new Color(0.00f, 0.94f, 1.00f, 1f), // High-Vis Cyan (best over white canvas)
            new Color(1.00f, 0.16f, 0.52f, 1f), // High-Vis Magenta
            new Color(0.06f, 0.91f, 0.47f, 1f), // Emerald Green
            new Color(1.00f, 0.72f, 0.00f, 1f), // Warm Amber
            new Color(0.08f, 0.08f, 0.08f, 1f), // Dark Charcoal
            new Color(1.00f, 1.00f, 1.00f, 1f)  // Chalk White
        };

        public void AssignSceneReferences(
            Transform eyeAnchor,
            MeshRenderer quadRenderer,
            CanvasSurfaceMapper mapper,
            CanvasLockController locker,
            CompanionSyncClient sync,
            QuestLocalImageLoader loader,
            QuestLaserUIInteractor laser,
            GameObject paletteRoot,
            GameObject lockedBanner,
            Text statusTxt,
            Text calibTxt,
            Text modeBtnTxt,
            Text passthroughBtnTxt,
            Text lockBannerTxt,
            Slider opacitySld,
            Slider thicknessSld,
            Slider noiseSld,
            Slider detailSld)
        {
            centerEyeAnchor = eyeAnchor;
            sketchQuadRenderer = quadRenderer;
            surfaceMapper = mapper;
            lockController = locker;
            syncClient = sync;
            localImageLoader = loader;
            laserInteractor = laser;
            unlockedPaletteRoot = paletteRoot;
            lockedStatusBannerRoot = lockedBanner;
            statusLabel = statusTxt;
            calibrationInstructionLabel = calibTxt;
            placementModeBtnLabel = modeBtnTxt;
            passthroughBtnLabel = passthroughBtnTxt;
            lockedBannerLabel = lockBannerTxt;
            opacitySlider = opacitySld;
            lineThicknessSlider = thicknessSld;
            noiseSmoothingSlider = noiseSld;
            detailSlider = detailSld;
        }

        private IEnumerator Start()
        {
            EnsurePassthroughAndFloorOrigin();
            InitializeMaterialAndStarterSketch();
            BindEvents();
            ApplyGridPreset(_gridPresetIndex);

            for (int i = 0; i < 12; i++) yield return null;

            if (lockController == null || !lockController.IsLocked)
            {
                if (surfaceMapper != null && centerEyeAnchor != null)
                {
                    surfaceMapper.PlaceFlatOnFloor(centerEyeAnchor, 0.44f);
                }
                SummonPaletteToView();
            }
        }

        private void Update()
        {
            if ((lockController == null || !lockController.IsLocked) &&
                OVRInput.GetDown(OVRInput.Button.Two, OVRInput.Controller.LTouch))
            {
                SummonPaletteToView();
            }
        }

        public void SummonPaletteToView()
        {
            if (unlockedPaletteRoot == null || centerEyeAnchor == null) return;

            Vector3 gaze = centerEyeAnchor.forward;
            Vector3 flatRight = Vector3.ProjectOnPlane(centerEyeAnchor.right, Vector3.up).normalized;
            if (flatRight.sqrMagnitude < 0.01f) flatRight = Vector3.right;

            Vector3 targetPos = centerEyeAnchor.position + gaze * 0.58f - flatRight * 0.22f;
            targetPos.y = Mathf.Max(0.32f, targetPos.y);

            Vector3 lookAway = (targetPos - centerEyeAnchor.position).normalized;
            unlockedPaletteRoot.transform.SetPositionAndRotation(targetPos, Quaternion.LookRotation(lookAway, Vector3.up));
            OVRInput.SetControllerVibration(0.15f, 0.2f, OVRInput.Controller.LTouch);
        }

        private void EnsurePassthroughAndFloorOrigin()
        {
            if (OVRManager.instance != null)
            {
                OVRManager.instance.isInsightPassthroughEnabled = true;
                OVRManager.instance.trackingOriginType = OVRManager.TrackingOrigin.Stage;
                OVRManager.instance.AllowRecenter = false;
                OVRManager.instance.shouldBoundaryVisibilityBeSuppressed = true;
                OVRManager.instance.launchSimultaneousHandsControllersOnStartup = true;
            }

            if (centerEyeAnchor != null)
            {
                var cam = centerEyeAnchor.GetComponent<Camera>();
                if (cam != null)
                {
                    cam.clearFlags = CameraClearFlags.SolidColor;
                    cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                    cam.nearClipPlane = 0.02f;
                }
            }
        }

        private void InitializeMaterialAndStarterSketch()
        {
            if (sketchQuadRenderer == null) return;

            Shader shader = Shader.Find("CanvasTrace/SketchContourOverlay");
            _sketchMaterial = shader != null
                ? new Material(shader)
                : new Material(Shader.Find("Sprites/Default"));

            sketchQuadRenderer.sharedMaterial = _sketchMaterial;
            _sketchMaterial.SetColor(PropLineTint, _passthroughLineColors[0]);
            _sketchMaterial.SetFloat(PropOpacity, 0.85f);
            _sketchMaterial.SetFloat(PropLineThickness, 0.45f); // Default Razor Hairline!
            _sketchMaterial.SetFloat(PropUseOnDevice, 0f);

            Texture2D starter = BuildStarterGuideTexture(1024, 1280);
            _sketchMaterial.SetTexture(PropMainTex, starter);
            if (surfaceMapper != null)
            {
                surfaceMapper.SetImageAspectRatio(1024f / 1280f, resizeHeightImmediately: true);
            }
        }

        private void BindEvents()
        {
            if (syncClient != null)
            {
                syncClient.OnStatusMessage += SetStatus;
                syncClient.OnSketchReceived += HandleSyncedSketchReceived;
            }

            if (surfaceMapper != null)
            {
                surfaceMapper.OnCalibrationStateChanged += HandleCalibrationStateChanged;
                surfaceMapper.OnPlacementModeChanged += HandlePlacementModeChanged;
                surfaceMapper.OnCanvasPoseUpdated += RepositionOverheadLockBanner;
            }

            if (lockController != null)
            {
                lockController.OnLockModeChanged += HandleLockModeChanged;
                lockController.OnPurePassthroughChanged += HandlePurePassthroughChanged;
                lockController.OnUnlockHoldProgressChanged += HandleUnlockProgress;
                lockController.OnLockedHintMessage += HandleLockedHintMessage;
            }

            if (opacitySlider != null) opacitySlider.onValueChanged.AddListener(SetOpacity);
            if (lineThicknessSlider != null) lineThicknessSlider.onValueChanged.AddListener(SetLineThickness);
            if (noiseSmoothingSlider != null) noiseSmoothingSlider.onValueChanged.AddListener(SetNoiseSmoothing);
            if (detailSlider != null) detailSlider.onValueChanged.AddListener(SetDetailSensitivity);
        }

        private void HandleSyncedSketchReceived(Texture2D tex, SyncedSketchDto dto)
        {
            if (_sketchMaterial == null || tex == null) return;
            _sketchMaterial.SetFloat(PropUseOnDevice, 0f);
            _sketchMaterial.SetTexture(PropMainTex, tex);

            float ratio = dto.aspectRatio > 0.05f ? dto.aspectRatio : (float)tex.width / Mathf.Max(1, tex.height);
            if (surfaceMapper != null && (lockController == null || !lockController.IsLocked))
            {
                surfaceMapper.SetImageAspectRatio(ratio, resizeHeightImmediately: true);
            }
            OVRInput.SetControllerVibration(0.25f, 0.4f, OVRInput.Controller.RTouch);
        }

        public void OnClickSyncCompanion()
        {
            if (syncClient != null) syncClient.DiscoverAndSyncNow();
        }

        public void OnClickCycleQuestLocalPhoto()
        {
            if (localImageLoader == null || _sketchMaterial == null) return;

            if (localImageLoader.TryLoadNextImage(out Texture2D tex, out string fileName))
            {
                _sketchMaterial.SetFloat(PropUseOnDevice, 1f);
                _sketchMaterial.SetTexture(PropMainTex, tex);
                float ratio = (float)tex.width / Mathf.Max(1, tex.height);
                if (surfaceMapper != null)
                {
                    surfaceMapper.SetImageAspectRatio(ratio, resizeHeightImmediately: true);
                }
                SetStatus($"Quest Photo: {fileName} (Hairline Filter ON)");
            }
            else
            {
                SetStatus("Drop .png/.jpg into Quest Download or Pictures folder");
            }
        }

        public void OnClickTogglePurePassthrough()
        {
            if (lockController != null)
            {
                lockController.TogglePurePassthrough();
            }
        }

        public void OnClickPlaceFlatOnFloor()
        {
            if (surfaceMapper != null && centerEyeAnchor != null)
            {
                surfaceMapper.PlaceFlatOnFloor(centerEyeAnchor, sketchQuadRenderer != null ? sketchQuadRenderer.transform.localScale.x : 0.44f);
                UpdateModeButtonText();
            }
        }

        public void OnClickSummonUpright()
        {
            if (surfaceMapper != null && centerEyeAnchor != null)
            {
                surfaceMapper.SummonInFrontOfViewer(centerEyeAnchor, sketchQuadRenderer != null ? sketchQuadRenderer.transform.localScale.x : 0.42f);
                UpdateModeButtonText();
            }
        }

        public void OnClickToggleFloorOrFree3D()
        {
            if (surfaceMapper != null)
            {
                surfaceMapper.ToggleFloorPlaneSlideMode();
                UpdateModeButtonText();
            }
        }

        private void UpdateModeButtonText()
        {
            if (placementModeBtnLabel != null && surfaceMapper != null)
            {
                placementModeBtnLabel.text = surfaceMapper.IsFloorPlaneSlideMode
                    ? "Drag Mode: FLOOR SLIDE"
                    : "Drag Mode: FREE 3D TILT";
            }
        }

        public void OnClickStartThreeCornerMap()
        {
            if (surfaceMapper == null) return;
            if (surfaceMapper.CurrentCalibrationState == CanvasSurfaceMapper.CalibrationState.Idle)
            {
                surfaceMapper.BeginThreeCornerCalibration();
            }
            else
            {
                surfaceMapper.CancelThreeCornerCalibration();
            }
        }

        public void OnClickCycleLineColor()
        {
            if (_sketchMaterial == null) return;
            _colorPresetIndex = (_colorPresetIndex + 1) % _passthroughLineColors.Length;
            _sketchMaterial.SetColor(PropLineTint, _passthroughLineColors[_colorPresetIndex]);
        }

        public void OnClickCycleGrid()
        {
            _gridPresetIndex = (_gridPresetIndex + 1) % 3;
            ApplyGridPreset(_gridPresetIndex);
        }

        private void ApplyGridPreset(int preset)
        {
            if (_sketchMaterial == null) return;
            float divs = preset == 0 ? 0f : (preset == 1 ? 3f : 4f);
            _sketchMaterial.SetFloat(PropGridDivisions, divs);
        }

        public void OnClickFlipHorizontal()
        {
            if (_sketchMaterial == null) return;
            _flipX = !_flipX;
            _sketchMaterial.SetFloat(PropFlipX, _flipX ? 1f : 0f);
        }

        public void OnClickToggleBlinkCheck()
        {
            if (lockController != null)
            {
                lockController.ToggleBlinkCheck();
                SetStatus(lockController.IsBlinkCheckActive ? "Auto-Blink ON (1.8s sketch / 1.2s real canvas)" : "Auto-Blink OFF");
            }
        }

        public void OnClickLockRoomSpace()
        {
            if (lockController != null) lockController.LockToRoomSpace();
        }

        public void OnClickLockMovingCanvasTracker()
        {
            if (lockController != null) lockController.LockToMovingCanvasTracker();
        }

        public void SetOpacity(float value)
        {
            if (_sketchMaterial != null) _sketchMaterial.SetFloat(PropOpacity, Mathf.Clamp01(value));
        }

        public void SetLineThickness(float value)
        {
            if (_sketchMaterial != null) _sketchMaterial.SetFloat(PropLineThickness, Mathf.Clamp(value, 0.15f, 1.8f));
        }

        public void SetNoiseSmoothing(float value)
        {
            if (_sketchMaterial != null) _sketchMaterial.SetFloat(PropNoiseSmoothing, Mathf.Clamp(value, 0.2f, 5.0f));
        }

        public void SetDetailSensitivity(float normalizedDetail)
        {
            if (_sketchMaterial != null)
            {
                float threshold = Mathf.Lerp(0.45f, 0.06f, Mathf.Clamp01(normalizedDetail));
                _sketchMaterial.SetFloat(PropEdgeThreshold, threshold);
            }
        }

        private void HandlePurePassthroughChanged(bool isPurePassthrough)
        {
            if (passthroughBtnLabel != null)
            {
                passthroughBtnLabel.text = isPurePassthrough
                    ? "PURE PASSTHROUGH: ON (Tap [A] / Pinch to Show Sketch)"
                    : "PEEK REAL CANVAS: Pure Passthrough ([A] or Free-Hand Pinch)";
            }

            if (lockController != null && lockController.IsLocked && lockedBannerLabel != null)
            {
                lockedBannerLabel.text = isPurePassthrough
                    ? "PURE PASSTHROUGH (Sketch Hidden)  •  Tap [A] or Pinch Free Hand to Show Sketch"
                    : _lockedBaseText;
            }
            else if (!isPurePassthrough)
            {
                SetStatus("Sketch Overlay Visible");
            }
            else
            {
                SetStatus("Pure Passthrough ON — Inspecting your real pencil drawing!");
            }
        }

        private void HandlePlacementModeChanged(string info)
        {
            UpdateModeButtonText();
            if (calibrationInstructionLabel != null) calibrationInstructionLabel.text = info;
        }

        private void HandleCalibrationStateChanged(CanvasSurfaceMapper.CalibrationState state)
        {
            if (calibrationInstructionLabel == null) return;

            switch (state)
            {
                case CanvasSurfaceMapper.CalibrationState.Idle:
                    calibrationInstructionLabel.text = "1-Click [A] or Pinch Free Hand = Pure Passthrough  •  GRIP = Move  •  2 GRIPS = Zoom";
                    break;
                case CanvasSurfaceMapper.CalibrationState.WaitingTopLeft:
                    calibrationInstructionLabel.text = "1/3: Touch Right Controller tip to TOP-LEFT canvas corner + Trigger";
                    break;
                case CanvasSurfaceMapper.CalibrationState.WaitingTopRight:
                    calibrationInstructionLabel.text = "2/3: Touch Right Controller tip to TOP-RIGHT canvas corner + Trigger";
                    break;
                case CanvasSurfaceMapper.CalibrationState.WaitingBottomLeft:
                    calibrationInstructionLabel.text = "3/3: Touch Right Controller tip to BOTTOM-LEFT canvas corner + Trigger";
                    break;
            }
        }

        private void HandleLockModeChanged(CanvasLockController.LockMode mode)
        {
            bool locked = mode != CanvasLockController.LockMode.Unlocked;

            if (syncClient != null) syncClient.SetPollingPaused(locked);
            if (laserInteractor != null) laserInteractor.SetInteractorEnabled(!locked);

            if (lockedStatusBannerRoot != null)
            {
                lockedStatusBannerRoot.SetActive(locked);
                RepositionOverheadLockBanner();
            }

            if (mode == CanvasLockController.LockMode.MovingCanvasTracker)
            {
                _lockedBaseText = "TRACKING CANVAS  •  [A] or Pinch Free Hand = Pure Passthrough  •  Hold [B] Unlock";
            }
            else if (mode == CanvasLockController.LockMode.RoomSpatialAnchor)
            {
                _lockedBaseText = "LOCKED  •  [A] or Pinch Free Hand = Pure Passthrough  •  Hold [B] Unlock";
            }

            if (lockedBannerLabel != null && locked)
            {
                lockedBannerLabel.text = _lockedBaseText;
            }

            if (!locked)
            {
                SummonPaletteToView();
                SetStatus("Unlocked — [A] or Pinch Free Hand toggles Pure Passthrough anytime.");
            }
        }

        private void HandleLockedHintMessage(string msg)
        {
            if (lockedBannerLabel == null) return;
            lockedBannerLabel.text = string.IsNullOrEmpty(msg) ? _lockedBaseText : msg;
            RepositionOverheadLockBanner();
        }

        private void HandleUnlockProgress(float progress)
        {
            if (lockedBannerLabel == null || lockController == null || !lockController.IsLocked) return;
            if (progress <= 0.02f)
            {
                lockedBannerLabel.text = lockController.IsPurePassthroughActive
                    ? "PURE PASSTHROUGH (Sketch Hidden)  •  Tap [A] or Pinch Free Hand to Show Sketch"
                    : _lockedBaseText;
            }
            else
            {
                int pct = Mathf.RoundToInt(progress * 100f);
                lockedBannerLabel.text = $"UNLOCKING... {pct}% (Keep holding B or Y)";
            }
        }

        private void RepositionOverheadLockBanner()
        {
            if (lockedStatusBannerRoot == null || sketchQuadRenderer == null) return;
            Transform qt = sketchQuadRenderer.transform;
            lockedStatusBannerRoot.transform.position = qt.position + qt.up * (qt.localScale.y * 0.5f + 0.07f) - qt.forward * 0.005f;
            lockedStatusBannerRoot.transform.rotation = qt.rotation;
        }

        private void SetStatus(string msg)
        {
            if (statusLabel != null) statusLabel.text = msg;
            Debug.Log("[CanvasTrace] " + msg);
        }

        private static Texture2D BuildStarterGuideTexture(int width, int height)
        {
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
            var pixels = new Color32[width * height];
            var clear = new Color32(0, 0, 0, 0);
            var white = new Color32(255, 255, 255, 255);

            for (int i = 0; i < pixels.Length; i++) pixels[i] = clear;

            float cx = width * 0.5f;
            float cy = height * 0.54f;
            float rx = width * 0.27f;
            float ry = height * 0.31f;

            // Single-pixel razor hairline starter guide!
            for (int deg = 0; deg < 7200; deg++)
            {
                float rad = deg * Mathf.Deg2Rad * 0.05f;
                int px = Mathf.Clamp(Mathf.RoundToInt(cx + Mathf.Cos(rad) * rx), 0, width - 1);
                int py = Mathf.Clamp(Mathf.RoundToInt(cy + Mathf.Sin(rad) * ry), 0, height - 1);
                pixels[py * width + px] = white;
            }

            int icx = Mathf.RoundToInt(cx);
            int icy = Mathf.RoundToInt(cy);
            for (int y = Mathf.RoundToInt(cy - ry * 1.15f); y <= Mathf.RoundToInt(cy + ry * 1.05f); y++)
            {
                if (y >= 0 && y < height) pixels[y * width + icx] = white;
            }
            for (int x = Mathf.RoundToInt(cx - rx * 1.05f); x <= Mathf.RoundToInt(cx + rx * 1.05f); x++)
            {
                if (x >= 0 && x < width) pixels[icy * width + x] = white;
            }

            tex.SetPixels32(pixels);
            tex.Apply();
            tex.wrapMode = TextureWrapMode.Clamp;
            return tex;
        }
    }
}
