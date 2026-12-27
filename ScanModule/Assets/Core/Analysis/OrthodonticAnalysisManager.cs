using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ScanModule.Analysis;
using ScanModule.Segmentation;
using UnityEngine;

/// <summary>
/// Scene MonoBehaviour orchestrator for the Orthodontic Analysis module (Phase 1+ foundation).
/// Enforces prerequisites (full ABO upper & lower bases + paired scans + jaw-type consistency +
/// at least Stage 1 width pairs), manages Occluded / Book-Open poses, reference planes, Bolton
/// calculations, and JSON report export. Phases 2-4 plug directly into this facade.
/// </summary>
public class OrthodonticAnalysisManager : MonoBehaviour
{
	public static OrthodonticAnalysisManager Instance { get; private set; }

	public bool IsActive { get; private set; }
	public ScanController UpperScan { get; private set; }
	public ScanController LowerScan { get; private set; }

	public AnalysisToolMode CurrentToolMode { get; private set; } = AnalysisToolMode.None;
	public ProjectionPlaneMode CurrentProjectionPlane { get; private set; } = ProjectionPlaneMode.None3D;
	public AnatomicalPlane CurrentTargetPlane { get; private set; } = AnatomicalPlane.Occlusal;
	public AnalysisPoseMode CurrentPoseMode { get; private set; } = AnalysisPoseMode.Occluded;

	public OrthodonticAnalysisReport CurrentReport { get; private set; } = new();

	public event Action OnAnalysisStateChanged;
	public event Action OnCrossSectionChanged;
	public event Action OnWalaChanged;

	public bool IsAnnotationToolActive => IsActive && AnalysisAnnotationController.IsAnnotationTool(CurrentToolMode);
	public bool IsOverjetOrOverbiteActive => IsActive && OverjetOverbiteController.IsOverjetOrOverbiteTool(CurrentToolMode);
	public bool IsWalaActive => IsActive && WalaRidgeController.IsWalaTool(CurrentToolMode);
	public bool IsPointerPlacementToolActive => IsAnnotationToolActive || IsOverjetOrOverbiteActive || IsWalaActive;
	public bool IsCrossSection2DDragging => _overjetOverbite != null && _overjetOverbite.Is2DPanelDragging;
	public bool IsCrossSectionPlaneHandleInteractive => IsOverjetOrOverbiteActive && _overjetOverbite != null && _overjetOverbite.IsPlaneHandleInteractive;
	public GameObject CrossSectionPlaneHandleObject => _overjetOverbite?.PlaneHandleObject;
	public int ActiveIncisorFdi => _overjetOverbite != null ? _overjetOverbite.ActiveIncisorFdi : 21;
	public CrossSectionPlaneManipulationMode CurrentCrossSectionPlaneMode => _overjetOverbite != null ? _overjetOverbite.PlaneManipulationMode : CrossSectionPlaneManipulationMode.Locked;
	public CrossSectionSliceResult LatestCrossSectionSlice => _overjetOverbite?.LatestSlice;
	public OverjetOverbiteMeasurementPair ActiveOverjetOverbitePair => _overjetOverbite?.GetActivePair();

	public GameObject LastPlacedAnnotationMarkObj =>
		IsWalaActive ? _walaRidge?.LastPlacedMarkObj :
		(IsOverjetOrOverbiteActive ? _overjetOverbite?.LastPlacedMarkObj : _annotations?.LastPlacedMarkObj);
	public string SelectedAnnotationId => _annotations?.SelectedAnnotationId;

	private readonly ReferencePlaneVisualizer _planeVisualizer = new();
	private readonly AnalysisVisualResources _visualResources = new();
	private AnalysisAnnotationController _annotations;
	private OverjetOverbiteController _overjetOverbite;
	private WalaRidgeController _walaRidge;

	private void Awake()
	{
		if (Instance != null && Instance != this)
		{
			Destroy(gameObject);
			return;
		}
		_annotations = new AnalysisAnnotationController(_visualResources);
		_overjetOverbite = new OverjetOverbiteController(_visualResources);
		_overjetOverbite.OnCrossSectionDataChanged += HandleCrossSectionInternalChanged;
		_walaRidge = new WalaRidgeController(_visualResources);
		_walaRidge.OnWalaDataChanged += HandleWalaInternalChanged;
		Instance = this;
	}

	private void LateUpdate()
	{
		if (IsActive)
		{
			_annotations?.RefreshDynamicVisualsIfScansMoved();
			_overjetOverbite?.RefreshIfScansMoved(IsOverjetOrOverbiteActive);
		}
	}

	private void OnEnable()
	{
		UIEvents.OnToggleAnalysisModeRequested += HandleToggleAnalysisMode;
		UIEvents.OnSetAnalysisToolModeRequested += HandleSetToolMode;
		UIEvents.OnSetAnalysisProjectionPlaneRequested += HandleSetProjectionPlane;
		UIEvents.OnSetAnalysisTargetPlaneRequested += HandleSetTargetPlane;
		UIEvents.OnSetAnalysisPoseModeRequested += HandleSetPoseMode;
		UIEvents.OnExportAnalysisJsonRequested += HandleExportAnalysisJson;
		UIEvents.OnFinishActiveAnalysisAnnotationRequested += HandleFinishActiveAnnotation;
		UIEvents.OnFlipSelectedAngleSupplementRequested += HandleFlipSelectedAngleSupplement;
		UIEvents.OnSelectAnalysisAnnotationRequested += HandleSelectAnnotation;
		UIEvents.OnDeleteSelectedAnalysisAnnotationRequested += HandleDeleteSelectedAnnotation;
		UIEvents.OnClearAllAnalysisAnnotationsRequested += HandleClearAllAnnotations;
		UIEvents.OnSelectCrossSectionIncisorRequested += HandleSelectCrossSectionIncisor;
		UIEvents.OnSetCrossSectionPlaneModeRequested += HandleSetCrossSectionPlaneMode;
		UIEvents.OnToggleCrossSectionPerpendicularToMDRequested += HandleToggleCrossSectionPerpMD;
		UIEvents.OnResetCrossSectionPlaneRequested += HandleResetCrossSectionPlane;
		UIEvents.OnNudgeCrossSectionSlideRequested += HandleNudgeCrossSectionSlide;
		UIEvents.OnNudgeCrossSectionRotateRequested += HandleNudgeCrossSectionRotate;
		UIEvents.OnClearOverjetOverbitePointsRequested += HandleClearOverjetOverbitePoints;
		UIEvents.OnToggleWalaOcclusalProjectionRequested += HandleToggleWalaOcclusalProjection;
		UIEvents.OnClearActiveWalaOptionRequested += HandleClearActiveWalaOption;
		Config.OnVisualConfigChanged += HandleVisualConfigChanged;
	}

