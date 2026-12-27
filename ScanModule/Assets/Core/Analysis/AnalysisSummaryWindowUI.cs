using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ScanModule.Analysis;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Unified scrollable World-Space VR window displaying all Orthodontic Analysis measurements:
///   - Scan names, timestamp, active unit calibration & pose
///   - Overall (12-tooth) & Anterior (6-tooth) Bolton ratios, surpluses & optional individual tooth widths
///   - Recorded Overjet & Overbite entries (clickable to jump to incisor & edit)
///   - Recorded WALA Ridge Options A / B / C with recommended expansion (clickable to switch & edit)
///   - Custom 3D Distances & Angles (clickable to select/highlight in 3D, flip, re-project, or delete)
///   - One-click JSON export
/// Generate a ready-to-tweak boilerplate hierarchy via:
///   Tools -> Dental Scan -> Build Analysis Summary Window (Boilerplate)
/// </summary>
public class AnalysisSummaryWindowUI : MonoBehaviour
{
	[Header("Behavior")]
	[Tooltip("Automatically show the summary window root while Orthodontic Analysis mode is active.")]
	public bool autoShowInAnalysisMode = true;
	[Tooltip("Optional root object toggled when autoShowInAnalysisMode is true (defaults to first child if null).")]
	public GameObject panelRoot;
	[Tooltip("Include individual segmentation tooth widths (17..27 & 47..37) under the Bolton section.")]
	public bool showIndividualToothWidths = false;

	[Header("Header & Status References")]
	public TextMeshProUGUI titleText;
	public TextMeshProUGUI metadataText;
	public TextMeshProUGUI footerStatusText;

	[Header("Scrollable Content Container")]
	public RectTransform contentContainer;

	private sealed class PooledRow
	{
		public GameObject root;
		public Image background;
		public Button button;
		public TextMeshProUGUI label;
		public LayoutElement layout;
		public Action onClick;
	}

	private readonly List<PooledRow> _rowPool = new();
	private int _activeRowCount = 0;
	private bool _subscribed = false;

	private static readonly Color SectionHeaderBg = new(0.16f, 0.22f, 0.31f, 1.00f);
	private static readonly Color StaticCardBg    = new(0.14f, 0.17f, 0.22f, 0.96f);
	private static readonly Color ClickableRowBg  = new(0.18f, 0.22f, 0.29f, 0.98f);
	private static readonly Color SelectedRowBg   = new(0.12f, 0.38f, 0.56f, 1.00f);

	private void OnEnable()
	{
		TrySubscribe();
		RefreshUI();
	}

	private void Start()
	{
		TrySubscribe();
		RefreshUI();
	}

	private void OnDisable()
	{
		Unsubscribe();
	}

	private void TrySubscribe()
	{
		if (_subscribed || OrthodonticAnalysisManager.Instance == null) return;
		OrthodonticAnalysisManager.Instance.OnAnalysisStateChanged += RefreshUI;
		OrthodonticAnalysisManager.Instance.OnCrossSectionChanged += RefreshUI;
		OrthodonticAnalysisManager.Instance.OnWalaChanged += RefreshUI;
		_subscribed = true;
	}

	private void Unsubscribe()
	{
		if (!_subscribed) return;
		if (OrthodonticAnalysisManager.Instance != null)
		{
			OrthodonticAnalysisManager.Instance.OnAnalysisStateChanged -= RefreshUI;
			OrthodonticAnalysisManager.Instance.OnCrossSectionChanged -= RefreshUI;
			OrthodonticAnalysisManager.Instance.OnWalaChanged -= RefreshUI;
		}
		_subscribed = false;
	}

