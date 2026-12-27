#if UNITY_EDITOR
using System;
using ScanModule.Analysis;
using TMPro;
using UnityEditor;
using UnityEditor.Events;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// Editor utility that generates a complete, pre-wired World-Space VR Cross-Section 2D Panel
/// under the currently selected GameObject (or scene root) so you can tweak styling/layout
/// directly in the Scene View or save it as a Prefab.
/// Open via: Tools -> Dental Scan -> Build Cross-Section 2D Panel (Boilerplate)
/// </summary>
public static class AnalysisUIPrefabBuilder
{
	[MenuItem("Tools/Dental Scan/Build Cross-Section 2D Panel (Boilerplate)")]
	[MenuItem("GameObject/Dental Scan/Cross-Section 2D Panel", false, 10)]
	public static void BuildCrossSection2DPanel()
	{
		Transform parent = Selection.activeTransform;

		GameObject canvasObj = new("CrossSection2D_Canvas");
		Undo.RegisterCreatedObjectUndo(canvasObj, "Create Cross-Section 2D Panel");
		if (parent != null)
		{
			canvasObj.transform.SetParent(parent, false);
		}
		else
		{
			canvasObj.transform.position = new Vector3(0.45f, 1.35f, 0.90f);
		}

		Canvas canvas = canvasObj.AddComponent<Canvas>();
		canvas.renderMode = RenderMode.WorldSpace;

		RectTransform canvasRt = canvasObj.GetComponent<RectTransform>();
		canvasRt.sizeDelta = new Vector2(780f, 640f);
		canvasRt.localScale = Vector3.one * 0.00085f; // ~66 cm x 54 cm VR floating panel

		canvasObj.AddComponent<CanvasScaler>();
		canvasObj.AddComponent<GraphicRaycaster>();
		TryAddTrackedDeviceGraphicRaycaster(canvasObj);

		CrossSectionPanelUI panelUI = canvasObj.AddComponent<CrossSectionPanelUI>();

		// Root frame (toggled by autoShowWithTool)
		GameObject root = CreateUIObject("PanelRoot", canvasObj.transform);
		StretchFill(root.GetComponent<RectTransform>());
		Image rootBg = root.AddComponent<Image>();
		rootBg.color = new Color(0.11f, 0.13f, 0.17f, 0.95f);
		panelUI.panelRoot = root;

		VerticalLayoutGroup rootLayout = root.AddComponent<VerticalLayoutGroup>();
		rootLayout.padding = new RectOffset(14, 14, 12, 12);
		rootLayout.spacing = 8f;
		rootLayout.childControlWidth = true;
		rootLayout.childControlHeight = true;
		rootLayout.childForceExpandWidth = true;
		rootLayout.childForceExpandHeight = false;

		// 1. Header title
		panelUI.titleText = CreateLabel("TitleText", root.transform, "Overjet — Tooth 21 — 2D Cross-Section", 22f, FontStyles.Bold, Color.white, 30f);
		panelUI.promptText = CreateLabel("PromptText", root.transform, "Step 1/2: Mark UPPER incisal edge.", 15f, FontStyles.Normal, new Color(0.75f, 0.86f, 0.98f, 1f), 22f);

		// 2. Top row: Incisors (12, 11, 21, 22) + Overjet / Overbite toggle
		GameObject row1 = CreateRow("IncisorAndModeRow", root.transform, 38f);
		CreateWiredIntButton(row1.transform, "Btn_12", "12 (R Lat)", 12, panelUI.ClickSelectIncisor, new Color(0.20f, 0.25f, 0.34f, 1f));
		CreateWiredIntButton(row1.transform, "Btn_11", "11 (R Cen)", 11, panelUI.ClickSelectIncisor, new Color(0.20f, 0.25f, 0.34f, 1f));
		CreateWiredIntButton(row1.transform, "Btn_21", "21 (L Cen)", 21, panelUI.ClickSelectIncisor, new Color(0.20f, 0.25f, 0.34f, 1f));
		CreateWiredIntButton(row1.transform, "Btn_22", "22 (L Lat)", 22, panelUI.ClickSelectIncisor, new Color(0.20f, 0.25f, 0.34f, 1f));
		CreateWiredButton(row1.transform, "Btn_Overjet", "Overjet", panelUI.ClickModeOverjet, new Color(0.10f, 0.45f, 0.91f, 1f));
		CreateWiredButton(row1.transform, "Btn_Overbite", "Overbite", panelUI.ClickModeOverbite, new Color(0.00f, 0.62f, 0.45f, 1f));

		// 3. 2D Cross-Section Vector Viewport
		GameObject vpObj = CreateUIObject("CrossSectionViewport", root.transform);
		LayoutElement vpLe = vpObj.AddComponent<LayoutElement>();
		vpLe.flexibleHeight = 1f;
		vpLe.minHeight = 320f;
		CrossSection2DGraphic graphic = vpObj.AddComponent<CrossSection2DGraphic>();
		graphic.raycastTarget = true;
		panelUI.crossSectionGraphic = graphic;

		// Dynamic leg readout labels inside viewport
		panelUI.horizontalLegLabel = CreateFloatingViewportLabel("HorizLegLabel", vpObj.transform, "0.00 mm");
		panelUI.verticalLegLabel   = CreateFloatingViewportLabel("VertLegLabel",  vpObj.transform, "0.00 mm");
		panelUI.hypotenuseLegLabel = CreateFloatingViewportLabel("HypoLegLabel",  vpObj.transform, "0.00 mm");

		// 4. Result summary + Plane status
		panelUI.resultSummaryText = CreateLabel("ResultSummaryText", root.transform, "Horizontal: -- | Vertical: --", 16f, FontStyles.Bold, new Color(0.92f, 0.96f, 1f, 1f), 40f);
		panelUI.planeStatusText   = CreateLabel("PlaneStatusText", root.transform, "Plane: Sagittal | LOCKED", 13.5f, FontStyles.Normal, new Color(0.76f, 0.80f, 0.86f, 1f), 20f);

		// 5. Plane lock / orientation / reset row
		GameObject row2 = CreateRow("PlaneControlsRow", root.transform, 34f);
		CreateWiredButton(row2.transform, "Btn_TogglePerpMD", "Toggle Perp M-D", panelUI.ClickTogglePerpendicularToMD, new Color(0.22f, 0.28f, 0.38f, 1f));
		CreateWiredButton(row2.transform, "Btn_LockPlane", "Lock Plane", panelUI.ClickLockPlane, new Color(0.35f, 0.24f, 0.24f, 1f));
		CreateWiredButton(row2.transform, "Btn_SlidePlane", "Slide M-D", panelUI.ClickUnlockSlidePlane, new Color(0.14f, 0.44f, 0.42f, 1f));
		CreateWiredButton(row2.transform, "Btn_RotatePlane", "Rotate Yaw", panelUI.ClickUnlockRotatePlane, new Color(0.55f, 0.36f, 0.12f, 1f));
		CreateWiredButton(row2.transform, "Btn_ResetPlane", "Reset Plane", panelUI.ClickResetPlane, new Color(0.28f, 0.30f, 0.35f, 1f));

		// 6. Fine nudge, Undo, Clear & Zoom row
		GameObject row3 = CreateRow("NudgeAndToolsRow", root.transform, 32f);
		CreateWiredButton(row3.transform, "Btn_SlideMinus", "Slide -", panelUI.ClickNudgeSlideLeft, new Color(0.22f, 0.25f, 0.30f, 1f));
		CreateWiredButton(row3.transform, "Btn_SlidePlus",  "Slide +", panelUI.ClickNudgeSlideRight, new Color(0.22f, 0.25f, 0.30f, 1f));
		CreateWiredButton(row3.transform, "Btn_RotMinus",   "Yaw -",   panelUI.ClickNudgeRotateLeft, new Color(0.22f, 0.25f, 0.30f, 1f));
		CreateWiredButton(row3.transform, "Btn_RotPlus",    "Yaw +",   panelUI.ClickNudgeRotateRight, new Color(0.22f, 0.25f, 0.30f, 1f));
		CreateWiredButton(row3.transform, "Btn_ZoomIn",     "Zoom +",  panelUI.ClickZoomIn, new Color(0.22f, 0.25f, 0.30f, 1f));
		CreateWiredButton(row3.transform, "Btn_ZoomOut",    "Zoom -",  panelUI.ClickZoomOut, new Color(0.22f, 0.25f, 0.30f, 1f));
		CreateWiredButton(row3.transform, "Btn_Undo",       "Undo",    panelUI.ClickUndoPoint, new Color(0.45f, 0.34f, 0.16f, 1f));
		CreateWiredButton(row3.transform, "Btn_Clear",      "Clear",   panelUI.ClickClearCurrentPoints, new Color(0.55f, 0.20f, 0.20f, 1f));

		Selection.activeGameObject = canvasObj;
		EditorUtility.SetDirty(canvasObj);
		Debug.Log("[AnalysisUIPrefabBuilder] Created pre-wired CrossSection2D_Canvas! Position it in your VR workspace or drag it into Project to save as a Prefab.");
	}