	private void OnDisable()
	{
		UIEvents.OnToggleAnalysisModeRequested -= HandleToggleAnalysisMode;
		UIEvents.OnSetAnalysisToolModeRequested -= HandleSetToolMode;
		UIEvents.OnSetAnalysisProjectionPlaneRequested -= HandleSetProjectionPlane;
		UIEvents.OnSetAnalysisTargetPlaneRequested -= HandleSetTargetPlane;
		UIEvents.OnSetAnalysisPoseModeRequested -= HandleSetPoseMode;
		UIEvents.OnExportAnalysisJsonRequested -= HandleExportAnalysisJson;
		UIEvents.OnFinishActiveAnalysisAnnotationRequested -= HandleFinishActiveAnnotation;
		UIEvents.OnFlipSelectedAngleSupplementRequested -= HandleFlipSelectedAngleSupplement;
		UIEvents.OnSelectAnalysisAnnotationRequested -= HandleSelectAnnotation;
		UIEvents.OnDeleteSelectedAnalysisAnnotationRequested -= HandleDeleteSelectedAnnotation;
		UIEvents.OnClearAllAnalysisAnnotationsRequested -= HandleClearAllAnnotations;
		UIEvents.OnSelectCrossSectionIncisorRequested -= HandleSelectCrossSectionIncisor;
		UIEvents.OnSetCrossSectionPlaneModeRequested -= HandleSetCrossSectionPlaneMode;
		UIEvents.OnToggleCrossSectionPerpendicularToMDRequested -= HandleToggleCrossSectionPerpMD;
		UIEvents.OnResetCrossSectionPlaneRequested -= HandleResetCrossSectionPlane;
		UIEvents.OnNudgeCrossSectionSlideRequested -= HandleNudgeCrossSectionSlide;
		UIEvents.OnNudgeCrossSectionRotateRequested -= HandleNudgeCrossSectionRotate;
		UIEvents.OnClearOverjetOverbitePointsRequested -= HandleClearOverjetOverbitePoints;
		UIEvents.OnToggleWalaOcclusalProjectionRequested -= HandleToggleWalaOcclusalProjection;
		UIEvents.OnClearActiveWalaOptionRequested -= HandleClearActiveWalaOption;
		Config.OnVisualConfigChanged -= HandleVisualConfigChanged;
	}

	private void OnDestroy()
	{
		if (Instance == this)
			Instance = null;

		if (_overjetOverbite != null)
		{
			_overjetOverbite.OnCrossSectionDataChanged -= HandleCrossSectionInternalChanged;
			_overjetOverbite.Dispose();
		}
		if (_walaRidge != null)
		{
			_walaRidge.OnWalaDataChanged -= HandleWalaInternalChanged;
			_walaRidge.Dispose();
		}
		_annotations?.Dispose();
		_planeVisualizer.Dispose();
		_visualResources.Dispose();
	}

	private void HandleCrossSectionInternalChanged()
	{
		_overjetOverbite?.SyncToReport(CurrentReport);
		OnCrossSectionChanged?.Invoke();
	}

	private void HandleWalaInternalChanged()
	{
		_walaRidge?.SyncToReport(CurrentReport);
		OnWalaChanged?.Invoke();
	}

	public bool IsScanInAnalysisContext(ScanController scan)
	{
		return IsActive && scan != null && (scan == UpperScan || scan == LowerScan);
	}

	public void HandleScanDestroyed(ScanController scan)
	{
		if (scan == null) return;
		if (scan == UpperScan || scan == LowerScan)
		{
			ExitAnalysisMode(silent: false, reason: "An active scan was deleted; Orthodontic Analysis closed.");
		}
	}

	public void ExitAnalysisMode(bool silent = false, string reason = null)
	{
		if (!IsActive && UpperScan == null && LowerScan == null) return;

		IsActive = false;
		CurrentToolMode = AnalysisToolMode.None;
		_annotations?.SetActivePolylinePulse(1f);
		_annotations?.ApplyVisibility(AnalysisVisualComponents.None);
		_overjetOverbite?.OnToolModeChanged(AnalysisToolMode.None, isAnalysisActive: false);
		_walaRidge?.OnToolModeChanged(AnalysisToolMode.None, isAnalysisActive: false);
		_planeVisualizer.Detach();

		if (ToothSegmentationManager.Instance != null && !ToothSegmentationManager.Instance.IsActive)
		{
			if (UpperScan != null) ToothSegmentationManager.Instance.ApplyExternalVisualMask(UpperScan, SegmentationVisualComponents.None);
			if (LowerScan != null) ToothSegmentationManager.Instance.ApplyExternalVisualMask(LowerScan, SegmentationVisualComponents.None);
		}

		UpperScan = null;
		LowerScan = null;

		OnAnalysisStateChanged?.Invoke();

		if (!silent)
		{
			UIEvents.RequestUIMessage(string.IsNullOrEmpty(reason) ? "Orthodontic Analysis mode OFF." : reason);
		}
	}

	private void HandleToggleAnalysisMode(bool active)
	{
		if (!active)
		{
			ExitAnalysisMode(silent: false);
			return;
		}

		TryEnterAnalysisMode();
	}