	public void RefreshUI()
	{
		if (!_subscribed) TrySubscribe();

		OrthodonticAnalysisManager mgr = OrthodonticAnalysisManager.Instance;
		bool active = mgr != null && mgr.IsActive;

		if (autoShowInAnalysisMode)
		{
			GameObject target = panelRoot != null ? panelRoot : (transform.childCount > 0 ? transform.GetChild(0).gameObject : null);
			if (target != null && target != gameObject)
				target.SetActive(active);
		}

		if (!active) return;

		OrthodonticAnalysisReport r = mgr.CurrentReport;
		if (titleText != null)
		{
			titleText.text = "Orthodontic Analysis Summary & Measurements";
		}

		if (metadataText != null)
		{
			string upperName = string.IsNullOrEmpty(r.upperScanName) ? "Upper" : r.upperScanName;
			string lowerName = string.IsNullOrEmpty(r.lowerScanName) ? "Lower" : r.lowerScanName;
			string localStamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
			metadataText.text =
				$"Upper: <b>{upperName}</b>  |  Lower: <b>{lowerName}</b>\n" +
				$"Updated: {localStamp}  |  Units: {MeasurementUnits.LengthUnitSuffix}, {MeasurementUnits.AngleUnitSuffix}  |  " +
				$"Pose: {mgr.CurrentPoseMode}  |  Tool: {mgr.CurrentToolMode}";
		}

		if (footerStatusText != null)
		{
			int distCnt = r.distances != null ? r.distances.Count : 0;
			int angCnt  = r.angles != null ? r.angles.Count : 0;
			int ojCnt   = r.overjetOverbite != null ? r.overjetOverbite.Count : 0;
			int walaCnt = r.walaRidge != null ? r.walaRidge.Count : 0;
			footerStatusText.text = $"Recorded: {distCnt} Dist, {angCnt} Ang, {ojCnt} Incisor(s), {walaCnt} WALA option(s)";
		}

		if (contentContainer == null) return;

		BeginBuildRows();

		// 1. BOLTON SECTION
		AddSectionHeader("1. BOLTON TOOTH-SIZE ANALYSIS");
		BuildBoltonRows(r.bolton);

		// 2. OVERJET & OVERBITE SECTION
		AddSectionHeader("2. OVERJET & OVERBITE (2D CROSS-SECTION)");
		BuildOverjetOverbiteRows(r.overjetOverbite, mgr);

		// 3. WALA RIDGE SECTION
		AddSectionHeader("3. WALA RIDGE (TRANSVERSAL ANALYSIS)");
		BuildWalaRows(r.walaRidge, mgr);

		// 4. CUSTOM 3D DISTANCES
		AddSectionHeader("4. 3D DISTANCE MEASUREMENTS (Click row to select)");
		BuildDistanceRows(r.distances, mgr.SelectedAnnotationId);

		// 5. CUSTOM 3D ANGLES
		AddSectionHeader("5. 3D ANGLE MEASUREMENTS (Click row to select)");
		BuildAngleRows(r.angles, mgr.SelectedAnnotationId);

		EndBuildRows();
	}

	private void BuildBoltonRows(BoltonAnalysisResult bolton)
	{
		if (bolton == null)
		{
			AddInfoCard("No Bolton data available.");
			return;
		}

		AddInfoCard(FormatBoltonBlock(bolton.overall12));
		AddInfoCard(FormatBoltonBlock(bolton.anterior6));

		if (showIndividualToothWidths && bolton.toothWidths != null && bolton.toothWidths.Count > 0)
		{
			var sb = new StringBuilder();
			sb.AppendLine("<b>Individual Tooth Widths (Mesial-Distal):</b>");
			sb.Append("Upper: ");
			AppendArchWidths(sb, bolton.toothWidths, isUpper: true);
			sb.AppendLine();
			sb.Append("Lower: ");
			AppendArchWidths(sb, bolton.toothWidths, isUpper: false);
			AddInfoCard(sb.ToString());
		}
	}

