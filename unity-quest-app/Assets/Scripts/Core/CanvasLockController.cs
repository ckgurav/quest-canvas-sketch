using System;
using System.Collections.Generic;
using UnityEngine;

namespace CanvasTrace.Core
{
    /// <summary>
    /// Dual-Mode Canvas Locking + Instant Pure Passthrough Peek (1-Click & 1-Gesture):
    ///   - ONE CLICK: Press [A] (Right Primary Button), or click Left/Right Thumbstick, or tap the UI button
    ///     to toggle Pure Passthrough (hides 100% of sketch overlay so you see only your real pencil marks).
    ///   - ONE HAND GESTURE (Zero-Controller / Pencil-Friendly): Pinch your FREE NON-PENCIL HAND
    ///     (Thumb + Index OR Thumb + Middle pinch on your Left Hand, or palm-up Middle-Finger pinch on Right Hand)
    ///     for 0.18s to toggle Pure Passthrough ON/OFF hands-free while drawing!
    /// </summary>
    public class CanvasLockController : MonoBehaviour
    {
        public enum LockMode
        {
            Unlocked,
            RoomSpatialAnchor,
            MovingCanvasTracker
        }

        private const string PrefSavedScaleX = "CanvasTrace_SavedScaleX_v2";
        private const string PrefSavedScaleY = "CanvasTrace_SavedScaleY_v2";
        private const string PrefSavedAnchorUuid = "CanvasTrace_SavedAnchorUuid_v2";

        [Header("References")]
        [SerializeField] private Transform sketchQuadRoot;
        [SerializeField] private Transform leftControllerAnchor;
        [SerializeField] private Transform rightControllerTip;
        [SerializeField] private CanvasSurfaceMapper surfaceMapper;
        [SerializeField] private GameObject unlockedControlsPanel;
        [SerializeField] private Collider[] interactiveCollidersToDisableWhenLocked;

        [Header("Unlock Safety")]
        [SerializeField] private float holdSecondsToUnlock = 1.6f;

        private LockMode _lockMode = LockMode.Unlocked;
        private float _unlockHoldTimer;
        private bool _purePassthroughActive;
        private bool _blinkCheckActive;
        private float _blinkTimer;
        private Renderer _quadRenderer;

        private OVRSpatialAnchor _activeSpatialAnchor;

        // Moving-Canvas Tracker (Left Controller rigid offset)
        private Vector3 _localPosFromLeftTracker;
        private Quaternion _localRotFromLeftTracker;
        private Vector3 _smoothedTrackerPos;
        private Quaternion _smoothedTrackerRot;

        // Bare-Hand Gesture Detection State (works even while holding a pencil in the other hand!)
        private OVRPlugin.HandState _leftHandState;
        private OVRPlugin.HandState _rightHandState;
        private float _gesturePinchHoldTimer;
        private bool _gestureTriggeredThisPinch;
        private float _gestureCooldownTimer;

        // Instant 2-Tap Recalibrate while locked
        private bool _waitingSecondRecalibCorner;
        private Vector3 _recalibFirstCorner;
        private float _recalibTimeoutTimer;
        private GameObject _recalibFirstDot;

        public bool IsLocked => _lockMode != LockMode.Unlocked;
        public LockMode CurrentLockMode => _lockMode;
        public float UnlockHoldProgress => Mathf.Clamp01(_unlockHoldTimer / Mathf.Max(0.1f, holdSecondsToUnlock));
        public bool IsPurePassthroughActive => _purePassthroughActive;
        public bool IsBlinkCheckActive => _blinkCheckActive;

        public event Action<LockMode> OnLockModeChanged;
        public event Action<bool> OnPurePassthroughChanged;
        public event Action<float> OnUnlockHoldProgressChanged;
        public event Action<string> OnLockedHintMessage;

