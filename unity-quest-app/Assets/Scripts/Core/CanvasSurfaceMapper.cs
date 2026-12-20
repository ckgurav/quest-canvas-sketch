using System;
using UnityEngine;

namespace CanvasTrace.Core
{
    /// <summary>
    /// Full 6DoF & Floor-Aware Sketch Frame Manipulator for Meta Quest 3S:
    ///   - One-Handed Ray/Direct Grab (Left or Right Grip button): freely move & place anywhere in 3D,
    ///     OR slide smoothly across a horizontal floor plane when Floor-Plane Assist is active.
    ///   - Two-Handed Pinch/Stretch & Spin (Hold BOTH Left Grip + Right Grip): pull hands apart to scale,
    ///     twist hands to rotate on the floor/easel, move together to slide.
    ///   - 4 Interactive Corner Handles: drag individual corners or tap 3 physical canvas corners to snap.
    ///   - One-click "Place Flat on Floor" & "Place Upright (Easel)".
    /// </summary>
    public class CanvasSurfaceMapper : MonoBehaviour
    {
        public enum CalibrationState
        {
            Idle,
            WaitingTopLeft,
            WaitingTopRight,
            WaitingBottomLeft
        }

        [Header("References")]
        [SerializeField] private Transform sketchQuadTransform;
        [SerializeField] private Transform leftControllerAnchor;
        [SerializeField] private Transform rightControllerAnchor;
        [SerializeField] private Transform rightControllerTip;

        [Header("Physical Offset & Speeds")]
        [SerializeField] private float surfaceNormalOffsetMeters = 0.002f;
        [SerializeField] private float stickNudgeSpeed = 0.25f;
        [SerializeField] private float stickScaleSpeed = 0.45f;
        [SerializeField] private float stickRotateSpeed = 40.0f;

        private CalibrationState _calibrationState = CalibrationState.Idle;
        private Vector3 _topLeftWorld;
        private Vector3 _topRightWorld;
        private Vector3 _bottomLeftWorld;

        private float _imageAspectRatio = 0.8f; // Default 4:5 (16x20")
        private bool _isMappingBlockedByLock;
        private bool _floorPlaneSlideMode = true; // Default ON for floor canvases so dragging stays perfectly flat!
        private float _floorPlaneHeightY = 0.008f; // 8mm above Guardian floor (typical stretched canvas thickness)

        // Single-hand grab state
        private Transform _activeGrabHand;
        private OVRInput.Controller _activeGrabController = OVRInput.Controller.None;
        private float _grabRayDistance = 0.8f;
        private Vector3 _grabLocalOffset;
        private Quaternion _grabRotationOffset;
        private float _grabInitialHandYaw;
        private float _grabInitialQuadYaw;

        // Two-hand pinch-scale/rotate state
        private bool _isTwoHandGrabbing;
        private float _twoHandInitialDist;
        private Vector3 _twoHandInitialScale;
        private Vector3 _twoHandInitialMidpoint;
        private Vector3 _twoHandInitialQuadPos;
        private Vector3 _twoHandInitialDir;
        private Quaternion _twoHandInitialRot;

        private BoxCollider _frameGrabCollider;
        private GameObject[] _cornerMarkers;
        private GameObject[] _frameCornerHandles;

        public CalibrationState CurrentCalibrationState => _calibrationState;
        public bool IsFloorPlaneSlideMode => _floorPlaneSlideMode;
        public BoxCollider FrameGrabCollider => _frameGrabCollider;

        public event Action<CalibrationState> OnCalibrationStateChanged;
        public event Action<string> OnPlacementModeChanged;
        public event Action OnCanvasPoseUpdated;

        public void ConfigureAnchors(
            Transform quad,
            Transform leftHand,
            Transform rightHand,
            Transform rightTip)
        {
            sketchQuadTransform = quad;
            leftControllerAnchor = leftHand;
            rightControllerAnchor = rightHand;
            rightControllerTip = rightTip;
            EnsureFrameColliderAndHandles();
        }

        public Transform SketchQuadTransform
        {
            get => sketchQuadTransform;
            set
            {
                sketchQuadTransform = value;
                EnsureFrameColliderAndHandles();
            }
        }

        public Transform RightControllerTip
        {
            get => rightControllerTip;
            set => rightControllerTip = value;
        }

