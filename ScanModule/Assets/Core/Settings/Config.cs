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

	[Header("Pointer Ray & Gizmo Visuals")]
	[Tooltip("Width of the precision pointer ray at the controller/hand origin (in meters).")]
	[Min(0.0002f)]
	public float pointerRayStartWidth = 0.0022f;
	[Tooltip("Width of the precision pointer ray at the target hit point (in meters).")]
	[Min(0.0002f)]
	public float pointerRayEndWidth = 0.0012f;
	[Tooltip("Precision pointer ray color while hovering the scan surface in idle placement mode.")]
	public Color pointerRayIdleColor = new(1f, 1f, 1f, 0.85f);
	[Tooltip("Precision pointer ray color when snapping to Point 0 to close an open spline loop.")]
	public Color pointerRayCloseLoopColor = new(0.00f, 0.72f, 0.58f, 1.00f);
	[Tooltip("Precision pointer ray color when hovering an existing placed point to edit/move.")]
	public Color pointerRayEditHoverColor = new(0.96f, 0.62f, 0.04f, 1.00f);
	[Tooltip("Precision pointer ray color while actively dragging a placed point (Trigger + Undo held).")]
	public Color pointerRayActiveDragColor = new(0.22f, 0.74f, 0.97f, 1.00f);
	[Tooltip("Precision pointer ray color when hovering a Stage 2 tooth axis handle.")]
	public Color pointerRayAxisHoverColor = new(0.22f, 0.74f, 0.97f, 0.95f);
	[Tooltip("Precision pointer ray color while actively dragging a Stage 2 tooth axis handle.")]
	public Color pointerRayAxisDragColor = new(0.00f, 0.72f, 0.58f, 1.00f);
	[Tooltip("Precision pointer ray color when hovering an invalid jaw or wrong segmented tooth collider during Analysis landmark placement.")]
	public Color pointerRayInvalidColor = new(0.92f, 0.25f, 0.25f, 0.95f);

	[Tooltip("Color of the 3D halo torus shown around Point 0 when snapping to close an open spline loop.")]
	public Color closeLoopHaloColor = new(0.00f, 0.72f, 0.58f, 1.00f);
	[Tooltip("Overall scale multiplier of the close-loop halo torus relative to the start mark's world diameter.")]
	[Min(0.1f)]
	public float closeLoopHaloScaleMult = 1.00f;
	[Tooltip("Tube thickness multiplier of the close-loop halo torus (1.0 = default thickness; changes ring thickness independently of overall scale).")]
	[Range(0.15f, 3.0f)]
	public float closeLoopHaloThicknessMult = 1.35f;
	[Tooltip("Surface normal lift of the close-loop halo torus (multiplier of the start mark's world diameter).")]
	[Min(0f)]
	public float closeLoopHaloSurfaceOffsetMult = 0.12f;
	[Tooltip("Ping-pong breathing speed (cycles/half-wave rate) when snapping to close an open spline loop.")]
	[Min(0f)]
	public float closeLoopPulseSpeed = 1.75f;
	[Tooltip("Minimum radial scale multiplier of the open spline tube during close-loop ping-pong pulse.")]
	[Min(0.1f)]
	public float closeLoopSplinePulseMinMult = 1.00f;
	[Tooltip("Maximum radial scale multiplier of the open spline tube during close-loop ping-pong pulse.")]
	[Min(0.1f)]
	public float closeLoopSplinePulseMaxMult = 1.75f;
	[Tooltip("Minimum scale multiplier of the close-loop halo torus during ping-pong pulse.")]
	[Min(0.1f)]
	public float closeLoopHaloPulseMinMult = 0.9f;
	[Tooltip("Maximum scale multiplier of the close-loop halo torus during ping-pong pulse.")]
	[Min(0.1f)]
	public float closeLoopHaloPulseMaxMult = 1.5f;

	[Tooltip("Color of the CAD diamond + crosshair reticle when hovering a placed point to edit/move.")]
	public Color editReticleHoverColor = new(0.8862745f, 0.49803922f, 0.09803922f, 1.00f);
    [Tooltip("Color of the CAD diamond + crosshair reticle while actively dragging a placed point.")]
	public Color editReticleDragColor = new (0.8901961f, 0.22352941f, 0.62352943f, 1.00f);
	[Tooltip("Overall scale multiplier of the edit/drag diamond + crosshair reticle relative to the mark's base world diameter.")]
	[Min(0.1f)]
	public float editReticleScaleMult = 1.00f;
	[Tooltip("Stroke thickness multiplier of the edit/drag diamond frame and crosshair prongs (1.0 = default thickness; changes stroke width & depth independently of overall scale).")]
	[Range(0.15f, 5.0f)]
	public float editReticleThicknessMult = 2.5f;
	[Tooltip("Surface normal lift of the edit/drag crosshair reticle (multiplier of the mark's base world diameter).")]
	[Min(0f)]
	public float editReticleSurfaceOffsetMult = 0.12f;
	[Tooltip("Subtle scale multiplier applied to a placed point itself while hovered or dragged (1.0 = no growth).")]
	[Min(0.5f)]
	public float hoveredPointScaleMult = 1.12f;

	[Header("Orthodontic Analysis: Units & Calibration")]
	[Tooltip("True = Metric (mm), False = Imperial (in).")]
	public bool isMetric = true;
	[Tooltip("Scale ratio between raw scan-local coordinates and real clinical units (default 1:1).")]
	public MeasurementScaleRatio measurementScaleRatio = MeasurementScaleRatio.Ratio1To1;
	[Tooltip("Inverts the scale ratio (e.g., 1:10x becomes 10x:1, dividing raw scan units by 10 when scans are 10x larger than real mm).")]
	public bool isInverseScaleRatio = true;
	[Tooltip("True = Degrees (deg), False = Radians (rad).")]
	public bool useDegrees = true;

	[Header("Orthodontic Analysis: Clinical Norms & Constants")]
	[Tooltip("Overall 12-tooth Bolton normal mean percentage (standard = 91.3%).")]
	public float boltonOverallMeanPercent = 91.3f;
	[Tooltip("Overall 12-tooth Bolton standard deviation percentage (standard = 1.91%).")]
	public float boltonOverallStdDevPercent = 1.91f;
	[Tooltip("Anterior 6-tooth Bolton normal mean percentage (standard = 77.2%).")]
	public float boltonAnteriorMeanPercent = 77.2f;
	[Tooltip("Anterior 6-tooth Bolton standard deviation percentage (standard = 1.65%).")]
	public float boltonAnteriorStdDevPercent = 1.65f;

	[Tooltip("WALA Option B (Andrews Element III): mandibular FA-to-WALA offset subtracted from W_WALA (standard = 4.0 mm).")]
	public float walaOptionBManOffsetMm = 4.0f;
	[Tooltip("WALA Option B (Andrews Element III): maxillary-to-mandibular FA expansion offset added (standard = 5.0 mm; net ideal W_max_FA = W_WALA - 4 + 5).")]
	public float walaOptionBMaxOffsetMm = 5.0f;
	[Tooltip("WALA Option C (Hybrid): normalization constant subtracted from W_WALA to approximate lower central fossae (standard = 13.0 mm).")]
	public float walaOptionCNormalizationOffsetMm = 13.0f;
	[Tooltip("Project WALA upper/lower width pairs onto the Occlusal plane so accidental vertical height differences do not skew transversal widths.")]
	public bool walaProjectOntoOcclusalPlane = true;
	[Tooltip("Guide and restrict WALA / analysis landmark placement to the anatomically valid jaw (Upper vs Lower) before clicking.")]
	public bool analysisRestrictToValidJaw = true;
	[Tooltip("When teeth are segmented (Stage 4), restrict tooth-specific landmarks (e.g., 16/26/46/36) strictly to the target tooth collider.")]
	public bool analysisRestrictToSegmentedToothColliders = false;

	[Tooltip("Show the smaller diagonal hypotenuse alongside the horizontal (overjet) and vertical (overbite) right-triangle legs.")]
	public bool showOverjetOverbiteHypotenuse = true;
	[Tooltip("Automatically snap paired casts to Occluded pose for Overjet/Overbite and Book-Open Face-Up pose for WALA Ridge.")]
	public bool autoSnapPoseForAnalysisTools = true;

	[Header("Orthodontic Analysis: Visibility & Visuals")]
	[Tooltip("Analysis visual overlays displayed while Orthodontic Analysis mode is active.")]
	public AnalysisVisualComponents analysisVisuals =
		AnalysisVisualComponents.DistanceAnnotations |
		AnalysisVisualComponents.AngleAnnotations |
		AnalysisVisualComponents.CrossSectionSlicePlane |
		AnalysisVisualComponents.OverjetOverbiteVisuals |
		AnalysisVisualComponents.WalaRidgeVisuals |
		AnalysisVisualComponents.MeasurementLabels3D;
	[Tooltip("Segmentation overlays kept visible while Orthodontic Analysis mode is active (default: FDI numbers only).")]
	public SegmentationVisualComponents analysisSegmentationOverlayVisuals = SegmentationVisualComponents.FdiNumbers;

	[Tooltip("Translucent color for the Occlusal reference plane in Analysis mode.")]
	public Color analysisOcclusalPlaneColor = new(0.10f, 0.45f, 0.91f, 0.16f);
	[Tooltip("Translucent color for the Sagittal reference plane in Analysis mode.")]
	public Color analysisSagittalPlaneColor = new(0.90f, 0.54f, 0.00f, 0.16f);
	[Tooltip("Translucent color for the Frontal (ABO back-wall) reference plane in Analysis mode.")]
	public Color analysisFrontalPlaneColor  = new(0.00f, 0.62f, 0.45f, 0.16f);

	[Header("Orthodontic Analysis: 3D Annotation Visuals")]
	[Tooltip("Scale multiplier for 3D analysis measurement points relative to markPrefab.")]
	[Min(0.05f)]
	public float analysisPointScaleMult = 0.50f;
	[Tooltip("Thickness multiplier for primary measurement rods relative to splineRadius.")]
	[Min(0.02f)]
	public float analysisLineThicknessMult = 0.22f;
	[Tooltip("Thickness multiplier for projection/drop helper rods relative to splineRadius.")]
	[Min(0.02f)]
	public float analysisHelperLineThicknessMult = 0.10f;
	[Tooltip("Base font size for 3D floating measurement labels (in clinical mm scale).")]
	[Min(2.0f)]
	public float analysisLabelFontSizeMult = 14.0f;
	[Tooltip("Render 3D analysis measurement labels on top of teeth & bases (TMP Overlay / ZTest Always) so values stay readable in Book-Open, Occluded, or manually rotated views.")]
	public bool analysisLabelsAlwaysOnTop = true;
	[Tooltip("Screen-space upward offset (in clinical mm) so floating labels sit cleanly above measurement rods rather than overlapping them.")]
	[Min(0f)]
	public float analysisLabelScreenUpOffsetMm = 2.0f;
	[Tooltip("Camera-facing pull distance (in clinical mm) so floating labels hover in front of the cast surface for comfortable VR stereo viewing.")]
	[Min(0f)]
	public float analysisLabelCameraPullMm = 3.5f;
	[Tooltip("Radius of 3D angle arc sector fans (in clinical mm; clamped automatically to shorter arm).")]
	[Min(0.5f)]
	public float analysisAngleArcRadiusMm = 3.5f;
	[Tooltip("Show the supplementary angle in parentheses alongside the active angle for Quad-Segment measurements.")]
	public bool analysisShowDualAngleSupplement = true;

	[Tooltip("Primary color for 3D Distance annotations (Cobalt Blue).")]
	public Color analysisDistanceColor = new(0.10f, 0.45f, 0.91f, 1.00f);
	[Tooltip("Highlight color for the currently selected 3D Distance annotation (Sky-Cyan).")]
	public Color analysisDistanceSelectedColor = new(0.22f, 0.74f, 0.97f, 1.00f);
	[Tooltip("Accent color for the active Polyline's last placed point (snap-to-finish target, Teal-Green).")]
	public Color analysisPolylineTerminalColor = new(0.00f, 0.72f, 0.58f, 1.00f);
	[Tooltip("Primary color for 3D Angle annotations (Warm Amber).")]
	public Color analysisAngleColor = new(0.90f, 0.54f, 0.00f, 1.00f);
	[Tooltip("Highlight color for the currently selected 3D Angle annotation (Sky-Cyan).")]
	public Color analysisAngleSelectedColor = new(0.22f, 0.74f, 0.97f, 1.00f);
	[Tooltip("Translucent fill color for 3D angle sector arc fans.")]
	public Color analysisAngleArcFillColor = new(0.90f, 0.54f, 0.00f, 0.28f);
	[Tooltip("Subtle color for flattened projection drop lines and quad-angle extension guides.")]
	public Color analysisHelperLineColor = new(0.39f, 0.45f, 0.55f, 0.75f);

	[Header("Orthodontic Analysis: 2D Cross-Section & Overjet/Overbite")]
	[Tooltip("Normal clinical Overjet minimum (mm, standard = 1.0 mm).")]
	public float overjetNormalMinMm = 1.0f;
	[Tooltip("Normal clinical Overjet maximum (mm, standard = 4.0 mm).")]
	public float overjetNormalMaxMm = 4.0f;
	[Tooltip("Normal clinical Overbite minimum (mm, standard = 1.0 mm).")]
	public float overbiteNormalMinMm = 1.0f;
	[Tooltip("Normal clinical Overbite maximum (mm, standard = 4.0 mm).")]
	public float overbiteNormalMaxMm = 4.0f;
	[Tooltip("Default half-span of the 2D cross-section viewport in clinical mm (zoom = 1x).")]
	[Min(5f)]
	public float crossSectionViewHalfSpanMm = 18.0f;
	[Tooltip("Maximum manual Mesial-Distal slide offset allowed for the cross-section plane (mm).")]
	[Min(2f)]
	public float crossSectionMaxSlideOffsetMm = 12.0f;
	[Tooltip("Maximum manual yaw rotation around the Occlusal vertical axis (degrees).")]
	[Range(5f, 89f)]
	public float crossSectionMaxYawDegrees = 75.0f;
	[Tooltip("Translucent color for the 3D incisor slicing plane on the casts.")]
	public Color crossSectionSlicePlaneColor = new(0.10f, 0.45f, 0.91f, 0.18f);
	[Tooltip("Background color of the 2D Cross-Section vector viewport.")]
	public Color crossSection2DBackgroundColor = new(0.97f, 0.98f, 0.99f, 0.96f);
	[Tooltip("Outline color for the sliced Upper cast contour in the 2D viewport.")]
	public Color crossSection2DUpperContourColor = new(0.12f, 0.16f, 0.24f, 1.00f);
	[Tooltip("Outline color for the sliced Lower cast contour in the 2D viewport.")]
	public Color crossSection2DLowerContourColor = new(0.32f, 0.39f, 0.50f, 1.00f);
	[Tooltip("Marker color for the Upper incisor point (3D & 2D).")]
	public Color crossSectionUpperPointColor = new(0.10f, 0.45f, 0.91f, 1.00f);
	[Tooltip("Marker color for the Lower incisor point (3D & 2D).")]
	public Color crossSectionLowerPointColor = new(0.90f, 0.54f, 0.00f, 1.00f);
	[Tooltip("Primary bold color for the active critical leg (Horizontal for Overjet, Vertical for Overbite).")]
	public Color crossSectionCriticalLegColor = new(0.00f, 0.72f, 0.58f, 1.00f);
	[Tooltip("Muted color for the non-critical right-triangle leg.")]
	public Color crossSectionSecondaryLegColor = new(0.39f, 0.45f, 0.55f, 1.00f);
	[Tooltip("Subtle color for the optional smaller diagonal hypotenuse.")]
	public Color crossSectionHypotenuseColor = new(0.58f, 0.64f, 0.72f, 0.70f);

	[Header("Orthodontic Analysis: WALA Ridge Visuals & Norms")]
	[Tooltip("Half-band around 0 mm considered an ideal transversal WALA delta (mm, default = 0.5 mm).")]
	[Min(0.05f)]
	public float walaIdealToleranceMm = 0.5f;
	[Tooltip("Marker & width-bar color for Upper WALA landmarks (16 / 26).")]
	public Color walaUpperColor = new(0.10f, 0.45f, 0.91f, 1.00f);
	[Tooltip("Marker & width-bar color for Lower WALA landmarks (46 / 36 or mucogingival WALA ridge).")]
	public Color walaLowerColor = new(0.00f, 0.72f, 0.58f, 1.00f);
	[Tooltip("Text color for negative WALA delta (narrow upper jaw requiring expansion).")]
	public Color walaDeltaDeficitColor = new(0.92f, 0.28f, 0.25f, 1.00f);
	[Tooltip("Text color for balanced/ideal WALA delta within tolerance.")]
	public Color walaDeltaIdealColor = new(0.00f, 0.72f, 0.58f, 1.00f);
	[Tooltip("Text color for positive WALA delta (upper wider than mandible / scissor-bite tendency).")]
	public Color walaDeltaExcessColor = new(0.95f, 0.62f, 0.08f, 1.00f);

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