	private static void AppendArchWidths(StringBuilder sb, List<ToothWidthRecord> widths, bool isUpper)
	{
		bool first = true;
		for (int i = 0; i < widths.Count; i++)
		{
			ToothWidthRecord w = widths[i];
			if (w.isUpper != isUpper) continue;
			if (!w.hasWidthPair && !w.isMissing) continue;

			if (!first) sb.Append("  |  ");
			first = false;
			if (w.isMissing)
				sb.Append($"{w.fdiNumber}: Missing");
			else
				sb.Append($"{w.fdiNumber}: {MeasurementUnits.FormatLengthFromMm(w.widthMm)}");
		}
		if (first) sb.Append("(none marked)");
	}

	private static string FormatBoltonBlock(BoltonRatioBlock b)
	{
		if (b == null) return "";
		if (!b.isValid)
		{
			return $"<b>{b.label}</b>\n<color=#F59E0B>{b.interpretation}</color>";
		}

		string ratioStr = b.ratioPercent.ToString("0.00", CultureInfo.InvariantCulture);
		string normStr  = $"{b.normalMeanPercent.ToString("0.0", CultureInfo.InvariantCulture)}% \u00B1 {b.normalStdDevPercent.ToString("0.00", CultureInfo.InvariantCulture)}%";
		string uSum = MeasurementUnits.FormatLengthFromMm(b.upperSumMm);
		string lSum = MeasurementUnits.FormatLengthFromMm(b.lowerSumMm);
		string surplusStr = b.mandibularSurplusMm > 0.005f
			? $"Mandibular Surplus: +{MeasurementUnits.FormatLengthFromMm(b.mandibularSurplusMm)}"
			: (b.maxillarySurplusMm > 0.005f
				? $"Maxillary Surplus: +{MeasurementUnits.FormatLengthFromMm(b.maxillarySurplusMm)}"
				: "Surplus: 0.00");

		string colorHex = Mathf.Abs(b.standardDeviationsFromMean) <= 1.0f
			? "#34D399"
			: (Mathf.Abs(b.standardDeviationsFromMean) <= 2.0f ? "#FBBF24" : "#F87171");

		return $"<b>{b.label}: <color={colorHex}>{ratioStr}%</color></b>  (Norm: {normStr})\n" +
			$"Upper Sum: {uSum}  |  Lower Sum: {lSum}  |  {surplusStr}\n" +
			$"{b.interpretation}";
	}

	private void BuildOverjetOverbiteRows(List<OverjetOverbiteEntry> entries, OrthodonticAnalysisManager mgr)
	{
		if (entries == null || entries.Count == 0)
		{
			AddInfoCard("No Overjet or Overbite measurements recorded yet. Open Overjet or Overbite tool to mark incisors (11, 12, 21, 22).");
			return;
		}

		bool showHypo = Config.Instance == null || Config.Instance.showOverjetOverbiteHypotenuse;
		for (int i = 0; i < entries.Count; i++)
		{
			OverjetOverbiteEntry e = entries[i];
			int capturedFdi = e.incisorFdi;
			bool isSelected = mgr.IsOverjetOrOverbiteActive && mgr.ActiveIncisorFdi == e.incisorFdi;

			var sb = new StringBuilder();
			sb.Append($"<b>Tooth {e.incisorFdi} ({OverjetOverbiteController.GetIncisorShortName(e.incisorFdi)})</b>");
			sb.Append(e.isRotatedPerpendicularToMesialDistal ? "  [Perp M-D]" : "  [Sagittal]");

			if (e.overjet != null && (e.overjet.hasUpperPoint || e.overjet.hasLowerPoint))
			{
				if (e.overjet.hasUpperPoint && e.overjet.hasLowerPoint)
				{
					string oj = MeasurementUnits.FormatLengthFromMm(e.overjet.signedHorizontalMm, includeSign: true);
					string hyp = showHypo ? $" (Diag {MeasurementUnits.FormatLengthFromMm(e.overjet.hypotenuseMm)})" : "";
					sb.Append($"\n  Overjet: <b>{oj}</b>{hyp} — {e.overjet.interpretation}");
				}
				else
				{
					string placed = e.overjet.hasUpperPoint ? "Upper placed, awaiting Lower" : "Lower placed, awaiting Upper";
					sb.Append($"\n  Overjet: <i>In progress (1/2 — {placed})</i>");
				}
			}
			if (e.overbite != null && (e.overbite.hasUpperPoint || e.overbite.hasLowerPoint))
			{
				if (e.overbite.hasUpperPoint && e.overbite.hasLowerPoint)
				{
					string ob = MeasurementUnits.FormatLengthFromMm(e.overbite.signedVerticalMm, includeSign: true);
					string hyp = showHypo ? $" (Diag {MeasurementUnits.FormatLengthFromMm(e.overbite.hypotenuseMm)})" : "";
					sb.Append($"\n  Overbite: <b>{ob}</b>{hyp} — {e.overbite.interpretation}");
				}
				else
				{
					string placed = e.overbite.hasUpperPoint ? "Upper placed, awaiting Lower" : "Lower placed, awaiting Upper";
					sb.Append($"\n  Overbite: <i>In progress (1/2 — {placed})</i>");
				}
			}

			AddClickableRow(sb.ToString(), isSelected, () =>
			{
				UIEvents.RequestSelectCrossSectionIncisor(capturedFdi);
			});
		}
	}