        private void Awake()
        {
            CreateCalibrationMarkers();
            EnsureFrameColliderAndHandles();
        }

        private void EnsureFrameColliderAndHandles()
        {
            if (sketchQuadTransform == null) return;

            _frameGrabCollider = sketchQuadTransform.GetComponent<BoxCollider>();
            if (_frameGrabCollider == null)
            {
                _frameGrabCollider = sketchQuadTransform.gameObject.AddComponent<BoxCollider>();
                _frameGrabCollider.size = new Vector3(1.04f, 1.04f, 0.04f);
            }

            if (_frameCornerHandles == null || _frameCornerHandles[0] == null)
            {
                _frameCornerHandles = new GameObject[4];
                Vector3[] localCorners =
                {
                    new Vector3(-0.5f,  0.5f, -0.002f),
                    new Vector3( 0.5f,  0.5f, -0.002f),
                    new Vector3(-0.5f, -0.5f, -0.002f),
                    new Vector3( 0.5f, -0.5f, -0.002f)
                };

                var handleMat = new Material(Shader.Find("Sprites/Default"))
                {
                    color = new Color(0f, 0.95f, 1f, 0.9f)
                };

                for (int i = 0; i < 4; i++)
                {
                    var corner = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    corner.name = $"FrameCornerHandle_{i}";
                    corner.transform.SetParent(sketchQuadTransform, false);
                    corner.transform.localPosition = localCorners[i];
                    corner.transform.localScale = new Vector3(0.035f, 0.035f, 0.01f);
                    Destroy(corner.GetComponent<Collider>());
                    corner.GetComponent<Renderer>().sharedMaterial = handleMat;
                    _frameCornerHandles[i] = corner;
                }
            }
        }

        private void CreateCalibrationMarkers()
        {
            _cornerMarkers = new GameObject[3];
            Color[] colors = { new Color(0f, 0.95f, 1f), new Color(0.1f, 1f, 0.5f), new Color(1f, 0.75f, 0.1f) };
            for (int i = 0; i < 3; i++)
            {
                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                sphere.name = $"CanvasCornerMarker_{i}";
                sphere.transform.localScale = Vector3.one * 0.016f;
                Destroy(sphere.GetComponent<Collider>());
                var mat = new Material(Shader.Find("Sprites/Default")) { color = colors[i] };
                sphere.GetComponent<Renderer>().sharedMaterial = mat;
                sphere.SetActive(false);
                _cornerMarkers[i] = sphere;
            }
        }

        public void SetLocked(bool isLocked)
        {
            _isMappingBlockedByLock = isLocked;
            _activeGrabHand = null;
            _isTwoHandGrabbing = false;

            if (_frameGrabCollider != null)
            {
                _frameGrabCollider.enabled = !isLocked;
            }

            if (_frameCornerHandles != null)
            {
                foreach (var h in _frameCornerHandles)
                {
                    if (h != null) h.SetActive(!isLocked);
                }
            }

            if (isLocked && _calibrationState != CalibrationState.Idle)
            {
                CancelThreeCornerCalibration();
            }
        }

        public void ToggleFloorPlaneSlideMode()
        {
            _floorPlaneSlideMode = !_floorPlaneSlideMode;
            if (_floorPlaneSlideMode && sketchQuadTransform != null)
            {
                _floorPlaneHeightY = sketchQuadTransform.position.y;
                // Level the quad flat horizontally while keeping its current yaw
                Vector3 currentUpOnFloor = Vector3.ProjectOnPlane(sketchQuadTransform.up, Vector3.up).normalized;
                if (currentUpOnFloor.sqrMagnitude < 0.01f) currentUpOnFloor = Vector3.forward;
                sketchQuadTransform.rotation = Quaternion.LookRotation(Vector3.down, currentUpOnFloor);
                OnCanvasPoseUpdated?.Invoke();
            }

            OnPlacementModeChanged?.Invoke(_floorPlaneSlideMode
                ? "Mode: Flat Floor Slide (Grip to slide on floor, Two Grips to zoom/spin)"
                : "Mode: Free 6DoF 3D Tilt (Grip to move & tilt anywhere in air/wall/easel)");
        }