	[MenuItem("Tools/Dental Scan/Build Analysis Summary Window (Boilerplate)")]
	[MenuItem("GameObject/Dental Scan/Analysis Summary Window", false, 11)]
	public static void BuildAnalysisSummaryWindow()
	{
		Transform parent = Selection.activeTransform;

		GameObject canvasObj = new("AnalysisSummary_Canvas");
		Undo.RegisterCreatedObjectUndo(canvasObj, "Create Analysis Summary Window");
		if (parent != null)
		{
			canvasObj.transform.SetParent(parent, false);
		}
		else
		{
			canvasObj.transform.position = new Vector3(-0.55f, 1.35f, 0.90f);
		}

		Canvas canvas = canvasObj.AddComponent<Canvas>();
		canvas.renderMode = RenderMode.WorldSpace;

		RectTransform canvasRt = canvasObj.GetComponent<RectTransform>();
		canvasRt.sizeDelta = new Vector2(820f, 700f);
		canvasRt.localScale = Vector3.one * 0.00085f;

		canvasObj.AddComponent<CanvasScaler>();
		canvasObj.AddComponent<GraphicRaycaster>();
		TryAddTrackedDeviceGraphicRaycaster(canvasObj);

		AnalysisSummaryWindowUI summaryUI = canvasObj.AddComponent<AnalysisSummaryWindowUI>();

		// Root panel
		GameObject root = CreateUIObject("PanelRoot", canvasObj.transform);
		StretchFill(root.GetComponent<RectTransform>());
		Image rootBg = root.AddComponent<Image>();
		rootBg.color = new Color(0.10f, 0.12f, 0.16f, 0.96f);
		summaryUI.panelRoot = root;

		VerticalLayoutGroup rootLayout = root.AddComponent<VerticalLayoutGroup>();
		rootLayout.padding = new RectOffset(14, 14, 12, 12);
		rootLayout.spacing = 8f;
		rootLayout.childControlWidth = true;
		rootLayout.childControlHeight = true;
		rootLayout.childForceExpandWidth = true;
		rootLayout.childForceExpandHeight = false;

		// Header & metadata
		summaryUI.titleText    = CreateLabel("TitleText", root.transform, "Orthodontic Analysis Summary & Measurements", 22f, FontStyles.Bold, Color.white, 30f);
		summaryUI.metadataText = CreateLabel("MetadataText", root.transform, "Upper: -- | Lower: --\nUpdated: -- | Units: mm, deg", 13.5f, FontStyles.Normal, new Color(0.75f, 0.84f, 0.95f, 1f), 36f);

		// ScrollRect container
		GameObject scrollObj = CreateUIObject("MeasurementsScrollView", root.transform);
		LayoutElement scrollLe = scrollObj.AddComponent<LayoutElement>();
		scrollLe.flexibleHeight = 1f;
		scrollLe.minHeight = 460f;
		Image scrollBg = scrollObj.AddComponent<Image>();
		scrollBg.color = new Color(0.07f, 0.09f, 0.12f, 0.95f);

		ScrollRect scrollRect = scrollObj.AddComponent<ScrollRect>();
		scrollRect.horizontal = false;
		scrollRect.vertical = true;
		scrollRect.movementType = ScrollRect.MovementType.Clamped;
		scrollRect.scrollSensitivity = 32f;

		GameObject viewportObj = CreateUIObject("Viewport", scrollObj.transform);
		RectTransform vpRt = viewportObj.GetComponent<RectTransform>();
		StretchFill(vpRt);
		Image vpImg = viewportObj.AddComponent<Image>();
		vpImg.color = new Color(1f, 1f, 1f, 0.01f);
		Mask vpMask = viewportObj.AddComponent<Mask>();
		vpMask.showMaskGraphic = false;

		GameObject contentObj = CreateUIObject("Content", viewportObj.transform);
		RectTransform contentRt = contentObj.GetComponent<RectTransform>();
		contentRt.anchorMin = new Vector2(0f, 1f);
		contentRt.anchorMax = new Vector2(1f, 1f);
		contentRt.pivot = new Vector2(0.5f, 1f);
		contentRt.offsetMin = new Vector2(0f, 0f);
		contentRt.offsetMax = new Vector2(0f, 0f);

		VerticalLayoutGroup contentVlg = contentObj.AddComponent<VerticalLayoutGroup>();
		contentVlg.padding = new RectOffset(8, 8, 8, 8);
		contentVlg.spacing = 6f;
		contentVlg.childControlWidth = true;
		contentVlg.childControlHeight = true;
		contentVlg.childForceExpandWidth = true;
		contentVlg.childForceExpandHeight = false;

		ContentSizeFitter csf = contentObj.AddComponent<ContentSizeFitter>();
		csf.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
		csf.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

		scrollRect.viewport = vpRt;
		scrollRect.content = contentRt;
		summaryUI.contentContainer = contentRt;

		// Footer status + action bar
		summaryUI.footerStatusText = CreateLabel("FooterStatusText", root.transform, "Recorded: 0 Dist, 0 Ang, 0 Incisor(s), 0 WALA option(s)", 13f, FontStyles.Normal, new Color(0.72f, 0.78f, 0.86f, 1f), 20f);

		GameObject footerRow = CreateRow("FooterActionsRow", root.transform, 38f);
		CreateWiredButton(footerRow.transform, "Btn_ExportJson",     "Export JSON",  summaryUI.ClickExportJson,                new Color(0.00f, 0.62f, 0.45f, 1f));
		CreateWiredButton(footerRow.transform, "Btn_Refresh",        "Refresh",      summaryUI.ClickRefresh,                   new Color(0.18f, 0.34f, 0.52f, 1f));
		CreateWiredButton(footerRow.transform, "Btn_ToothWidths",    "Tooth Widths", summaryUI.ClickToggleIndividualToothWidths, new Color(0.24f, 0.28f, 0.36f, 1f));
		CreateWiredButton(footerRow.transform, "Btn_PoseOccluded",   "Occluded",     summaryUI.ClickPoseOccluded,              new Color(0.22f, 0.28f, 0.38f, 1f));
		CreateWiredButton(footerRow.transform, "Btn_PoseBookOpen",   "Book-Open",    summaryUI.ClickPoseBookOpen,              new Color(0.22f, 0.28f, 0.38f, 1f));
		CreateWiredButton(footerRow.transform, "Btn_FlipAngle",      "Flip Angle",   summaryUI.ClickFlipSelectedAngle,         new Color(0.55f, 0.36f, 0.12f, 1f));
		CreateWiredButton(footerRow.transform, "Btn_DeleteSelected", "Delete Sel",   summaryUI.ClickDeleteSelected,            new Color(0.55f, 0.20f, 0.20f, 1f));

		Selection.activeGameObject = canvasObj;
		EditorUtility.SetDirty(canvasObj);
		Debug.Log("[AnalysisUIPrefabBuilder] Created pre-wired AnalysisSummary_Canvas! Position it in your VR workspace or save it as a Prefab.");
	}