	private void BuildWalaRows(List<WalaAnalysisEntry> entries, OrthodonticAnalysisManager mgr)
	{
		if (entries == null || entries.Count == 0)
		{
			AddInfoCard("No WALA Ridge transversal measurements recorded yet. Choose WALA Option A, B, or C.");
			return;
		}

		float tol = Config.Instance != null ? Config.Instance.walaIdealToleranceMm : 0.5f;
		for (int i = 0; i < entries.Count; i++)
		{
			WalaAnalysisEntry e = entries[i];
			AnalysisToolMode toolForOpt = WalaRidgeController.OptionToTool(e.option);
			bool isSelected = mgr.CurrentToolMode == toolForOpt;
			string optName = WalaRidgeController.GetOptionShortName(e.option);
			string projTag = e.projectOntoOcclusalPlane ? "Occl" : "3D";

			string text;
			if (!e.isComplete)
			{
				int count = (e.hasUpperRightPoint ? 1 : 0) + (e.hasUpperLeftPoint ? 1 : 0) +
					(e.hasLowerRightPoint ? 1 : 0) + (e.hasLowerLeftPoint ? 1 : 0);
				text = $"<b>{optName}</b> [{projTag}] — In progress ({count}/4 landmarks placed)";
			}
			else
			{
				string deltaColor = e.deltaMm < -tol ? "#F87171" : (e.deltaMm > tol ? "#FBBF24" : "#34D399");
				text =
					$"<b>{optName}</b> [{projTag}]  |  \u0394: <color={deltaColor}><b>{MeasurementUnits.FormatLengthFromMm(e.deltaMm, includeSign: true)}</b></color>  |  " +
					$"Expand: <b>{MeasurementUnits.FormatLengthFromMm(e.recommendedExpansionMm)}</b>\n" +
					$"Upper: {MeasurementUnits.FormatLengthFromMm(e.upperWidthMm)}  |  Lower: {MeasurementUnits.FormatLengthFromMm(e.lowerWidthMm)}  |  " +
					$"Target: {MeasurementUnits.FormatLengthFromMm(e.normalizedTargetMm)}\n" +
					$"{e.interpretation}";
			}

			AddClickableRow(text, isSelected, () =>
			{
				UIEvents.RequestSetAnalysisToolMode(toolForOpt);
			});
		}
	}

