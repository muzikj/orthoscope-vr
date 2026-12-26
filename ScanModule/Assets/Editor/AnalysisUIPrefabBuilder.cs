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