        public void SetImageAspectRatio(float widthOverHeight, bool resizeHeightImmediately = true)
        {
            if (widthOverHeight <= 0.05f) return;
            _imageAspectRatio = widthOverHeight;

            if (resizeHeightImmediately && sketchQuadTransform != null && !_isMappingBlockedByLock)
            {
                Vector3 scale = sketchQuadTransform.localScale;
                scale.y = scale.x / _imageAspectRatio;
                sketchQuadTransform.localScale = scale;
                OnCanvasPoseUpdated?.Invoke();
            }
        }

        /// <summary>
        /// Places the sketch perfectly flat (horizontal) right on the floor in front of the user.
        /// </summary>
        public void PlaceFlatOnFloor(Transform centerEyeAnchor, float defaultWidthMeters = 0.45f)
        {
            if (_isMappingBlockedByLock || sketchQuadTransform == null || centerEyeAnchor == null) return;

            _floorPlaneSlideMode = true;

            Vector3 forwardFlat = Vector3.ProjectOnPlane(centerEyeAnchor.forward, Vector3.up).normalized;
            if (forwardFlat.sqrMagnitude < 0.01f) forwardFlat = Vector3.forward;

            // Place 50cm in front of user's feet on the floor (y = 0.012m = 1.2cm canvas thickness above floor)
            _floorPlaneHeightY = 0.012f;
            Vector3 feetPos = new Vector3(centerEyeAnchor.position.x, _floorPlaneHeightY, centerEyeAnchor.position.z);
            Vector3 targetPos = feetPos + forwardFlat * 0.50f;

            // LookRotation(down, forwardFlat): Quad front face (-Z) points straight UP (+Y),
            // top of image (+Y) points forward away from user's toes, +X points right!
            Quaternion flatRot = Quaternion.LookRotation(Vector3.down, forwardFlat);

            float heightMeters = defaultWidthMeters / Mathf.Max(0.1f, _imageAspectRatio);
            sketchQuadTransform.SetPositionAndRotation(targetPos, flatRot);
            sketchQuadTransform.localScale = new Vector3(defaultWidthMeters, heightMeters, 1f);

            OnPlacementModeChanged?.Invoke("Placed flat on floor! Hold Grip to slide, both Grips to resize/spin.");
            OnCanvasPoseUpdated?.Invoke();
        }

        /// <summary>
        /// Places the sketch upright 65cm in front of the user's chest (for vertical easels/walls).
        /// </summary>
        public void SummonInFrontOfViewer(Transform centerEyeAnchor, float defaultWidthMeters = 0.42f)
        {
            if (_isMappingBlockedByLock || sketchQuadTransform == null || centerEyeAnchor == null) return;

            _floorPlaneSlideMode = false;

            Vector3 forwardFlat = Vector3.ProjectOnPlane(centerEyeAnchor.forward, Vector3.up).normalized;
            if (forwardFlat.sqrMagnitude < 0.01f) forwardFlat = centerEyeAnchor.forward;

            Vector3 targetPos = centerEyeAnchor.position + forwardFlat * 0.65f;
            Quaternion uprightRot = Quaternion.LookRotation(forwardFlat, Vector3.up);

            float heightMeters = defaultWidthMeters / Mathf.Max(0.1f, _imageAspectRatio);
            sketchQuadTransform.SetPositionAndRotation(targetPos, uprightRot);
            sketchQuadTransform.localScale = new Vector3(defaultWidthMeters, heightMeters, 1f);

            OnPlacementModeChanged?.Invoke("Placed upright (Free 3D Mode)! Hold Grip to drag & tilt anywhere.");
            OnCanvasPoseUpdated?.Invoke();
        }

        public void BeginThreeCornerCalibration()
        {
            if (_isMappingBlockedByLock) return;
            HideCornerMarkers();
            _calibrationState = CalibrationState.WaitingTopLeft;
            OnCalibrationStateChanged?.Invoke(_calibrationState);
        }

        public void CancelThreeCornerCalibration()
        {
            HideCornerMarkers();
            _calibrationState = CalibrationState.Idle;
            OnCalibrationStateChanged?.Invoke(_calibrationState);
        }

        private void HideCornerMarkers()
        {
            if (_cornerMarkers == null) return;
            foreach (var m in _cornerMarkers)
            {
                if (m != null) m.SetActive(false);
            }
        }