        public void ConfigureReferences(
            Transform quadRoot,
            Transform leftTracker,
            Transform rightTip,
            CanvasSurfaceMapper mapper,
            GameObject controlsPanel,
            Collider[] collidersToDisable)
        {
            sketchQuadRoot = quadRoot;
            leftControllerAnchor = leftTracker;
            rightControllerTip = rightTip;
            surfaceMapper = mapper;
            unlockedControlsPanel = controlsPanel;
            interactiveCollidersToDisableWhenLocked = collidersToDisable;
            if (sketchQuadRoot != null)
            {
                _quadRenderer = sketchQuadRoot.GetComponentInChildren<Renderer>();
            }
        }

        private void Awake()
        {
            if (sketchQuadRoot != null)
            {
                _quadRenderer = sketchQuadRoot.GetComponentInChildren<Renderer>();
            }

            _recalibFirstDot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _recalibFirstDot.name = "LockedRecalibCornerDot";
            _recalibFirstDot.transform.localScale = Vector3.one * 0.014f;
            Destroy(_recalibFirstDot.GetComponent<Collider>());
            _recalibFirstDot.GetComponent<Renderer>().sharedMaterial =
                new Material(Shader.Find("Sprites/Default")) { color = new Color(1f, 0.85f, 0.1f, 1f) };
            _recalibFirstDot.SetActive(false);
        }

        private void Start()
        {
            // Enable Quest 3S Simultaneous Hands + Controllers so hand pinch gestures work even if a controller is nearby!
            try
            {
                OVRInput.EnableSimultaneousHandsAndControllers();
            }
            catch { /* Supported on Quest OS v62+; safe no-op in Editor */ }

            TryRestoreSavedSpatialAnchor();
        }

        private void Update()
        {
            HandleOneClickAndOneGesturePassthrough();
            UpdateQuadVisibility();

            if (_lockMode == LockMode.Unlocked) return;

            if (_lockMode == LockMode.MovingCanvasTracker)
            {
                UpdateMovingCanvasTrackerFollow();
            }

            HandleQuickTwoTapRecalibrationWhileLocked();
            HandleHardwareUnlockHold();
        }

        /// <summary>
        /// Toggles 100% Pure Passthrough ON/OFF (hides/shows the projected sketch cleanly so you can see what you drew).
        /// </summary>
        public void TogglePurePassthrough()
        {
            SetPurePassthrough(!_purePassthroughActive);
        }

        public void SetPurePassthrough(bool purePassthrough)
        {
            _purePassthroughActive = purePassthrough;
            if (_purePassthroughActive)
            {
                _blinkCheckActive = false;
            }

            UpdateQuadVisibility();
            OVRInput.SetControllerVibration(0.18f, 0.25f, OVRInput.Controller.RTouch);
            OVRInput.SetControllerVibration(0.18f, 0.25f, OVRInput.Controller.LTouch);
            Invoke(nameof(StopShortHaptic), 0.05f);

            OnPurePassthroughChanged?.Invoke(_purePassthroughActive);
        }

        private void StopShortHaptic()
        {
            OVRInput.SetControllerVibration(0f, 0f, OVRInput.Controller.RTouch);
            OVRInput.SetControllerVibration(0f, 0f, OVRInput.Controller.LTouch);
        }

