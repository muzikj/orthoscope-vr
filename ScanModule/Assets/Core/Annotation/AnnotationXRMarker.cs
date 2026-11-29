using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

public class AnnotationXRMarker : MonoBehaviour
{
	[Tooltip("Transform for correct XR pointing when using physical controllers.")]
	public Transform controllerPointerOrigin;
	[Tooltip("Transform for correct XR pointing when using hand controllers.")]
	public Transform handPointerOrigin;
	[Tooltip("InputAction for triggering marker placement.")]
	public InputActionReference triggerAction;
	[Tooltip("InputAction for undoing the last marker.")]
	public InputActionReference undoAction;
	[Tooltip("Use the precision laser when pointing at the editable scan in Stages 1-3 or hovering/moving points, automatically hiding the default XR ray so only one ray is ever visible.")]
	public bool showPrecisionSegmentationRay = true;
	[Tooltip("Optional override: assign the default XR ray LineRenderer(s) to hide while our precision laser is active. Leave empty to auto-detect from the active pointer hierarchy.")]
	public LineRenderer[] defaultPointerRaysOverride;
	[Tooltip("Grace window (seconds) to press both Trigger + Undo while hovering a point before a single-button press executes.")]
	[Range(0.05f, 0.5f)]
	public float dualButtonChordWindow = 0.22f;

	private enum EditablePointKind
	{
		None,
		BasePlanar,     // BaseBuilder Occlusal (3) & Sagittal (2) points
		BaseGumSpline,  // BaseBuilder GumSkirt outline spline points
		SegPairPoint,   // Tooth Segmentation Stage 1 Mesial/Distal disk pair points
		SegToothMargin  // Tooth Segmentation Stage 3 circling tooth spline points
	}

	private struct EditablePointTarget
	{
		public EditablePointKind kind;
		public ScanController scan;
		public AnnotationManager spline;
		public int fdiNumber;
		public int pointIndex;
		public bool flag; // isSagittal (BasePlanar) or isDistal (SegPairPoint)
		public GameObject markObj;

		public bool IsValid => kind != EditablePointKind.None && markObj != null;

		public bool Matches(EditablePointTarget other) =>
			kind == other.kind &&
			scan == other.scan &&
			spline == other.spline &&
			fdiNumber == other.fdiNumber &&
			pointIndex == other.pointIndex &&
			flag == other.flag;
	}

	private enum PendingHoverAction
	{
		None,
		Trigger,
		Undo
	}

	private GameObject _ghostMark;
	private GameObject _closingGhostMark;
	private AnnotationManager _currentSpline;
	private ScanController _hoveredScan;

	// Current surface raycast state (kept even when _ghostMark is hidden while hovering a point)
	private bool _hasSurfaceHit;
	private Vector3 _surfacePos;
	private Vector3 _surfaceNormal;
	private bool _surfaceIsClosingSnap;

	// Stage 2 axis handle hover/drag
	private ToothAxisHandle _hoveredAxisHandle;
	private ToothAxisHandle _draggedAxisHandle;
	private float _axisDragDistance;

	// Unified point hover & dual-button (Trigger + Undo) drag
	private EditablePointTarget _hoveredPoint;
	private Vector3 _hoveredPointOriginalScale;
	private bool _hasSavedHoverScale;

	// Prevents a freshly placed point from immediately snapping into hover/enlarge until the ray leaves it
	private GameObject _ignoredUntilLeftMarkObj;

	private EditablePointTarget _draggedPoint;
	private bool _isDraggingPoint;
	private bool _suppressInputsUntilBothReleased;

	// Deferred single-button action while hovering a movable point so dual-button presses never misfire
	private PendingHoverAction _pendingHoverAction = PendingHoverAction.None;
	private float _pendingHoverTimer;
	private EditablePointTarget _pendingPointTarget;
	private bool _pendingHasSurfaceHit;
	private Vector3 _pendingSurfacePos;
	private Vector3 _pendingSurfaceNormal;
	private bool _pendingIsClosingSnap;
	private ScanController _pendingScan;
	private AnnotationManager _pendingSpline;
	private bool _pendingSegActive;

	private LineRenderer _pointerRay;
	private Material _pointerRayMat;

	// Default XR ray suppression cache (ensures strictly 1 visible ray at all times)
	private Transform _cachedRayOrigin;
	private readonly List<LineRenderer> _suppressedDefaultRays = new();
	private bool _defaultRaysHidden = false;

	private static readonly Color RayIdleColor = new(1f, 1f, 1f, 0.85f);
	private static readonly Color RayHoverHandleColor = new(0.20f, 0.90f, 1.00f, 0.95f);
	private static readonly Color RayDragHandleColor = new(0.20f, 1.00f, 0.45f, 1.00f);

	private bool IsTriggerHeld => triggerAction != null && triggerAction.action.IsPressed();
	private bool IsUndoHeld => undoAction != null && undoAction.action.IsPressed();

	private bool IsMarkingPlanes => BaseBuilder.Instance != null &&
		(BaseBuilder.Instance.currentState == BaseBuilder.BuilderState.MarkOcclusal ||
		 BaseBuilder.Instance.currentState == BaseBuilder.BuilderState.MarkSagittal);

	private bool IsSegmentingTeeth => ToothSegmentationManager.Instance != null &&
		ToothSegmentationManager.Instance.IsActive;

	private Transform ActivePointerOrigin
	{
		get
		{
			if (controllerPointerOrigin != null && controllerPointerOrigin.gameObject.activeInHierarchy)
				return controllerPointerOrigin;
			if (handPointerOrigin != null && handPointerOrigin.gameObject.activeInHierarchy)
				return handPointerOrigin;
			return null;
		}
	}

