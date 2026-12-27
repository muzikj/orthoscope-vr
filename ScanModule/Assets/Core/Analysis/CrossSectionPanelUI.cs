using System.Globalization;
using ScanModule.Analysis;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// Interactive World-Space VR UI panel for the Incisor 2D Cross-Section + Overjet/Overbite tool.
/// Supports XR UI Ray clicks and drags directly on the 2D cross-section graphic (always sticking
/// magnetically to the sliced cast outlines, taking priority over second-hand 3D collisions) while
/// staying 100% synced with the 3D cast landmarks, right-triangle legs, and OrthodonticAnalysisManager.
/// Generate a ready-to-tweak boilerplate hierarchy via:
///   Tools -> Dental Scan -> Build Cross-Section 2D Panel (Boilerplate)
/// </summary>
public class CrossSectionPanelUI : MonoBehaviour
{
	[Header("Behavior")]
	[Tooltip("Automatically show the panel root when Overjet or Overbite tool is active and hide it otherwise.")]
	public bool autoShowWithTool = true;
	[Tooltip("Optional root object to toggle on/off when autoShowWithTool is true (defaults to first child if null).")]
	public GameObject panelRoot;

	[Header("2D Cross-Section Viewport")]
	public CrossSection2DGraphic crossSectionGraphic;

	[Header("Dynamic Leg Readout Labels (Inside Viewport)")]
	public TextMeshProUGUI horizontalLegLabel;
	public TextMeshProUGUI verticalLegLabel;
	public TextMeshProUGUI hypotenuseLegLabel;

	[Header("Header & Status Labels")]
	public TextMeshProUGUI titleText;
	public TextMeshProUGUI promptText;
	public TextMeshProUGUI planeStatusText;
	public TextMeshProUGUI resultSummaryText;

	private float _zoomMultiplier = 1f;
	private bool _isDragging2DPoint = false;
	private bool _draggingUpperPoint = true;
	private bool _subscribed = false;

	private void OnEnable()
	{
		BindViewportEvents(true);
		TrySubscribe();
		RefreshUI();
	}

	private void Start()
	{
		BindViewportEvents(true);
		TrySubscribe();
		RefreshUI();
	}

	private void OnDisable()
	{
		End2DDrag();
		BindViewportEvents(false);
		Unsubscribe();
	}

	private void BindViewportEvents(bool bind)
	{
		if (crossSectionGraphic == null) return;
		crossSectionGraphic.PointerDown -= OnPointerDown;
		crossSectionGraphic.PointerDrag -= OnDrag;
		crossSectionGraphic.PointerUp   -= OnPointerUp;
		crossSectionGraphic.PointerMove -= OnPointerMove;
		crossSectionGraphic.PointerExit -= OnPointerExit;

		if (bind)
		{
			crossSectionGraphic.PointerDown += OnPointerDown;
			crossSectionGraphic.PointerDrag += OnDrag;
			crossSectionGraphic.PointerUp   += OnPointerUp;
			crossSectionGraphic.PointerMove += OnPointerMove;
			crossSectionGraphic.PointerExit += OnPointerExit;
		}
	}

	private void TrySubscribe()
	{
		if (_subscribed || OrthodonticAnalysisManager.Instance == null) return;
		OrthodonticAnalysisManager.Instance.OnAnalysisStateChanged += RefreshUI;
		OrthodonticAnalysisManager.Instance.OnCrossSectionChanged += RefreshUI;
		_subscribed = true;
	}

	private void Unsubscribe()
	{
		if (!_subscribed) return;
		if (OrthodonticAnalysisManager.Instance != null)
		{
			OrthodonticAnalysisManager.Instance.OnAnalysisStateChanged -= RefreshUI;
			OrthodonticAnalysisManager.Instance.OnCrossSectionChanged -= RefreshUI;
		}
		_subscribed = false;
	}