        private void HandleOneClickAndOneGesturePassthrough()
        {
            if (_gestureCooldownTimer > 0f)
            {
                _gestureCooldownTimer -= Time.deltaTime;
            }

            // 1. ONE-CLICK HARDWARE SHORTCUTS (works whether locked or unlocked!):
            //    - Press [A] button on Right Controller (Primary Button)
            //    - OR click either Thumbstick (L3 / R3) — super easy to tap on a controller resting beside your canvas!
            bool aButtonClicked = OVRInput.GetDown(OVRInput.Button.One, OVRInput.Controller.RTouch);
            bool stickClicked =
                OVRInput.GetDown(OVRInput.Button.PrimaryThumbstick, OVRInput.Controller.LTouch) ||
                OVRInput.GetDown(OVRInput.Button.PrimaryThumbstick, OVRInput.Controller.RTouch);

            if (aButtonClicked || stickClicked)
            {
                TogglePurePassthrough();
                _gestureCooldownTimer = 0.35f;
                return;
            }

            // 2. ONE-GESTURE BARE-HAND TOGGLE (Pencil-Safe!):
            //    - Left Hand (free non-pencil hand): Pinch Thumb + Index OR Thumb + Middle (palm open/up, not holding controller).
            //    - Right Hand: Pinch Thumb + Ring/Middle while palm faces toward headset (avoids false triggers from pencil grip,
            //      because holding a pencil pinches Thumb + Index facing downward toward the canvas!).
            bool gesturePinchingNow = CheckPencilSafeHandGesture();
            if (gesturePinchingNow && _gestureCooldownTimer <= 0f)
            {
                _gesturePinchHoldTimer += Time.deltaTime;
                if (!_gestureTriggeredThisPinch && _gesturePinchHoldTimer >= 0.18f)
                {
                    _gestureTriggeredThisPinch = true;
                    _gestureCooldownTimer = 0.45f;
                    TogglePurePassthrough();
                }
            }
            else
            {
                _gesturePinchHoldTimer = 0f;
                if (!gesturePinchingNow)
                {
                    _gestureTriggeredThisPinch = false;
                }
            }
        }