	[MenuItem("Tools/Dental Scan/Build Analysis Toolbar (Boilerplate)")]
	[MenuItem("GameObject/Dental Scan/Analysis Toolbar", false, 12)]
	public static void BuildAnalysisToolbar()
	{
		Transform parent = Selection.activeTransform;

		GameObject canvasObj = new("AnalysisToolbar_Canvas");
		Undo.RegisterCreatedObjectUndo(canvasObj, "Create Analysis Toolbar");
		if (parent != null)
		{
			canvasObj.transform.SetParent(parent, false);
		}
		else
		{
			canvasObj.transform.position = new Vector3(0f, 0.92f, 0.85f);
		}

		Canvas canvas = canvasObj.AddComponent<Canvas>();
		canvas.renderMode = RenderMode.WorldSpace;

		RectTransform canvasRt = canvasObj.GetComponent<RectTransform>();
		canvasRt.sizeDelta = new Vector2(920f, 340f);
		canvasRt.localScale = Vector3.one * 0.00080f;

		canvasObj.AddComponent<CanvasScaler>();
		canvasObj.AddComponent<GraphicRaycaster>();
		TryAddTrackedDeviceGraphicRaycaster(canvasObj);

		AnalysisToolbarUI toolbar = canvasObj.AddComponent<AnalysisToolbarUI>();

		GameObject root = CreateUIObject("PanelRoot", canvasObj.transform);
		StretchFill(root.GetComponent<RectTransform>());
		Image rootBg = root.AddComponent<Image>();
		rootBg.color = new Color(0.10f, 0.12f, 0.16f, 0.95f);

		VerticalLayoutGroup vlg = root.AddComponent<VerticalLayoutGroup>();
		vlg.padding = new RectOffset(12, 12, 10, 10);
		vlg.spacing = 6f;
		vlg.childControlWidth = true;
		vlg.childControlHeight = true;
		vlg.childForceExpandWidth = true;
		vlg.childForceExpandHeight = false;

		toolbar.statusText = CreateLabel("StatusText", root.transform, "Analysis Mode: OFF", 14.5f, FontStyles.Normal, new Color(0.84f, 0.91f, 0.99f, 1f), 36f);

		// Row 1: Session & Pose
		GameObject r1 = CreateRow("SessionRow", root.transform, 38f);
		CreateWiredButton(r1.transform, "Btn_StartAnalysis", "Start Analysis", toolbar.ClickStartAnalysis, new Color(0.00f, 0.56f, 0.45f, 1f));
		CreateWiredButton(r1.transform, "Btn_StopAnalysis",  "Exit Analysis",  toolbar.ClickStopAnalysis,  new Color(0.45f, 0.20f, 0.22f, 1f));
		CreateWiredButton(r1.transform, "Btn_StopTool",      "Stop Tool",      toolbar.ClickStopTool,      new Color(0.32f, 0.34f, 0.40f, 1f));
		CreateWiredButton(r1.transform, "Btn_PoseOccluded",  "Occluded",       toolbar.ClickPoseOccluded,  new Color(0.20f, 0.27f, 0.38f, 1f));
		CreateWiredButton(r1.transform, "Btn_PoseBookOpen",  "Book-Open",      toolbar.ClickPoseBookOpen,  new Color(0.20f, 0.27f, 0.38f, 1f));
		CreateWiredButton(r1.transform, "Btn_ExportJson",    "Export JSON",    toolbar.ClickExportJson,    new Color(0.10f, 0.45f, 0.91f, 1f));

		// Row 2: 3D Distance Tools
		GameObject r2 = CreateRow("DistanceRow", root.transform, 36f);
		CreateWiredButton(r2.transform, "Btn_DistPair",     "Dist: Pair",      toolbar.ClickDistancePair,         new Color(0.12f, 0.38f, 0.72f, 1f));
		CreateWiredButton(r2.transform, "Btn_DistPoly",     "Dist: Polyline",  toolbar.ClickDistancePolyline,     new Color(0.12f, 0.38f, 0.72f, 1f));
		CreateWiredButton(r2.transform, "Btn_DistPtPlane",  "Dist: Pt-Plane",  toolbar.ClickDistancePointToPlane, new Color(0.12f, 0.38f, 0.72f, 1f));
		CreateWiredButton(r2.transform, "Btn_FinishPoly",   "Finish Polyline", toolbar.ClickFinishPolyline,       new Color(0.00f, 0.55f, 0.45f, 1f));
		CreateWiredButton(r2.transform, "Btn_DeleteSel",    "Delete Sel",      toolbar.ClickDeleteSelected,       new Color(0.52f, 0.22f, 0.22f, 1f));

		// Row 3: 3D Angle Tools
		GameObject r3 = CreateRow("AngleRow", root.transform, 36f);
		CreateWiredButton(r3.transform, "Btn_AngTriple",    "Angle: 3-Pt",     toolbar.ClickAngleTriple,       new Color(0.68f, 0.40f, 0.08f, 1f));
		CreateWiredButton(r3.transform, "Btn_AngQuad",      "Angle: 4-Pt",     toolbar.ClickAngleQuad,         new Color(0.68f, 0.40f, 0.08f, 1f));
		CreateWiredButton(r3.transform, "Btn_AngLinePlane", "Angle: Ln-Plane", toolbar.ClickAngleLineToPlane,  new Color(0.68f, 0.40f, 0.08f, 1f));
		CreateWiredButton(r3.transform, "Btn_FlipAngle",    "Flip Obt/Acute",  toolbar.ClickFlipAngle,         new Color(0.48f, 0.34f, 0.14f, 1f));

		// Row 4: Projection & Target Plane switches
		GameObject r4 = CreateRow("PlanesRow", root.transform, 34f);
		CreateWiredButton(r4.transform, "Btn_Proj3D",    "Proj: 3D",   toolbar.ClickProj3D,       new Color(0.22f, 0.26f, 0.34f, 1f));
		CreateWiredButton(r4.transform, "Btn_ProjOccl",  "Proj: Occl", toolbar.ClickProjOcclusal, new Color(0.22f, 0.26f, 0.34f, 1f));
		CreateWiredButton(r4.transform, "Btn_ProjSag",   "Proj: Sag",  toolbar.ClickProjSagittal, new Color(0.22f, 0.26f, 0.34f, 1f));
		CreateWiredButton(r4.transform, "Btn_ProjFrnt",  "Proj: Frnt", toolbar.ClickProjFrontal,  new Color(0.22f, 0.26f, 0.34f, 1f));
		CreateWiredButton(r4.transform, "Btn_TgtOccl",   "Plane: Occl", toolbar.ClickTargetOcclusal, new Color(0.18f, 0.32f, 0.40f, 1f));
		CreateWiredButton(r4.transform, "Btn_TgtSag",    "Plane: Sag",  toolbar.ClickTargetSagittal, new Color(0.18f, 0.32f, 0.40f, 1f));
		CreateWiredButton(r4.transform, "Btn_TgtFrnt",   "Plane: Frnt", toolbar.ClickTargetFrontal,  new Color(0.18f, 0.32f, 0.40f, 1f));

		// Row 5: Clinical Tools (Overjet / Overbite & WALA A/B/C)
		GameObject r5 = CreateRow("ClinicalRow", root.transform, 38f);
		CreateWiredButton(r5.transform, "Btn_Overjet",      "Overjet",        toolbar.ClickOverjet,                new Color(0.10f, 0.45f, 0.91f, 1f));
		CreateWiredButton(r5.transform, "Btn_Overbite",     "Overbite",       toolbar.ClickOverbite,               new Color(0.00f, 0.62f, 0.45f, 1f));
		CreateWiredButton(r5.transform, "Btn_WalaA",        "WALA A (Teeth)", toolbar.ClickWalaOptionA,            new Color(0.12f, 0.48f, 0.56f, 1f));
		CreateWiredButton(r5.transform, "Btn_WalaB",        "WALA B (True)",  toolbar.ClickWalaOptionB,            new Color(0.12f, 0.48f, 0.56f, 1f));
		CreateWiredButton(r5.transform, "Btn_WalaC",        "WALA C (Hybr)",  toolbar.ClickWalaOptionC,            new Color(0.12f, 0.48f, 0.56f, 1f));
		CreateWiredButton(r5.transform, "Btn_WalaProj",     "WALA Occl Proj", toolbar.ClickToggleWalaOcclusalProj, new Color(0.24f, 0.28f, 0.36f, 1f));
		CreateWiredButton(r5.transform, "Btn_WalaClear",    "Clear WALA",     toolbar.ClickClearWalaOption,        new Color(0.50f, 0.22f, 0.22f, 1f));

		Selection.activeGameObject = canvasObj;
		EditorUtility.SetDirty(canvasObj);
		Debug.Log("[AnalysisUIPrefabBuilder] Created pre-wired AnalysisToolbar_Canvas! Position it in your VR workspace or save it as a Prefab.");
	}

