using UnityEngine;

using TMPro;
using System.Collections.Generic;
using System;

public class UIManager : MonoBehaviour
{
	[Header("Feedback Infographics")]
	public TextMeshProUGUI text;

	[Header("Format Selection")]
	public TMP_Dropdown formatDropdown;

	[Header("Dental Scan Selection")]
	public TMP_Dropdown scanDropdown;
	public LocalFileProvider scanProvider;

	private FileFormat _fileFormat;
	private List<FileMeta> _availableScans = new();

	private void Awake()
	{
		DisableText();
	}

	private void Start()
	{
		PopulateFormatOptions();
		PopulateScans();
	}

	private void OnEnable()
	{
		UIEvents.OnUIMessageRequested += HandleUIMessageRequested;
	}

	private void OnDisable()
	{
		UIEvents.OnUIMessageRequested -= HandleUIMessageRequested;
	}

	private void OnDestroy()
	{
		// we have to disable the non-persistent event listener if destroyed
		if (formatDropdown != null) formatDropdown.onValueChanged.RemoveListener(OnFormatChanged);
	}

	private void PopulateFormatOptions()
	{
		if (formatDropdown == null) return;

		formatDropdown.ClearOptions();

		string[] formats = Enum.GetNames(typeof(FileFormat));
		formatDropdown.AddOptions(new List<string>(formats));

		formatDropdown.onValueChanged.AddListener(OnFormatChanged);
	}

	private void OnFormatChanged(int index)
	{
		FileFormat newFormat = (FileFormat)index;

		if (_fileFormat != newFormat)
		{
			_fileFormat = newFormat;

			PopulateScans();
		}
	}

	private void PopulateScans(bool bNotify = false)
	{
		if (scanDropdown == null || scanProvider == null) return;

		scanDropdown.ClearOptions();

		_availableScans.Clear();
		_availableScans = scanProvider.GetAvailableFiles(_fileFormat);

		List<string> scanOptions = new();
		foreach (FileMeta scan in _availableScans)
		{
			scanOptions.Add(scan.displayName);
		}
		scanDropdown.AddOptions(scanOptions);

		if (bNotify)
		{
			UIEvents.RequestUIMessage("Scan list refreshed!");
		}
	}

	private void DisableText() => ChangeTextVisibility(false);
	private void EnableText() => ChangeTextVisibility(true);

	private void ChangeTextVisibility(bool visible)
	{
		if (text != null)
		{
			text.gameObject.SetActive(visible);
		}
	}

	private void ChangeText(string newText)
	{
		if (text != null)
		{
			text.text = newText;
		}
	}

	private void HandleUIMessageRequested(string message)
	{
		ChangeText(message);
		EnableText();

		float displayDuration = (!string.IsNullOrEmpty(message) &&
			(message.Contains("Warning") || message.Contains("Skipped") || message.Contains("Blocked") || message.Contains("Illegal")))
			? 6.5f
			: 3.5f;

		CancelInvoke(nameof(DisableText));
		Invoke(nameof(DisableText), displayDuration);
	}

	private string GetSelectedScanPath()
	{
		int index = scanDropdown.value;

		if (_availableScans == null || _availableScans.Count == 0 || index < 0 || index >= _availableScans.Count)
		{
			return string.Empty;
		}
		
		return _availableScans[index].filePath;
	}

	public void ClickRefreshDropdown() => PopulateScans(true);
	public void ClickImportSelectedScan() => UIEvents.RequestImportScan(GetSelectedScanPath());

	public void ClickDeleteScan() => UIEvents.RequestDeleteScan();
	public void ClickResetScan() => UIEvents.RequestResetScan();

	public void ClickChangeScale(float scaleFactor) => UIEvents.RequestScaleScan(scaleFactor);

	public void ClickAdvanceBuilder() => UIEvents.RequestAdvanceBuilder();
	public void ClickResetBuilder() => UIEvents.RequestResetBuilder();