	public void RefreshUI()
	{
		if (!_subscribed) TrySubscribe();

		OrthodonticAnalysisManager mgr = OrthodonticAnalysisManager.Instance;
		bool showPanel = mgr != null && mgr.IsActive && mgr.IsOverjetOrOverbiteActive;

		if (autoShowWithTool)
		{
			GameObject target = panelRoot != null ? panelRoot : (transform.childCount > 0 ? transform.GetChild(0).gameObject : null);
			if (target != null && target != gameObject)
				target.SetActive(showPanel);
		}

		if (!showPanel)
		{
			End2DDrag();
			return;
		}

		CrossSectionSliceResult slice = mgr.LatestCrossSectionSlice;
		OverjetOverbiteMeasurementPair pair = mgr.ActiveOverjetOverbitePair;
		bool isOverbite = mgr.CurrentToolMode == AnalysisToolMode.Overbite;
		int fdi = mgr.ActiveIncisorFdi;

		if (crossSectionGraphic != null)
		{
			crossSectionGraphic.SetData(slice, pair, isOverbite, _zoomMultiplier);
		}

		if (titleText != null)
		{
			string modeName = isOverbite ? "Overbite" : "Overjet";
			titleText.text = $"{modeName} — Tooth {fdi} ({OverjetOverbiteController.GetIncisorShortName(fdi)}) — 2D Cross-Section";
		}

		if (promptText != null)
		{
			promptText.text = mgr.GetOverjetOverbitePrompt();
		}

		if (planeStatusText != null && mgr.GetActiveIncisorPlaneInfo(out bool perpMd, out float slideMm, out float yawDeg))
		{
			string orient = perpMd ? "Perp M-D" : "Sagittal";
			string lockState = mgr.CurrentCrossSectionPlaneMode switch
			{
				CrossSectionPlaneManipulationMode.SlideMesialDistal          => "UNLOCKED: Slide M-D",
				CrossSectionPlaneManipulationMode.RotateAroundOcclusalNormal => "UNLOCKED: Rotate Yaw",
				_                                                            => "LOCKED"
			};
			string slideStr = MeasurementUnits.FormatLengthFromMm(slideMm, includeSign: true);
			string yawStr = MeasurementUnits.UseDegrees
				? $"{yawDeg.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture)}\u00B0"
				: $"{(yawDeg * Mathf.Deg2Rad).ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture)} rad";
			planeStatusText.text = $"Plane: {orient} | {lockState} | Slide {slideStr} | Yaw {yawStr}";
		}

		if (resultSummaryText != null)
		{
			if (pair != null && pair.hasUpperPoint && pair.hasLowerPoint)
			{
				string ojVal = MeasurementUnits.FormatLengthFromMm(pair.signedHorizontalMm, includeSign: true);
				string obVal = MeasurementUnits.FormatLengthFromMm(pair.signedVerticalMm, includeSign: true);
				string hypVal = MeasurementUnits.FormatLengthFromMm(pair.hypotenuseMm);
				bool showHypo = Config.Instance == null || Config.Instance.showOverjetOverbiteHypotenuse;
				resultSummaryText.text = showHypo
					? $"Horizontal: {ojVal}  |  Vertical: {obVal}  |  Diag: {hypVal}\n{pair.interpretation}"
					: $"Horizontal: {ojVal}  |  Vertical: {obVal}\n{pair.interpretation}";
			}
			else
			{
				resultSummaryText.text = "Click Upper & Lower incisor outlines (in 2D or 3D) to compute right-triangle values.";
			}
		}

		UpdateViewportLegLabels(slice, pair, isOverbite);
	}