	private static void TryAddTrackedDeviceGraphicRaycaster(GameObject canvasObj)
	{
		Type xritRaycaster = Type.GetType("UnityEngine.XR.Interaction.Toolkit.UI.TrackedDeviceGraphicRaycaster, Unity.XR.Interaction.Toolkit");
		if (xritRaycaster != null && canvasObj.GetComponent(xritRaycaster) == null)
		{
			canvasObj.AddComponent(xritRaycaster);
		}
	}

	private static GameObject CreateUIObject(string name, Transform parent)
	{
		GameObject obj = new(name, typeof(RectTransform));
		obj.transform.SetParent(parent, false);
		return obj;
	}

	private static void StretchFill(RectTransform rt)
	{
		rt.anchorMin = Vector2.zero;
		rt.anchorMax = Vector2.one;
		rt.offsetMin = Vector2.zero;
		rt.offsetMax = Vector2.zero;
	}

	private static GameObject CreateRow(string name, Transform parent, float height)
	{
		GameObject row = CreateUIObject(name, parent);
		LayoutElement le = row.AddComponent<LayoutElement>();
		le.preferredHeight = height;
		le.minHeight = height;

		HorizontalLayoutGroup hlg = row.AddComponent<HorizontalLayoutGroup>();
		hlg.spacing = 6f;
		hlg.childControlWidth = true;
		hlg.childControlHeight = true;
		hlg.childForceExpandWidth = true;
		hlg.childForceExpandHeight = true;
		return row;
	}