	public bool TryEnterAnalysisMode()
	{
		if (!TryResolveAndValidatePairedScans(out ScanController upper, out ScanController lower, out string error, out string softNotice))
		{
			UIEvents.RequestUIMessage(error);
			return false;
		}

		// Gracefully suspend Segmentation editing while keeping all segmentation data intact
		SegmentationVisualComponents overlayMask = Config.Instance != null
			? Config.Instance.analysisSegmentationOverlayVisuals
			: SegmentationVisualComponents.FdiNumbers;

		if (ToothSegmentationManager.Instance != null)
		{
			ToothSegmentationManager.Instance.SuspendForAnalysisMode(overlayMask);
		}

		UpperScan = upper;
		LowerScan = lower;
		IsActive = true;
		CurrentToolMode = AnalysisToolMode.None;
		CurrentProjectionPlane = ProjectionPlaneMode.None3D;
		CurrentTargetPlane = AnatomicalPlane.Occlusal;
		_annotations?.SetActiveScans(UpperScan, LowerScan);
		_overjetOverbite?.SetActiveScans(UpperScan, LowerScan);
		_walaRidge?.SetActiveScans(UpperScan, LowerScan);

		// Ensure the configured segmentation overlays are applied cleanly on both scans
		if (ToothSegmentationManager.Instance != null)
		{
			ToothSegmentationManager.Instance.ApplyExternalVisualMask(UpperScan, overlayMask);
			ToothSegmentationManager.Instance.ApplyExternalVisualMask(LowerScan, overlayMask);
		}

		RefreshReportAndVisuals();

		string boltonSummary = BuildShortBoltonBanner(CurrentReport.bolton);
		string banner = $"Orthodontic Analysis Ready.\n{boltonSummary}";
		if (!string.IsNullOrEmpty(softNotice))
		{
			banner += $"\n{softNotice}";
		}
		UIEvents.RequestUIMessage(banner);

		OnAnalysisStateChanged?.Invoke();
		return true;
	}

	private bool TryResolveAndValidatePairedScans(
		out ScanController upper,
		out ScanController lower,
		out string errorMessage,
		out string softNotice)
	{
		upper = null;
		lower = null;
		errorMessage = null;
		softNotice = null;

		// 1. Prefer active paired scans from ToothSegmentationManager
		if (ToothSegmentationManager.Instance != null &&
			ToothSegmentationManager.Instance.TryGetActivePairedScans(out ScanController segUpper, out ScanController segLower))
		{
			upper = segUpper;
			lower = segLower;
		}

		// 2. Otherwise check selected paired scans
		if (upper == null || lower == null)
		{
			List<ScanController> selected = SegmentationContext.GetSelectedScansOrderedByImport();
			foreach (var s in selected)
			{
				if (s == null || s.PairedScan == null) continue;
				if (TryOrderUpperLower(s, s.PairedScan, out upper, out lower))
					break;
			}
		}

		// 3. Otherwise check if there is exactly one paired Upper+Lower duo in the scene
		if (upper == null || lower == null)
		{
			List<ScanController> all = SegmentationContext.GetAllScansOrderedByImport();
			HashSet<ScanController> seen = new();
			int pairCount = 0;
			ScanController foundUpper = null;
			ScanController foundLower = null;

			foreach (var s in all)
			{
				if (s == null || s.PairedScan == null || !seen.Add(s)) continue;
				seen.Add(s.PairedScan);
				if (TryOrderUpperLower(s, s.PairedScan, out ScanController u, out ScanController l))
				{
					pairCount++;
					foundUpper = u;
					foundLower = l;
				}
			}

			if (pairCount == 1)
			{
				upper = foundUpper;
				lower = foundLower;
			}
		}

		if (upper == null || lower == null || upper.PairedScan != lower || lower.PairedScan != upper)
		{
			errorMessage = "Blocked: Analysis requires a paired Upper + Lower scan duo.\nPair both casts first in Segmentation.";
			return false;
		}

		// 4. Require full ABO bases built on both scans
		bool upperHasBase = upper.ReferenceFrame.isValid && upper.transform.Find("Ortho_Upper_Final") != null;
		bool lowerHasBase = lower.ReferenceFrame.isValid && lower.transform.Find("Ortho_Lower_Final") != null;
		if (!upperHasBase || !lowerHasBase)
		{
			errorMessage = "Blocked: Both paired scans must have completed ABO bases (Upper & Lower) before entering Analysis.";
			return false;
		}

		// 5. Enforce jaw-type consistency between BaseBuilder and Segmentation
		if (upper.jawType != upper.ReferenceFrame.baseBuiltJawType ||
			lower.jawType != lower.ReferenceFrame.baseBuiltJawType ||
			upper.jawType != ScanController.JawType.Upper ||
			lower.jawType != ScanController.JawType.Lower)
		{
			errorMessage = "Blocked: Jaw type mismatch between ABO Base and Segmentation assignment.\nRestore Upper/Lower jaw labels so they match their built bases.";
			return false;
		}

		// 6. Enforce at least partial segmentation (Stage 1 complete pairs for every marked non-missing tooth)
		if (!ValidateMinimumToothPairs(upper, isUpper: true, out int upperPairCount, out int upperAxisCount, out string upperErr))
		{
			errorMessage = upperErr;
			return false;
		}
		if (!ValidateMinimumToothPairs(lower, isUpper: false, out int lowerPairCount, out int lowerAxisCount, out string lowerErr))
		{
			errorMessage = lowerErr;
			return false;
		}

		if (upperAxisCount < upperPairCount || lowerAxisCount < lowerPairCount)
		{
			softNotice = "Note: Stage 2 tooth axes are not all finalized yet (Stage 1 widths are ready; Stage 2 recommended for axis accuracy).";
		}

		return true;
	}

	private static bool TryOrderUpperLower(ScanController a, ScanController b, out ScanController upper, out ScanController lower)
	{
		upper = null;
		lower = null;
		if (a == null || b == null || a == b) return false;

		if (a.jawType == ScanController.JawType.Upper && b.jawType == ScanController.JawType.Lower)
		{
			upper = a;
			lower = b;
			return true;
		}
		if (a.jawType == ScanController.JawType.Lower && b.jawType == ScanController.JawType.Upper)
		{
			upper = b;
			lower = a;
			return true;
		}
		return false;
	}