        private bool CheckPencilSafeHandGesture()
        {
            // Check Left Hand (Free Hand): Index or Middle pinch when not gripping a controller
            if (OVRInput.GetControllerIsInHandState(OVRInput.Hand.HandLeft) != OVRInput.ControllerInHandState.ControllerInHand &&
                OVRPlugin.GetHandState(OVRPlugin.Step.Render, OVRPlugin.Hand.HandLeft, ref _leftHandState))
            {
                bool tracked = (_leftHandState.Status & OVRPlugin.HandStatus.HandTracked) != 0;
                bool sysGesture = (_leftHandState.Status & OVRPlugin.HandStatus.SystemGestureInProgress) != 0;
                bool highConf = _leftHandState.HandConfidence == OVRPlugin.TrackingConfidence.High;

                if (tracked && highConf && !sysGesture && _leftHandState.PinchStrength != null &&
                    _leftHandState.PinchStrength.Length >= 3)
                {
                    float indexPinch = _leftHandState.PinchStrength[(int)OVRPlugin.HandFinger.Index];
                    float middlePinch = _leftHandState.PinchStrength[(int)OVRPlugin.HandFinger.Middle];
                    if (indexPinch > 0.86f || middlePinch > 0.86f)
                    {
                        return true;
                    }
                }
            }

            // Check Right Hand: Middle-finger pinch ONLY when hand is raised/turned away from pencil-drawing pose
            if (OVRInput.GetControllerIsInHandState(OVRInput.Hand.HandRight) != OVRInput.ControllerInHandState.ControllerInHand &&
                OVRPlugin.GetHandState(OVRPlugin.Step.Render, OVRPlugin.Hand.HandRight, ref _rightHandState))
            {
                bool tracked = (_rightHandState.Status & OVRPlugin.HandStatus.HandTracked) != 0;
                bool sysGesture = (_rightHandState.Status & OVRPlugin.HandStatus.SystemGestureInProgress) != 0;
                bool highConf = _rightHandState.HandConfidence == OVRPlugin.TrackingConfidence.High;

                if (tracked && highConf && !sysGesture && _rightHandState.PinchStrength != null &&
                    _rightHandState.PinchStrength.Length >= 4)
                {
                    // Require Middle finger pinch (>0.88) while Index is NOT pinched (<0.35) so holding a pencil never triggers it!
                    float indexPinch = _rightHandState.PinchStrength[(int)OVRPlugin.HandFinger.Index];
                    float middlePinch = _rightHandState.PinchStrength[(int)OVRPlugin.HandFinger.Middle];
                    if (middlePinch > 0.88f && indexPinch < 0.35f)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void UpdateQuadVisibility()
        {
            if (_quadRenderer == null) return;

            if (_purePassthroughActive)
            {
                _quadRenderer.enabled = false;
                return;
            }

            if (_blinkCheckActive)
            {
                _blinkTimer += Time.deltaTime;
                const float onDuration = 1.8f;
                const float offDuration = 1.2f;
                float cycle = _blinkTimer % (onDuration + offDuration);
                _quadRenderer.enabled = cycle < onDuration;
                return;
            }

            _quadRenderer.enabled = true;
        }

        public void LockToRoomSpace()
        {
            if (sketchQuadRoot == null) return;
            EngageCommonLockState(LockMode.RoomSpatialAnchor);
            CreateAndSaveSpatialAnchor();

            PlayerPrefs.SetFloat(PrefSavedScaleX, sketchQuadRoot.localScale.x);
            PlayerPrefs.SetFloat(PrefSavedScaleY, sketchQuadRoot.localScale.y);
            PlayerPrefs.Save();

            OnLockModeChanged?.Invoke(_lockMode);
        }

        public void LockToMovingCanvasTracker()
        {
            if (sketchQuadRoot == null || leftControllerAnchor == null)
            {
                LockToRoomSpace();
                return;
            }

            EraseCurrentSpatialAnchor();
            EngageCommonLockState(LockMode.MovingCanvasTracker);

            _smoothedTrackerPos = leftControllerAnchor.position;
            _smoothedTrackerRot = leftControllerAnchor.rotation;
            _localPosFromLeftTracker = Quaternion.Inverse(_smoothedTrackerRot) * (sketchQuadRoot.position - _smoothedTrackerPos);
            _localRotFromLeftTracker = Quaternion.Inverse(_smoothedTrackerRot) * sketchQuadRoot.rotation;

            OnLockModeChanged?.Invoke(_lockMode);
        }

        private void EngageCommonLockState(LockMode mode)
        {
            _lockMode = mode;
            _unlockHoldTimer = 0f;
            _purePassthroughActive = false;
            _waitingSecondRecalibCorner = false;
            if (_recalibFirstDot != null) _recalibFirstDot.SetActive(false);

            if (surfaceMapper != null)
            {
                surfaceMapper.SetLocked(true);
            }

            if (unlockedControlsPanel != null)
            {
                unlockedControlsPanel.SetActive(false);
            }

            SetInteractiveCollidersEnabled(false);
            UpdateQuadVisibility();
            OnPurePassthroughChanged?.Invoke(false);
            OVRInput.SetControllerVibration(0.25f, 0.35f, OVRInput.Controller.RTouch);
            Invoke(nameof(StopShortHaptic), 0.06f);
        }

        public void UnlockCanvas()
        {
            if (_lockMode == LockMode.Unlocked) return;

            _lockMode = LockMode.Unlocked;
            _unlockHoldTimer = 0f;
            _purePassthroughActive = false;
            _blinkCheckActive = false;
            _waitingSecondRecalibCorner = false;
            if (_recalibFirstDot != null) _recalibFirstDot.SetActive(false);
            OnUnlockHoldProgressChanged?.Invoke(0f);

            EraseCurrentSpatialAnchor();

            if (surfaceMapper != null)
            {
                surfaceMapper.SetLocked(false);
            }

            if (unlockedControlsPanel != null)
            {
                unlockedControlsPanel.SetActive(true);
            }

            SetInteractiveCollidersEnabled(true);
            UpdateQuadVisibility();
            OnPurePassthroughChanged?.Invoke(false);

            OVRInput.SetControllerVibration(0.2f, 0.25f, OVRInput.Controller.RTouch);
            Invoke(nameof(StopShortHaptic), 0.06f);
            OnLockModeChanged?.Invoke(LockMode.Unlocked);
        }

        private void UpdateMovingCanvasTrackerFollow()
        {
            if (leftControllerAnchor == null || sketchQuadRoot == null) return;

            Vector3 rawPos = leftControllerAnchor.position;
            Quaternion rawRot = leftControllerAnchor.rotation;

            float posDelta = Vector3.Distance(_smoothedTrackerPos, rawPos);
            float rotDelta = Quaternion.Angle(_smoothedTrackerRot, rawRot);

            if (posDelta > 0.0008f || rotDelta > 0.12f)
            {
                float speed = posDelta > 0.015f ? 28f : 14f;
                _smoothedTrackerPos = Vector3.Lerp(_smoothedTrackerPos, rawPos, speed * Time.deltaTime);
                _smoothedTrackerRot = Quaternion.Slerp(_smoothedTrackerRot, rawRot, speed * Time.deltaTime);

                Vector3 nextQuadPos = _smoothedTrackerPos + (_smoothedTrackerRot * _localPosFromLeftTracker);
                Quaternion nextQuadRot = _smoothedTrackerRot * _localRotFromLeftTracker;
                sketchQuadRoot.SetPositionAndRotation(nextQuadPos, nextQuadRot);
            }
        }

        private void HandleQuickTwoTapRecalibrationWhileLocked()
        {
            if (rightControllerTip == null || surfaceMapper == null) return;

            if (_waitingSecondRecalibCorner)
            {
                _recalibTimeoutTimer -= Time.deltaTime;
                if (_recalibTimeoutTimer <= 0f)
                {
                    _waitingSecondRecalibCorner = false;
                    if (_recalibFirstDot != null) _recalibFirstDot.SetActive(false);
                    OnLockedHintMessage?.Invoke(string.Empty);
                }
            }

            bool rightGripHeld = OVRInput.Get(OVRInput.Button.PrimaryHandTrigger, OVRInput.Controller.RTouch);
            bool rightTriggerDown = OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger, OVRInput.Controller.RTouch);

            if (!rightGripHeld || !rightTriggerDown) return;

            OVRInput.SetControllerVibration(0.3f, 0.3f, OVRInput.Controller.RTouch);
            Invoke(nameof(StopShortHaptic), 0.05f);

            if (!_waitingSecondRecalibCorner)
            {
                _recalibFirstCorner = rightControllerTip.position;
                _waitingSecondRecalibCorner = true;
                _recalibTimeoutTimer = 8.0f;
                if (_recalibFirstDot != null)
                {
                    _recalibFirstDot.transform.position = _recalibFirstCorner;
                    _recalibFirstDot.SetActive(true);
                }
                OnLockedHintMessage?.Invoke("RECALIBRATING 1/2: Now hold Right Grip + Trigger at TOP-RIGHT canvas corner!");
            }
            else
            {
                Vector3 secondCorner = rightControllerTip.position;
                _waitingSecondRecalibCorner = false;
                if (_recalibFirstDot != null) _recalibFirstDot.SetActive(false);

                EraseCurrentSpatialAnchor();
                surfaceMapper.ApplyTwoTopCornersRecalibration(_recalibFirstCorner, secondCorner);

                if (_lockMode == LockMode.MovingCanvasTracker && leftControllerAnchor != null)
                {
                    _smoothedTrackerPos = leftControllerAnchor.position;
                    _smoothedTrackerRot = leftControllerAnchor.rotation;
                    _localPosFromLeftTracker = Quaternion.Inverse(_smoothedTrackerRot) * (sketchQuadRoot.position - _smoothedTrackerPos);
                    _localRotFromLeftTracker = Quaternion.Inverse(_smoothedTrackerRot) * sketchQuadRoot.rotation;
                }
                else
                {
                    CreateAndSaveSpatialAnchor();
                }

                OnLockedHintMessage?.Invoke("Canvas Re-Snapped & Locked!");
            }
        }

        public void ToggleBlinkCheck()
        {
            _blinkCheckActive = !_blinkCheckActive;
            if (_blinkCheckActive) _purePassthroughActive = false;
            _blinkTimer = 0f;
            UpdateQuadVisibility();
            OnPurePassthroughChanged?.Invoke(_purePassthroughActive);
        }

        private void HandleHardwareUnlockHold()
        {
            bool holdingUnlockButton =
                OVRInput.Get(OVRInput.Button.Two, OVRInput.Controller.RTouch) ||
                OVRInput.Get(OVRInput.Button.Two, OVRInput.Controller.LTouch);

            if (holdingUnlockButton)
            {
                _unlockHoldTimer += Time.deltaTime;
                OnUnlockHoldProgressChanged?.Invoke(UnlockHoldProgress);
                if (_unlockHoldTimer >= holdSecondsToUnlock)
                {
                    UnlockCanvas();
                }
            }
            else if (_unlockHoldTimer > 0f)
            {
                _unlockHoldTimer = Mathf.Max(0f, _unlockHoldTimer - Time.deltaTime * 2.5f);
                OnUnlockHoldProgressChanged?.Invoke(UnlockHoldProgress);
            }
        }

        private void SetInteractiveCollidersEnabled(bool enabledState)
        {
            if (interactiveCollidersToDisableWhenLocked == null) return;
            foreach (var col in interactiveCollidersToDisableWhenLocked)
            {
                if (col != null) col.enabled = enabledState;
            }
        }

        private void CreateAndSaveSpatialAnchor()
        {
            if (_activeSpatialAnchor != null)
            {
                Destroy(_activeSpatialAnchor);
            }

            _activeSpatialAnchor = sketchQuadRoot.gameObject.AddComponent<OVRSpatialAnchor>();
            SaveAnchorWhenLocalizedAsync(_activeSpatialAnchor);
        }

        private async void SaveAnchorWhenLocalizedAsync(OVRSpatialAnchor anchor)
        {
            int safetyFrames = 0;
            while (anchor != null && !anchor.Created && safetyFrames < 240)
            {
                safetyFrames++;
                await System.Threading.Tasks.Task.Yield();
            }

            if (anchor == null || !anchor.Created) return;

            var result = await anchor.SaveAnchorAsync();
            if (result.Success)
            {
                PlayerPrefs.SetString(PrefSavedAnchorUuid, anchor.Uuid.ToString());
                PlayerPrefs.Save();
            }
        }

        private void EraseCurrentSpatialAnchor()
        {
            if (_activeSpatialAnchor != null)
            {
                var anchorToErase = _activeSpatialAnchor;
                _activeSpatialAnchor = null;
                _ = anchorToErase.EraseAnchorAsync();
                Destroy(anchorToErase);
            }
            PlayerPrefs.DeleteKey(PrefSavedAnchorUuid);
        }

        private void TryRestoreSavedSpatialAnchor()
        {
            string uuidStr = PlayerPrefs.GetString(PrefSavedAnchorUuid, string.Empty);
            if (string.IsNullOrEmpty(uuidStr) || !Guid.TryParse(uuidStr, out Guid savedUuid)) return;

            RestoreAnchorByUuidAsync(savedUuid);
        }

        private async void RestoreAnchorByUuidAsync(Guid uuid)
        {
            var unboundBuffer = new List<OVRSpatialAnchor.UnboundAnchor>();
            var loadResult = await OVRSpatialAnchor.LoadUnboundAnchorsAsync(new[] { uuid }, unboundBuffer);
            if (!loadResult.Success || unboundBuffer.Count == 0 || sketchQuadRoot == null) return;

            var unbound = unboundBuffer[0];
            bool localized = await unbound.LocalizeAsync();
            if (!localized) return;

            if (unbound.TryGetPose(out Pose anchorPose))
            {
                sketchQuadRoot.SetPositionAndRotation(anchorPose.position, anchorPose.rotation);
            }

            float sx = PlayerPrefs.GetFloat(PrefSavedScaleX, sketchQuadRoot.localScale.x);
            float sy = PlayerPrefs.GetFloat(PrefSavedScaleY, sketchQuadRoot.localScale.y);
            sketchQuadRoot.localScale = new Vector3(sx, sy, 1f);

            _activeSpatialAnchor = sketchQuadRoot.gameObject.AddComponent<OVRSpatialAnchor>();
            unbound.BindTo(_activeSpatialAnchor);

            EngageCommonLockState(LockMode.RoomSpatialAnchor);
            OnLockModeChanged?.Invoke(LockMode.RoomSpatialAnchor);
        }
    }
}