	private void Awake()
	{
		if (Config.Instance.ghostMarkPrefab != null)
		{
			_ghostMark = Instantiate(Config.Instance.ghostMarkPrefab);
			_ghostMark.transform.localScale = Config.Instance.ghostMarkPrefab.transform.localScale * Config.Instance.scanScale;
			_ghostMark.SetActive(false);
		}
		if (Config.Instance.closingGhostMarkPrefab != null)
		{
			_closingGhostMark = Instantiate(Config.Instance.closingGhostMarkPrefab);
			_closingGhostMark.transform.localScale = Config.Instance.closingGhostMarkPrefab.transform.localScale * Config.Instance.scanScale;
			_closingGhostMark.SetActive(false);
		}

		CreatePersistentPointerRay();
	}

	private void CreatePersistentPointerRay()
	{
		GameObject rayObj = new("SegmentationPointerRay");
		rayObj.transform.SetParent(transform, false);

		_pointerRay = rayObj.AddComponent<LineRenderer>();
		_pointerRay.useWorldSpace = true;
		_pointerRay.positionCount = 2;
		_pointerRay.startWidth = 0.0022f;
		_pointerRay.endWidth = 0.0012f;
		_pointerRay.shadowCastingMode = ShadowCastingMode.Off;
		_pointerRay.receiveShadows = false;
		_pointerRay.numCapVertices = 4;

		Shader rayShader = Shader.Find("Sprites/Default")
			?? Shader.Find("Universal Render Pipeline/Unlit")
			?? Shader.Find("Unlit/Color");
		_pointerRayMat = new Material(rayShader);
		_pointerRay.sharedMaterial = _pointerRayMat;
		_pointerRay.enabled = false;
	}

	private void RefreshTrackedDefaultRays(Transform activeOrigin)
	{
		if (activeOrigin == _cachedRayOrigin && _suppressedDefaultRays.Count > 0)
			return;

		SetDefaultRaysSuppressed(false);
		_suppressedDefaultRays.Clear();
		_cachedRayOrigin = activeOrigin;

		if (defaultPointerRaysOverride != null && defaultPointerRaysOverride.Length > 0)
		{
			foreach (var lr in defaultPointerRaysOverride)
			{
				if (lr != null && lr != _pointerRay)
					_suppressedDefaultRays.Add(lr);
			}
			return;
		}

		if (activeOrigin == null) return;

		Transform current = activeOrigin;
		for (int depth = 0; depth < 5 && current != null; depth++)
		{
			if (IsRigRootStopNode(current)) break;

			LineRenderer[] found = current.GetComponentsInChildren<LineRenderer>(true);
			int addedCount = 0;
			foreach (var lr in found)
			{
				if (lr == null || lr == _pointerRay) continue;
				if (!_suppressedDefaultRays.Contains(lr))
				{
					_suppressedDefaultRays.Add(lr);
					addedCount++;
				}
			}

			if (addedCount > 0) break;
			current = current.parent;
		}
	}