	private void UpdateViewportLegLabels(CrossSectionSliceResult slice, OverjetOverbiteMeasurementPair pair, bool isOverbite)
	{
		bool hasBoth = crossSectionGraphic != null && slice != null && slice.frame.isValid &&
			pair != null && pair.hasUpperPoint && pair.hasLowerPoint;

		if (!hasBoth)
		{
			if (horizontalLegLabel != null) horizontalLegLabel.gameObject.SetActive(false);
			if (verticalLegLabel != null)   verticalLegLabel.gameObject.SetActive(false);
			if (hypotenuseLegLabel != null) hypotenuseLegLabel.gameObject.SetActive(false);
			return;
		}

		Vector2 uPx = crossSectionGraphic.MmToRectLocal(slice.frame.UpperLocalTo2DMm(pair.upperPointLocal));
		Vector2 lPx = crossSectionGraphic.MmToRectLocal(slice.frame.UpperLocalTo2DMm(pair.lowerPointLocal));
		Vector2 cornerPx = new(lPx.x, uPx.y);

		bool showHypo = Config.Instance == null || Config.Instance.showOverjetOverbiteHypotenuse;
		Color critCol = Config.Instance != null ? Config.Instance.crossSectionCriticalLegColor  : new Color(0.00f, 0.56f, 0.45f, 1.00f);
		Color secCol  = Config.Instance != null ? Config.Instance.crossSectionSecondaryLegColor : new Color(0.32f, 0.38f, 0.48f, 1.00f);
		Color hypoCol = Config.Instance != null ? Config.Instance.crossSectionHypotenuseColor   : new Color(0.45f, 0.50f, 0.58f, 0.85f);

		// Horizontal leg label (critical in Overjet)
		if (horizontalLegLabel != null)
		{
			horizontalLegLabel.gameObject.SetActive(true);
			horizontalLegLabel.text = MeasurementUnits.FormatLengthFromMm(pair.signedHorizontalMm, includeSign: true);
			horizontalLegLabel.fontSize = isOverbite ? 14f : 20f;
			horizontalLegLabel.fontStyle = isOverbite ? FontStyles.Normal : FontStyles.Bold;
			horizontalLegLabel.color = isOverbite ? secCol : critCol;
			float yShift = (uPx.y >= lPx.y) ? 16f : -16f;
			horizontalLegLabel.rectTransform.anchoredPosition = ((uPx + cornerPx) * 0.5f) + new Vector2(0f, yShift);
		}

		// Vertical leg label (critical in Overbite)
		if (verticalLegLabel != null)
		{
			verticalLegLabel.gameObject.SetActive(true);
			verticalLegLabel.text = MeasurementUnits.FormatLengthFromMm(pair.signedVerticalMm, includeSign: true);
			verticalLegLabel.fontSize = isOverbite ? 20f : 14f;
			verticalLegLabel.fontStyle = isOverbite ? FontStyles.Bold : FontStyles.Normal;
			verticalLegLabel.color = isOverbite ? critCol : secCol;
			float xShift = (lPx.x >= uPx.x) ? 38f : -38f;
			verticalLegLabel.rectTransform.anchoredPosition = ((cornerPx + lPx) * 0.5f) + new Vector2(xShift, 0f);
		}

		// Smaller diagonal hypotenuse label (optional via Config)
		if (hypotenuseLegLabel != null)
		{
			hypotenuseLegLabel.gameObject.SetActive(showHypo);
			if (showHypo)
			{
				hypotenuseLegLabel.text = MeasurementUnits.FormatLengthFromMm(pair.hypotenuseMm);
				hypotenuseLegLabel.fontSize = 11.5f;
				hypotenuseLegLabel.fontStyle = FontStyles.Italic;
				hypotenuseLegLabel.color = hypoCol;
				Vector2 diagNormal = new Vector2(-(lPx.y - uPx.y), lPx.x - uPx.x);
				diagNormal = diagNormal.sqrMagnitude > 1e-4f ? diagNormal.normalized : Vector2.left;
				// Push hypotenuse label away from cornerPx so it never overlaps the catheti labels
				if (Vector2.Dot(diagNormal, cornerPx - ((uPx + lPx) * 0.5f)) > 0f)
					diagNormal = -diagNormal;
				hypotenuseLegLabel.rectTransform.anchoredPosition = ((uPx + lPx) * 0.5f) + (diagNormal * 18f);
			}
		}
	}

	// =========================================================================
	// 2D POINTER INTERACTION (WORKS WITH XR UI RAY INTERACTOR + MOUSE)
	// =========================================================================