	private static bool ValidateMinimumToothPairs(
		ScanController scan,
		bool isUpper,
		out int completedPairCount,
		out int completedAxisCount,
		out string error)
	{
		completedPairCount = 0;
		completedAxisCount = 0;
		error = null;

		int[] arch = isUpper ? DentalAnatomyDatabase.UpperArchOrder : DentalAnatomyDatabase.LowerArchOrder;
		List<int> halfMarked = new();

		foreach (int fdi in arch)
		{
			if (!scan.TeethData.TryGetValue(fdi, out ToothData t) || t == null) continue;
			if (t.status == ToothStatus.Missing) continue;

			if (t.HasWidthPair)
			{
				completedPairCount++;
				if (t.HasAxis) completedAxisCount++;
			}
			else if (t.mesialPointLocal.HasValue || t.distalPointLocal.HasValue)
			{
				halfMarked.Add(fdi);
			}
		}

		string archLabel = isUpper ? "Upper" : "Lower";
		if (halfMarked.Count > 0)
		{
			error = $"Blocked: {archLabel} jaw has incomplete Mesial/Distal pairs on tooth/teeth {string.Join(", ", halfMarked)}.\nFinish or clear them in Stage 1 first.";
			return false;
		}

		if (completedPairCount == 0)
		{
			error = $"Blocked: {archLabel} jaw has no Mesial/Distal tooth pairs marked.\nComplete at least Stage 1 segmentation before entering Analysis.";
			return false;
		}

		return true;
	}

	private void HandleSetToolMode(AnalysisToolMode mode)
	{
		if (!IsActive)
		{
			if (mode == AnalysisToolMode.None) return;
			if (!TryEnterAnalysisMode()) return;
		}

		_annotations?.OnToolModeChanged(mode);
		CurrentToolMode = mode;

		if (Config.Instance != null && Config.Instance.autoSnapPoseForAnalysisTools)
		{
			if (mode == AnalysisToolMode.Overjet || mode == AnalysisToolMode.Overbite)
			{
				ApplyPoseMode(AnalysisPoseMode.Occluded, showBanner: false);
			}
			else if (mode == AnalysisToolMode.WalaOptionA || mode == AnalysisToolMode.WalaOptionB || mode == AnalysisToolMode.WalaOptionC)
			{
				ApplyPoseMode(AnalysisPoseMode.BookOpenFaceUp, showBanner: false);
			}
		}

		_overjetOverbite?.OnToolModeChanged(mode, isAnalysisActive: true);
		_walaRidge?.OnToolModeChanged(mode, isAnalysisActive: true);
		RefreshReferencePlaneVisuals();
		OnAnalysisStateChanged?.Invoke();

		if (mode == AnalysisToolMode.None)
			UIEvents.RequestUIMessage("Analysis tool stopped (Idle).");
		else if (OverjetOverbiteController.IsOverjetOrOverbiteTool(mode) && _overjetOverbite != null)
			UIEvents.RequestUIMessage(_overjetOverbite.GetCurrentStepPrompt());
		else if (WalaRidgeController.IsWalaTool(mode) && _walaRidge != null)
			UIEvents.RequestUIMessage(_walaRidge.GetCurrentStepPrompt());
		else
			UIEvents.RequestUIMessage($"Analysis tool active: {mode}");
	}

	private void HandleSetProjectionPlane(ProjectionPlaneMode planeMode)
	{
		CurrentProjectionPlane = planeMode;
		string msg = $"Measurement projection: {planeMode}";
		if (IsActive && _annotations != null && _annotations.ApplyProjectionPlaneToSelected(planeMode, out string updatedMsg))
		{
			msg = updatedMsg;
			_annotations.SyncToReport(CurrentReport);
		}
		RefreshReferencePlaneVisuals();
		OnAnalysisStateChanged?.Invoke();
		if (IsActive)
		{
			UIEvents.RequestUIMessage(msg);
		}
	}

	private void HandleSetTargetPlane(AnatomicalPlane targetPlane)
	{
		CurrentTargetPlane = targetPlane;
		string msg = $"Target reference plane: {targetPlane}";
		if (IsActive && _annotations != null && _annotations.ApplyTargetPlaneToSelected(targetPlane, out string updatedMsg))
		{
			msg = updatedMsg;
			_annotations.SyncToReport(CurrentReport);
		}
		RefreshReferencePlaneVisuals();
		OnAnalysisStateChanged?.Invoke();
		if (IsActive)
		{
			UIEvents.RequestUIMessage(msg);
		}
	}

	private void HandleFinishActiveAnnotation()
	{
		if (!IsActive || _annotations == null) return;
		if (_annotations.FinishActiveAnnotation(out string msg))
		{
			_annotations.SyncToReport(CurrentReport);
			OnAnalysisStateChanged?.Invoke();
			if (!string.IsNullOrEmpty(msg)) UIEvents.RequestUIMessage(msg);
		}
	}

	private void HandleFlipSelectedAngleSupplement()
	{
		if (!IsActive || _annotations == null) return;
		_annotations.FlipSelectedAngleSupplement(out string msg);
		_annotations.SyncToReport(CurrentReport);
		OnAnalysisStateChanged?.Invoke();
		if (!string.IsNullOrEmpty(msg)) UIEvents.RequestUIMessage(msg);
	}

	private void HandleSelectAnnotation(string annotationId)
	{
		if (!IsActive || _annotations == null) return;
		_annotations.SelectAnnotation(annotationId);
		OnAnalysisStateChanged?.Invoke();
	}

	private void HandleDeleteSelectedAnnotation()
	{
		if (!IsActive || _annotations == null) return;
		if (_annotations.DeleteSelected(out string msg))
		{
			_annotations.SyncToReport(CurrentReport);
			OnAnalysisStateChanged?.Invoke();
		}
		if (!string.IsNullOrEmpty(msg)) UIEvents.RequestUIMessage(msg);
	}

	private void HandleClearAllAnnotations()
	{
		if (!IsActive || _annotations == null) return;
		_annotations.ClearAll();
		_annotations.SyncToReport(CurrentReport);
		OnAnalysisStateChanged?.Invoke();
		UIEvents.RequestUIMessage("Cleared all distance & angle annotations.");
	}

	private void HandleSetPoseMode(AnalysisPoseMode poseMode)
	{
		if (!IsActive)
		{
			if (!TryEnterAnalysisMode()) return;
		}

		ApplyPoseMode(poseMode, showBanner: true);
	}