        private void Update()
        {
            if (_isMappingBlockedByLock || sketchQuadTransform == null) return;

            // Quick shortcut: Press Left Controller [X] button anytime when unlocked to snap flat onto floor!
            if (OVRInput.GetDown(OVRInput.Button.One, OVRInput.Controller.LTouch))
            {
                Camera mainCam = Camera.main;
                if (mainCam != null) PlaceFlatOnFloor(mainCam.transform, sketchQuadTransform.localScale.x);
                return;
            }

            if (_calibrationState != CalibrationState.Idle)
            {
                HandleCalibrationInput();
                return;
            }

            if (HandleTwoHandPinchScaleAndRotate())
            {
                return;
            }

            if (HandleSingleHandGripMove())
            {
                return;
            }

            HandleThumbstickFineTune();
        }

        private bool HandleTwoHandPinchScaleAndRotate()
        {
            if (leftControllerAnchor == null || rightControllerAnchor == null) return false;

            bool leftGrip = OVRInput.Get(OVRInput.Button.PrimaryHandTrigger, OVRInput.Controller.LTouch);
            bool rightGrip = OVRInput.Get(OVRInput.Button.PrimaryHandTrigger, OVRInput.Controller.RTouch);

            if (leftGrip && rightGrip)
            {
                Vector3 lPos = leftControllerAnchor.position;
                Vector3 rPos = rightControllerAnchor.position;
                float currentDist = Mathf.Max(0.04f, Vector3.Distance(lPos, rPos));
                Vector3 currentMid = (lPos + rPos) * 0.5f;

                if (!_isTwoHandGrabbing)
                {
                    _isTwoHandGrabbing = true;
                    _activeGrabHand = null;
                    _twoHandInitialDist = currentDist;
                    _twoHandInitialScale = sketchQuadTransform.localScale;
                    _twoHandInitialMidpoint = currentMid;
                    _twoHandInitialQuadPos = sketchQuadTransform.position;
                    _twoHandInitialDir = (rPos - lPos).normalized;
                    _twoHandInitialRot = sketchQuadTransform.rotation;
                    OVRInput.SetControllerVibration(0.2f, 0.25f, OVRInput.Controller.LTouch);
                    OVRInput.SetControllerVibration(0.2f, 0.25f, OVRInput.Controller.RTouch);
                    return true;
                }

                // 1. Uniform aspect-locked scale
                float scaleRatio = currentDist / _twoHandInitialDist;
                Vector3 nextScale = _twoHandInitialScale * scaleRatio;
                nextScale.x = Mathf.Clamp(nextScale.x, 0.08f, 3.5f);
                nextScale.y = nextScale.x / Mathf.Max(0.1f, _imageAspectRatio);
                nextScale.z = 1f;
                sketchQuadTransform.localScale = nextScale;

                // 2. Planar spin around canvas normal
                Vector3 planeNormal = _floorPlaneSlideMode ? Vector3.up : sketchQuadTransform.forward;
                Vector3 initProj = Vector3.ProjectOnPlane(_twoHandInitialDir, planeNormal).normalized;
                Vector3 currProj = Vector3.ProjectOnPlane((rPos - lPos).normalized, planeNormal).normalized;
                if (initProj.sqrMagnitude > 0.01f && currProj.sqrMagnitude > 0.01f)
                {
                    float signedAngle = Vector3.SignedAngle(initProj, currProj, planeNormal);
                    sketchQuadTransform.rotation = Quaternion.AngleAxis(signedAngle, planeNormal) * _twoHandInitialRot;
                }

                // 3. Midpoint translation
                Vector3 moveDelta = currentMid - _twoHandInitialMidpoint;
                if (_floorPlaneSlideMode)
                {
                    moveDelta.y = 0f; // Keep flat on floor height unless adjusted with stick
                }
                sketchQuadTransform.position = _twoHandInitialQuadPos + moveDelta;

                OnCanvasPoseUpdated?.Invoke();
                return true;
            }

            if (_isTwoHandGrabbing)
            {
                _isTwoHandGrabbing = false;
                OVRInput.SetControllerVibration(0f, 0f, OVRInput.Controller.LTouch);
                OVRInput.SetControllerVibration(0f, 0f, OVRInput.Controller.RTouch);
            }
            return false;
        }