	private void BuildDistanceRows(List<DistanceMeasurementRecord> distances, string selectedId)
	{
		if (distances == null || distances.Count == 0)
		{
			AddInfoCard("No custom 3D distance measurements recorded yet.");
			return;
		}

		for (int i = 0; i < distances.Count; i++)
		{
			DistanceMeasurementRecord d = distances[i];
			string capturedId = d.id;
			bool isSel = !string.IsNullOrEmpty(selectedId) && selectedId == d.id;

			string modeTag = d.mode == AnalysisToolMode.DistancePointToPlane
				? $"[{d.targetPlane}]"
				: $"[{d.projectionPlane}]";

			string valueStr = d.mode == AnalysisToolMode.DistancePointToPlane
				? MeasurementUnits.FormatLengthFromMm(d.signedDistanceMm, includeSign: true)
				: MeasurementUnits.FormatLengthFromMm(d.totalLengthMm);

			var sb = new StringBuilder();
			sb.Append($"<b>{d.displayName}</b> {modeTag}:  <b>{valueStr}</b>");
			if (!d.isComplete) sb.Append("  <i>(in progress)</i>");

			if (d.mode == AnalysisToolMode.DistancePolyline && d.segmentLengthsMm != null && d.segmentLengthsMm.Count > 1)
			{
				sb.Append("\n  Segments: ");
				for (int s = 0; s < d.segmentLengthsMm.Count; s++)
				{
					if (s > 0) sb.Append(" + ");
					sb.Append(MeasurementUnits.FormatLengthFromMm(d.segmentLengthsMm[s]));
				}
			}

			AddClickableRow(sb.ToString(), isSel, () =>
			{
				UIEvents.RequestSelectAnalysisAnnotation(capturedId);
			});
		}
	}

	private void BuildAngleRows(List<AngleMeasurementRecord> angles, string selectedId)
	{
		if (angles == null || angles.Count == 0)
		{
			AddInfoCard("No custom 3D angle measurements recorded yet.");
			return;
		}

		for (int i = 0; i < angles.Count; i++)
		{
			AngleMeasurementRecord a = angles[i];
			string capturedId = a.id;
			bool isSel = !string.IsNullOrEmpty(selectedId) && selectedId == a.id;

			string tag = a.mode == AnalysisToolMode.AngleLineToPlane
				? $"[{a.targetPlane}]"
				: $"[{a.projectionPlane}]";

			string activeStr = MeasurementUnits.FormatAngleFromDegrees(a.activeAngleDegrees);
			string suppStr = a.useObtuseAngle
				? $"Obtuse (Acute {MeasurementUnits.FormatAngleFromDegrees(a.acuteAngleDegrees)})"
				: $"Acute (Obtuse {MeasurementUnits.FormatAngleFromDegrees(a.obtuseAngleDegrees)})";

			string status = a.isComplete ? suppStr : "<i>(in progress)</i>";
			string text = $"<b>{a.displayName}</b> {tag}:  <b>{activeStr}</b>  —  {status}";

			AddClickableRow(text, isSel, () =>
			{
				UIEvents.RequestSelectAnalysisAnnotation(capturedId);
			});
		}
	}

	// =========================================================================
	// POOLED ROW BUILDERS (ZERO RUNTIME DESTROY/INSTANTIATE CHURN)
	// =========================================================================

	private void BeginBuildRows()
	{
		_activeRowCount = 0;
	}

	private void EndBuildRows()
	{
		for (int i = _activeRowCount; i < _rowPool.Count; i++)
		{
			if (_rowPool[i].root != null)
				_rowPool[i].root.SetActive(false);
		}
		LayoutRebuilder.ForceRebuildLayoutImmediate(contentContainer);
	}

	private void AddSectionHeader(string header)
	{
		PooledRow row = AcquireRow();
		row.background.color = SectionHeaderBg;
		row.button.interactable = false;
		row.onClick = null;
		row.label.text = header;
		row.label.fontSize = 15f;
		row.label.fontStyle = FontStyles.Bold;
		row.label.color = new Color(0.56f, 0.82f, 0.99f, 1f);
		row.layout.minHeight = 28f;
	}

