using System;

using UnityEngine;

public enum OrthoView
{
	Front,
	Back,
	Left,
	Right,
	Top,
	Bottom
}

public class UIEvents
{
	// importing scans
	public static event Action<string> OnImportScanRequested;
	public static void RequestImportScan(string path) => OnImportScanRequested?.Invoke(path);
	
	// deleting selected scans
	public static event Action OnResetRequested;
	public static void RequestResetScan() => OnResetRequested?.Invoke();

	// resetting selected scans
	public static event Action OnDeleteRequested;
	public static void RequestDeleteScan() => OnDeleteRequested?.Invoke();

	// scaling selected scans
	public static event Action<float> OnScaleRequested;
	public static void RequestScaleScan(float scaleFactor) => OnScaleRequested?.Invoke(scaleFactor);

	// advancing the base builder
	public static event Action OnAdvanceBuilderRequested;
	public static void RequestAdvanceBuilder() => OnAdvanceBuilderRequested?.Invoke();

	// resetting the base builder
	public static event Action OnResetBuilderRequested;
	public static void RequestResetBuilder() => OnResetBuilderRequested?.Invoke();

	// logging messages to the UI banner
	public static event Action<string> OnUIMessageRequested;
	public static void RequestUIMessage(string message) => OnUIMessageRequested?.Invoke(message);

	// rotating selected scans to orthographic views
	public static event Action<OrthoView> OnSnapViewRequested;
	public static void RequestSnapView(OrthoView view) => OnSnapViewRequested?.Invoke(view);

	// aligning finished bases
	public static event Action OnAlignBasesRequested;
	public static void RequestAlignBases() => OnAlignBasesRequested?.Invoke();

	// multi-grabbing movement
	public static event Action<Transform> OnGroupGrabStarted;
	public static event Action<Transform> OnGroupMoved;
	public static event Action OnGroupGrabEnded;
	public static void RequestGroupGrabStart(Transform leaderTransform) => OnGroupGrabStarted?.Invoke(leaderTransform);
	public static void RequestGroupMove(Transform leaderTransform) => OnGroupMoved?.Invoke(leaderTransform);
	public static void RequestGroupGrabEnd() => OnGroupGrabEnded?.Invoke();

	// injecting debug data
	public static event Action<int> OnInjectDebugDataRequested;
	public static void RequestInjectDebugData(int setIndex = 0) => OnInjectDebugDataRequested?.Invoke(setIndex);

	// injecting tooth segmentation debug data
	public static event Action<int> OnInjectSegmentationDebugDataRequested;
	public static void RequestInjectSegmentationDebugData(int setIndex = 0) => OnInjectSegmentationDebugDataRequested?.Invoke(setIndex);

	// running full one-click debug workflow (import -> base -> pair -> segmentation)
	public static event Action<int> OnRunDebugWorkflowRequested;
	public static void RequestRunDebugWorkflow(int presetIndex = 0) => OnRunDebugWorkflowRequested?.Invoke(presetIndex);

	// tooth segmentation events
	public static event Action<bool> OnToggleSegmentationModeRequested;
	public static void RequestToggleSegmentationMode(bool active) => OnToggleSegmentationModeRequested?.Invoke(active);

	public static event Action<int> OnSelectToothRequested;
	public static void RequestSelectTooth(int fdiNumber) => OnSelectToothRequested?.Invoke(fdiNumber);

	public static event Action<int, bool> OnMarkToothMissingRequested;
	public static void RequestMarkToothMissing(int fdiNumber, bool isMissing) => OnMarkToothMissingRequested?.Invoke(fdiNumber, isMissing);

	public static event Action OnToggleCurrentToothMissingRequested;
	public static void RequestToggleCurrentToothMissing() => OnToggleCurrentToothMissingRequested?.Invoke();

	public static event Action OnClearCurrentToothRequested;
	public static void RequestClearCurrentTooth() => OnClearCurrentToothRequested?.Invoke();

	// Advances & locks the current segmentation stage (MarkPairs -> EditAxes -> DefineBounds -> ExtractedMeshes)
	public static event Action OnExecuteSegmentationRequested;
	public static void RequestExecuteSegmentation() => OnExecuteSegmentationRequested?.Invoke();

	// Unlocks & steps back to the previous segmentation stage (or jumps to a specific stage) and refreshes downstream data
	public static event Action OnUnlockPreviousSegmentationStageRequested;
	public static void RequestUnlockPreviousSegmentationStage() => OnUnlockPreviousSegmentationStageRequested?.Invoke();

	public static event Action<SegmentationStage> OnSetSegmentationStageRequested;
	public static void RequestSetSegmentationStage(SegmentationStage stage) => OnSetSegmentationStageRequested?.Invoke(stage);

	// Jaw assignment (Upper / Lower / Unassigned), Upper+Lower pairing, and UI repainting
	public static event Action<ScanController.JawType> OnSetSelectedScansJawTypeRequested;
	public static void RequestSetSelectedScansJawType(ScanController.JawType jawType) => OnSetSelectedScansJawTypeRequested?.Invoke(jawType);