	private static TextMeshProUGUI CreateLabel(string name, Transform parent, string text, float size, FontStyles style, Color color, float height)
	{
		GameObject obj = CreateUIObject(name, parent);
		LayoutElement le = obj.AddComponent<LayoutElement>();
		le.preferredHeight = height;
		le.minHeight = height;

		TextMeshProUGUI tmp = obj.AddComponent<TextMeshProUGUI>();
		tmp.text = text;
		tmp.fontSize = size;
		tmp.fontStyle = style;
		tmp.color = color;
		tmp.alignment = TextAlignmentOptions.Left;
		tmp.raycastTarget = false;
		return tmp;
	}

	private static TextMeshProUGUI CreateFloatingViewportLabel(string name, Transform parent, string text)
	{
		GameObject obj = CreateUIObject(name, parent);
		RectTransform rt = obj.GetComponent<RectTransform>();
		rt.anchorMin = new Vector2(0.5f, 0.5f);
		rt.anchorMax = new Vector2(0.5f, 0.5f);
		rt.sizeDelta = new Vector2(120f, 30f);

		TextMeshProUGUI tmp = obj.AddComponent<TextMeshProUGUI>();
		tmp.text = text;
		tmp.fontSize = 16f;
		tmp.alignment = TextAlignmentOptions.Center;
		tmp.color = Color.black;
		tmp.raycastTarget = false;
		obj.SetActive(false);
		return tmp;
	}