	private void AddInfoCard(string body)
	{
		PooledRow row = AcquireRow();
		row.background.color = StaticCardBg;
		row.button.interactable = false;
		row.onClick = null;
		row.label.text = body;
		row.label.fontSize = 14f;
		row.label.fontStyle = FontStyles.Normal;
		row.label.color = new Color(0.92f, 0.94f, 0.97f, 1f);
		row.layout.minHeight = 32f;
	}

	private void AddClickableRow(string body, bool isSelected, Action onClick)
	{
		PooledRow row = AcquireRow();
		row.background.color = isSelected ? SelectedRowBg : ClickableRowBg;
		row.button.interactable = true;
		row.onClick = onClick;
		row.label.text = body;
		row.label.fontSize = 14f;
		row.label.fontStyle = FontStyles.Normal;
		row.label.color = Color.white;
		row.layout.minHeight = 34f;
	}

	private PooledRow AcquireRow()
	{
		if (_activeRowCount < _rowPool.Count)
		{
			PooledRow existing = _rowPool[_activeRowCount++];
			existing.root.SetActive(true);
			existing.root.transform.SetAsLastSibling();
			return existing;
		}

		GameObject rowObj = new($"SummaryRow_{_rowPool.Count}", typeof(RectTransform));
		rowObj.transform.SetParent(contentContainer, false);

		Image bg = rowObj.AddComponent<Image>();
		Button btn = rowObj.AddComponent<Button>();
		ColorBlock cb = btn.colors;
		cb.normalColor = Color.white;
		cb.highlightedColor = new Color(1.12f, 1.12f, 1.12f, 1f);
		cb.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
		cb.disabledColor = Color.white;
		btn.colors = cb;

		LayoutElement le = rowObj.AddComponent<LayoutElement>();
		le.minHeight = 30f;

		VerticalLayoutGroup vlg = rowObj.AddComponent<VerticalLayoutGroup>();
		vlg.padding = new RectOffset(10, 10, 6, 6);
		vlg.childControlWidth = true;
		vlg.childControlHeight = true;
		vlg.childForceExpandWidth = true;
		vlg.childForceExpandHeight = false;

		GameObject txtObj = new("Text", typeof(RectTransform));
		txtObj.transform.SetParent(rowObj.transform, false);
		TextMeshProUGUI tmp = txtObj.AddComponent<TextMeshProUGUI>();
		tmp.alignment = TextAlignmentOptions.Left;
		tmp.textWrappingMode = TextWrappingModes.Normal;
		tmp.raycastTarget = false;

		var created = new PooledRow
		{
			root = rowObj,
			background = bg,
			button = btn,
			label = tmp,
			layout = le
		};

		btn.onClick.AddListener(() => created.onClick?.Invoke());
		_rowPool.Add(created);
		_activeRowCount++;
		return created;
	}

	// =========================================================================
	// BUTTON CLICK WRAPPERS (FOR PREFAB / INSPECTOR WIRING)
	// =========================================================================

	public void ClickExportJson() => UIEvents.RequestExportAnalysisJson();
	public void ClickRefresh() => OrthodonticAnalysisManager.Instance?.RefreshReportAndVisuals();
	public void ClickToggleIndividualToothWidths() { showIndividualToothWidths = !showIndividualToothWidths; RefreshUI(); }
	public void ClickPoseOccluded() => UIEvents.RequestSetAnalysisPoseMode(AnalysisPoseMode.Occluded);
	public void ClickPoseBookOpen() => UIEvents.RequestSetAnalysisPoseMode(AnalysisPoseMode.BookOpenFaceUp);
	public void ClickFlipSelectedAngle() => UIEvents.RequestFlipSelectedAngleSupplement();
	public void ClickDeleteSelected() => UIEvents.RequestDeleteSelectedAnalysisAnnotation();
}