	public void ApplyPoseMode(AnalysisPoseMode poseMode, bool showBanner = true)
	{
		if (UpperScan == null || LowerScan == null) return;

		CurrentPoseMode = poseMode;
		float currentScale = UpperScan.transform.localScale.x;
		float scaleRatio = (Config.Instance != null && Config.Instance.scanScale > 1e-6f)
			? (currentScale / Config.Instance.scanScale)
			: 1f;

		if (poseMode == AnalysisPoseMode.Occluded)
		{
			UpperScan.transform.SetPositionAndRotation(UpperScan.OriginalPosition, UpperScan.OriginalRotation);
			LowerScan.transform.SetPositionAndRotation(LowerScan.OriginalPosition, LowerScan.OriginalRotation);
			UpperScan.transform.localScale = Vector3.one * currentScale;
			LowerScan.transform.localScale = Vector3.one * currentScale;

			if (showBanner)
				UIEvents.RequestUIMessage("Casts snapped to Occluded pose.");
		}
		else
		{
			// Book-open face-up pose (mirrors BaseAligner with zero vertex-array allocations)
			Quaternion lowerRot = Quaternion.Euler(90f, 0f, 0f) * LowerScan.OriginalRotation;
			Quaternion upperRot = Quaternion.Euler(-90f, 0f, 0f) * UpperScan.OriginalRotation;

			LowerScan.transform.SetPositionAndRotation(LowerScan.OriginalPosition, lowerRot);
			UpperScan.transform.SetPositionAndRotation(LowerScan.OriginalPosition, upperRot);
			LowerScan.transform.localScale = Vector3.one * currentScale;
			UpperScan.transform.localScale = Vector3.one * currentScale;

			Bounds lowerBounds = ComputeScanHierarchyBounds(LowerScan);
			Bounds upperBounds = ComputeScanHierarchyBounds(UpperScan);

			float gap = (Config.Instance != null ? Config.Instance.widePadding : 0.03f) * 1.5f * scaleRatio;
			float offsetX = lowerBounds.center.x - upperBounds.center.x;
			float offsetY = (lowerBounds.max.y - upperBounds.min.y) + gap;

			Vector3 lowerBackWorld = LowerScan.transform.TransformPoint(LowerScan.ReferenceFrame.frontalOriginLocal);
			Vector3 upperBackWorld = UpperScan.transform.TransformPoint(UpperScan.ReferenceFrame.frontalOriginLocal);
			float offsetZ = lowerBackWorld.z - upperBackWorld.z;

			UpperScan.transform.position += new Vector3(offsetX, offsetY, offsetZ);

			if (showBanner)
				UIEvents.RequestUIMessage("Casts opened Face-Up (Book Open).");
		}

		_annotations?.RefreshAllVisuals();
		_annotations?.SyncToReport(CurrentReport);
		OnAnalysisStateChanged?.Invoke();
	}

	private static Bounds ComputeScanHierarchyBounds(ScanController scan)
	{
		MeshRenderer[] renderers = scan.GetComponentsInChildren<MeshRenderer>(false);
		bool hasBounds = false;
		Bounds total = default;
		for (int i = 0; i < renderers.Length; i++)
		{
			MeshRenderer r = renderers[i];
			if (r == null || !r.enabled) continue;
			if (r.gameObject.name.StartsWith("AnalysisPlane_", StringComparison.Ordinal)) continue;
			if (!hasBounds)
			{
				total = r.bounds;
				hasBounds = true;
			}
			else
			{
				total.Encapsulate(r.bounds);
			}
		}
		return hasBounds ? total : new Bounds(scan.transform.position, Vector3.one * 0.05f);
	}

	public void RefreshReportAndVisuals()
	{
		if (!IsActive || UpperScan == null || LowerScan == null) return;

		CurrentReport.exportedAtUtc = DateTime.UtcNow.ToString("O");
		CurrentReport.upperScanName = UpperScan.gameObject.name;
		CurrentReport.lowerScanName = LowerScan.gameObject.name;
		CurrentReport.lengthUnit = MeasurementUnits.LengthUnitSuffix;
		CurrentReport.angleUnit = MeasurementUnits.AngleUnitSuffix;
		CurrentReport.rawUnitsToMillimeters = MeasurementUnits.GetRawLocalToMillimetersFactor();
		CurrentReport.bolton = BoltonCalculator.Compute(UpperScan, LowerScan);

		_annotations?.RefreshAllVisuals();
		_annotations?.SyncToReport(CurrentReport);
		_overjetOverbite?.RefreshAllVisuals(IsOverjetOrOverbiteActive);
		_overjetOverbite?.SyncToReport(CurrentReport);
		_walaRidge?.RefreshAllVisuals(IsWalaActive);
		_walaRidge?.SyncToReport(CurrentReport);
		RefreshReferencePlaneVisuals();
		OnAnalysisStateChanged?.Invoke();
	}

	private void RefreshReferencePlaneVisuals()
	{
		if (!IsActive || UpperScan == null)
		{
			_planeVisualizer.SetAllVisible(false);
			return;
		}

		AnalysisVisualComponents mask = Config.Instance != null
			? Config.Instance.analysisVisuals
			: AnalysisVisualComponents.Everything;
		bool showAllPlanes = (mask & AnalysisVisualComponents.ReferencePlanes) != 0;

		AnatomicalPlane? highlightPlane = null;
		if (CurrentToolMode == AnalysisToolMode.DistancePointToPlane || CurrentToolMode == AnalysisToolMode.AngleLineToPlane)
		{
			highlightPlane = CurrentTargetPlane;
		}
		else if (CurrentProjectionPlane != ProjectionPlaneMode.None3D &&
			(CurrentToolMode == AnalysisToolMode.DistancePair ||
			 CurrentToolMode == AnalysisToolMode.DistancePolyline ||
			 CurrentToolMode == AnalysisToolMode.AngleTriplePoint ||
			 CurrentToolMode == AnalysisToolMode.AngleQuadSegment))
		{
			highlightPlane = CurrentProjectionPlane switch
			{
				ProjectionPlaneMode.Occlusal => AnatomicalPlane.Occlusal,
				ProjectionPlaneMode.Sagittal => AnatomicalPlane.Sagittal,
				ProjectionPlaneMode.Frontal  => AnatomicalPlane.Frontal,
				_                            => null
			};
		}

		_planeVisualizer.AttachAndRefresh(UpperScan, showAllPlanes, highlightPlane);
	}