	private static bool IsRigRootStopNode(Transform t)
	{
		if (t == null) return true;
		string n = t.name;
		if (n.IndexOf("Camera Offset", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
			n.IndexOf("XR Origin", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
			n.IndexOf("OVRCameraRig", System.StringComparison.OrdinalIgnoreCase) >= 0)
		{
			return true;
		}

		Component[] comps = t.GetComponents<Component>();
		foreach (var c in comps)
		{
			if (c == null) continue;
			string typeName = c.GetType().Name;
			if (typeName == "XROrigin" || typeName == "OVRCameraRig")
				return true;
		}

		return false;
	}

	private void SetDefaultRaysSuppressed(bool suppress)
	{
		if (_defaultRaysHidden == suppress) return;
		_defaultRaysHidden = suppress;

		for (int i = _suppressedDefaultRays.Count - 1; i >= 0; i--)
		{
			LineRenderer lr = _suppressedDefaultRays[i];
			if (lr == null)
			{
				_suppressedDefaultRays.RemoveAt(i);
				continue;
			}
			lr.forceRenderingOff = suppress;
		}
	}

	private void UpdatePointerRayVisual(Transform activeOrigin, bool visible, Vector3 start, Vector3 end, Color color)
	{
		bool showCustom = showPrecisionSegmentationRay && visible && _pointerRay != null;

		if (showCustom)
		{
			RefreshTrackedDefaultRays(activeOrigin);
			SetDefaultRaysSuppressed(true);

			_pointerRay.enabled = true;
			_pointerRay.SetPosition(0, start);
			_pointerRay.SetPosition(1, end);
			_pointerRay.startColor = color;
			_pointerRay.endColor = color;
		}
		else
		{
			if (_pointerRay != null) _pointerRay.enabled = false;
			SetDefaultRaysSuppressed(false);
		}
	}

	private void OnEnable()
	{
		if (triggerAction != null)
		{
			triggerAction.action.Enable();
			triggerAction.action.performed += OnTriggerPressed;
			triggerAction.action.canceled += OnTriggerReleased;
		}
		if (undoAction != null)
		{
			undoAction.action.Enable();
			undoAction.action.performed += OnUndoPressed;
			undoAction.action.canceled += OnUndoReleased;
		}
	}

	private void OnDisable()
	{
		StopDraggingPoint();
		ClearHoveredEditablePoint();
		_ignoredUntilLeftMarkObj = null;
		_pendingHoverAction = PendingHoverAction.None;
		UpdatePointerRayVisual(null, false, Vector3.zero, Vector3.zero, RayIdleColor);

		if (triggerAction != null)
		{
			triggerAction.action.performed -= OnTriggerPressed;
			triggerAction.action.canceled -= OnTriggerReleased;
			triggerAction.action.Disable();
		}
		if (undoAction != null)
		{
			undoAction.action.performed -= OnUndoPressed;
			undoAction.action.canceled -= OnUndoReleased;
			undoAction.action.Disable();
		}
	}

	private void OnDestroy()
	{
		ClearHoveredEditablePoint();
		SetDefaultRaysSuppressed(false);
		if (_pointerRayMat != null) Destroy(_pointerRayMat);
	}

	// =========================================================================
	// EDITABLE POINT HOVER & DUAL-BUTTON DRAG HELPERS
	// =========================================================================

	private void SetHoveredEditablePoint(EditablePointTarget target, bool enlargeMark = true)
	{
		if (_hoveredPoint.IsValid && _hoveredPoint.Matches(target))
		{
			if (_hasSavedHoverScale && target.markObj != null)
			{
				target.markObj.transform.localScale = enlargeMark
					? _hoveredPointOriginalScale * 1.38f
					: _hoveredPointOriginalScale;
			}
			return;
		}

		ClearHoveredEditablePoint();

		if (target.IsValid)
		{
			_hoveredPoint = target;
			_hoveredPointOriginalScale = target.markObj.transform.localScale;
			_hasSavedHoverScale = true;
			if (enlargeMark)
			{
				target.markObj.transform.localScale = _hoveredPointOriginalScale * 1.38f;
			}
		}
	}

	private void ClearHoveredEditablePoint()
	{
		if (_hasSavedHoverScale && _hoveredPoint.markObj != null)
		{
			_hoveredPoint.markObj.transform.localScale = _hoveredPointOriginalScale;
		}
		_hoveredPoint = default;
		_hasSavedHoverScale = false;
	}

	private static float GetScanScaleRatio(ScanController scan)
	{
		if (scan == null || Config.Instance == null || Config.Instance.scanScale <= 1e-6f)
			return 1f;
		return Mathf.Max(scan.transform.lossyScale.x / Config.Instance.scanScale, 0.05f);
	}

	private static float GetScaledSurfaceOffset(ScanController scan)
	{
		return Config.Instance.splineSurfaceOffset * GetScanScaleRatio(scan);
	}

	private static bool RaycastScanIncludingBackfaces(Vector3 rayOrigin, Vector3 rayDir, float maxDist, out RaycastHit hit)
	{
		bool prevBackfaces = Physics.queriesHitBackfaces;
		Physics.queriesHitBackfaces = true;
		try
		{
			return Physics.Raycast(rayOrigin, rayDir, out hit, maxDist, Config.Instance.scanRaycastLayer);
		}
		finally
		{
			Physics.queriesHitBackfaces = prevBackfaces;
		}
	}

	private static bool IsWorldPointOccludedByScan(Vector3 rayOrigin, Vector3 pointWorldPos, float clearance)
	{
		Vector3 toPoint = pointWorldPos - rayOrigin;
		float dist = toPoint.magnitude;
		float checkDist = dist - clearance;
		if (checkDist <= 1e-4f) return false;

		return RaycastScanIncludingBackfaces(rayOrigin, toPoint / dist, checkDist, out _);
	}

	private bool TryFindHoveredEditablePoint(
		Vector3 rayOrigin, Vector3 rayDir, bool segActive, SegmentationStage segStage,
		bool hasSurfaceHit, float surfaceHitDist, float surfaceScaleRatio,
		out EditablePointTarget target)
	{
		target = default;
		float frontGrace = (segActive && segStage == SegmentationStage.DefineBounds)
			? (0.0018f * surfaceScaleRatio)
			: (0.0030f * surfaceScaleRatio);
		float maxDist = hasSurfaceHit
			? Mathf.Min(Config.Instance.raycastMaxDistance, surfaceHitDist + frontGrace)
			: Config.Instance.raycastMaxDistance;

		bool found = false;

		if (segActive)
		{
			if (segStage == SegmentationStage.MarkPairs)
			{
				if (ToothSegmentationManager.Instance.TryRaycastPairPoint(
					rayOrigin, rayDir, maxDist,
					out ScanController hitScan, out int fdi, out bool isDistal, out _, out _, out GameObject markObj))
				{
					target = new EditablePointTarget
					{
						kind = EditablePointKind.SegPairPoint,
						scan = hitScan,
						fdiNumber = fdi,
						flag = isDistal,
						markObj = markObj
					};
					found = true;
				}
			}
			else if (segStage == SegmentationStage.DefineBounds)
			{
				if (ToothSegmentationManager.Instance.TryRaycastToothMarginPoint(
					rayOrigin, rayDir, maxDist,
					out ScanController hitScan, out int fdi, out AnnotationManager spline, out int ptIdx, out _, out _, out GameObject markObj))
				{
					target = new EditablePointTarget
					{
						kind = EditablePointKind.SegToothMargin,
						scan = hitScan,
						spline = spline,
						fdiNumber = fdi,
						pointIndex = ptIdx,
						markObj = markObj
					};
					found = true;
				}
			}
		}
		else if (IsMarkingPlanes && BaseBuilder.Instance != null)
		{
			// BaseBuilder: Occlusal (3) & Sagittal (2) planar points
			if (BaseBuilder.Instance.TryRaycastPlanarPoint(
				rayOrigin, rayDir, maxDist,
				out bool isSagittal, out int ptIdx, out _, out _, out GameObject markObj))
			{
				target = new EditablePointTarget
				{
					kind = EditablePointKind.BasePlanar,
					scan = markObj != null ? markObj.GetComponentInParent<ScanController>() : null,
					pointIndex = ptIdx,
					flag = isSagittal,
					markObj = markObj
				};
				found = true;
			}
		}
		else
		{
			// BaseBuilder: GumSkirt outline spline points (open OR closed)
			IReadOnlyList<AnnotationManager> splines = AnnotationManager.ActiveInstances;
			float bestDist = float.MaxValue;
			float bestPerpSq = float.MaxValue;

			for (int i = 0; i < splines.Count; i++)
			{
				AnnotationManager sp = splines[i];
				if (sp == null || sp.role != AnnotationManager.SplineRole.GumSkirt) continue;
				if (sp.TryRaycastPoint(rayOrigin, rayDir, maxDist, out int idx, out float dist, out float perpSq, out GameObject markObj))
				{
					bool isBetter = !found || (Mathf.Abs(dist - bestDist) < 0.025f ? perpSq < bestPerpSq : dist < bestDist);
					if (isBetter)
					{
						found = true;
						bestDist = dist;
						bestPerpSq = perpSq;
						target = new EditablePointTarget
						{
							kind = EditablePointKind.BaseGumSpline,
							scan = sp.GetComponentInParent<ScanController>(),
							spline = sp,
							pointIndex = idx,
							markObj = markObj
						};
					}
				}
			}
		}

		if (found && target.markObj != null)
		{
			float markScaleRatio = GetScanScaleRatio(target.scan);
			float clearance = Mathf.Max(target.markObj.transform.lossyScale.x * 0.75f, 0.0008f * markScaleRatio);
			if (IsWorldPointOccludedByScan(rayOrigin, target.markObj.transform.position, clearance))
			{
				target = default;
				return false;
			}
		}

		return found;
	}

	private void StartDraggingPoint(EditablePointTarget target)
	{
		if (!target.IsValid) return;

		_ignoredUntilLeftMarkObj = null;
		SetHoveredEditablePoint(target, enlargeMark: true);
		_draggedPoint = target;
		_isDraggingPoint = true;

		if (_hasSavedHoverScale && _draggedPoint.markObj != null)
		{
			_draggedPoint.markObj.transform.localScale = _hoveredPointOriginalScale * 1.45f;
		}

		switch (_draggedPoint.kind)
		{
			case EditablePointKind.SegPairPoint:
				ToothSegmentationManager.Instance?.BeginMovePairPoint(_draggedPoint.scan, _draggedPoint.fdiNumber, _draggedPoint.flag);
				break;
			case EditablePointKind.SegToothMargin:
				ToothSegmentationManager.Instance?.BeginMoveToothMarginPoint(_draggedPoint.scan, _draggedPoint.fdiNumber);
				break;
		}
	}

	private void MoveDraggedPoint(Vector3 worldPos, Vector3 worldNormal)
	{
		if (!_isDraggingPoint || !_draggedPoint.IsValid) return;

		switch (_draggedPoint.kind)
		{
			case EditablePointKind.BasePlanar:
				BaseBuilder.Instance?.MovePlanarPoint(_draggedPoint.flag, _draggedPoint.pointIndex, worldPos, worldNormal);
				break;

			case EditablePointKind.BaseGumSpline:
				_draggedPoint.spline?.MoveSplinePoint(_draggedPoint.pointIndex, worldPos, worldNormal);
				break;

			case EditablePointKind.SegPairPoint:
				ToothSegmentationManager.Instance?.MovePairPoint(_draggedPoint.scan, _draggedPoint.fdiNumber, _draggedPoint.flag, worldPos, worldNormal);
				break;

			case EditablePointKind.SegToothMargin:
				_draggedPoint.spline?.MoveSplinePoint(_draggedPoint.pointIndex, worldPos, worldNormal);
				break;
		}
	}

	private void StopDraggingPoint()
	{
		if (!_isDraggingPoint) return;

		EditablePointTarget finished = _draggedPoint;
		_isDraggingPoint = false;
		_draggedPoint = default;

		ClearHoveredEditablePoint();

		switch (finished.kind)
		{
			case EditablePointKind.BasePlanar:
				UIEvents.RequestUIMessage(finished.flag ? "Moved Sagittal point." : "Moved Occlusal point.");
				break;

			case EditablePointKind.BaseGumSpline:
				UIEvents.RequestUIMessage("Moved Gum outline point.");
				break;

			case EditablePointKind.SegPairPoint:
				ToothSegmentationManager.Instance?.EndMovePairPoint(finished.scan, finished.fdiNumber);
				break;

			case EditablePointKind.SegToothMargin:
				ToothSegmentationManager.Instance?.EndMoveToothMarginPoint(finished.fdiNumber);
				break;
		}
	}

	// =========================================================================
	// UPDATE LOOP
	// =========================================================================

	private void Update()
	{
		if (_suppressInputsUntilBothReleased && !IsTriggerHeld && !IsUndoHeld)
		{
			_suppressInputsUntilBothReleased = false;
		}

		Transform currentOrigin = ActivePointerOrigin;
		if (currentOrigin == null || _ghostMark == null || _closingGhostMark == null)
		{
			if (_isDraggingPoint) StopDraggingPoint();
			ClearHoveredEditablePoint();
			UpdatePointerRayVisual(null, false, Vector3.zero, Vector3.zero, RayIdleColor);
			return;
		}

		// Resolve pending dual-button chord window
		if (_pendingHoverAction != PendingHoverAction.None)
		{
			if (IsTriggerHeld && IsUndoHeld && _pendingPointTarget.IsValid)
			{
				EditablePointTarget target = _pendingPointTarget;
				_pendingHoverAction = PendingHoverAction.None;
				_pendingPointTarget = default;
				StartDraggingPoint(target);
			}
			else
			{
				_pendingHoverTimer -= Time.deltaTime;
				if (_pendingHoverTimer <= 0f)
				{
					PendingHoverAction toRun = _pendingHoverAction;
					_pendingHoverAction = PendingHoverAction.None;
					_pendingPointTarget = default;

					if (toRun == PendingHoverAction.Trigger)
						ExecutePendingTriggerAction();
					else if (toRun == PendingHoverAction.Undo)
						ExecuteNormalUndoAction();
				}
			}
		}

		// Active dual-button point drag: glide hovered point along the scan surface
		if (_isDraggingPoint)
		{
			if (!_draggedPoint.IsValid || !IsTriggerHeld || !IsUndoHeld)
			{
				StopDraggingPoint();
				_suppressInputsUntilBothReleased = true;
			}
			else
			{
				if (Physics.Raycast(currentOrigin.position, currentOrigin.forward, out RaycastHit dragHit, Config.Instance.raycastMaxDistance, Config.Instance.scanRaycastLayer))
				{
					bool dragOccludedByBackface = RaycastScanIncludingBackfaces(
						currentOrigin.position, currentOrigin.forward, dragHit.distance, out RaycastHit dragOccHit)
						&& dragOccHit.distance < dragHit.distance - 1e-4f;

					if (!dragOccludedByBackface)
					{
						ScanController dragScan = dragHit.collider.GetComponentInParent<ScanController>();
						if (_draggedPoint.scan == null || dragScan == _draggedPoint.scan)
						{
							Vector3 newPos = dragHit.point + (dragHit.normal * GetScaledSurfaceOffset(dragScan));
							MoveDraggedPoint(newPos, dragHit.normal);
						}
					}
				}

				_ghostMark.SetActive(false);
				_closingGhostMark.SetActive(false);
				Vector3 rayEnd = _draggedPoint.markObj != null
					? _draggedPoint.markObj.transform.position
					: currentOrigin.position + (currentOrigin.forward * 0.5f);
				UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, rayEnd, RayDragHandleColor);
				return;
			}
		}

		bool segActive = IsSegmentingTeeth;
		SegmentationStage segStage = segActive ? ToothSegmentationManager.Instance.CurrentStage : SegmentationStage.Inactive;

		// Raycast the scan surface (front-only for valid placement, plus double-sided for occlusion)
		// so Stage 1-3 & BaseBuilder hover checks and clicks never x-ray through front OR hollow back faces.
		bool hasFrontSurfaceHit = Physics.Raycast(
			currentOrigin.position,
			currentOrigin.forward,
			out RaycastHit hit,
			Config.Instance.raycastMaxDistance,
			Config.Instance.scanRaycastLayer);

		bool hasOcclusionHit = RaycastScanIncludingBackfaces(
			currentOrigin.position,
			currentOrigin.forward,
			Config.Instance.raycastMaxDistance,
			out RaycastHit occlusionHit);

		bool frontOccludedByBackface = hasFrontSurfaceHit && hasOcclusionHit && (occlusionHit.distance < hit.distance - 1e-4f);
		bool hasRawSurfaceHit = hasFrontSurfaceHit && !frontOccludedByBackface;

		ScanController rawHitScan = hasRawSurfaceHit ? hit.collider.GetComponentInParent<ScanController>() : null;
		ScanController occlusionHitScan = hasOcclusionHit ? occlusionHit.collider.GetComponentInParent<ScanController>() : null;
		float surfaceScaleRatio = GetScanScaleRatio(hasRawSurfaceHit ? rawHitScan : occlusionHitScan);

		// Stage 2 (EditAxes): prioritize direct pointer hover & trigger-drag on Red Axis Handles
		if (segActive && segStage == SegmentationStage.EditAxes)
		{
			ClearHoveredEditablePoint();
			_ignoredUntilLeftMarkObj = null;

			if (_draggedAxisHandle != null)
			{
				if (IsTriggerHeld)
				{
					Vector3 targetWorld = currentOrigin.position + (currentOrigin.forward * _axisDragDistance);
					ToothSegmentationManager.Instance.DragToothAxisTowardWorldPoint(
						_draggedAxisHandle.Scan, _draggedAxisHandle.FdiNumber, targetWorld);
					_ghostMark.SetActive(false);
					_closingGhostMark.SetActive(false);
					UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, _draggedAxisHandle.transform.position, RayDragHandleColor);
					return;
				}
				else
				{
					_draggedAxisHandle = null;
					ToothSegmentationManager.Instance.EndAxisHandleDrag();
				}
			}

			float axisMaxDist = hasOcclusionHit
				? Mathf.Min(Config.Instance.raycastMaxDistance, occlusionHit.distance + (0.005f * surfaceScaleRatio))
				: Config.Instance.raycastMaxDistance;

			if (ToothSegmentationManager.Instance.TryRaycastAxisHandle(
				currentOrigin.position, currentOrigin.forward, axisMaxDist,
				out ToothAxisHandle hitHandle, out float hitDist))
			{
				float handleScaleRatio = GetScanScaleRatio(hitHandle.Scan);
				float handleClearance = Mathf.Max(hitHandle.transform.lossyScale.x * 0.75f, 0.002f * handleScaleRatio);
				if (!IsWorldPointOccludedByScan(currentOrigin.position, hitHandle.transform.position, handleClearance))
				{
					_hoveredAxisHandle = hitHandle;
					_axisDragDistance = hitDist;
					_hoveredScan = hitHandle.Scan;
					_currentSpline = null;
					_hasSurfaceHit = false;
					_surfaceIsClosingSnap = false;
					ToothSegmentationManager.Instance.SetHoveredAxisHandle(hitHandle.FdiNumber);
					_ghostMark.SetActive(false);
					_closingGhostMark.SetActive(false);
					UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, hitHandle.transform.position, RayHoverHandleColor);
					return;
				}
			}

			if (_hoveredAxisHandle != null)
			{
				_hoveredAxisHandle = null;
				ToothSegmentationManager.Instance.SetHoveredAxisHandle(-1);
			}
		}
		else
		{
			_hoveredAxisHandle = null;
			if (_draggedAxisHandle != null)
			{
				_draggedAxisHandle = null;
				ToothSegmentationManager.Instance?.EndAxisHandleDrag();
			}
		}

