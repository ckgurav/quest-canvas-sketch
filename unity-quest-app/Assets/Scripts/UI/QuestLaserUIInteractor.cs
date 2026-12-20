using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace CanvasTrace.UI
{
    /// <summary>
    /// Responsive Quest 3S Laser Pointer + Grabbable Panel Controller:
    ///   - Always shows a clean aiming ray + glowing reticle dot when unlocked so aiming is effortless.
    ///   - Highlights hovered buttons + triggers subtle Quest Plus controller haptics on hover/click.
    ///   - Dragging the Palette's GrabHeader lets the user move & tilt the UI palette anywhere (e.g. near the floor).
    /// </summary>
    [RequireComponent(typeof(LineRenderer))]
    public class QuestLaserUIInteractor : MonoBehaviour
    {
        [SerializeField] private Transform rayOrigin;
        [SerializeField] private Canvas targetWorldCanvas;
        [SerializeField] private BoxCollider dragHeaderCollider;
        [SerializeField] private float defaultRayLength = 1.25f;
        [SerializeField] private float maxRayDistance = 4.0f;

        private LineRenderer _lineRenderer;
        private GameObject _reticleDot;
        private Slider _activeDraggedSlider;
        private Button _lastHoveredButton;
        private readonly Dictionary<Button, Color> _originalButtonColors = new Dictionary<Button, Color>();

        private bool _isDraggingPanel;
        private float _panelDragDistance;
        private Vector3 _panelDragOffset;
        private bool _interactorEnabled = true;

        public void Configure(Transform origin, Canvas worldCanvas, BoxCollider headerDragCollider)
        {
            rayOrigin = origin;
            targetWorldCanvas = worldCanvas;
            dragHeaderCollider = headerDragCollider;
            EnsureInteractiveCollidersOnCanvas();
        }

        public void SetInteractorEnabled(bool enabledState)
        {
            _interactorEnabled = enabledState;
            if (_lineRenderer != null) _lineRenderer.enabled = enabledState;
            if (_reticleDot != null) _reticleDot.SetActive(enabledState);
            if (!enabledState)
            {
                _activeDraggedSlider = null;
                _isDraggingPanel = false;
                RestoreHoveredButtonColor();
            }
        }

        private void Awake()
        {
            _lineRenderer = GetComponent<LineRenderer>();
            _lineRenderer.positionCount = 2;
            _lineRenderer.startWidth = 0.0028f;
            _lineRenderer.endWidth = 0.0012f;
            _lineRenderer.useWorldSpace = true;

            var mat = new Material(Shader.Find("Sprites/Default"));
            mat.color = new Color(0f, 0.92f, 1f, 0.72f);
            _lineRenderer.sharedMaterial = mat;

            _reticleDot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _reticleDot.name = "UIReticleDot";
            _reticleDot.transform.localScale = Vector3.one * 0.011f;
            Destroy(_reticleDot.GetComponent<Collider>());
            _reticleDot.GetComponent<Renderer>().sharedMaterial =
                new Material(Shader.Find("Sprites/Default")) { color = new Color(0.2f, 1f, 0.95f, 0.95f) };
        }

        private void Start()
        {
            EnsureInteractiveCollidersOnCanvas();
        }

        public void EnsureInteractiveCollidersOnCanvas()
        {
            if (targetWorldCanvas == null) return;

            foreach (var btn in targetWorldCanvas.GetComponentsInChildren<Button>(includeInactive: true))
            {
                AttachColliderToRect(btn.GetComponent<RectTransform>());
                if (btn.targetGraphic != null && !_originalButtonColors.ContainsKey(btn))
                {
                    _originalButtonColors[btn] = btn.targetGraphic.color;
                }
            }

            foreach (var sld in targetWorldCanvas.GetComponentsInChildren<Slider>(includeInactive: true))
            {
                AttachColliderToRect(sld.GetComponent<RectTransform>());
            }
        }

        private static void AttachColliderToRect(RectTransform rt)
        {
            if (rt == null || rt.GetComponent<BoxCollider>() != null) return;
            var col = rt.gameObject.AddComponent<BoxCollider>();
            Vector2 size = rt.sizeDelta;
            if (size.x < 10f) size.x = 200f;
            if (size.y < 10f) size.y = 44f;
            col.size = new Vector3(size.x, size.y, 12f);
        }

        private void Update()
        {
            bool panelVisible = targetWorldCanvas != null && targetWorldCanvas.gameObject.activeInHierarchy;
            if (!_interactorEnabled || rayOrigin == null || !panelVisible)
            {
                if (_lineRenderer != null) _lineRenderer.enabled = false;
                if (_reticleDot != null) _reticleDot.SetActive(false);
                return;
            }

            bool triggerDown = OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger, OVRInput.Controller.RTouch);
            bool triggerHeld = OVRInput.Get(OVRInput.Button.PrimaryIndexTrigger, OVRInput.Controller.RTouch);
            bool triggerUp = OVRInput.GetUp(OVRInput.Button.PrimaryIndexTrigger, OVRInput.Controller.RTouch);

            if (triggerUp)
            {
                _activeDraggedSlider = null;
                _isDraggingPanel = false;
                OVRInput.SetControllerVibration(0f, 0f, OVRInput.Controller.RTouch);
            }

            if (_isDraggingPanel && triggerHeld && targetWorldCanvas != null)
            {
                Vector2 stick = OVRInput.Get(OVRInput.Axis2D.PrimaryThumbstick, OVRInput.Controller.RTouch);
                if (Mathf.Abs(stick.y) > 0.15f)
                {
                    _panelDragDistance = Mathf.Clamp(_panelDragDistance + stick.y * 0.7f * Time.deltaTime, 0.30f, 2.2f);
                }

                Vector3 targetPos = rayOrigin.position + rayOrigin.forward * _panelDragDistance + _panelDragOffset;
                Transform pt = targetWorldCanvas.transform;
                pt.position = Vector3.Lerp(pt.position, targetPos, 20f * Time.deltaTime);

                Camera cam = Camera.main;
                if (cam != null)
                {
                    Vector3 lookDir = pt.position - cam.transform.position;
                    if (lookDir.sqrMagnitude > 0.01f)
                    {
                        pt.rotation = Quaternion.Slerp(pt.rotation, Quaternion.LookRotation(lookDir.normalized, Vector3.up), 16f * Time.deltaTime);
                    }
                }

                _lineRenderer.enabled = true;
                _lineRenderer.SetPosition(0, rayOrigin.position);
                _lineRenderer.SetPosition(1, pt.position);
                _reticleDot.SetActive(true);
                _reticleDot.transform.position = pt.position;
                return;
            }

            Ray ray = new Ray(rayOrigin.position, rayOrigin.forward);
            bool hitSomething = Physics.Raycast(ray, out RaycastHit hit, maxRayDistance);

            _lineRenderer.enabled = true;
            _lineRenderer.SetPosition(0, ray.origin);
            Vector3 endPt = hitSomething ? hit.point : ray.origin + ray.direction * defaultRayLength;
            _lineRenderer.SetPosition(1, endPt);

            _reticleDot.SetActive(hitSomething);
            if (hitSomething)
            {
                _reticleDot.transform.position = hit.point;
            }

            // Hover visual + subtle haptic tick
            Button hoveredBtn = hitSomething ? hit.collider.GetComponent<Button>() : null;
            if (hoveredBtn != _lastHoveredButton)
            {
                RestoreHoveredButtonColor();
                _lastHoveredButton = hoveredBtn;
                if (_lastHoveredButton != null && _lastHoveredButton.targetGraphic != null)
                {
                    if (!_originalButtonColors.ContainsKey(_lastHoveredButton))
                    {
                        _originalButtonColors[_lastHoveredButton] = _lastHoveredButton.targetGraphic.color;
                    }
                    Color baseCol = _originalButtonColors[_lastHoveredButton];
                    _lastHoveredButton.targetGraphic.color = Color.Lerp(baseCol, Color.white, 0.25f);
                    OVRInput.SetControllerVibration(0.08f, 0.1f, OVRInput.Controller.RTouch);
                    Invoke(nameof(StopHoverHaptic), 0.02f);
                }
            }

            if (triggerDown && hitSomething)
            {
                if (dragHeaderCollider != null && hit.collider == dragHeaderCollider && targetWorldCanvas != null)
                {
                    _isDraggingPanel = true;
                    _panelDragDistance = hit.distance;
                    _panelDragOffset = targetWorldCanvas.transform.position - hit.point;
                    OVRInput.SetControllerVibration(0.2f, 0.25f, OVRInput.Controller.RTouch);
                    Invoke(nameof(StopHoverHaptic), 0.04f);
                    return;
                }

                if (hoveredBtn != null && hoveredBtn.interactable)
                {
                    OVRInput.SetControllerVibration(0.25f, 0.35f, OVRInput.Controller.RTouch);
                    Invoke(nameof(StopHoverHaptic), 0.04f);
                    hoveredBtn.onClick.Invoke();
                    return;
                }

                var sld = hit.collider.GetComponent<Slider>();
                if (sld != null && sld.interactable)
                {
                    _activeDraggedSlider = sld;
                    UpdateSliderFromHitPoint(sld, hit.point);
                }
            }
            else if (triggerHeld && _activeDraggedSlider != null && hitSomething)
            {
                UpdateSliderFromHitPoint(_activeDraggedSlider, hit.point);
            }
        }

        private void StopHoverHaptic()
        {
            OVRInput.SetControllerVibration(0f, 0f, OVRInput.Controller.RTouch);
        }

        private void RestoreHoveredButtonColor()
        {
            if (_lastHoveredButton != null &&
                _lastHoveredButton.targetGraphic != null &&
                _originalButtonColors.TryGetValue(_lastHoveredButton, out Color orig))
            {
                _lastHoveredButton.targetGraphic.color = orig;
            }
            _lastHoveredButton = null;
        }

        private static void UpdateSliderFromHitPoint(Slider slider, Vector3 worldHitPoint)
        {
            var rt = slider.GetComponent<RectTransform>();
            if (rt == null) return;
            Vector3 localPt = rt.InverseTransformPoint(worldHitPoint);
            float width = Mathf.Max(1f, rt.rect.width > 1f ? rt.rect.width : rt.sizeDelta.x);
            float norm = Mathf.Clamp01((localPt.x / width) + 0.5f);
            slider.value = Mathf.Lerp(slider.minValue, slider.maxValue, norm);
        }
    }
}