	private void HandleVisualConfigChanged()
	{
		if (!IsActive || UpperScan == null || LowerScan == null) return;

		if (ToothSegmentationManager.Instance != null && Config.Instance != null)
		{
			ToothSegmentationManager.Instance.ApplyExternalVisualMask(UpperScan, Config.Instance.analysisSegmentationOverlayVisuals);
			ToothSegmentationManager.Instance.ApplyExternalVisualMask(LowerScan, Config.Instance.analysisSegmentationOverlayVisuals);
		}

		RefreshReportAndVisuals();
	}

	private void HandleExportAnalysisJson()
	{
		if (!IsActive || UpperScan == null || LowerScan == null)
		{
			UIEvents.RequestUIMessage("Enter Orthodontic Analysis mode before exporting a report.");
			return;
		}

		ExportReportToJson();
	}

	public string ExportReportToJson()
	{
		RefreshReportAndVisuals();

		string json = JsonUtility.ToJson(CurrentReport, prettyPrint: true);
		string dir = Path.Combine(Application.persistentDataPath, "AnalysisReports");
		Directory.CreateDirectory(dir);

		string stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
		string safeUpper = SanitizeFileName(UpperScan != null ? UpperScan.gameObject.name : "Upper");
		string filePath = Path.Combine(dir, $"{safeUpper}_Analysis_{stamp}.json");
		File.WriteAllText(filePath, json, new UTF8Encoding(false));

		Debug.Log($"[OrthodonticAnalysis] Exported analysis JSON to: {filePath}");
		UIEvents.RequestUIMessage($"Analysis JSON saved:\n{Path.GetFileName(filePath)}");
		return filePath;
	}

	private static string BuildShortBoltonBanner(BoltonAnalysisResult b)
	{
		if (b == null) return "";
		string ov = b.overall12.isValid
			? $"Bolton Overall: {b.overall12.ratioPercent:0.0}% ({b.overall12.interpretation})"
			: $"Bolton Overall: {b.overall12.interpretation}";
		string ant = b.anterior6.isValid
			? $"Bolton Anterior: {b.anterior6.ratioPercent:0.0}% ({b.anterior6.interpretation})"
			: $"Bolton Anterior: {b.anterior6.interpretation}";
		return $"{ov}\n{ant}";
	}

	private static string SanitizeFileName(string name)
	{
		if (string.IsNullOrEmpty(name)) return "Scan";
		char[] invalid = Path.GetInvalidFileNameChars();
		var sb = new StringBuilder(name.Length);
		foreach (char c in name)
			sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
		return sb.ToString();
	}

	// =========================================================================
	// VR POINTER & EDITING FACADE (AnnotationXRMarker API)
	// =========================================================================

	public bool ValidateActivePointerHover(ScanController hitScan, Collider hitCollider, out string blockedReason)
	{
		blockedReason = null;
		if (!IsActive || hitScan == null || !IsScanInAnalysisContext(hitScan))
		{
			blockedReason = "Aim at one of the paired Analysis casts.";
			return false;
		}

		if (IsWalaActive && _walaRidge != null)
		{
			return _walaRidge.ValidateHoverOrPlacement(hitScan, hitCollider, explicitSlotIndex: null, out blockedReason);
		}

		if (IsOverjetOrOverbiteActive && _overjetOverbite != null)
		{
			OverjetOverbiteMeasurementPair pair = _overjetOverbite.GetActivePair();
			bool restrictJaw = Config.Instance == null || Config.Instance.analysisRestrictToValidJaw;
			if (restrictJaw && pair != null)
			{
				if (!pair.hasUpperPoint && hitScan != UpperScan)
				{
					blockedReason = "Mark the UPPER incisal edge on the Upper cast first.";
					return false;
				}
				if (pair.hasUpperPoint && !pair.hasLowerPoint && hitScan != LowerScan)
				{
					blockedReason = "Mark the LOWER incisor landmark on the Lower cast.";
					return false;
				}
			}
		}

		return true;
	}

	public void HandlePointerTrigger(Vector3 worldPos, Vector3 worldNormal, ScanController hitScan, bool finishPolylineSnap = false, Collider hitCollider = null)
	{
		if (!IsActive || _annotations == null || hitScan == null) return;
		if (!IsScanInAnalysisContext(hitScan))
		{
			UIEvents.RequestUIMessage($"'{hitScan.name}' is not part of the active Analysis pair.");
			return;
		}

		if (WalaRidgeController.IsWalaTool(CurrentToolMode) && _walaRidge != null)
		{
			_walaRidge.Handle3DPointerTrigger(hitScan, hitCollider, worldPos, worldNormal, out string wMsg);
			_walaRidge.SyncToReport(CurrentReport);
			OnAnalysisStateChanged?.Invoke();
			if (!string.IsNullOrEmpty(wMsg))
				UIEvents.RequestUIMessage(wMsg);
			return;
		}

		if (OverjetOverbiteController.IsOverjetOrOverbiteTool(CurrentToolMode) && _overjetOverbite != null)
		{
			_overjetOverbite.Handle3DPointerTrigger(hitScan, worldPos, out string msg);
			_overjetOverbite.SyncToReport(CurrentReport);
			OnAnalysisStateChanged?.Invoke();
			if (!string.IsNullOrEmpty(msg))
				UIEvents.RequestUIMessage(msg);
			return;
		}

		if (AnalysisAnnotationController.IsAnnotationTool(CurrentToolMode))
		{
			_annotations.HandlePointerTrigger(
				CurrentToolMode,
				CurrentProjectionPlane,
				CurrentTargetPlane,
				hitScan,
				worldPos,
				worldNormal,
				finishPolylineSnap,
				out string msg);
			_annotations.SyncToReport(CurrentReport);
			OnAnalysisStateChanged?.Invoke();
			if (!string.IsNullOrEmpty(msg))
				UIEvents.RequestUIMessage(msg);
		}
	}

	public bool WillSnapToActivePolylineEnd(Vector3 worldPos, out Vector3 snapPos, out Vector3 snapNorm)
	{
		if (IsActive && CurrentToolMode == AnalysisToolMode.DistancePolyline && _annotations != null)
			return _annotations.WillSnapToActivePolylineEnd(worldPos, out snapPos, out snapNorm);

		snapPos = worldPos;
		snapNorm = Vector3.up;
		return false;
	}