		// Resolve scan surface hit state (scan, active spline, and closing-loop snap state)
		_hasSurfaceHit = false;
		_hoveredScan = null;
		_currentSpline = null;
		_surfaceIsClosingSnap = false;
		Vector3 rawHitPoint = Vector3.zero;

		if (hasRawSurfaceHit)
		{
			_hoveredScan = rawHitScan;
			rawHitPoint = hit.point;
			float scaledSurfaceOffset = GetScaledSurfaceOffset(_hoveredScan);

			if (segActive && _hoveredScan != null && ToothSegmentationManager.Instance.IsScanInActiveContext(_hoveredScan))
			{
				if (segStage == SegmentationStage.MarkPairs || segStage == SegmentationStage.EditAxes)
				{
					_hasSurfaceHit = true;
					_surfacePos = hit.point + (hit.normal * scaledSurfaceOffset);
					_surfaceNormal = hit.normal;
				}
				else if (segStage == SegmentationStage.DefineBounds)
				{
					_currentSpline = ToothSegmentationManager.Instance.GetOrCreateActiveToothSpline(_hoveredScan);
					if (_currentSpline != null && !_currentSpline.bClosed)
					{
						Vector3 potentialPosition = hit.point + (hit.normal * scaledSurfaceOffset);
						if (_currentSpline.WillSnapToStart(potentialPosition, out Vector3 snapPos, out Vector3 snapNorm))
						{
							_hasSurfaceHit = true;
							_surfacePos = snapPos;
							_surfaceNormal = snapNorm;
							_surfaceIsClosingSnap = true;
						}
						else
						{
							_hasSurfaceHit = true;
							_surfacePos = potentialPosition;
							_surfaceNormal = hit.normal;
						}
					}
					else if (ToothSegmentationManager.Instance.IsScanInActiveContext(_hoveredScan))
					{
						// Allow clicking directly onto the paired partner jaw (or advancing past a closed loop)
						_hasSurfaceHit = true;
						_surfacePos = hit.point + (hit.normal * scaledSurfaceOffset);
						_surfaceNormal = hit.normal;
					}
				}
			}
			else if (!segActive)
			{
				Transform hitParent = hit.collider.transform.parent;
				if (hitParent != null)
				{
					IReadOnlyList<AnnotationManager> splines = AnnotationManager.ActiveInstances;
					for (int i = 0; i < splines.Count; i++)
					{
						AnnotationManager spline = splines[i];
						if (spline != null && spline.role == AnnotationManager.SplineRole.GumSkirt && spline.transform.IsChildOf(hitParent))
						{
							_currentSpline = spline;
							break;
						}
					}
				}

				if (_currentSpline != null && (IsMarkingPlanes || !_currentSpline.bClosed))
				{
					Vector3 potentialPosition = hit.point + (hit.normal * scaledSurfaceOffset);
					if (!IsMarkingPlanes && _currentSpline.WillSnapToStart(potentialPosition, out Vector3 snapPos, out Vector3 snapNorm))
					{
						_hasSurfaceHit = true;
						_surfacePos = snapPos;
						_surfaceNormal = snapNorm;
						_surfaceIsClosingSnap = true;
					}
					else
					{
						_hasSurfaceHit = true;
						_surfacePos = potentialPosition;
						_surfaceNormal = hit.normal;
					}
				}
			}
		}