	public void ClickViewFront() => UIEvents.RequestSnapView(OrthoView.Front);
	public void ClickViewBack() => UIEvents.RequestSnapView(OrthoView.Back);
	public void ClickViewLeft() => UIEvents.RequestSnapView(OrthoView.Left);
	public void ClickViewRight() => UIEvents.RequestSnapView(OrthoView.Right);
	public void ClickViewTop() => UIEvents.RequestSnapView(OrthoView.Top);
	public void ClickViewBottom() => UIEvents.RequestSnapView(OrthoView.Bottom);

	public void ClickAlignBases() => UIEvents.RequestAlignBases();

	public void ClickInjectDebugData(int setIndex) => UIEvents.RequestInjectDebugData(setIndex);
	public void ClickInjectSegmentationDebugData(int setIndex) => UIEvents.RequestInjectSegmentationDebugData(setIndex);
	public void ClickRunDebugWorkflow(int presetIndex) => UIEvents.RequestRunDebugWorkflow(presetIndex);

	public void ClickStartToothSegmentation() => UIEvents.RequestToggleSegmentationMode(true);
	public void ClickStopToothSegmentation() => UIEvents.RequestToggleSegmentationMode(false);
	public void ClickSelectTooth(int fdiNumber) => UIEvents.RequestSelectTooth(fdiNumber);
	public void ClickClearCurrentTooth() => UIEvents.RequestClearCurrentTooth();

	// Advances to the next stage (Pairs -> Axes -> Bounds -> Extract Meshes)
	public void ClickExecuteSegmentation() => UIEvents.RequestExecuteSegmentation();
	public void ClickAdvanceSegmentationStage() => UIEvents.RequestExecuteSegmentation();

	// Unlocks the previous stage so you can edit Pairs, Axes, or Bounds and recalculate
	public void ClickUnlockPreviousSegmentationStage() => UIEvents.RequestUnlockPreviousSegmentationStage();
	public void ClickSetSegmentationStage(int stageIndex) => UIEvents.RequestSetSegmentationStage((SegmentationStage)stageIndex);

	public void ClickToggleCurrentToothMissing() => UIEvents.RequestToggleCurrentToothMissing();

	// Jaw type assignment (Upper / Lower / Unassigned), Upper+Lower pairing, and UI repainting
	public void ClickSetSelectedScansUpper() => UIEvents.RequestSetSelectedScansJawType(ScanController.JawType.Upper);
	public void ClickSetSelectedScansLower() => UIEvents.RequestSetSelectedScansJawType(ScanController.JawType.Lower);
	public void ClickSetSelectedScansUnassigned() => UIEvents.RequestSetSelectedScansJawType(ScanController.JawType.Unassigned);
	public void ClickSetSelectedScansJawType(int jawTypeIndex) => UIEvents.RequestSetSelectedScansJawType((ScanController.JawType)jawTypeIndex);

	public void ClickPairSelectedScans() => UIEvents.RequestPairSelectedScans();
	public void ClickUnpairSelectedScans() => UIEvents.RequestUnpairSelectedScans();
	public void ClickRepaintSegmentationUI() => UIEvents.RequestRepaintSegmentationUI();

