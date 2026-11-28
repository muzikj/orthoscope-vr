using System;
using UnityEngine;

[Flags]
public enum SegmentationVisualComponents
{
	None               = 0,
	MesialDistalPoints = 1 << 0, // Stage 1 Mesial & Distal marker spheres
	SeparatingDisks    = 1 << 1, // Semi-transparent interproximal separating disks
	CaliperBracket     = 1 << 2, // 3-sided rectangular bracket framing the tooth crown
	FdiNumbers         = 1 << 3, // Floating tooth FDI number labels
	CrownAnchorDot     = 1 << 4, // Anchor dot on crown center where the axis starts
	AxisRod            = 1 << 5, // Tooth long-axis shaft
	AxisHandle         = 1 << 6, // Axis tilt handle
	AxisArrowHead      = 1 << 7, // Directional arrowhead at the tip of the long axis
	MarginSplines      = 1 << 8, // Stage 3 tooth boundary cut splines
	Everything         = ~0
}

public class Config : MonoBehaviour
{
	public static Config Instance { get; private set; }
	public static event Action OnVisualConfigChanged;

	public enum ToothSegmentationMode
	{
		Manual,
		AutoSentis,  // TODO: Unity Sentis 3D AI model
	}

	[Header("General Settings")]
	[Tooltip("Default scale factor for the scans (in meters).")]
	public float scanScale = 0.010f;
	[Tooltip("Initial rotation (to have teeth in line with the view, as if looking at a patient)")]
	public Quaternion scanRotation = Quaternion.Euler(0f, 0f, 0f);

	[Header("Interaction Settings")]
	[Tooltip("Time in seconds to hold before triggering a hold action.")]
	public float holdThreshold = 0.35f;
	[Tooltip("Maximum distance for raycasting when placing spline marks.")]
	public float raycastMaxDistance = 7.5f;
	[Tooltip("Hit-radius multiplier (relative to each placed point's world scale) for hovering/moving existing points. Smaller = less aggressive, larger = easier to catch.")]
	[Range(0.2f, 3.0f)]
	public float pointHoverThresholdMult = 0.85f;

	[Header("Spline Marking Settings")]
	[Tooltip("LayerMask for raycasting when placing spline markers.")]
	public LayerMask scanRaycastLayer;
	[Tooltip("GameObject Prefab for the 3D mark.")]
	public GameObject markPrefab;
	[Tooltip("GameObject Prefab for the ghost mark (preview before placing - smaller than a normal Mark).")]
	public GameObject ghostMarkPrefab;
	[Tooltip("GameObject Prefab for the closing ghost mark (preview for closing the loop - bigger than a normal Mark).")]
	public GameObject closingGhostMarkPrefab;
	[Tooltip("GameObject Prefab for the plane preview (the flat surface preview when finishing an occlusal or sagittal plane).")]
	public GameObject planePreviewPrefab;
	[Tooltip("Material for the spline.")]
	public Material splineMaterial;
	[Tooltip("Material for the loop spline (the spline that connects the last point to the first).")]
	public Material loopSplineMaterial;
	[Tooltip("Material for the in-progress line/plane.")]
	public Material markProgressMat;
	[Tooltip("Material for the completed line/plane.")]
	public Material markCompleteMat;
	[Tooltip("Material for the occlusal plane.")]
	public Material occlusalPlaneMaterial;
	[Tooltip("Material for the sagittal plane.")]
	public Material sagittalPlaneMaterial;
	[Tooltip("Radius of the spline.")]
	public float splineRadius = 0.0025f;
	[Tooltip("Offset for the spline surface to prevent z-fighting.")]
	public float splineSurfaceOffset = 0.0005f;
	[Tooltip("How far out to start the raycast (in meters).")]
	public float projectionDistance = 0.05f;
	[Tooltip("Number of segments per curve for the spline (how many segments are created per line, between two points that is).")]
	public int splineCurveResolution = 16;
	[Tooltip("Number of segments around the radius of the spline (in essence, how rounded or box-like the tube is).")]
	public int splineRadialResolution = 8;
	[Tooltip("The multiplier for the mark radius that is the threshold for snapping the last point to the first point to create a closed loop.")]
	public float closeLoopSnappingThresholdMult = 0.9f;