		// Check if aiming at any unoccluded movable placed point (BaseBuilder planes/gum outline OR Segmentation Stage 1/3 points)
		bool foundEditable = TryFindHoveredEditablePoint(
			currentOrigin.position,
			currentOrigin.forward,
			segActive,
			segStage,
			hasOcclusionHit,
			hasOcclusionHit ? occlusionHit.distance : Config.Instance.raycastMaxDistance,
			surfaceScaleRatio,
			out EditablePointTarget hoveredPt);

		// Ignore a freshly placed point until the pointer leaves it once (eliminates instant bloat/laggy feel)
		if (_ignoredUntilLeftMarkObj != null)
		{
			if (!foundEditable || hoveredPt.markObj != _ignoredUntilLeftMarkObj)
			{
				_ignoredUntilLeftMarkObj = null;
			}
			else
			{
				foundEditable = false;
				hoveredPt = default;
			}
		}

		if (foundEditable)
		{
			if (_hoveredScan == null) _hoveredScan = hoveredPt.scan;
			if (_currentSpline == null)
			{
				if (hoveredPt.kind == EditablePointKind.BaseGumSpline)
					_currentSpline = hoveredPt.spline;
				else if (hoveredPt.kind == EditablePointKind.SegToothMargin &&
					ToothSegmentationManager.Instance != null &&
					hoveredPt.fdiNumber == ToothSegmentationManager.Instance.CurrentToothFDI)
					_currentSpline = hoveredPt.spline;
			}

			// If hovering Point 0 of an active open spline (3+ pts), treat single-click Trigger as loop close
			// while still allowing Trigger+Undo to move Point 0!
			bool isHoveringActiveSplineStart =
				(hoveredPt.kind == EditablePointKind.SegToothMargin || hoveredPt.kind == EditablePointKind.BaseGumSpline) &&
				hoveredPt.spline != null &&
				hoveredPt.spline == _currentSpline &&
				hoveredPt.pointIndex == 0 &&
				!_currentSpline.bClosed &&
				_currentSpline.PointCount >= 3;

			if (isHoveringActiveSplineStart && _currentSpline.TryGetPointWorldPose(0, out Vector3 startWorldPos, out Vector3 startWorldNorm))
			{
				_hasSurfaceHit = true;
				_surfacePos = startWorldPos;
				_surfaceNormal = startWorldNorm;
				_surfaceIsClosingSnap = true;

				SetHoveredEditablePoint(hoveredPt, enlargeMark: false);
				float roleScale = (_currentSpline.role == AnnotationManager.SplineRole.ToothMargin)
					? Config.Instance.toothSplineRadiusMult
					: 1f;
				_closingGhostMark.transform.localScale = Config.Instance.closingGhostMarkPrefab.transform.localScale * (_currentSpline.transform.lossyScale.x * roleScale);
				_ghostMark.SetActive(false);
				_closingGhostMark.SetActive(true);
				_closingGhostMark.transform.SetPositionAndRotation(startWorldPos, Quaternion.LookRotation(startWorldNorm));
				UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, startWorldPos, RayHoverHandleColor);
				return;
			}