	public bool IsActivePolylineEndPoint(string annotationId, int pointIndex, out Vector3 worldPos, out Vector3 worldNorm)
	{
		if (IsActive && CurrentToolMode == AnalysisToolMode.DistancePolyline && _annotations != null)
			return _annotations.IsActivePolylineEndPoint(annotationId, pointIndex, out worldPos, out worldNorm);

		worldPos = Vector3.zero;
		worldNorm = Vector3.up;
		return false;
	}

	public void SetActivePolylineClosePulse(float radiusScale)
	{
		_annotations?.SetActivePolylinePulse(radiusScale);
	}

	public bool TryRaycastAnnotationPoint(
		Vector3 rayOrigin,
		Vector3 rayDir,
		float maxDist,
		out string annotationId,
		out int pointIndex,
		out ScanController ownerScan,
		out float dist,
		out float perpSq,
		out GameObject markObj)
	{
		if (IsActive && _annotations != null)
		{
			return _annotations.TryRaycastPoint(
				rayOrigin, rayDir, maxDist,
				out annotationId, out pointIndex, out ownerScan, out dist, out perpSq, out markObj);
		}

		annotationId = null;
		pointIndex = -1;
		ownerScan = null;
		dist = float.MaxValue;
		perpSq = float.MaxValue;
		markObj = null;
		return false;
	}

	public void BeginMoveAnnotationPoint(string annotationId, int pointIndex)
	{
		_annotations?.BeginMovePoint(annotationId, pointIndex);
	}

	public void MoveAnnotationPoint(string annotationId, int pointIndex, ScanController hitScan, Vector3 worldPos, Vector3 worldNormal)
	{
		if (!IsActive || _annotations == null) return;
		_annotations.MovePoint(annotationId, pointIndex, hitScan, worldPos, worldNormal);
		_annotations.SyncToReport(CurrentReport);
	}

	public void EndMoveAnnotationPoint(string annotationId)
	{
		if (!IsActive || _annotations == null) return;
		string msg = _annotations.EndMovePoint(annotationId);
		_annotations.SyncToReport(CurrentReport);
		OnAnalysisStateChanged?.Invoke();
		if (!string.IsNullOrEmpty(msg))
			UIEvents.RequestUIMessage($"Moved point -> {msg}");
	}

	public void UndoLastAnnotationAction()
	{
		if (!IsActive) return;

		if (IsWalaActive && _walaRidge != null)
		{
			if (_walaRidge.UndoLastPoint(out string wMsg))
			{
				_walaRidge.SyncToReport(CurrentReport);
				OnAnalysisStateChanged?.Invoke();
			}
			if (!string.IsNullOrEmpty(wMsg))
				UIEvents.RequestUIMessage(wMsg);
			return;
		}

		if (IsOverjetOrOverbiteActive && _overjetOverbite != null)
		{
			if (_overjetOverbite.UndoLastPoint(out string ojMsg))
			{
				_overjetOverbite.SyncToReport(CurrentReport);
				OnAnalysisStateChanged?.Invoke();
			}
			if (!string.IsNullOrEmpty(ojMsg))
				UIEvents.RequestUIMessage(ojMsg);
			return;
		}

		if (_annotations == null) return;
		if (_annotations.UndoLastAction(out string msg))
		{
			_annotations.SyncToReport(CurrentReport);
			OnAnalysisStateChanged?.Invoke();
		}
		if (!string.IsNullOrEmpty(msg))
			UIEvents.RequestUIMessage(msg);
	}

	// =========================================================================
	// CROSS-SECTION & OVERJET/OVERBITE FACADE (2D PANEL & 3D VR HANDLE API)
	// =========================================================================

	public bool GetActiveIncisorPlaneInfo(out bool isRotatedPerpMd, out float slideMm, out float yawDeg)
	{
		if (_overjetOverbite != null)
			return _overjetOverbite.GetActiveIncisorPlaneInfo(out isRotatedPerpMd, out slideMm, out yawDeg);

		isRotatedPerpMd = false;
		slideMm = 0f;
		yawDeg = 0f;
		return false;
	}

	public string GetOverjetOverbitePrompt() =>
		_overjetOverbite != null ? _overjetOverbite.GetCurrentStepPrompt() : string.Empty;

	public void SetCrossSection2DDragging(bool dragging)
	{
		if (_overjetOverbite != null) _overjetOverbite.Is2DPanelDragging = dragging;
	}

	public void HandleCrossSection2DInteraction(Vector2 pt2DMm, bool isDrag, bool dragIsUpper, out bool resolvedIsUpper)
	{
		resolvedIsUpper = dragIsUpper;
		if (!IsOverjetOrOverbiteActive || _overjetOverbite == null) return;
		_overjetOverbite.Handle2DPanelClickOrDrag(pt2DMm, isDrag, dragIsUpper, out resolvedIsUpper, out string msg);
		_overjetOverbite.SyncToReport(CurrentReport);
		if (!isDrag && !string.IsNullOrEmpty(msg))
			UIEvents.RequestUIMessage(msg);
	}

	public bool TryRaycastCrossSectionPlaneHandle(Vector3 rayOrigin, Vector3 rayDir, float maxDist, out float bestDist)
	{
		if (IsOverjetOrOverbiteActive && _overjetOverbite != null)
			return _overjetOverbite.TryRaycastPlaneHandle(rayOrigin, rayDir, maxDist, out bestDist);
		bestDist = float.MaxValue;
		return false;
	}

	public void SetCrossSectionPlaneHandleHovered(bool hovered) =>
		_overjetOverbite?.SetPlaneHandleHovered(hovered);

	public void BeginCrossSectionPlaneHandleDrag(Vector3 pointerWorld) =>
		_overjetOverbite?.BeginPlaneHandleDrag(pointerWorld);

	public void DragCrossSectionPlaneHandleToward(Vector3 targetWorld) =>
		_overjetOverbite?.DragPlaneHandleTowardWorldPoint(targetWorld);

	public void EndCrossSectionPlaneHandleDrag() =>
		_overjetOverbite?.EndPlaneHandleDrag();