	[Header("Base meshing")]
	[Tooltip("Material for the ABO bases.")]
	public Material baseMaterial;
	[Tooltip("How far away from the tube the triangles still get cut (in meters).")]
	public float cutRadius = 0.0075f;
	[Tooltip("How far the skirt (between the n-gon and the teeth) of the base drops (in meters).")]
	public float skirtDepth = 0.03f;
	[Tooltip("How tall the straight n-gon walls are (in meters).")]
	public float baseHeight = 0.05f;
	[Tooltip("How much wider the base n-gon is than the teeth (in meters).")]
	public float widePadding = 0.03f;
	[Tooltip("How much to flare out the skirt, so it droops nicely (in meters).")]
	public float outwardFlare = 0.002f;
	[Tooltip("Minimum distance between spline points to count them (in meters).")]
	public float minDistance = 0.003f;
	[Tooltip("How much we want to flatten the ABO Gum curve.")]
	public int smoothingPasses = 8;
	[Tooltip("The blur radius, i.e. how wide a net we cast to average points (a value of X translates to 2X + 1 points).")]
	public int smoothingWindowSize = 3;
	[Tooltip("Distance between points when densifying the curve (in meters).")]
	public float densificationDistance = 0.5f;

	[Header("Tooth Segmentation Settings")]
	[Tooltip("Manual = user traces closed spline loops per tooth. AutoSentis = stub for future Unity Sentis AI model.")]
	public ToothSegmentationMode segmentationMode = ToothSegmentationMode.Manual;
	[Tooltip("Barrier radius around the tooth margin spline where crown flood-fill stops (in meters).")]
	public float toothMarginCutRadius = 0.0012f;
	[Tooltip("Automatically save per-vertex FDI ground-truth labels to JSON for 3D ML model training.")]
	public bool exportMLTrainingLabels = false;
	[Tooltip("Raycast projection distance for ToothMargin splines (in meters).")]
	public float toothProjectionDistance = 0.002f;
	[Tooltip("Tube radius multiplier for ToothMargin splines relative to splineRadius.")]
	public float toothSplineRadiusMult = 0.35f;
	[Tooltip("Keep original scan material & vertex normals in Stage 4 so segmented teeth + remaining jaw render seamlessly as the whole jaw.")]
	public bool preserveOriginalJawAppearance = true;
	[Tooltip("Seal the bottom opening of extracted teeth with a flat cap fan. Leave false for pure in-place face splitting.")]
	public bool capExtractedToothBottoms = false;
	[Tooltip("Lock Stage 2 axis tilting strictly to the Mesial-Distal plane. Leave false for free 3D cone joystick tilt.")]
	public bool constrainAxisTiltToMesialDistal = false;
	[Tooltip("Maximum tilt angle (degrees) allowed from the default tooth axis.")]
	[Range(5f, 80f)]
	public float maxAxisTiltDegrees = 45f;

	[Header("Tooth Segmentation Visibility (Per Stage)")]
	[Tooltip("Components shown during Stage 1 (Mark Width Pairs).")]
	public SegmentationVisualComponents stage1PairsVisuals =
		SegmentationVisualComponents.MesialDistalPoints |
		SegmentationVisualComponents.SeparatingDisks |
		SegmentationVisualComponents.CaliperBracket |
		SegmentationVisualComponents.FdiNumbers;

	[Tooltip("Components shown during Stage 2 (Edit Tooth Axes).")]
	public SegmentationVisualComponents stage2AxesVisuals =
		SegmentationVisualComponents.MesialDistalPoints |
		SegmentationVisualComponents.SeparatingDisks |
		SegmentationVisualComponents.CaliperBracket |
		SegmentationVisualComponents.FdiNumbers |
		SegmentationVisualComponents.CrownAnchorDot |
		SegmentationVisualComponents.AxisRod |
		SegmentationVisualComponents.AxisHandle |
		SegmentationVisualComponents.AxisArrowHead;

	[Tooltip("Components shown during Stage 3 (Define Tooth Margin Bounds).")]
	public SegmentationVisualComponents stage3BoundsVisuals =
		SegmentationVisualComponents.FdiNumbers |
		SegmentationVisualComponents.MarginSplines;

	[Tooltip("Components shown during Stage 4 (Extracted Tooth Meshes).")]
	public SegmentationVisualComponents stage4ExtractedVisuals =
		SegmentationVisualComponents.None;