	public static event Action OnPairSelectedScansRequested;
	public static void RequestPairSelectedScans() => OnPairSelectedScansRequested?.Invoke();

	public static event Action OnUnpairSelectedScansRequested;
	public static void RequestUnpairSelectedScans() => OnUnpairSelectedScansRequested?.Invoke();

	public static event Action OnRepaintSegmentationUIRequested;
	public static void RequestRepaintSegmentationUI() => OnRepaintSegmentationUIRequested?.Invoke();

	public static event Action<int, ToothStatus> OnToothStatusUpdated;
	public static void NotifyToothStatusUpdated(int fdiNumber, ToothStatus status) => OnToothStatusUpdated?.Invoke(fdiNumber, status);

	// orthodontic analysis events
	public static event Action<bool> OnToggleAnalysisModeRequested;
	public static void RequestToggleAnalysisMode(bool active) => OnToggleAnalysisModeRequested?.Invoke(active);

	public static event Action<AnalysisToolMode> OnSetAnalysisToolModeRequested;
	public static void RequestSetAnalysisToolMode(AnalysisToolMode mode) => OnSetAnalysisToolModeRequested?.Invoke(mode);

	public static event Action<ProjectionPlaneMode> OnSetAnalysisProjectionPlaneRequested;
	public static void RequestSetAnalysisProjectionPlane(ProjectionPlaneMode mode) => OnSetAnalysisProjectionPlaneRequested?.Invoke(mode);

	public static event Action<AnatomicalPlane> OnSetAnalysisTargetPlaneRequested;
	public static void RequestSetAnalysisTargetPlane(AnatomicalPlane plane) => OnSetAnalysisTargetPlaneRequested?.Invoke(plane);

	public static event Action<AnalysisPoseMode> OnSetAnalysisPoseModeRequested;
	public static void RequestSetAnalysisPoseMode(AnalysisPoseMode pose) => OnSetAnalysisPoseModeRequested?.Invoke(pose);

	public static event Action OnExportAnalysisJsonRequested;
	public static void RequestExportAnalysisJson() => OnExportAnalysisJsonRequested?.Invoke();

	public static event Action OnFinishActiveAnalysisAnnotationRequested;
	public static void RequestFinishActiveAnalysisAnnotation() => OnFinishActiveAnalysisAnnotationRequested?.Invoke();

	public static event Action OnFlipSelectedAngleSupplementRequested;
	public static void RequestFlipSelectedAngleSupplement() => OnFlipSelectedAngleSupplementRequested?.Invoke();

	public static event Action<string> OnSelectAnalysisAnnotationRequested;
	public static void RequestSelectAnalysisAnnotation(string annotationId) => OnSelectAnalysisAnnotationRequested?.Invoke(annotationId);

	public static event Action OnDeleteSelectedAnalysisAnnotationRequested;
	public static void RequestDeleteSelectedAnalysisAnnotation() => OnDeleteSelectedAnalysisAnnotationRequested?.Invoke();

	public static event Action OnClearAllAnalysisAnnotationsRequested;
	public static void RequestClearAllAnalysisAnnotations() => OnClearAllAnalysisAnnotationsRequested?.Invoke();

	// orthodontic analysis: 2D cross-section + overjet/overbite events
	public static event Action<int> OnSelectCrossSectionIncisorRequested;
	public static void RequestSelectCrossSectionIncisor(int incisorFdi) => OnSelectCrossSectionIncisorRequested?.Invoke(incisorFdi);

	public static event Action<CrossSectionPlaneManipulationMode> OnSetCrossSectionPlaneModeRequested;
	public static void RequestSetCrossSectionPlaneMode(CrossSectionPlaneManipulationMode mode) => OnSetCrossSectionPlaneModeRequested?.Invoke(mode);

	public static event Action OnToggleCrossSectionPerpendicularToMDRequested;
	public static void RequestToggleCrossSectionPerpendicularToMD() => OnToggleCrossSectionPerpendicularToMDRequested?.Invoke();

	public static event Action OnResetCrossSectionPlaneRequested;
	public static void RequestResetCrossSectionPlane() => OnResetCrossSectionPlaneRequested?.Invoke();

	public static event Action<float> OnNudgeCrossSectionSlideRequested;
	public static void RequestNudgeCrossSectionSlide(float deltaMm) => OnNudgeCrossSectionSlideRequested?.Invoke(deltaMm);

	public static event Action<float> OnNudgeCrossSectionRotateRequested;
	public static void RequestNudgeCrossSectionRotate(float deltaDegrees) => OnNudgeCrossSectionRotateRequested?.Invoke(deltaDegrees);

	public static event Action OnClearOverjetOverbitePointsRequested;
	public static void RequestClearOverjetOverbitePoints() => OnClearOverjetOverbitePointsRequested?.Invoke();

	// orthodontic analysis: WALA ridge events
	public static event Action OnToggleWalaOcclusalProjectionRequested;
	public static void RequestToggleWalaOcclusalProjection() => OnToggleWalaOcclusalProjectionRequested?.Invoke();

	public static event Action OnClearActiveWalaOptionRequested;
	public static void RequestClearActiveWalaOption() => OnClearActiveWalaOptionRequested?.Invoke();
}
