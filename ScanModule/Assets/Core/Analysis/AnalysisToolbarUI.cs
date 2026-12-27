using TMPro;
using UnityEngine;

/// <summary>
/// Optional World-Space VR control bar component that routes every Orthodontic Analysis action
/// through UIEvents and displays the live active tool, projection plane, and step prompt.
/// Generate a ready-to-tweak boilerplate hierarchy via:
///   Tools -> Dental Scan -> Build Analysis Toolbar (Boilerplate)
/// </summary>
public class AnalysisToolbarUI : MonoBehaviour
{
	[Header("Status Readout")]
	public TextMeshProUGUI statusText;

	private bool _subscribed = false;

	private void OnEnable()
	{
		TrySubscribe();
		RefreshStatus();
	}

	private void Start()
	{
		TrySubscribe();
		RefreshStatus();
	}

	private void OnDisable()
	{
		Unsubscribe();
	}

	private void TrySubscribe()
	{
		if (_subscribed || OrthodonticAnalysisManager.Instance == null) return;
		OrthodonticAnalysisManager.Instance.OnAnalysisStateChanged += RefreshStatus;
		OrthodonticAnalysisManager.Instance.OnCrossSectionChanged += RefreshStatus;
		OrthodonticAnalysisManager.Instance.OnWalaChanged += RefreshStatus;
		_subscribed = true;
	}

	private void Unsubscribe()
	{
		if (!_subscribed) return;
		if (OrthodonticAnalysisManager.Instance != null)
		{
			OrthodonticAnalysisManager.Instance.OnAnalysisStateChanged -= RefreshStatus;
			OrthodonticAnalysisManager.Instance.OnCrossSectionChanged -= RefreshStatus;
			OrthodonticAnalysisManager.Instance.OnWalaChanged -= RefreshStatus;
		}
		_subscribed = false;
	}

	public void RefreshStatus()
	{
		if (!_subscribed) TrySubscribe();
		if (statusText == null) return;

		OrthodonticAnalysisManager mgr = OrthodonticAnalysisManager.Instance;
		if (mgr == null || !mgr.IsActive)
		{
			statusText.text = "Analysis Mode: OFF (Pair Upper + Lower with ABO Bases & Stage 1+ widths, then press Start Analysis)";
			return;
		}

		string extraPrompt = string.Empty;
		if (mgr.IsOverjetOrOverbiteActive)
			extraPrompt = $" | {mgr.GetOverjetOverbitePrompt()}";
		else if (mgr.IsWalaActive)
			extraPrompt = $" | {mgr.GetWalaPrompt()}";

		statusText.text =
			$"Active Tool: <b>{mgr.CurrentToolMode}</b>  |  Proj: {mgr.CurrentProjectionPlane}  |  " +
			$"Target Plane: {mgr.CurrentTargetPlane}  |  Pose: {mgr.CurrentPoseMode}{extraPrompt}";
	}

	// Session & Pose
	public void ClickStartAnalysis() => UIEvents.RequestToggleAnalysisMode(true);
	public void ClickStopAnalysis() => UIEvents.RequestToggleAnalysisMode(false);
	public void ClickStopTool() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.None);
	public void ClickPoseOccluded() => UIEvents.RequestSetAnalysisPoseMode(AnalysisPoseMode.Occluded);
	public void ClickPoseBookOpen() => UIEvents.RequestSetAnalysisPoseMode(AnalysisPoseMode.BookOpenFaceUp);
	public void ClickExportJson() => UIEvents.RequestExportAnalysisJson();

	// 3D Distances
	public void ClickDistancePair() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.DistancePair);
	public void ClickDistancePolyline() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.DistancePolyline);
	public void ClickDistancePointToPlane() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.DistancePointToPlane);
	public void ClickFinishPolyline() => UIEvents.RequestFinishActiveAnalysisAnnotation();

	// 3D Angles
	public void ClickAngleTriple() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.AngleTriplePoint);
	public void ClickAngleQuad() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.AngleQuadSegment);
	public void ClickAngleLineToPlane() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.AngleLineToPlane);
	public void ClickFlipAngle() => UIEvents.RequestFlipSelectedAngleSupplement();

	// Planes
	public void ClickProj3D() => UIEvents.RequestSetAnalysisProjectionPlane(ProjectionPlaneMode.None3D);
	public void ClickProjOcclusal() => UIEvents.RequestSetAnalysisProjectionPlane(ProjectionPlaneMode.Occlusal);
	public void ClickProjSagittal() => UIEvents.RequestSetAnalysisProjectionPlane(ProjectionPlaneMode.Sagittal);
	public void ClickProjFrontal() => UIEvents.RequestSetAnalysisProjectionPlane(ProjectionPlaneMode.Frontal);

	public void ClickTargetOcclusal() => UIEvents.RequestSetAnalysisTargetPlane(AnatomicalPlane.Occlusal);
	public void ClickTargetSagittal() => UIEvents.RequestSetAnalysisTargetPlane(AnatomicalPlane.Sagittal);
	public void ClickTargetFrontal() => UIEvents.RequestSetAnalysisTargetPlane(AnatomicalPlane.Frontal);

	// Clinical Tools: Overjet/Overbite & WALA Ridge
	public void ClickOverjet() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.Overjet);
	public void ClickOverbite() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.Overbite);
	public void ClickWalaOptionA() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.WalaOptionA);
	public void ClickWalaOptionB() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.WalaOptionB);
	public void ClickWalaOptionC() => UIEvents.RequestSetAnalysisToolMode(AnalysisToolMode.WalaOptionC);
	public void ClickToggleWalaOcclusalProj() => UIEvents.RequestToggleWalaOcclusalProjection();
	public void ClickClearWalaOption() => UIEvents.RequestClearActiveWalaOption();
	public void ClickDeleteSelected() => UIEvents.RequestDeleteSelectedAnalysisAnnotation();
}