			// Hovering a non-start placed point -> do not snap-close onto a different point
			_surfaceIsClosingSnap = false;
			SetHoveredEditablePoint(hoveredPt, enlargeMark: true);
			_ghostMark.SetActive(false);
			_closingGhostMark.SetActive(false);
			UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, hoveredPt.markObj.transform.position, RayHoverHandleColor);
			return;
		}

		ClearHoveredEditablePoint();

		// Standard non-hovered visuals
		if (segActive && _hoveredScan != null)
		{
			if (segStage == SegmentationStage.MarkPairs || segStage == SegmentationStage.EditAxes)
			{
				_ghostMark.transform.localScale = Config.Instance.ghostMarkPrefab.transform.localScale * (_hoveredScan.transform.lossyScale.x * 0.65f);
				_ghostMark.SetActive(true);
				_closingGhostMark.SetActive(false);
				_ghostMark.transform.SetPositionAndRotation(_surfacePos, Quaternion.LookRotation(_surfaceNormal));
				UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, rawHitPoint, RayIdleColor);
				return;
			}

			if (segStage == SegmentationStage.DefineBounds)
			{
				if (_hasSurfaceHit)
				{
					float roleScale = Config.Instance.toothSplineRadiusMult;
					float hostScale = (_currentSpline != null ? _currentSpline.transform.lossyScale.x : _hoveredScan.transform.lossyScale.x);
					_ghostMark.transform.localScale = Config.Instance.ghostMarkPrefab.transform.localScale * (hostScale * roleScale);
					_closingGhostMark.transform.localScale = Config.Instance.closingGhostMarkPrefab.transform.localScale * (hostScale * roleScale);

					if (_surfaceIsClosingSnap)
					{
						_ghostMark.SetActive(false);
						_closingGhostMark.SetActive(true);
						_closingGhostMark.transform.SetPositionAndRotation(_surfacePos, Quaternion.LookRotation(_surfaceNormal));
						UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, _surfacePos, RayHoverHandleColor);
						return;
					}
					else
					{
						_ghostMark.SetActive(true);
						_closingGhostMark.SetActive(false);
						_ghostMark.transform.SetPositionAndRotation(_surfacePos, Quaternion.LookRotation(_surfaceNormal));
						UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, rawHitPoint, RayIdleColor);
						return;
					}
				}

				_ghostMark.SetActive(false);
				_closingGhostMark.SetActive(false);
				UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, rawHitPoint, RayIdleColor);
				return;
			}

			// Stage 4 (ExtractedMeshes): restore normal ray so user can grab individual teeth freely
			_ghostMark.SetActive(false);
			_closingGhostMark.SetActive(false);
			UpdatePointerRayVisual(currentOrigin, false, Vector3.zero, Vector3.zero, RayIdleColor);
			return;
		}

		// Standard BaseBuilder Planes & GumSkirt Spline: use normal ray
		UpdatePointerRayVisual(currentOrigin, false, Vector3.zero, Vector3.zero, RayIdleColor);

		if (!segActive && _currentSpline != null && _hasSurfaceHit)
		{
			_ghostMark.transform.localScale = Config.Instance.ghostMarkPrefab.transform.localScale * _currentSpline.transform.lossyScale.x;
			_closingGhostMark.transform.localScale = Config.Instance.closingGhostMarkPrefab.transform.localScale * _currentSpline.transform.lossyScale.x;

			if (_surfaceIsClosingSnap)
			{
				_ghostMark.SetActive(false);
				_closingGhostMark.SetActive(true);
				_closingGhostMark.transform.SetPositionAndRotation(_surfacePos, Quaternion.LookRotation(_surfaceNormal));
			}
			else
			{
				_ghostMark.SetActive(true);
				_closingGhostMark.SetActive(false);
				_ghostMark.transform.SetPositionAndRotation(_surfacePos, Quaternion.LookRotation(_surfaceNormal));
			}
			return;
		}

		_ghostMark.SetActive(false);
		_closingGhostMark.SetActive(false);
	}

	// =========================================================================
	// INPUT HANDLERS (SINGLE PRESS VS DUAL-BUTTON HOLD TO MOVE HOVERED POINT)
	// =========================================================================

	private void OnTriggerPressed(InputAction.CallbackContext context)
	{
		if (_suppressInputsUntilBothReleased || _isDraggingPoint) return;

		if (IsSegmentingTeeth && ToothSegmentationManager.Instance.CurrentStage == SegmentationStage.EditAxes && _hoveredAxisHandle != null)
		{
			_draggedAxisHandle = _hoveredAxisHandle;
			ToothSegmentationManager.Instance.BeginAxisHandleDrag(_draggedAxisHandle.Scan, _draggedAxisHandle.FdiNumber);
			return;
		}

		// If Undo was just pressed while hovering a point, immediately enter dual-button drag
		if (_pendingHoverAction == PendingHoverAction.Undo && _pendingPointTarget.IsValid)
		{
			EditablePointTarget target = _pendingPointTarget;
			_pendingHoverAction = PendingHoverAction.None;
			_pendingPointTarget = default;
			StartDraggingPoint(target);
			return;
		}

		if (_hoveredPoint.IsValid)
		{
			if (IsUndoHeld)
			{
				StartDraggingPoint(_hoveredPoint);
				return;
			}

			// Start brief chord window so pressing Trigger + Undo moves the point instead of placing/closing
			_pendingHoverAction = PendingHoverAction.Trigger;
			_pendingHoverTimer = dualButtonChordWindow;
			_pendingPointTarget = _hoveredPoint;
			_pendingHasSurfaceHit = _hasSurfaceHit;
			_pendingSurfacePos = _surfacePos;
			_pendingSurfaceNormal = _surfaceNormal;
			_pendingIsClosingSnap = _surfaceIsClosingSnap;
			_pendingScan = _hoveredScan;
			_pendingSpline = _currentSpline;
			_pendingSegActive = IsSegmentingTeeth;
			return;
		}

		ExecuteTriggerAction(IsSegmentingTeeth, _hasSurfaceHit, _surfacePos, _surfaceNormal, _surfaceIsClosingSnap, _hoveredScan, _currentSpline);
	}

	private void OnTriggerReleased(InputAction.CallbackContext context)
	{
		if (_draggedAxisHandle != null)
		{
			_draggedAxisHandle = null;
			ToothSegmentationManager.Instance?.EndAxisHandleDrag();
		}

		if (_isDraggingPoint)
		{
			StopDraggingPoint();
			_suppressInputsUntilBothReleased = true;
			return;
		}

		// Quick tap on Trigger while hovering a point (e.g. snapping to 1st point to close loop) executes immediately on release
		if (_pendingHoverAction == PendingHoverAction.Trigger)
		{
			_pendingHoverAction = PendingHoverAction.None;
			_pendingPointTarget = default;
			ExecutePendingTriggerAction();
		}
	}

	private void OnUndoPressed(InputAction.CallbackContext context)
	{
		if (_suppressInputsUntilBothReleased || _isDraggingPoint) return;

		// If Trigger was just pressed while hovering a point, immediately enter dual-button drag
		if (_pendingHoverAction == PendingHoverAction.Trigger && _pendingPointTarget.IsValid)
		{
			EditablePointTarget target = _pendingPointTarget;
			_pendingHoverAction = PendingHoverAction.None;
			_pendingPointTarget = default;
			StartDraggingPoint(target);
			return;
		}

		if (_hoveredPoint.IsValid)
		{
			if (IsTriggerHeld)
			{
				StartDraggingPoint(_hoveredPoint);
				return;
			}

			// Start brief chord window so pressing Undo + Trigger moves the point instead of deleting the last one
			_pendingHoverAction = PendingHoverAction.Undo;
			_pendingHoverTimer = dualButtonChordWindow;
			_pendingPointTarget = _hoveredPoint;
			return;
		}

		ExecuteNormalUndoAction();
	}

	private void OnUndoReleased(InputAction.CallbackContext context)
	{
		if (_isDraggingPoint)
		{
			StopDraggingPoint();
			_suppressInputsUntilBothReleased = true;
			return;
		}

		if (_pendingHoverAction == PendingHoverAction.Undo)
		{
			_pendingHoverAction = PendingHoverAction.None;
			_pendingPointTarget = default;
			ExecuteNormalUndoAction();
		}
	}

	private void ExecutePendingTriggerAction()
	{
		ExecuteTriggerAction(_pendingSegActive, _pendingHasSurfaceHit, _pendingSurfacePos, _pendingSurfaceNormal, _pendingIsClosingSnap, _pendingScan, _pendingSpline);
	}

	private void ExecuteTriggerAction(bool segActive, bool hasSurface, Vector3 pos, Vector3 normal, bool forceCloseLoop, ScanController scan, AnnotationManager spline)
	{
		if (!hasSurface) return;

		if (segActive)
		{
			if (scan != null)
			{
				SegmentationStage stage = ToothSegmentationManager.Instance.CurrentStage;
				ToothSegmentationManager.Instance.HandlePointerTrigger(pos, normal, scan, forceCloseLoop);

				if (stage == SegmentationStage.MarkPairs)
				{
					_ignoredUntilLeftMarkObj = ToothSegmentationManager.Instance.LastPlacedPairMarkObj;
				}
				else if (stage == SegmentationStage.DefineBounds && !forceCloseLoop)
				{
					AnnotationManager activeSpline = spline != null ? spline : ToothSegmentationManager.Instance.GetOrCreateActiveToothSpline(scan);
					_ignoredUntilLeftMarkObj = (activeSpline != null && !activeSpline.bClosed) ? activeSpline.LastPlacedMarkObj : null;
				}
			}
			return;
		}

		if (spline != null)
		{
			if (IsMarkingPlanes)
			{
				BaseBuilder.Instance.AddPlanarPoint(pos, normal, spline.transform);
				_ignoredUntilLeftMarkObj = BaseBuilder.Instance.LastPlacedMarkObj;
			}
			else if (!spline.bClosed)
			{
				if (forceCloseLoop && spline.PointCount >= 3)
				{
					spline.ForceCloseLoop();
					_ignoredUntilLeftMarkObj = null;
				}
				else
				{
					spline.AddSplinePoint(pos, normal);
					_ignoredUntilLeftMarkObj = spline.bClosed ? null : spline.LastPlacedMarkObj;
				}
			}
		}
	}

	private void ExecuteNormalUndoAction()
	{
		_ignoredUntilLeftMarkObj = null;

		if (IsSegmentingTeeth)
		{
			ToothSegmentationManager.Instance.UndoLastPoint();
		}
		else if (IsMarkingPlanes)
		{
			BaseBuilder.Instance.RemoveLastPlanarPoint();
		}
		else if (_currentSpline != null)
		{
			_currentSpline.RemoveLastSplinePoint();
		}
	}
}