	public void OnPointerMove(PointerEventData eventData)
	{
		if (crossSectionGraphic == null || !TryEventToViewportMm(eventData, out Vector2 rectLocal, out Vector2 ptMm))
		{
			crossSectionGraphic?.SetHoverState(-1, false, Vector2.zero);
			return;
		}

		int hitIdx = FindHovered2DPointIndex(rectLocal);
		if (hitIdx >= 0)
		{
			crossSectionGraphic.SetHoverState(hitIdx, false, Vector2.zero);
			return;
		}

		OrthodonticAnalysisManager mgr = OrthodonticAnalysisManager.Instance;
		CrossSectionSliceResult slice = mgr != null ? mgr.LatestCrossSectionSlice : null;
		OverjetOverbiteMeasurementPair pair = mgr != null ? mgr.ActiveOverjetOverbitePair : null;
		if (slice != null && pair != null)
		{
			bool previewUpper = !pair.hasUpperPoint || (pair.hasUpperPoint && pair.hasLowerPoint);
			if (pair.hasUpperPoint && pair.hasLowerPoint)
			{
				slice.TrySnapToNearestOutline(ptMm, true, out _, out _, out float dU);
				slice.TrySnapToNearestOutline(ptMm, false, out _, out _, out float dL);
				previewUpper = dU <= dL;
			}
			if (slice.TrySnapToNearestOutline(ptMm, previewUpper, out Vector2 snapped, out _, out _))
			{
				crossSectionGraphic.SetHoverState(-1, true, snapped);
				return;
			}
		}

		crossSectionGraphic.SetHoverState(-1, false, Vector2.zero);
	}

	public void OnPointerExit(PointerEventData eventData)
	{
		crossSectionGraphic?.SetHoverState(-1, false, Vector2.zero);
	}

	public void OnPointerDown(PointerEventData eventData)
	{
		OrthodonticAnalysisManager mgr = OrthodonticAnalysisManager.Instance;
		if (mgr == null || !mgr.IsOverjetOrOverbiteActive || crossSectionGraphic == null)
			return;

		if (!TryEventToViewportMm(eventData, out Vector2 rectLocal, out Vector2 ptMm))
			return;

		int hitIdx = FindHovered2DPointIndex(rectLocal);
		if (hitIdx >= 0)
		{
			_isDragging2DPoint = true;
			_draggingUpperPoint = (hitIdx == 0);
			mgr.SetCrossSection2DDragging(true);
			mgr.HandleCrossSection2DInteraction(ptMm, isDrag: true, dragIsUpper: _draggingUpperPoint, out _);
			return;
		}

		// Placing a new point (and immediately allowing drag adjustment while held)
		mgr.SetCrossSection2DDragging(true);
		mgr.HandleCrossSection2DInteraction(ptMm, isDrag: false, dragIsUpper: true, out bool placedUpper);
		_isDragging2DPoint = true;
		_draggingUpperPoint = placedUpper;
	}

	public void OnDrag(PointerEventData eventData)
	{
		if (!_isDragging2DPoint) return;
		OrthodonticAnalysisManager mgr = OrthodonticAnalysisManager.Instance;
		if (mgr == null || !mgr.IsOverjetOrOverbiteActive || crossSectionGraphic == null)
		{
			End2DDrag();
			return;
		}

		if (TryEventToViewportMm(eventData, out _, out Vector2 ptMm))
		{
			mgr.HandleCrossSection2DInteraction(ptMm, isDrag: true, dragIsUpper: _draggingUpperPoint, out _);
		}
	}

	public void OnPointerUp(PointerEventData eventData)
	{
		End2DDrag();
	}

	private void End2DDrag()
	{
		if (!_isDragging2DPoint) return;
		_isDragging2DPoint = false;
		OrthodonticAnalysisManager.Instance?.SetCrossSection2DDragging(false);
	}