	[Header("Tooth Segmentation Visual Materials")]
	[Tooltip("Material for the 1st boundary point (Mesial) of a tooth.")]
	public Material toothMesialMat;
	[Tooltip("Material for the 2nd boundary point (Distal) of a tooth.")]
	public Material toothDistalMat;
	[Tooltip("Material for the Tooth Long Axis rod (also default fallback for handle & cone if left empty).")]
	public Material toothAxisMat;
	[Tooltip("Material for the Axis Handle (falls back to toothAxisMat if empty).")]
	public Material toothAxisHandleMat;
	[Tooltip("Material for the Axis Arrow Head (falls back to toothAxisMat if empty).")]
	public Material toothAxisArrowConeMat;
	[Tooltip("Highlight material for hovered/selected Axis Handle & Arrowhead (falls back to selectedToothHighlightMaterial).")]
	public Material toothAxisHoverHighlightMat;
	[Tooltip("Material for the Crown Surface anchor dot (defaults to green if empty).")]
	public Material toothCrownAnchorMat;
	[Tooltip("Semi-transparent material for the Mesial/Distal interproximal separating disks.")]
	public Material toothDiskMat;
	[Tooltip("Material for the Mesial/Distal separating disks of the currently selected/hovered tooth in Stage 2.")]
	public Material toothDiskSelectedMat;
	[Tooltip("Material for the 3-sided rectangular caliper bracket framing each tooth.")]
	public Material toothCaliperBracketMat;
	[Tooltip("Material for the rectangular caliper bracket of the currently selected/hovered tooth in Stage 2.")]
	public Material toothCaliperBracketSelectedMat;
	[Tooltip("Optional material for FDI number labels (accepts a TextMeshPro SDF material, or a standard material whose color will be applied to the text).")]
	public Material fdiNumberTextMaterial;
	[Tooltip("Base text color for floating FDI tooth numbers.")]
	public Color fdiNumberTextColor = Color.white;
	[Tooltip("Outline color for floating FDI tooth numbers.")]
	public Color fdiNumberOutlineColor = Color.black;
	[Tooltip("Material applied to segmented teeth when preserveOriginalJawAppearance is false.")]
	public Material segmentedToothMaterial;
	[Tooltip("Material applied to the remaining gingiva mesh when preserveOriginalJawAppearance is false.")]
	public Material segmentedGingivaMaterial;
	[Tooltip("Highlight material when a segmented tooth is selected in Stage 4 (defaults to cyan if left empty).")]
	public Material selectedToothHighlightMaterial;

	[Header("Tooth Segmentation Visual Sizing")]
	[Tooltip("Scale multiplier for Mesial/Distal points relative to markPrefab.")]
	[Min(0.05f)]
	public float toothPairMarkScaleMult = 0.55f;
	[Tooltip("Separating disk radius as a multiplier of tooth width (smaller = tighter, larger = wider).")]
	[Min(0.05f)]
	public float toothDiskRadiusMult = 0.48f;
	[Tooltip("Rectangular caliper bracket bar thickness multiplier relative to splineRadius.")]
	[Min(0.02f)]
	public float caliperBarThicknessMult = 0.20f;
	[Tooltip("Height clearance of the caliper top bar above the highest tooth cusp (multiplier of tooth width).")]
	[Min(0.0f)]
	public float caliperCrownClearanceMult = 0.28f;
	[Tooltip("FDI tooth number font size multiplier relative to tooth width.")]
	[Min(0.2f)]
	public float fdiNumberFontSizeMult = 3.0f;
	[Tooltip("Extra vertical offset of FDI numbers above the highest tooth cusp (multiplier of tooth width).")]
	public float fdiNumberExtraOffsetMult = 0.36f;
	[Tooltip("Outline thickness of FDI tooth numbers (0 = no outline, 1 = maximum SDF outline).")]
	[Range(0f, 1f)]
	public float fdiNumberOutlineWidth = 0.22f;
	[Tooltip("Scale multiplier for the crown anchor dot relative to markPrefab.")]
	[Min(0.05f)]
	public float crownAnchorDotScaleMult = 0.45f;
	[Tooltip("Thickness multiplier for the long axis rod relative to splineRadius.")]
	[Min(0.02f)]
	public float axisRodThicknessMult = 0.28f;
	[Tooltip("Distance of the grabbable axis handle above the caliper top bar (multiplier of tooth width; makes handle taller/shorter).")]
	[Min(0.05f)]
	public float axisHandleHeightMult = 0.45f;
	[Tooltip("Resting scale of the axis handle relative to markPrefab.")]
	[Min(0.05f)]
	public float axisHandleScaleMult = 0.74f;
	[Tooltip("Selected scale of the axis handle relative to markPrefab.")]
	[Min(0.05f)]
	public float axisHandleSelectedScaleMult = 0.98f;
	[Tooltip("Hovered scale of the axis handle relative to markPrefab.")]
	[Min(0.05f)]
	public float axisHandleHoveredScaleMult = 1.20f;
	[Tooltip("Extra axis rod length from the axis handle to the base of the arrow head (multiplier of tooth width).")]
	[Min(0.05f)]
	public float axisArrowHeightAboveHandleMult = 0.48f;
	[Tooltip("Axis arrow head base radius as a multiplier of tooth width.")]
	[Min(0.02f)]
	public float axisArrowConeRadiusMult = 0.11f;
	[Tooltip("Axis arrow head length as a multiplier of tooth width.")]
	[Min(0.05f)]
	public float axisArrowConeLengthMult = 0.34f;

	private void Awake()
	{
		if (Instance != null && Instance != this)
		{
			Destroy(gameObject);

			return;
		}

		Instance = this;
		DontDestroyOnLoad(gameObject);
	}

	private void OnValidate()
	{
		if (Application.isPlaying && Instance == this)
		{
			OnVisualConfigChanged?.Invoke();
		}
	}
}