        private bool HandleSingleHandGripMove()
        {
            bool rightGripDown = OVRInput.GetDown(OVRInput.Button.PrimaryHandTrigger, OVRInput.Controller.RTouch);
            bool leftGripDown = OVRInput.GetDown(OVRInput.Button.PrimaryHandTrigger, OVRInput.Controller.LTouch);

            if (_activeGrabHand == null)
            {
                if (rightGripDown && rightControllerAnchor != null)
                {
                    StartSingleHandGrab(rightControllerAnchor, OVRInput.Controller.RTouch);
                }
                else if (leftGripDown && leftControllerAnchor != null)
                {
                    StartSingleHandGrab(leftControllerAnchor, OVRInput.Controller.LTouch);
                }
            }

            if (_activeGrabHand == null) return false;

            bool stillHolding = OVRInput.Get(OVRInput.Button.PrimaryHandTrigger, _activeGrabController);
            if (!stillHolding)
            {
                OVRInput.SetControllerVibration(0f, 0f, _activeGrabController);
                _activeGrabHand = null;
                _activeGrabController = OVRInput.Controller.None;
                return false;
            }

            // Allow reeling distance or floor height with active hand's thumbstick Y while holding Grip!
            Vector2 stick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, _activeGrabController);

            if (_floorPlaneSlideMode)
            {
                // Adjust floor height finely with Stick Y (e.g., thick canvas board vs paper on floor)
                if (Mathf.Abs(stick.y) > 0.15f)
                {
                    _floorPlaneHeightY += stick.y * 0.15f * Time.deltaTime;
                }

                Plane floorPlane = new Plane(Vector3.up, new Vector3(0f, _floorPlaneHeightY, 0f));
                Ray ray = new Ray(_activeGrabHand.position, _activeGrabHand.forward);

                Vector3 targetFloorPt;
                if (floorPlane.Raycast(ray, out float enter) && enter > 0.02f && enter < 4.5f)
                {
                    targetFloorPt = ray.GetPoint(enter) + _grabLocalOffset;
                }
                else
                {
                    // If pointing horizontally, project controller position straight down onto floor
                    targetFloorPt = new Vector3(_activeGrabHand.position.x, _floorPlaneHeightY, _activeGrabHand.position.z)
                                    + Vector3.ProjectOnPlane(_activeGrabHand.forward, Vector3.up).normalized * 0.35f;
                }

                targetFloorPt.y = _floorPlaneHeightY;
                sketchQuadTransform.position = Vector3.Lerp(sketchQuadTransform.position, targetFloorPt, 24f * Time.deltaTime);

                // Rotate on floor with Stick X or wrist yaw
                float handYaw = _activeGrabHand.eulerAngles.y;
                float yawDelta = Mathf.DeltaAngle(_grabInitialHandYaw, handYaw);
                float nextYaw = _grabInitialQuadYaw + yawDelta;
                Vector3 upDir = Quaternion.Euler(0f, nextYaw, 0f) * Vector3.forward;
                sketchQuadTransform.rotation = Quaternion.LookRotation(Vector3.down, upDir);
            }
            else
            {
                // Full 6DoF Free 3D Placement (walls, tilted easels, tables)
                if (Mathf.Abs(stick.y) > 0.15f)
                {
                    _grabRayDistance = Mathf.Clamp(_grabRayDistance + stick.y * 0.85f * Time.deltaTime, 0.12f, 3.5f);
                }

                Vector3 targetPos = _activeGrabHand.position + _activeGrabHand.forward * _grabRayDistance + _grabLocalOffset;
                Quaternion targetRot = _activeGrabHand.rotation * _grabRotationOffset;
                sketchQuadTransform.SetPositionAndRotation(
                    Vector3.Lerp(sketchQuadTransform.position, targetPos, 24f * Time.deltaTime),
                    Quaternion.Slerp(sketchQuadTransform.rotation, targetRot, 24f * Time.deltaTime));
            }

            OnCanvasPoseUpdated?.Invoke();
            return true;
        }