	private bool TryEventToViewportMm(PointerEventData eventData, out Vector2 rectLocal, out Vector2 ptMm)
	{
		rectLocal = Vector2.zero;
		ptMm = Vector2.zero;
		if (crossSectionGraphic == null) return false;

		RectTransform rt = crossSectionGraphic.rectTransform;
		if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, eventData.position, eventData.pressEventCamera ?? eventData.enterEventCamera, out rectLocal))
			return false;

		if (!rt.rect.Contains(rectLocal)) return false;

		ptMm = crossSectionGraphic.RectLocalToMm(rectLocal);
		return true;
	}

	private int FindHovered2DPointIndex(Vector2 rectLocal)
	{
		OrthodonticAnalysisManager mgr = OrthodonticAnalysisManager.Instance;
		if (mgr == null || crossSectionGraphic == null) return -1;

		CrossSectionSliceResult slice = mgr.LatestCrossSectionSlice;
		OverjetOverbiteMeasurementPair pair = mgr.ActiveOverjetOverbitePair;
		if (slice == null || !slice.frame.isValid || pair == null) return -1;

		float grabRadiusPx = Mathf.Clamp(crossSectionGraphic.rectTransform.rect.height * 0.045f, 14f, 34f);
		float bestSq = grabRadiusPx * grabRadiusPx;
		int bestIdx = -1;

		if (pair.hasUpperPoint)
		{
			Vector2 uPx = crossSectionGraphic.MmToRectLocal(slice.frame.UpperLocalTo2DMm(pair.upperPointLocal));
			float dSq = (rectLocal - uPx).sqrMagnitude;
			if (dSq < bestSq) { bestSq = dSq; bestIdx = 0; }
		}
		if (pair.hasLowerPoint)
		{
			Vector2 lPx = crossSectionGraphic.MmToRectLocal(slice.frame.UpperLocalTo2DMm(pair.lowerPointLocal));
			float dSq = (rectLocal - lPx).sqrMagnitude;
			if (dSq < bestSq) { bestIdx = 1; }
		}
		return bestIdx;
	}

	// =========================================================================
	// BUTTON CLICK WRAPPERS (FOR PREFAB / INSPECTOR WIRING)
	// =========================================================================

	public void ClickSelectIncisor(int fdi) => UIEvents.RequestSelectCrossSectionIncisor(fdi);
	public void ClickModeOverjet() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.Overjet);
	public void ClickModeOverbite() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.Overbite);
	public void ClickTogglePerpendicularToMD() => UIEvents.RequestToggleCrossSectionPerpendicularToMD();
	public void ClickLockPlane() => UIEvents.RequestSetCrossSectionPlaneMode(CrossSectionPlaneManipulationMode.Locked);
	public void ClickUnlockSlidePlane() => UIEvents.RequestSetCrossSectionPlaneMode(CrossSectionPlaneManipulationMode.SlideMesialDistal);
	public void ClickUnlockRotatePlane() => UIEvents.RequestSetCrossSectionPlaneMode(CrossSectionPlaneManipulationMode.RotateAroundOcclusalNormal);
	public void ClickResetPlane() => UIEvents.RequestResetCrossSectionPlane();
	public void ClickNudgeSlideLeft() => UIEvents.RequestNudgeCrossSectionSlide(-0.5f);
	public void ClickNudgeSlideRight() => UIEvents.RequestNudgeCrossSectionSlide(0.5f);
	public void ClickNudgeRotateLeft() => UIEvents.RequestNudgeCrossSectionRotate(-2.5f);
	public void ClickNudgeRotateRight() => UIEvents.RequestNudgeCrossSectionRotate(2.5f);
	public void ClickClearCurrentPoints() => UIEvents.RequestClearOverjetOverbitePoints();
	public void ClickUndoPoint() => OrthodonticAnalysisManager.Instance?.UndoLastAnnotationAction();
	public void ClickZoomIn() { _zoomMultiplier = Mathf.Clamp(_zoomMultiplier * 1.25f, 0.35f, 4f); RefreshUI(); }
	public void ClickZoomOut() { _zoomMultiplier = Mathf.Clamp(_zoomMultiplier / 1.25f, 0.35f, 4f); RefreshUI(); }
	public void ClickResetZoom() { _zoomMultiplier = 1f; RefreshUI(); }
}