	// Orthodontic Analysis controls
	public void ClickStartAnalysisMode() => UIEvents.RequestToggleAnalysisMode(true);
	public void ClickStopAnalysisMode() => UIEvents.RequestToggleAnalysisMode(false);
	public void ClickStopAnalysisTool() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.None);
	public void ClickSetAnalysisToolMode(int toolModeIndex) => UIEvents.RequestSetAnalysisToolMode((AnalysisToolMode)toolModeIndex);

	public void ClickSetAnalysisProjection3D() => UIEvents.RequestSetAnalysisProjectionPlane(ProjectionPlaneMode.None3D);
	public void ClickSetAnalysisProjectionOcclusal() => UIEvents.RequestSetAnalysisProjectionPlane(ProjectionPlaneMode.Occlusal);
	public void ClickSetAnalysisProjectionSagittal() => UIEvents.RequestSetAnalysisProjectionPlane(ProjectionPlaneMode.Sagittal);
	public void ClickSetAnalysisProjectionFrontal() => UIEvents.RequestSetAnalysisProjectionPlane(ProjectionPlaneMode.Frontal);

	public void ClickSetAnalysisTargetOcclusal() => UIEvents.RequestSetAnalysisTargetPlane(AnatomicalPlane.Occlusal);
	public void ClickSetAnalysisTargetSagittal() => UIEvents.RequestSetAnalysisTargetPlane(AnatomicalPlane.Sagittal);
	public void ClickSetAnalysisTargetFrontal() => UIEvents.RequestSetAnalysisTargetPlane(AnatomicalPlane.Frontal);

	public void ClickSetAnalysisPoseOccluded() => UIEvents.RequestSetAnalysisPoseMode(AnalysisPoseMode.Occluded);
	public void ClickSetAnalysisPoseBookOpen() => UIEvents.RequestSetAnalysisPoseMode(AnalysisPoseMode.BookOpenFaceUp);
	public void ClickExportAnalysisJson() => UIEvents.RequestExportAnalysisJson();

	// Orthodontic Analysis: 3D Distance & Angle tools
	public void ClickStartDistancePair() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.DistancePair);
	public void ClickStartDistancePolyline() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.DistancePolyline);
	public void ClickStartDistancePointToPlane() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.DistancePointToPlane);

	public void ClickStartAngleTriplePoint() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.AngleTriplePoint);
	public void ClickStartAngleQuadSegment() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.AngleQuadSegment);
	public void ClickStartAngleLineToPlane() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.AngleLineToPlane);

	public void ClickFinishActiveAnalysisAnnotation() => UIEvents.RequestFinishActiveAnalysisAnnotation();
	public void ClickFlipSelectedAngleSupplement() => UIEvents.RequestFlipSelectedAngleSupplement();
	public void ClickSelectAnalysisAnnotation(string annotationId) => UIEvents.RequestSelectAnalysisAnnotation(annotationId);
	public void ClickDeleteSelectedAnalysisAnnotation() => UIEvents.RequestDeleteSelectedAnalysisAnnotation();
	public void ClickClearAllAnalysisAnnotations() => UIEvents.RequestClearAllAnalysisAnnotations();

	// Orthodontic Analysis: 2D Cross-Section + Overjet / Overbite
	public void ClickStartOverjetMode() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.Overjet);
	public void ClickStartOverbiteMode() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.Overbite);
	public void ClickSelectCrossSectionIncisor(int incisorFdi) => UIEvents.RequestSelectCrossSectionIncisor(incisorFdi);
	public void ClickToggleCrossSectionPerpendicularToMD() => UIEvents.RequestToggleCrossSectionPerpendicularToMD();
	public void ClickLockCrossSectionPlane() => UIEvents.RequestSetCrossSectionPlaneMode(CrossSectionPlaneManipulationMode.Locked);
	public void ClickUnlockSlideCrossSectionPlane() => UIEvents.RequestSetCrossSectionPlaneMode(CrossSectionPlaneManipulationMode.SlideMesialDistal);
	public void ClickUnlockRotateCrossSectionPlane() => UIEvents.RequestSetCrossSectionPlaneMode(CrossSectionPlaneManipulationMode.RotateAroundOcclusalNormal);
	public void ClickResetCrossSectionPlane() => UIEvents.RequestResetCrossSectionPlane();
	public void ClickNudgeCrossSectionSlide(float deltaMm) => UIEvents.RequestNudgeCrossSectionSlide(deltaMm);
	public void ClickNudgeCrossSectionRotate(float deltaDegrees) => UIEvents.RequestNudgeCrossSectionRotate(deltaDegrees);
	public void ClickClearOverjetOverbitePoints() => UIEvents.RequestClearOverjetOverbitePoints();

	// Orthodontic Analysis: WALA Ridge (Transversal Analysis)
	public void ClickStartWalaOptionA() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.WalaOptionA);
	public void ClickStartWalaOptionB() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.WalaOptionB);
	public void ClickStartWalaOptionC() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.WalaOptionC);
	public void ClickToggleWalaOcclusalProjection() => UIEvents.RequestToggleWalaOcclusalProjection();
	public void ClickClearActiveWalaOption() => UIEvents.RequestClearActiveWalaOption();
}