	public bool TryRaycastOverjetOverbitePoint(
		Vector3 rayOrigin, Vector3 rayDir, float maxDist,
		out bool isUpperPoint, out float dist, out float perpSq, out GameObject markObj)
	{
		if (IsOverjetOrOverbiteActive && _overjetOverbite != null)
		{
			return _overjetOverbite.TryRaycast3DPoint(
				rayOrigin, rayDir, maxDist,
				out isUpperPoint, out dist, out perpSq, out markObj);
		}
		isUpperPoint = true;
		dist = float.MaxValue;
		perpSq = float.MaxValue;
		markObj = null;
		return false;
	}

	public void MoveOverjetOverbitePoint(bool isUpperPoint, Vector3 worldPos)
	{
		if (!IsOverjetOrOverbiteActive || _overjetOverbite == null) return;
		_overjetOverbite.Move3DPoint(isUpperPoint, worldPos);
		_overjetOverbite.SyncToReport(CurrentReport);
	}

	public void EndMoveOverjetOverbitePoint()
	{
		if (!IsOverjetOrOverbiteActive || _overjetOverbite == null) return;
		string msg = _overjetOverbite.EndMove3DPoint();
		_overjetOverbite.SyncToReport(CurrentReport);
		OnAnalysisStateChanged?.Invoke();
		if (!string.IsNullOrEmpty(msg))
			UIEvents.RequestUIMessage(msg);
	}

	private void HandleSelectCrossSectionIncisor(int fdi)
	{
		if (!IsActive)
		{
			if (!TryEnterAnalysisMode()) return;
		}
		if (!IsOverjetOrOverbiteActive)
		{
			HandleSetToolMode(AnalysisToolMode.Overjet);
		}
		if (_overjetOverbite != null)
		{
			_overjetOverbite.SelectIncisor(fdi, out string msg);
			OnAnalysisStateChanged?.Invoke();
			if (!string.IsNullOrEmpty(msg)) UIEvents.RequestUIMessage(msg);
		}
	}

	private void HandleSetCrossSectionPlaneMode(CrossSectionPlaneManipulationMode mode)
	{
		if (!IsOverjetOrOverbiteActive || _overjetOverbite == null) return;
		_overjetOverbite.SetPlaneManipulationMode(mode, out string msg);
		OnAnalysisStateChanged?.Invoke();
		if (!string.IsNullOrEmpty(msg)) UIEvents.RequestUIMessage(msg);
	}

	private void HandleToggleCrossSectionPerpMD()
	{
		if (!IsOverjetOrOverbiteActive || _overjetOverbite == null) return;
		_overjetOverbite.TogglePerpendicularToMesialDistal(out string msg);
		OnAnalysisStateChanged?.Invoke();
		if (!string.IsNullOrEmpty(msg)) UIEvents.RequestUIMessage(msg);
	}

	private void HandleResetCrossSectionPlane()
	{
		if (!IsOverjetOrOverbiteActive || _overjetOverbite == null) return;
		_overjetOverbite.ResetActivePlaneToDefault(out string msg);
		OnAnalysisStateChanged?.Invoke();
		if (!string.IsNullOrEmpty(msg)) UIEvents.RequestUIMessage(msg);
	}

	private void HandleNudgeCrossSectionSlide(float deltaMm)
	{
		if (!IsOverjetOrOverbiteActive || _overjetOverbite == null) return;
		_overjetOverbite.NudgeSlideMm(deltaMm);
	}

	private void HandleNudgeCrossSectionRotate(float deltaDeg)
	{
		if (!IsOverjetOrOverbiteActive || _overjetOverbite == null) return;
		_overjetOverbite.NudgeRotateDegrees(deltaDeg);
	}

	private void HandleClearOverjetOverbitePoints()
	{
		if (!IsOverjetOrOverbiteActive || _overjetOverbite == null) return;
		_overjetOverbite.ClearCurrentModePoints(out string msg);
		_overjetOverbite.SyncToReport(CurrentReport);
		OnAnalysisStateChanged?.Invoke();
		if (!string.IsNullOrEmpty(msg)) UIEvents.RequestUIMessage(msg);
	}

	// =========================================================================
	// WALA RIDGE FACADE (AnnotationXRMarker & UI API)
	// =========================================================================

	public string GetWalaPrompt() =>
		_walaRidge != null ? _walaRidge.GetCurrentStepPrompt() : string.Empty;

	public bool TryRaycastWalaPoint(
		Vector3 rayOrigin, Vector3 rayDir, float maxDist,
		out int slotIndex, out ScanController ownerScan,
		out float dist, out float perpSq, out GameObject markObj)
	{
		if (IsWalaActive && _walaRidge != null)
		{
			return _walaRidge.TryRaycastPoint(
				rayOrigin, rayDir, maxDist,
				out slotIndex, out ownerScan, out dist, out perpSq, out markObj);
		}
		slotIndex = -1;
		ownerScan = null;
		dist = float.MaxValue;
		perpSq = float.MaxValue;
		markObj = null;
		return false;
	}

	public void MoveWalaPoint(int slotIndex, ScanController hitScan, Collider hitCollider, Vector3 worldPos, Vector3 worldNormal)
	{
		if (!IsWalaActive || _walaRidge == null) return;
		_walaRidge.MovePoint(slotIndex, hitScan, hitCollider, worldPos, worldNormal);
		_walaRidge.SyncToReport(CurrentReport);
	}

	public void EndMoveWalaPoint()
	{
		if (!IsWalaActive || _walaRidge == null) return;
		string msg = _walaRidge.EndMovePoint();
		_walaRidge.SyncToReport(CurrentReport);
		OnAnalysisStateChanged?.Invoke();
		if (!string.IsNullOrEmpty(msg))
			UIEvents.RequestUIMessage(msg);
	}

	private void HandleToggleWalaOcclusalProjection()
	{
		if (!IsWalaActive || _walaRidge == null) return;
		_walaRidge.ToggleOcclusalProjection(out string msg);
		_walaRidge.SyncToReport(CurrentReport);
		OnAnalysisStateChanged?.Invoke();
		if (!string.IsNullOrEmpty(msg)) UIEvents.RequestUIMessage(msg);
	}

	private void HandleClearActiveWalaOption()
	{
		if (!IsWalaActive || _walaRidge == null) return;
		_walaRidge.ClearActiveOption(out string msg);
		_walaRidge.SyncToReport(CurrentReport);
		OnAnalysisStateChanged?.Invoke();
		if (!string.IsNullOrEmpty(msg)) UIEvents.RequestUIMessage(msg);
	}
}