        private void StartSingleHandGrab(Transform hand, OVRInput.Controller controller)
        {
            // Ignore grab if pointing directly at the Studio Palette UI
            Ray ray = new Ray(hand.position, hand.forward);
            if (Physics.Raycast(ray, out RaycastHit hit, 3.0f) && hit.collider != _frameGrabCollider)
            {
                return;
            }

            _activeGrabHand = hand;
            _activeGrabController = controller;
            OVRInput.SetControllerVibration(0.15f, 0.2f, controller);

            if (_floorPlaneSlideMode)
            {
                _floorPlaneHeightY = sketchQuadTransform.position.y;
                Plane floorPlane = new Plane(Vector3.up, new Vector3(0f, _floorPlaneHeightY, 0f));
                if (floorPlane.Raycast(ray, out float enter) && enter > 0.02f && enter < 4.5f)
                {
                    Vector3 hitPt = ray.GetPoint(enter);
                    // If user aimed near the quad, preserve grab offset so it doesn't jump; if far away, bring quad under ray!
                    Vector3 diff = sketchQuadTransform.position - hitPt;
                    diff.y = 0f;
                    _grabLocalOffset = diff.magnitude < 0.45f ? diff : Vector3.zero;
                }
                else
                {
                    _grabLocalOffset = Vector3.zero;
                }

                _grabInitialHandYaw = hand.eulerAngles.y;
                Vector3 upFlat = Vector3.ProjectOnPlane(sketchQuadTransform.up, Vector3.up).normalized;
                _grabInitialQuadYaw = upFlat.sqrMagnitude > 0.01f ? Quaternion.LookRotation(upFlat, Vector3.up).eulerAngles.y : 0f;
            }
            else
            {
                if (_frameGrabCollider != null && _frameGrabCollider.Raycast(ray, out RaycastHit quadHit, 4.0f))
                {
                    _grabRayDistance = quadHit.distance;
                    _grabLocalOffset = sketchQuadTransform.position - quadHit.point;
                }
                else
                {
                    _grabRayDistance = Mathf.Clamp(Vector3.Distance(hand.position, sketchQuadTransform.position), 0.25f, 2.0f);
                    _grabLocalOffset = Vector3.zero;
                }
                _grabRotationOffset = Quaternion.Inverse(hand.rotation) * sketchQuadTransform.rotation;
            }
        }