	private static Button CreateButtonBase(Transform parent, string name, string caption, Color bgColor)
	{
		GameObject btnObj = CreateUIObject(name, parent);
		Image img = btnObj.AddComponent<Image>();
		img.color = bgColor;

		Button btn = btnObj.AddComponent<Button>();
		ColorBlock cb = btn.colors;
		cb.normalColor = Color.white;
		cb.highlightedColor = new Color(1.15f, 1.15f, 1.15f, 1f);
		cb.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
		btn.colors = cb;

		GameObject txtObj = CreateUIObject("Label", btnObj.transform);
		StretchFill(txtObj.GetComponent<RectTransform>());
		TextMeshProUGUI tmp = txtObj.AddComponent<TextMeshProUGUI>();
		tmp.text = caption;
		tmp.fontSize = 14f;
		tmp.fontStyle = FontStyles.Bold;
		tmp.alignment = TextAlignmentOptions.Center;
		tmp.color = Color.white;
		tmp.raycastTarget = false;

		return btn;
	}

	private static void CreateWiredButton(Transform parent, string name, string caption, UnityAction action, Color bgColor)
	{
		Button btn = CreateButtonBase(parent, name, caption, bgColor);
		UnityEventTools.AddVoidPersistentListener(btn.onClick, action);
	}

	private static void CreateWiredIntButton(Transform parent, string name, string caption, int arg, UnityAction<int> action, Color bgColor)
	{
		Button btn = CreateButtonBase(parent, name, caption, bgColor);
		UnityEventTools.AddIntPersistentListener(btn.onClick, action, arg);
	}
}
#endif