        private void HandleThumbstickFineTune()
        {
            Vector2 rightStick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, OVRInput.Controller.RTouch);
            Vector2 leftStick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, OVRInput.Controller.LTouch);
            bool changed = false;

            // Right Thumbstick: precision X/Y slide along the canvas plane
            if (rightStick.sqrMagnitude > 0.03f)
            {
                Vector3 delta =
                    (sketchQuadTransform.right * rightStick.x + sketchQuadTransform.up * rightStick.y) *
                    (stickNudgeSpeed * Time.deltaTime);
                sketchQuadTransform.position += delta;
                if (_floorPlaneSlideMode) _floorPlaneHeightY = sketchQuadTransform.position.y;
                changed = true;
            }

            // Left Thumbstick Y: smooth aspect-locked scale; Left Thumbstick X: smooth planar rotation
            if (Mathf.Abs(leftStick.y) > 0.14f)
            {
                float factor = 1f + leftStick.y * stickScaleSpeed * Time.deltaTime;
                Vector3 nextScale = sketchQuadTransform.localScale * factor;
                nextScale.x = Mathf.Clamp(nextScale.x, 0.08f, 3.5f);
                nextScale.y = nextScale.x / Mathf.Max(0.1f, _imageAspectRatio);
                nextScale.z = 1f;
                sketchQuadTransform.localScale = nextScale;
                changed = true;
            }

            if (Mathf.Abs(leftStick.x) > 0.14f)
            {
                sketchQuadTransform.Rotate(Vector3.forward, -leftStick.x * stickRotateSpeed * Time.deltaTime, Space.Self);
                changed = true;
            }

            if (changed)
            {
                OnCanvasPoseUpdated?.Invoke();
            }
        }

        private void HandleCalibrationInput()
        {
            if (rightControllerTip == null) return;

            bool confirmPressed = OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger, OVRInput.Controller.RTouch);
            bool cancelPressed = OVRInput.GetDown(OVRInput.Button.Two, OVRInput.Controller.RTouch);

            if (cancelPressed)
            {
                CancelThreeCornerCalibration();
                return;
            }

            if (confirmPressed)
            {
                OVRInput.SetControllerVibration(0.3f, 0.3f, OVRInput.Controller.RTouch);
                RecordCalibrationPoint(rightControllerTip.position);
            }
        }

        public void RecordCalibrationPoint(Vector3 worldPoint)
        {
            switch (_calibrationState)
            {
                case CalibrationState.WaitingTopLeft:
                    _topLeftWorld = worldPoint;
                    ShowMarker(0, worldPoint);
                    _calibrationState = CalibrationState.WaitingTopRight;
                    OnCalibrationStateChanged?.Invoke(_calibrationState);
                    break;

                case CalibrationState.WaitingTopRight:
                    _topRightWorld = worldPoint;
                    ShowMarker(1, worldPoint);
                    _calibrationState = CalibrationState.WaitingBottomLeft;
                    OnCalibrationStateChanged?.Invoke(_calibrationState);
                    break;

                case CalibrationState.WaitingBottomLeft:
                    _bottomLeftWorld = worldPoint;
                    ShowMarker(2, worldPoint);
                    ApplyThreeCornerFit();
                    HideCornerMarkers();
                    _calibrationState = CalibrationState.Idle;
                    OnCalibrationStateChanged?.Invoke(_calibrationState);
                    break;
            }
        }

        /// <summary>
        /// Quick 2-corner position & rotation recalibration (keeps current scale, updates position & angle!).
        /// Used when the physical canvas on the floor is bumped or moved!
        /// </summary>
        public void ApplyTwoTopCornersRecalibration(Vector3 newTopLeft, Vector3 newTopRight)
        {
            if (sketchQuadTransform == null) return;
            Vector3 rightEdge = newTopRight - newTopLeft;
            if (rightEdge.magnitude < 0.04f) return;

            Vector3 xAxis = rightEdge.normalized;
            // Detect if points are roughly horizontal (canvas on floor) vs vertical
            bool isHorizontalCanvas = Mathf.Abs(xAxis.y) < 0.35f && Vector3.Dot(sketchQuadTransform.forward, Vector3.down) > 0.65f;
            Vector3 forwardNormal = isHorizontalCanvas ? Vector3.down : sketchQuadTransform.forward;
            Vector3 yAxis = Vector3.Cross(forwardNormal, xAxis).normalized;

            float w = sketchQuadTransform.localScale.x;
            float h = sketchQuadTransform.localScale.y;
            Vector3 center = newTopLeft + (xAxis * (w * 0.5f)) - (yAxis * (h * 0.5f)) - forwardNormal * surfaceNormalOffsetMeters;

            sketchQuadTransform.SetPositionAndRotation(center, Quaternion.LookRotation(forwardNormal, yAxis));
            _floorPlaneHeightY = center.y;
            OnCanvasPoseUpdated?.Invoke();
        }

        private void ShowMarker(int idx, Vector3 pos)
        {
            if (_cornerMarkers != null && idx >= 0 && idx < _cornerMarkers.Length && _cornerMarkers[idx] != null)
            {
                _cornerMarkers[idx].transform.position = pos;
                _cornerMarkers[idx].SetActive(true);
            }
        }

        private void ApplyThreeCornerFit()
        {
            Vector3 rightEdge = _topRightWorld - _topLeftWorld;
            Vector3 downEdge = _bottomLeftWorld - _topLeftWorld;

            float widthMeters = rightEdge.magnitude;
            float heightMeters = downEdge.magnitude;
            if (widthMeters < 0.05f || heightMeters < 0.05f) return;

            Vector3 xAxis = rightEdge.normalized;
            Vector3 rawUp = -downEdge.normalized;
            Vector3 forwardNormal = Vector3.Cross(xAxis, rawUp).normalized;
            Vector3 yAxis = Vector3.Cross(forwardNormal, xAxis).normalized;

            Vector3 center = _topLeftWorld + (xAxis * (widthMeters * 0.5f)) - (yAxis * (heightMeters * 0.5f));
            center -= forwardNormal * surfaceNormalOffsetMeters;

            sketchQuadTransform.SetPositionAndRotation(center, Quaternion.LookRotation(forwardNormal, yAxis));
            sketchQuadTransform.localScale = new Vector3(widthMeters, heightMeters, 1f);
            _floorPlaneSlideMode = Vector3.Dot(forwardNormal, Vector3.down) > 0.75f;
            _floorPlaneHeightY = center.y;
            OnCanvasPoseUpdated?.Invoke();
        }
    }
}
