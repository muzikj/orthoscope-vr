using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

public class AnnotationXRMarker : MonoBehaviour
{
	[Tooltip("Transform for correct XR pointing when using physical controllers.")]
	public Transform controllerPointerOrigin;
	[Tooltip("Transform for correct XR pointing when using hand controllers.")]
	public Transform handPointerOrigin;
	[Tooltip("InputAction for triggering marker placement.")]
	public InputActionReference triggerAction;
	[Tooltip("InputAction for undoing the last marker.")]
	public InputActionReference undoAction;
	[Tooltip("Use the precision laser when pointing at the editable scan in Stages 1-3 or hovering/moving points, automatically hiding the default XR ray so only one ray is ever visible.")]
	public bool showPrecisionSegmentationRay = true;
	[Tooltip("Optional override: assign the default XR ray LineRenderer(s) to hide while our precision laser is active. Leave empty to auto-detect from the active pointer hierarchy.")]
	public LineRenderer[] defaultPointerRaysOverride;
	[Tooltip("Grace window (seconds) to press both Trigger + Undo while hovering a point before a single-button press executes.")]
	[Range(0.05f, 0.5f)]
	public float dualButtonChordWindow = 0.22f;

	private enum EditablePointKind
	{
		None,
		BasePlanar,     // BaseBuilder Occlusal (3) & Sagittal (2) points
		BaseGumSpline,  // BaseBuilder GumSkirt outline spline points
		SegPairPoint,   // Tooth Segmentation Stage 1 Mesial/Distal disk pair points
		SegToothMargin,       // Tooth Segmentation Stage 3 circling tooth spline points
		AnalysisPoint,        // Orthodontic Analysis Distance & Angle measurement points
		AnalysisOverjetPoint, // Orthodontic Analysis Overjet & Overbite synced 3D/2D points
		AnalysisWalaPoint     // Orthodontic Analysis WALA Ridge transversal landmarks
	}

	private struct EditablePointTarget
	{
		public EditablePointKind kind;
		public ScanController scan;
		public AnnotationManager spline;
		public string analysisAnnotationId;
		public int fdiNumber;
		public int pointIndex;
		public bool flag; // isSagittal (BasePlanar) or isDistal (SegPairPoint)
		public GameObject markObj;

		public bool IsValid => kind != EditablePointKind.None && markObj != null;

		public bool Matches(EditablePointTarget other) =>
			kind == other.kind &&
			scan == other.scan &&
			spline == other.spline &&
			analysisAnnotationId == other.analysisAnnotationId &&
			fdiNumber == other.fdiNumber &&
			pointIndex == other.pointIndex &&
			flag == other.flag;
	}

	private enum PendingHoverAction
	{
		None,
		Trigger,
		Undo
	}

	private GameObject _ghostMark;
	private AnnotationManager _currentSpline;
	private ScanController _hoveredScan;

	// Procedural VR CAD gizmos (zero prefabs required, cleanly destroyed in OnDestroy)
	private GameObject _closeHaloObj;
	private Mesh _closeHaloMesh;
	private Material _closeHaloMat;
	private float _builtCloseHaloThicknessMult = -1f;
	private AnnotationManager _pulsingSpline;

	private GameObject _editReticleObj;
	private Mesh _editReticleMesh;
	private Material _editReticleMat;
	private float _builtEditReticleThicknessMult = -1f;
	private bool _editReticleUsesDragColor;

	// Current surface raycast state (kept even when _ghostMark is hidden while hovering a point)
	private bool _hasSurfaceHit;
	private Vector3 _surfacePos;
	private Vector3 _surfaceNormal;
	private bool _surfaceIsClosingSnap;
	private Collider _surfaceCollider;
	private bool _surfacePlacementValid = true;

	// Stage 2 axis handle hover/drag
	private ToothAxisHandle _hoveredAxisHandle;
	private ToothAxisHandle _draggedAxisHandle;
	private float _axisDragDistance;

	// Analysis Cross-Section 3D slice plane handle hover/drag
	private bool _hoveredCrossSectionHandle;
	private bool _draggingCrossSectionHandle;
	private float _crossSectionDragDistance;

	// Unified point hover & dual-button (Trigger + Undo) drag
	private EditablePointTarget _hoveredPoint;
	private Vector3 _hoveredPointOriginalScale;
	private float _hoveredPointAppliedScaleMult = 1f;
	private bool _hasSavedHoverScale;

	// Prevents a freshly placed point from immediately snapping into hover/enlarge until the ray leaves it
	private GameObject _ignoredUntilLeftMarkObj;

	private EditablePointTarget _draggedPoint;
	private bool _isDraggingPoint;
	private bool _suppressInputsUntilBothReleased;

	// Deferred single-button action while hovering a movable point so dual-button presses never misfire
	private PendingHoverAction _pendingHoverAction = PendingHoverAction.None;
	private float _pendingHoverTimer;
	private EditablePointTarget _pendingPointTarget;
	private bool _pendingHasSurfaceHit;
	private Vector3 _pendingSurfacePos;
	private Vector3 _pendingSurfaceNormal;
	private bool _pendingIsClosingSnap;
	private ScanController _pendingScan;
	private Collider _pendingCollider;
	private AnnotationManager _pendingSpline;
	private bool _pendingSegActive;
	private bool _pendingAnalysisActive;
	private bool _isPulsingAnalysisPolyline;

	private LineRenderer _pointerRay;
	private Material _pointerRayMat;

	// Default XR ray suppression cache (ensures strictly 1 visible ray at all times)
	private Transform _cachedRayOrigin;
	private readonly List<LineRenderer> _suppressedDefaultRays = new();
	private bool _defaultRaysHidden = false;

	private static Color RayIdleColor => Config.Instance != null ? Config.Instance.pointerRayIdleColor : new Color(1f, 1f, 1f, 0.85f);
	private static Color RayCloseLoopColor => Config.Instance != null ? Config.Instance.pointerRayCloseLoopColor : new Color(0.00f, 0.72f, 0.58f, 1.00f);
	private static Color RayEditHoverColor => Config.Instance != null ? Config.Instance.pointerRayEditHoverColor : new Color(0.96f, 0.62f, 0.04f, 1.00f);
	private static Color RayActiveDragColor => Config.Instance != null ? Config.Instance.pointerRayActiveDragColor : new Color(0.22f, 0.74f, 0.97f, 1.00f);
	private static Color RayAxisHoverColor => Config.Instance != null ? Config.Instance.pointerRayAxisHoverColor : new Color(0.22f, 0.74f, 0.97f, 0.95f);
	private static Color RayAxisDragColor => Config.Instance != null ? Config.Instance.pointerRayAxisDragColor : new Color(0.00f, 0.72f, 0.58f, 1.00f);
	private static Color RayInvalidColor => Config.Instance != null ? Config.Instance.pointerRayInvalidColor : new Color(0.92f, 0.25f, 0.25f, 0.95f);

	private static Color CloseHaloColor => Config.Instance != null ? Config.Instance.closeLoopHaloColor : new Color(0.00f, 0.72f, 0.58f, 1.00f);
	private static float CloseHaloScaleMult => Config.Instance != null ? Config.Instance.closeLoopHaloScaleMult : 1.00f;
	private static float CloseHaloThicknessMult => Config.Instance != null ? Config.Instance.closeLoopHaloThicknessMult : 1.00f;
	private static float CloseHaloSurfaceOffsetMult => Config.Instance != null ? Config.Instance.closeLoopHaloSurfaceOffsetMult : 0.12f;
	private static float ClosePulseSpeed => Config.Instance != null ? Config.Instance.closeLoopPulseSpeed : 2.4f;
	private static float CloseSplineMinPulseMult => Config.Instance != null ? Config.Instance.closeLoopSplinePulseMinMult : 1.00f;
	private static float CloseSplineMaxPulseMult => Config.Instance != null ? Config.Instance.closeLoopSplinePulseMaxMult : 1.65f;
	private static float CloseHaloMinPulseMult => Config.Instance != null ? Config.Instance.closeLoopHaloPulseMinMult : 0.95f;
	private static float CloseHaloMaxPulseMult => Config.Instance != null ? Config.Instance.closeLoopHaloPulseMaxMult : 1.14f;

	private static Color EditReticleHoverColor => Config.Instance != null ? Config.Instance.editReticleHoverColor : new Color(0.96f, 0.62f, 0.04f, 1.00f);
	private static Color EditReticleDragColor => Config.Instance != null ? Config.Instance.editReticleDragColor : new Color(0.22f, 0.74f, 0.97f, 1.00f);
	private static float EditReticleScaleMult => Config.Instance != null ? Config.Instance.editReticleScaleMult : 1.00f;
	private static float EditReticleThicknessMult => Config.Instance != null ? Config.Instance.editReticleThicknessMult : 1.00f;
	private static float EditReticleSurfaceOffsetMult => Config.Instance != null ? Config.Instance.editReticleSurfaceOffsetMult : 0.12f;
	private static float HoveredPointScaleMult => Config.Instance != null ? Config.Instance.hoveredPointScaleMult : 1.12f;

	private bool IsTriggerHeld => triggerAction != null && triggerAction.action.IsPressed();
	private bool IsUndoHeld => undoAction != null && undoAction.action.IsPressed();

	private bool IsMarkingPlanes => BaseBuilder.Instance != null &&
		(BaseBuilder.Instance.currentState == BaseBuilder.BuilderState.MarkOcclusal ||
		 BaseBuilder.Instance.currentState == BaseBuilder.BuilderState.MarkSagittal);

	private bool IsSegmentingTeeth => ToothSegmentationManager.Instance != null &&
		ToothSegmentationManager.Instance.IsActive;

	private bool IsAnalyzing => OrthodonticAnalysisManager.Instance != null &&
		OrthodonticAnalysisManager.Instance.IsActive;

	private Transform ActivePointerOrigin
	{
		get
		{
			if (controllerPointerOrigin != null && controllerPointerOrigin.gameObject.activeInHierarchy)
				return controllerPointerOrigin;
			if (handPointerOrigin != null && handPointerOrigin.gameObject.activeInHierarchy)
				return handPointerOrigin;
			return null;
		}
	}

	private void Awake()
	{
		if (Config.Instance.ghostMarkPrefab != null)
		{
			_ghostMark = Instantiate(Config.Instance.ghostMarkPrefab);
			_ghostMark.transform.localScale = Config.Instance.ghostMarkPrefab.transform.localScale * Config.Instance.scanScale;
			_ghostMark.SetActive(false);
		}

		CreatePersistentPointerRay();
		CreatePersistentGizmos();
	}

	private void CreatePersistentGizmos()
	{
		Shader gizmoShader = Shader.Find("Universal Render Pipeline/Unlit")
			?? Shader.Find("Sprites/Default")
			?? Shader.Find("Unlit/Color");

		// 1. Halo Torus for Snap-to-Close Loop
		_closeHaloMesh = new Mesh { name = "SegGizmo_CloseHaloTorus" };
		RebuildCloseHaloMeshIfNeeded(force: true);
		_closeHaloMat = CreateUnlitGizmoMaterial(gizmoShader, "SegGizmo_CloseHaloMat", CloseHaloColor);

		_closeHaloObj = new GameObject("CloseLoopHaloGizmo");
		_closeHaloObj.transform.SetParent(transform, false);
		MeshFilter haloMf = _closeHaloObj.AddComponent<MeshFilter>();
		haloMf.sharedMesh = _closeHaloMesh;
		MeshRenderer haloMr = _closeHaloObj.AddComponent<MeshRenderer>();
		haloMr.sharedMaterial = _closeHaloMat;
		haloMr.shadowCastingMode = ShadowCastingMode.Off;
		haloMr.receiveShadows = false;
		_closeHaloObj.SetActive(false);

		// 2. CAD Diamond + 4-Prong Crosshair Reticle for Edit Hover & Active Drag
		_editReticleMesh = new Mesh { name = "SegGizmo_EditDiamondCrosshair" };
		RebuildEditReticleMeshIfNeeded(force: true);
		_editReticleMat = CreateUnlitGizmoMaterial(gizmoShader, "SegGizmo_EditReticleMat", EditReticleHoverColor);
		_editReticleUsesDragColor = false;

		_editReticleObj = new GameObject("EditPointReticleGizmo");
		_editReticleObj.transform.SetParent(transform, false);
		MeshFilter retMf = _editReticleObj.AddComponent<MeshFilter>();
		retMf.sharedMesh = _editReticleMesh;
		MeshRenderer retMr = _editReticleObj.AddComponent<MeshRenderer>();
		retMr.sharedMaterial = _editReticleMat;
		retMr.shadowCastingMode = ShadowCastingMode.Off;
		retMr.receiveShadows = false;
		_editReticleObj.SetActive(false);
	}

	private static Material CreateUnlitGizmoMaterial(Shader shader, string matName, Color color)
	{
		Material mat = new(shader) { name = matName };
		ApplyGizmoColor(mat, color);
		if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", (float)CullMode.Off);
		if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 0f);
		return mat;
	}

	private static void ApplyGizmoColor(Material mat, Color color)
	{
		if (mat == null) return;
		mat.color = color;
		if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
		if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
	}

	private void RebuildCloseHaloMeshIfNeeded(bool force = false)
	{
		if (_closeHaloMesh == null) return;
		float thicknessMult = Mathf.Clamp(CloseHaloThicknessMult, 0.15f, 3.0f);
		if (!force && Mathf.Approximately(thicknessMult, _builtCloseHaloThicknessMult))
			return;

		_builtCloseHaloThicknessMult = thicknessMult;
		const float majorRadius = 0.92f;
		float minorRadius = Mathf.Clamp(0.13f * thicknessMult, 0.015f, majorRadius * 0.85f);
		PopulateTorusMesh(_closeHaloMesh, majorRadius, minorRadius, majorSegs: 28, minorSegs: 12);
	}

	private void RebuildEditReticleMeshIfNeeded(bool force = false)
	{
		if (_editReticleMesh == null) return;
		float thicknessMult = Mathf.Clamp(EditReticleThicknessMult, 0.15f, 5.0f);
		if (!force && Mathf.Approximately(thicknessMult, _builtEditReticleThicknessMult))
			return;

		_builtEditReticleThicknessMult = thicknessMult;
		PopulateDiamondCrosshairReticleMesh(_editReticleMesh, thicknessMult);
	}

	private static void PopulateTorusMesh(Mesh targetMesh, float majorRadius, float minorRadius, int majorSegs, int minorSegs)
	{
		int vertCount = majorSegs * minorSegs;
		Vector3[] verts = new Vector3[vertCount];
		Vector3[] norms = new Vector3[vertCount];
		int[] tris = new int[majorSegs * minorSegs * 6];

		// Torus lies in the XY plane so Quaternion.LookRotation(surfaceNormal) aligns it tangent to the tooth surface
		for (int i = 0; i < majorSegs; i++)
		{
			float u = (i / (float)majorSegs) * Mathf.PI * 2f;
			float cosU = Mathf.Cos(u);
			float sinU = Mathf.Sin(u);
			Vector3 radialDir = new(cosU, sinU, 0f);
			Vector3 ringCenter = radialDir * majorRadius;

			for (int j = 0; j < minorSegs; j++)
			{
				float v = (j / (float)minorSegs) * Mathf.PI * 2f;
				Vector3 tubeNorm = (radialDir * Mathf.Cos(v)) + (Vector3.forward * Mathf.Sin(v));
				int idx = i * minorSegs + j;
				verts[idx] = ringCenter + (tubeNorm * minorRadius);
				norms[idx] = tubeNorm.normalized;
			}
		}

		int t = 0;
		for (int i = 0; i < majorSegs; i++)
		{
			int iNext = (i + 1) % majorSegs;
			for (int j = 0; j < minorSegs; j++)
			{
				int jNext = (j + 1) % minorSegs;
				int a = i * minorSegs + j;
				int b = iNext * minorSegs + j;
				int c = iNext * minorSegs + jNext;
				int d = i * minorSegs + jNext;

				tris[t++] = a; tris[t++] = b; tris[t++] = c;
				tris[t++] = a; tris[t++] = c; tris[t++] = d;
			}
		}

		targetMesh.Clear();
		targetMesh.SetVertices(verts);
		targetMesh.SetNormals(norms);
		targetMesh.SetTriangles(tris, 0);
		targetMesh.RecalculateBounds();
	}

	private static void PopulateDiamondCrosshairReticleMesh(Mesh targetMesh, float thicknessMult)
	{
		// Solid 3D extruded hollow diamond + 4 cardinal crosshair prongs in the XY plane.
		// Keeps the diamond centerline fixed at midR so thicknessMult adjusts stroke width & depth without changing overall size.
		List<Vector3> verts = new(256);
		List<int> tris = new(512);

		const float midR = 1.11f;
		float halfBandR = Mathf.Min(0.09f * thicknessMult, 0.36f);
		float innerR = midR - halfBandR;
		float outerR = midR + halfBandR;

		float halfZ = 0.045f * thicknessMult;
		float prongHalfW = 0.065f * thicknessMult;
		float overlap = Mathf.Min(halfBandR * 0.65f, prongHalfW + 0.02f);
		float prongStart = Mathf.Max(innerR + (halfBandR * 0.25f), outerR - overlap);
		float prongEnd = Mathf.Max(1.68f, outerR + 0.30f);

		Vector2[] outerCorners =
		{
			new(0f, outerR),
			new(outerR, 0f),
			new(0f, -outerR),
			new(-outerR, 0f)
		};
		Vector2[] innerCorners =
		{
			new(0f, innerR),
			new(innerR, 0f),
			new(0f, -innerR),
			new(-innerR, 0f)
		};

		// 4 extruded trapezoid segments forming the hollow diamond frame
		for (int i = 0; i < 4; i++)
		{
			int next = (i + 1) % 4;
			AddExtrudedQuad2D(verts, tris, innerCorners[i], outerCorners[i], outerCorners[next], innerCorners[next], halfZ);
		}

		// 4 cardinal crosshair prongs extending outward from the diamond tips (+Y, +X, -Y, -X)
		AddExtrudedQuad2D(verts, tris,
			new Vector2(-prongHalfW, prongStart), new Vector2(-prongHalfW, prongEnd),
			new Vector2(prongHalfW, prongEnd), new Vector2(prongHalfW, prongStart), halfZ);
		AddExtrudedQuad2D(verts, tris,
			new Vector2(prongStart, prongHalfW), new Vector2(prongEnd, prongHalfW),
			new Vector2(prongEnd, -prongHalfW), new Vector2(prongStart, -prongHalfW), halfZ);
		AddExtrudedQuad2D(verts, tris,
			new Vector2(prongHalfW, -prongStart), new Vector2(prongHalfW, -prongEnd),
			new Vector2(-prongHalfW, -prongEnd), new Vector2(-prongHalfW, -prongStart), halfZ);
		AddExtrudedQuad2D(verts, tris,
			new Vector2(-prongStart, -prongHalfW), new Vector2(-prongEnd, -prongHalfW),
			new Vector2(-prongEnd, prongHalfW), new Vector2(-prongStart, prongHalfW), halfZ);

		targetMesh.Clear();
		targetMesh.SetVertices(verts);
		targetMesh.SetTriangles(tris, 0);
		targetMesh.RecalculateNormals();
		targetMesh.RecalculateBounds();
	}

	private static void AddExtrudedQuad2D(List<Vector3> verts, List<int> tris, Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float halfZ)
	{
		int b = verts.Count;
		// Front face (+Z)
		verts.Add(new Vector3(p0.x, p0.y, halfZ));
		verts.Add(new Vector3(p1.x, p1.y, halfZ));
		verts.Add(new Vector3(p2.x, p2.y, halfZ));
		verts.Add(new Vector3(p3.x, p3.y, halfZ));
		// Back face (-Z)
		verts.Add(new Vector3(p0.x, p0.y, -halfZ));
		verts.Add(new Vector3(p1.x, p1.y, -halfZ));
		verts.Add(new Vector3(p2.x, p2.y, -halfZ));
		verts.Add(new Vector3(p3.x, p3.y, -halfZ));

		// Front & back faces
		tris.Add(b + 0); tris.Add(b + 1); tris.Add(b + 2);
		tris.Add(b + 0); tris.Add(b + 2); tris.Add(b + 3);
		tris.Add(b + 4); tris.Add(b + 6); tris.Add(b + 5);
		tris.Add(b + 4); tris.Add(b + 7); tris.Add(b + 6);

		// 4 side walls
		for (int e = 0; e < 4; e++)
		{
			int eNext = (e + 1) % 4;
			int f0 = b + e;
			int f1 = b + eNext;
			int k0 = b + 4 + e;
			int k1 = b + 4 + eNext;
			tris.Add(f0); tris.Add(k0); tris.Add(k1);
			tris.Add(f0); tris.Add(k1); tris.Add(f1);
		}
	}

	private void HandleVisualConfigChanged()
	{
		if (_pointerRay != null && Config.Instance != null)
		{
			_pointerRay.startWidth = Config.Instance.pointerRayStartWidth;
			_pointerRay.endWidth = Config.Instance.pointerRayEndWidth;
		}
		ApplyGizmoColor(_closeHaloMat, CloseHaloColor);
		ApplyGizmoColor(_editReticleMat, _editReticleUsesDragColor ? EditReticleDragColor : EditReticleHoverColor);
		RebuildCloseHaloMeshIfNeeded();
		RebuildEditReticleMeshIfNeeded();
	}

	private void ShowCloseLoopVisual(AnnotationManager spline, Vector3 worldPos, Vector3 worldNormal, float markWorldDiameter, bool pulseAnalysisPolyline = false)
	{
		HideEditReticleVisual();

		float speed = ClosePulseSpeed;
		float breath = speed > 1e-4f
			? Mathf.SmoothStep(0f, 1f, Mathf.PingPong(Time.time * speed, 1f))
			: 0f;

		if (_pulsingSpline != null && _pulsingSpline != spline)
		{
			_pulsingSpline.SetClosePreviewPulse(1f);
		}
		_pulsingSpline = spline;
		if (_pulsingSpline != null)
		{
			_pulsingSpline.SetClosePreviewPulse(Mathf.Lerp(CloseSplineMinPulseMult, CloseSplineMaxPulseMult, breath));
		}

		if (pulseAnalysisPolyline)
		{
			_isPulsingAnalysisPolyline = true;
			OrthodonticAnalysisManager.Instance?.SetActivePolylineClosePulse(Mathf.Lerp(CloseSplineMinPulseMult, CloseSplineMaxPulseMult, breath));
		}
		else if (_isPulsingAnalysisPolyline)
		{
			_isPulsingAnalysisPolyline = false;
			OrthodonticAnalysisManager.Instance?.SetActivePolylineClosePulse(1f);
		}

		if (_closeHaloObj != null)
		{
			Vector3 safeNormal = worldNormal.sqrMagnitude > 1e-6f ? worldNormal.normalized : Vector3.up;
			float haloPulse = Mathf.Lerp(CloseHaloMinPulseMult, CloseHaloMaxPulseMult, breath);
			_closeHaloObj.SetActive(true);
			_closeHaloObj.transform.SetPositionAndRotation(
				worldPos + (safeNormal * (markWorldDiameter * CloseHaloSurfaceOffsetMult)),
				Quaternion.LookRotation(safeNormal));
			_closeHaloObj.transform.localScale = Vector3.one * (markWorldDiameter * CloseHaloScaleMult * haloPulse);
		}
	}

	private void HideCloseLoopVisual()
	{
		if (_pulsingSpline != null)
		{
			_pulsingSpline.SetClosePreviewPulse(1f);
			_pulsingSpline = null;
		}
		if (_isPulsingAnalysisPolyline)
		{
			_isPulsingAnalysisPolyline = false;
			OrthodonticAnalysisManager.Instance?.SetActivePolylineClosePulse(1f);
		}
		if (_closeHaloObj != null && _closeHaloObj.activeSelf)
		{
			_closeHaloObj.SetActive(false);
		}
	}

	private void ShowEditReticleVisual(GameObject markObj, bool isDragging)
	{
		HideCloseLoopVisual();
		if (_editReticleObj == null || markObj == null) return;

		if (_editReticleUsesDragColor != isDragging)
		{
			_editReticleUsesDragColor = isDragging;
			ApplyGizmoColor(_editReticleMat, isDragging ? EditReticleDragColor : EditReticleHoverColor);
		}

		float currentWorldSize = markObj.transform.lossyScale.x;
		float divisor = _hasSavedHoverScale ? Mathf.Max(_hoveredPointAppliedScaleMult, 0.01f) : 1f;
		float baseWorldDiameter = currentWorldSize / divisor;
		Vector3 surfaceNormal = markObj.transform.forward;
		if (surfaceNormal.sqrMagnitude < 1e-6f) surfaceNormal = Vector3.up;
		else surfaceNormal.Normalize();

		_editReticleObj.SetActive(true);
		_editReticleObj.transform.SetPositionAndRotation(
			markObj.transform.position + (surfaceNormal * (baseWorldDiameter * EditReticleSurfaceOffsetMult)),
			markObj.transform.rotation);
		_editReticleObj.transform.localScale = Vector3.one * (baseWorldDiameter * EditReticleScaleMult);
	}

	private void HideEditReticleVisual()
	{
		if (_editReticleObj != null && _editReticleObj.activeSelf)
		{
			_editReticleObj.SetActive(false);
		}
	}

	private void CreatePersistentPointerRay()
	{
		GameObject rayObj = new("SegmentationPointerRay");
		rayObj.transform.SetParent(transform, false);

		_pointerRay = rayObj.AddComponent<LineRenderer>();
		_pointerRay.useWorldSpace = true;
		_pointerRay.positionCount = 2;
		_pointerRay.startWidth = Config.Instance != null ? Config.Instance.pointerRayStartWidth : 0.0022f;
		_pointerRay.endWidth = Config.Instance != null ? Config.Instance.pointerRayEndWidth : 0.0012f;
		_pointerRay.shadowCastingMode = ShadowCastingMode.Off;
		_pointerRay.receiveShadows = false;
		_pointerRay.numCapVertices = 4;

		Shader rayShader = Shader.Find("Sprites/Default")
			?? Shader.Find("Universal Render Pipeline/Unlit")
			?? Shader.Find("Unlit/Color");
		_pointerRayMat = new Material(rayShader);
		_pointerRay.sharedMaterial = _pointerRayMat;
		_pointerRay.enabled = false;
	}

	private void RefreshTrackedDefaultRays(Transform activeOrigin)
	{
		if (activeOrigin == _cachedRayOrigin && _suppressedDefaultRays.Count > 0)
			return;

		SetDefaultRaysSuppressed(false);
		_suppressedDefaultRays.Clear();
		_cachedRayOrigin = activeOrigin;

		if (defaultPointerRaysOverride != null && defaultPointerRaysOverride.Length > 0)
		{
			foreach (var lr in defaultPointerRaysOverride)
			{
				if (lr != null && lr != _pointerRay)
					_suppressedDefaultRays.Add(lr);
			}
			return;
		}

		if (activeOrigin == null) return;

		Transform current = activeOrigin;
		for (int depth = 0; depth < 5 && current != null; depth++)
		{
			if (IsRigRootStopNode(current)) break;

			LineRenderer[] found = current.GetComponentsInChildren<LineRenderer>(true);
			int addedCount = 0;
			foreach (var lr in found)
			{
				if (lr == null || lr == _pointerRay) continue;
				if (!_suppressedDefaultRays.Contains(lr))
				{
					_suppressedDefaultRays.Add(lr);
					addedCount++;
				}
			}

			if (addedCount > 0) break;
			current = current.parent;
		}
	}

	private static bool IsRigRootStopNode(Transform t)
	{
		if (t == null) return true;
		string n = t.name;
		if (n.IndexOf("Camera Offset", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
			n.IndexOf("XR Origin", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
			n.IndexOf("OVRCameraRig", System.StringComparison.OrdinalIgnoreCase) >= 0)
		{
			return true;
		}

		Component[] comps = t.GetComponents<Component>();
		foreach (var c in comps)
		{
			if (c == null) continue;
			string typeName = c.GetType().Name;
			if (typeName == "XROrigin" || typeName == "OVRCameraRig")
				return true;
		}

		return false;
	}

	private void SetDefaultRaysSuppressed(bool suppress)
	{
		if (_defaultRaysHidden == suppress) return;
		_defaultRaysHidden = suppress;

		for (int i = _suppressedDefaultRays.Count - 1; i >= 0; i--)
		{
			LineRenderer lr = _suppressedDefaultRays[i];
			if (lr == null)
			{
				_suppressedDefaultRays.RemoveAt(i);
				continue;
			}
			lr.forceRenderingOff = suppress;
		}
	}

	private void UpdatePointerRayVisual(Transform activeOrigin, bool visible, Vector3 start, Vector3 end, Color color)
	{
		bool showCustom = showPrecisionSegmentationRay && visible && _pointerRay != null;

		if (showCustom)
		{
			RefreshTrackedDefaultRays(activeOrigin);
			SetDefaultRaysSuppressed(true);

			_pointerRay.enabled = true;
			_pointerRay.SetPosition(0, start);
			_pointerRay.SetPosition(1, end);
			_pointerRay.startColor = color;
			_pointerRay.endColor = color;
		}
		else
		{
			if (_pointerRay != null) _pointerRay.enabled = false;
			SetDefaultRaysSuppressed(false);
		}
	}

	private void OnEnable()
	{
		Config.OnVisualConfigChanged += HandleVisualConfigChanged;
		HandleVisualConfigChanged();

		if (triggerAction != null)
		{
			triggerAction.action.Enable();
			triggerAction.action.performed += OnTriggerPressed;
			triggerAction.action.canceled += OnTriggerReleased;
		}
		if (undoAction != null)
		{
			undoAction.action.Enable();
			undoAction.action.performed += OnUndoPressed;
			undoAction.action.canceled += OnUndoReleased;
		}
	}

	private void OnDisable()
	{
		Config.OnVisualConfigChanged -= HandleVisualConfigChanged;

		StopDraggingPoint();
		ClearHoveredEditablePoint();
		HideCloseLoopVisual();
		HideEditReticleVisual();
		_ignoredUntilLeftMarkObj = null;
		_pendingHoverAction = PendingHoverAction.None;
		UpdatePointerRayVisual(null, false, Vector3.zero, Vector3.zero, RayIdleColor);

		if (triggerAction != null)
		{
			triggerAction.action.performed -= OnTriggerPressed;
			triggerAction.action.canceled -= OnTriggerReleased;
			triggerAction.action.Disable();
		}
		if (undoAction != null)
		{
			undoAction.action.performed -= OnUndoPressed;
			undoAction.action.canceled -= OnUndoReleased;
			undoAction.action.Disable();
		}
	}

	private void OnDestroy()
	{
		ClearHoveredEditablePoint();
		HideCloseLoopVisual();
		HideEditReticleVisual();
		SetDefaultRaysSuppressed(false);

		if (_pointerRayMat != null) { Destroy(_pointerRayMat); _pointerRayMat = null; }
		if (_closeHaloMesh != null) { Destroy(_closeHaloMesh); _closeHaloMesh = null; }
		if (_closeHaloMat != null) { Destroy(_closeHaloMat); _closeHaloMat = null; }
		if (_editReticleMesh != null) { Destroy(_editReticleMesh); _editReticleMesh = null; }
		if (_editReticleMat != null) { Destroy(_editReticleMat); _editReticleMat = null; }
	}

	// =========================================================================
	// EDITABLE POINT HOVER & DUAL-BUTTON DRAG HELPERS
	// =========================================================================

	private void SetHoveredEditablePoint(EditablePointTarget target, bool enlargeMark = true)
	{
		float appliedMult = enlargeMark ? HoveredPointScaleMult : 1f;

		if (_hoveredPoint.IsValid && _hoveredPoint.Matches(target))
		{
			if (_hasSavedHoverScale && target.markObj != null)
			{
				_hoveredPointAppliedScaleMult = appliedMult;
				target.markObj.transform.localScale = _hoveredPointOriginalScale * appliedMult;
			}
			return;
		}

		ClearHoveredEditablePoint();

		if (target.IsValid)
		{
			_hoveredPoint = target;
			_hoveredPointOriginalScale = target.markObj.transform.localScale;
			_hoveredPointAppliedScaleMult = appliedMult;
			_hasSavedHoverScale = true;
			target.markObj.transform.localScale = _hoveredPointOriginalScale * appliedMult;
		}
	}

	private void ClearHoveredEditablePoint()
	{
		if (_hasSavedHoverScale && _hoveredPoint.markObj != null)
		{
			_hoveredPoint.markObj.transform.localScale = _hoveredPointOriginalScale;
		}
		_hoveredPoint = default;
		_hoveredPointAppliedScaleMult = 1f;
		_hasSavedHoverScale = false;
	}

	private static float GetScanScaleRatio(ScanController scan)
	{
		if (scan == null || Config.Instance == null || Config.Instance.scanScale <= 1e-6f)
			return 1f;
		return Mathf.Max(scan.transform.lossyScale.x / Config.Instance.scanScale, 0.05f);
	}

	private static float GetScaledSurfaceOffset(ScanController scan)
	{
		return Config.Instance.splineSurfaceOffset * GetScanScaleRatio(scan);
	}

	private static bool RaycastScanIncludingBackfaces(Vector3 rayOrigin, Vector3 rayDir, float maxDist, out RaycastHit hit)
	{
		bool prevBackfaces = Physics.queriesHitBackfaces;
		Physics.queriesHitBackfaces = true;
		try
		{
			return Physics.Raycast(rayOrigin, rayDir, out hit, maxDist, Config.Instance.scanRaycastLayer);
		}
		finally
		{
			Physics.queriesHitBackfaces = prevBackfaces;
		}
	}

	private static bool IsWorldPointOccludedByScan(Vector3 rayOrigin, Vector3 pointWorldPos, float clearance)
	{
		Vector3 toPoint = pointWorldPos - rayOrigin;
		float dist = toPoint.magnitude;
		float checkDist = dist - clearance;
		if (checkDist <= 1e-4f) return false;

		return RaycastScanIncludingBackfaces(rayOrigin, toPoint / dist, checkDist, out _);
	}

	private bool TryFindHoveredEditablePoint(
		Vector3 rayOrigin, Vector3 rayDir, bool analysisActive, bool segActive, SegmentationStage segStage,
		bool hasSurfaceHit, float surfaceHitDist, float surfaceScaleRatio,
		out EditablePointTarget target)
	{
		target = default;
		float frontGrace = (segActive && segStage == SegmentationStage.DefineBounds)
			? (0.0018f * surfaceScaleRatio)
			: (0.0030f * surfaceScaleRatio);
		float maxDist = hasSurfaceHit
			? Mathf.Min(Config.Instance.raycastMaxDistance, surfaceHitDist + frontGrace)
			: Config.Instance.raycastMaxDistance;

		bool found = false;

		if (analysisActive)
		{
			if (OrthodonticAnalysisManager.Instance.IsWalaActive &&
				OrthodonticAnalysisManager.Instance.TryRaycastWalaPoint(
					rayOrigin, rayDir, maxDist,
					out int walaSlot, out ScanController walaScan, out _, out _, out GameObject walaMarkObj))
			{
				target = new EditablePointTarget
				{
					kind = EditablePointKind.AnalysisWalaPoint,
					scan = walaScan,
					pointIndex = walaSlot,
					markObj = walaMarkObj
				};
				found = true;
			}
			else if (OrthodonticAnalysisManager.Instance.IsOverjetOrOverbiteActive &&
				OrthodonticAnalysisManager.Instance.TryRaycastOverjetOverbitePoint(
					rayOrigin, rayDir, maxDist,
					out bool isUpperPt, out _, out _, out GameObject ojMarkObj))
			{
				target = new EditablePointTarget
				{
					kind = EditablePointKind.AnalysisOverjetPoint,
					scan = isUpperPt ? OrthodonticAnalysisManager.Instance.UpperScan : OrthodonticAnalysisManager.Instance.LowerScan,
					flag = isUpperPt,
					markObj = ojMarkObj
				};
				found = true;
			}
			else if (OrthodonticAnalysisManager.Instance.TryRaycastAnnotationPoint(
				rayOrigin, rayDir, maxDist,
				out string annId, out int ptIdx, out ScanController ownerScan, out _, out _, out GameObject markObj))
			{
				target = new EditablePointTarget
				{
					kind = EditablePointKind.AnalysisPoint,
					scan = ownerScan,
					analysisAnnotationId = annId,
					pointIndex = ptIdx,
					markObj = markObj
				};
				found = true;
			}
		}
		else if (segActive)
		{
			if (segStage == SegmentationStage.MarkPairs)
			{
				if (ToothSegmentationManager.Instance.TryRaycastPairPoint(
					rayOrigin, rayDir, maxDist,
					out ScanController hitScan, out int fdi, out bool isDistal, out _, out _, out GameObject markObj))
				{
					target = new EditablePointTarget
					{
						kind = EditablePointKind.SegPairPoint,
						scan = hitScan,
						fdiNumber = fdi,
						flag = isDistal,
						markObj = markObj
					};
					found = true;
				}
			}
			else if (segStage == SegmentationStage.DefineBounds)
			{
				if (ToothSegmentationManager.Instance.TryRaycastToothMarginPoint(
					rayOrigin, rayDir, maxDist,
					out ScanController hitScan, out int fdi, out AnnotationManager spline, out int ptIdx, out _, out _, out GameObject markObj))
				{
					target = new EditablePointTarget
					{
						kind = EditablePointKind.SegToothMargin,
						scan = hitScan,
						spline = spline,
						fdiNumber = fdi,
						pointIndex = ptIdx,
						markObj = markObj
					};
					found = true;
				}
			}
		}
		else if (IsMarkingPlanes && BaseBuilder.Instance != null)
		{
			// BaseBuilder: Occlusal (3) & Sagittal (2) planar points
			if (BaseBuilder.Instance.TryRaycastPlanarPoint(
				rayOrigin, rayDir, maxDist,
				out bool isSagittal, out int ptIdx, out _, out _, out GameObject markObj))
			{
				target = new EditablePointTarget
				{
					kind = EditablePointKind.BasePlanar,
					scan = markObj != null ? markObj.GetComponentInParent<ScanController>() : null,
					pointIndex = ptIdx,
					flag = isSagittal,
					markObj = markObj
				};
				found = true;
			}
		}
		else
		{
			// BaseBuilder: GumSkirt outline spline points (open OR closed)
			IReadOnlyList<AnnotationManager> splines = AnnotationManager.ActiveInstances;
			float bestDist = float.MaxValue;
			float bestPerpSq = float.MaxValue;

			for (int i = 0; i < splines.Count; i++)
			{
				AnnotationManager sp = splines[i];
				if (sp == null || sp.role != AnnotationManager.SplineRole.GumSkirt) continue;
				if (sp.TryRaycastPoint(rayOrigin, rayDir, maxDist, out int idx, out float dist, out float perpSq, out GameObject markObj))
				{
					bool isBetter = !found || (Mathf.Abs(dist - bestDist) < 0.025f ? perpSq < bestPerpSq : dist < bestDist);
					if (isBetter)
					{
						found = true;
						bestDist = dist;
						bestPerpSq = perpSq;
						target = new EditablePointTarget
						{
							kind = EditablePointKind.BaseGumSpline,
							scan = sp.GetComponentInParent<ScanController>(),
							spline = sp,
							pointIndex = idx,
							markObj = markObj
						};
					}
				}
			}
		}

		if (found && target.markObj != null)
		{
			float markScaleRatio = GetScanScaleRatio(target.scan);
			float clearance = Mathf.Max(target.markObj.transform.lossyScale.x * 0.75f, 0.0008f * markScaleRatio);
			if (IsWorldPointOccludedByScan(rayOrigin, target.markObj.transform.position, clearance))
			{
				target = default;
				return false;
			}
		}

		return found;
	}

	private void StartDraggingPoint(EditablePointTarget target)
	{
		if (!target.IsValid) return;

		_ignoredUntilLeftMarkObj = null;
		SetHoveredEditablePoint(target, enlargeMark: true);
		_draggedPoint = target;
		_isDraggingPoint = true;

		if (_hasSavedHoverScale && _draggedPoint.markObj != null)
		{
			_hoveredPointAppliedScaleMult = HoveredPointScaleMult;
			_draggedPoint.markObj.transform.localScale = _hoveredPointOriginalScale * _hoveredPointAppliedScaleMult;
		}

		switch (_draggedPoint.kind)
		{
			case EditablePointKind.SegPairPoint:
				ToothSegmentationManager.Instance?.BeginMovePairPoint(_draggedPoint.scan, _draggedPoint.fdiNumber, _draggedPoint.flag);
				break;
			case EditablePointKind.SegToothMargin:
				ToothSegmentationManager.Instance?.BeginMoveToothMarginPoint(_draggedPoint.scan, _draggedPoint.fdiNumber);
				break;
			case EditablePointKind.AnalysisPoint:
				OrthodonticAnalysisManager.Instance?.BeginMoveAnnotationPoint(_draggedPoint.analysisAnnotationId, _draggedPoint.pointIndex);
				break;
		}
	}

	private void MoveDraggedPoint(ScanController hitScan, Collider hitCollider, Vector3 worldPos, Vector3 worldNormal)
	{
		if (!_isDraggingPoint || !_draggedPoint.IsValid) return;

		switch (_draggedPoint.kind)
		{
			case EditablePointKind.BasePlanar:
				BaseBuilder.Instance?.MovePlanarPoint(_draggedPoint.flag, _draggedPoint.pointIndex, worldPos, worldNormal);
				break;

			case EditablePointKind.BaseGumSpline:
				_draggedPoint.spline?.MoveSplinePoint(_draggedPoint.pointIndex, worldPos, worldNormal);
				break;

			case EditablePointKind.SegPairPoint:
				ToothSegmentationManager.Instance?.MovePairPoint(_draggedPoint.scan, _draggedPoint.fdiNumber, _draggedPoint.flag, worldPos, worldNormal);
				break;

			case EditablePointKind.SegToothMargin:
				_draggedPoint.spline?.MoveSplinePoint(_draggedPoint.pointIndex, worldPos, worldNormal);
				break;

			case EditablePointKind.AnalysisPoint:
				OrthodonticAnalysisManager.Instance?.MoveAnnotationPoint(_draggedPoint.analysisAnnotationId, _draggedPoint.pointIndex, hitScan, worldPos, worldNormal);
				break;

			case EditablePointKind.AnalysisOverjetPoint:
				OrthodonticAnalysisManager.Instance?.MoveOverjetOverbitePoint(_draggedPoint.flag, worldPos);
				break;

			case EditablePointKind.AnalysisWalaPoint:
				OrthodonticAnalysisManager.Instance?.MoveWalaPoint(_draggedPoint.pointIndex, hitScan, hitCollider, worldPos, worldNormal);
				break;
		}
	}

	private void StopDraggingPoint()
	{
		if (!_isDraggingPoint) return;

		EditablePointTarget finished = _draggedPoint;
		_isDraggingPoint = false;
		_draggedPoint = default;

		ClearHoveredEditablePoint();

		switch (finished.kind)
		{
			case EditablePointKind.BasePlanar:
				UIEvents.RequestUIMessage(finished.flag ? "Moved Sagittal point." : "Moved Occlusal point.");
				break;

			case EditablePointKind.BaseGumSpline:
				UIEvents.RequestUIMessage("Moved Gum outline point.");
				break;

			case EditablePointKind.SegPairPoint:
				ToothSegmentationManager.Instance?.EndMovePairPoint(finished.scan, finished.fdiNumber);
				break;

			case EditablePointKind.SegToothMargin:
				ToothSegmentationManager.Instance?.EndMoveToothMarginPoint(finished.fdiNumber);
				break;

			case EditablePointKind.AnalysisPoint:
				OrthodonticAnalysisManager.Instance?.EndMoveAnnotationPoint(finished.analysisAnnotationId);
				break;

			case EditablePointKind.AnalysisOverjetPoint:
				OrthodonticAnalysisManager.Instance?.EndMoveOverjetOverbitePoint();
				break;

			case EditablePointKind.AnalysisWalaPoint:
				OrthodonticAnalysisManager.Instance?.EndMoveWalaPoint();
				break;
		}
	}

	// =========================================================================
	// UPDATE LOOP
	// =========================================================================

	private void Update()
	{
		if (_suppressInputsUntilBothReleased && !IsTriggerHeld && !IsUndoHeld)
		{
			_suppressInputsUntilBothReleased = false;
		}

		Transform currentOrigin = ActivePointerOrigin;
		if (currentOrigin == null || _ghostMark == null)
		{
			if (_isDraggingPoint) StopDraggingPoint();
			ClearHoveredEditablePoint();
			HideCloseLoopVisual();
			HideEditReticleVisual();
			UpdatePointerRayVisual(null, false, Vector3.zero, Vector3.zero, RayIdleColor);
			return;
		}

		// Resolve pending dual-button chord window
		if (_pendingHoverAction != PendingHoverAction.None)
		{
			if (IsTriggerHeld && IsUndoHeld && _pendingPointTarget.IsValid)
			{
				EditablePointTarget target = _pendingPointTarget;
				_pendingHoverAction = PendingHoverAction.None;
				_pendingPointTarget = default;
				StartDraggingPoint(target);
			}
			else
			{
				_pendingHoverTimer -= Time.deltaTime;
				if (_pendingHoverTimer <= 0f)
				{
					PendingHoverAction toRun = _pendingHoverAction;
					_pendingHoverAction = PendingHoverAction.None;
					_pendingPointTarget = default;

					if (toRun == PendingHoverAction.Trigger)
						ExecutePendingTriggerAction();
					else if (toRun == PendingHoverAction.Undo)
						ExecuteNormalUndoAction();
				}
			}
		}

		// Active dual-button point drag: glide hovered point along the scan surface
		if (_isDraggingPoint)
		{
			if (!_draggedPoint.IsValid || !IsTriggerHeld || !IsUndoHeld)
			{
				StopDraggingPoint();
				_suppressInputsUntilBothReleased = true;
			}
			else
			{
				if (Physics.Raycast(currentOrigin.position, currentOrigin.forward, out RaycastHit dragHit, Config.Instance.raycastMaxDistance, Config.Instance.scanRaycastLayer))
				{
					bool dragOccludedByBackface = RaycastScanIncludingBackfaces(
						currentOrigin.position, currentOrigin.forward, dragHit.distance, out RaycastHit dragOccHit)
						&& dragOccHit.distance < dragHit.distance - 1e-4f;

					if (!dragOccludedByBackface)
					{
						ScanController dragScan = dragHit.collider.GetComponentInParent<ScanController>();
						bool isAnalysisDrag = _draggedPoint.kind == EditablePointKind.AnalysisPoint
							|| _draggedPoint.kind == EditablePointKind.AnalysisOverjetPoint
							|| _draggedPoint.kind == EditablePointKind.AnalysisWalaPoint;
						bool allowDragOnScan = isAnalysisDrag
							? (OrthodonticAnalysisManager.Instance != null && !OrthodonticAnalysisManager.Instance.IsCrossSection2DDragging && OrthodonticAnalysisManager.Instance.IsScanInAnalysisContext(dragScan))
							: (_draggedPoint.scan == null || dragScan == _draggedPoint.scan);
						if (allowDragOnScan)
						{
							Vector3 newPos = dragHit.point + (dragHit.normal * GetScaledSurfaceOffset(dragScan));
							MoveDraggedPoint(dragScan, dragHit.collider, newPos, dragHit.normal);
						}
					}
				}

				_ghostMark.SetActive(false);
				ShowEditReticleVisual(_draggedPoint.markObj, isDragging: true);
				Vector3 rayEnd = _draggedPoint.markObj != null
					? _draggedPoint.markObj.transform.position
					: currentOrigin.position + (currentOrigin.forward * 0.5f);
				UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, rayEnd, RayActiveDragColor);
				return;
			}
		}

		bool analysisActive = IsAnalyzing;
		bool segActive = !analysisActive && IsSegmentingTeeth;
		SegmentationStage segStage = segActive ? ToothSegmentationManager.Instance.CurrentStage : SegmentationStage.Inactive;

		// Raycast the scan surface (front-only for valid placement, plus double-sided for occlusion)
		// so Stage 1-3 & BaseBuilder hover checks and clicks never x-ray through front OR hollow back faces.
		bool hasFrontSurfaceHit = Physics.Raycast(
			currentOrigin.position,
			currentOrigin.forward,
			out RaycastHit hit,
			Config.Instance.raycastMaxDistance,
			Config.Instance.scanRaycastLayer);

		bool hasOcclusionHit = RaycastScanIncludingBackfaces(
			currentOrigin.position,
			currentOrigin.forward,
			Config.Instance.raycastMaxDistance,
			out RaycastHit occlusionHit);

		bool frontOccludedByBackface = hasFrontSurfaceHit && hasOcclusionHit && (occlusionHit.distance < hit.distance - 1e-4f);
		bool hasRawSurfaceHit = hasFrontSurfaceHit && !frontOccludedByBackface;

		ScanController rawHitScan = hasRawSurfaceHit ? hit.collider.GetComponentInParent<ScanController>() : null;
		ScanController occlusionHitScan = hasOcclusionHit ? occlusionHit.collider.GetComponentInParent<ScanController>() : null;
		float surfaceScaleRatio = GetScanScaleRatio(hasRawSurfaceHit ? rawHitScan : occlusionHitScan);

		// Analysis Cross-Section: prioritize 3D Slice Plane Handle when unlocked (Slide M-D or Rotate Yaw)
		if (analysisActive && OrthodonticAnalysisManager.Instance.IsCrossSectionPlaneHandleInteractive && !OrthodonticAnalysisManager.Instance.IsCrossSection2DDragging)
		{
			if (_draggingCrossSectionHandle)
			{
				if (IsTriggerHeld)
				{
					Vector3 targetWorld = currentOrigin.position + (currentOrigin.forward * _crossSectionDragDistance);
					OrthodonticAnalysisManager.Instance.DragCrossSectionPlaneHandleToward(targetWorld);
					_ghostMark.SetActive(false);
					HideCloseLoopVisual();
					HideEditReticleVisual();
					GameObject hObj = OrthodonticAnalysisManager.Instance.CrossSectionPlaneHandleObject;
					Vector3 hEnd = hObj != null ? hObj.transform.position : targetWorld;
					UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, hEnd, RayAxisDragColor);
					return;
				}
				else
				{
					_draggingCrossSectionHandle = false;
					OrthodonticAnalysisManager.Instance.EndCrossSectionPlaneHandleDrag();
				}
			}

			if (OrthodonticAnalysisManager.Instance.TryRaycastCrossSectionPlaneHandle(
				currentOrigin.position, currentOrigin.forward, Config.Instance.raycastMaxDistance, out float handleDist))
			{
				_hoveredCrossSectionHandle = true;
				_crossSectionDragDistance = handleDist;
				OrthodonticAnalysisManager.Instance.SetCrossSectionPlaneHandleHovered(true);
				ClearHoveredEditablePoint();
				_ghostMark.SetActive(false);
				HideCloseLoopVisual();
				HideEditReticleVisual();
				GameObject hObj = OrthodonticAnalysisManager.Instance.CrossSectionPlaneHandleObject;
				Vector3 hEnd = hObj != null ? hObj.transform.position : currentOrigin.position + (currentOrigin.forward * handleDist);
				UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, hEnd, RayAxisHoverColor);
				return;
			}
			else if (_hoveredCrossSectionHandle)
			{
				_hoveredCrossSectionHandle = false;
				OrthodonticAnalysisManager.Instance.SetCrossSectionPlaneHandleHovered(false);
			}
		}
		else
		{
			if (_hoveredCrossSectionHandle)
			{
				_hoveredCrossSectionHandle = false;
				OrthodonticAnalysisManager.Instance?.SetCrossSectionPlaneHandleHovered(false);
			}
			if (_draggingCrossSectionHandle)
			{
				_draggingCrossSectionHandle = false;
				OrthodonticAnalysisManager.Instance?.EndCrossSectionPlaneHandleDrag();
			}
		}

		// Stage 2 (EditAxes): prioritize direct pointer hover & trigger-drag on Red Axis Handles
		if (segActive && segStage == SegmentationStage.EditAxes)
		{
			ClearHoveredEditablePoint();
			_ignoredUntilLeftMarkObj = null;

			if (_draggedAxisHandle != null)
			{
				if (IsTriggerHeld)
				{
					Vector3 targetWorld = currentOrigin.position + (currentOrigin.forward * _axisDragDistance);
					ToothSegmentationManager.Instance.DragToothAxisTowardWorldPoint(
						_draggedAxisHandle.Scan, _draggedAxisHandle.FdiNumber, targetWorld);
					_ghostMark.SetActive(false);
					HideCloseLoopVisual();
					HideEditReticleVisual();
					UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, _draggedAxisHandle.transform.position, RayAxisDragColor);
					return;
				}
				else
				{
					_draggedAxisHandle = null;
					ToothSegmentationManager.Instance.EndAxisHandleDrag();
				}
			}

			float axisMaxDist = hasOcclusionHit
				? Mathf.Min(Config.Instance.raycastMaxDistance, occlusionHit.distance + (0.005f * surfaceScaleRatio))
				: Config.Instance.raycastMaxDistance;

			if (ToothSegmentationManager.Instance.TryRaycastAxisHandle(
				currentOrigin.position, currentOrigin.forward, axisMaxDist,
				out ToothAxisHandle hitHandle, out float hitDist))
			{
				float handleScaleRatio = GetScanScaleRatio(hitHandle.Scan);
				float handleClearance = Mathf.Max(hitHandle.transform.lossyScale.x * 0.75f, 0.002f * handleScaleRatio);
				if (!IsWorldPointOccludedByScan(currentOrigin.position, hitHandle.transform.position, handleClearance))
				{
					_hoveredAxisHandle = hitHandle;
					_axisDragDistance = hitDist;
					_hoveredScan = hitHandle.Scan;
					_currentSpline = null;
					_hasSurfaceHit = false;
					_surfaceIsClosingSnap = false;
					ToothSegmentationManager.Instance.SetHoveredAxisHandle(hitHandle.FdiNumber);
					_ghostMark.SetActive(false);
					HideCloseLoopVisual();
					HideEditReticleVisual();
					UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, hitHandle.transform.position, RayAxisHoverColor);
					return;
				}
			}

			if (_hoveredAxisHandle != null)
			{
				_hoveredAxisHandle = null;
				ToothSegmentationManager.Instance.SetHoveredAxisHandle(-1);
			}
		}
		else
		{
			_hoveredAxisHandle = null;
			if (_draggedAxisHandle != null)
			{
				_draggedAxisHandle = null;
				ToothSegmentationManager.Instance?.EndAxisHandleDrag();
			}
		}

		// Resolve scan surface hit state (scan, active spline, and closing-loop snap state)
		_hasSurfaceHit = false;
		_hoveredScan = null;
		_surfaceCollider = null;
		_surfacePlacementValid = true;
		_currentSpline = null;
		_surfaceIsClosingSnap = false;
		Vector3 rawHitPoint = Vector3.zero;

		if (hasRawSurfaceHit)
		{
			_hoveredScan = rawHitScan;
			_surfaceCollider = hit.collider;
			rawHitPoint = hit.point;
			float scaledSurfaceOffset = GetScaledSurfaceOffset(_hoveredScan);

			if (analysisActive && _hoveredScan != null &&
				OrthodonticAnalysisManager.Instance.IsScanInAnalysisContext(_hoveredScan) &&
				OrthodonticAnalysisManager.Instance.IsPointerPlacementToolActive)
			{
				_surfacePlacementValid = OrthodonticAnalysisManager.Instance.ValidateActivePointerHover(_hoveredScan, _surfaceCollider, out _);
				Vector3 potentialPosition = hit.point + (hit.normal * scaledSurfaceOffset);
				if (OrthodonticAnalysisManager.Instance.WillSnapToActivePolylineEnd(potentialPosition, out Vector3 snapPos, out Vector3 snapNorm))
				{
					_hasSurfaceHit = true;
					_surfacePos = snapPos;
					_surfaceNormal = snapNorm;
					_surfaceIsClosingSnap = true;
				}
				else
				{
					_hasSurfaceHit = true;
					_surfacePos = potentialPosition;
					_surfaceNormal = hit.normal;
				}
			}
			else if (segActive && _hoveredScan != null && ToothSegmentationManager.Instance.IsScanInActiveContext(_hoveredScan))
			{
				if (segStage == SegmentationStage.MarkPairs || segStage == SegmentationStage.EditAxes)
				{
					_hasSurfaceHit = true;
					_surfacePos = hit.point + (hit.normal * scaledSurfaceOffset);
					_surfaceNormal = hit.normal;
				}
				else if (segStage == SegmentationStage.DefineBounds)
				{
					_currentSpline = ToothSegmentationManager.Instance.GetOrCreateActiveToothSpline(_hoveredScan);
					if (_currentSpline != null && !_currentSpline.bClosed)
					{
						Vector3 potentialPosition = hit.point + (hit.normal * scaledSurfaceOffset);
						if (_currentSpline.WillSnapToStart(potentialPosition, out Vector3 snapPos, out Vector3 snapNorm))
						{
							_hasSurfaceHit = true;
							_surfacePos = snapPos;
							_surfaceNormal = snapNorm;
							_surfaceIsClosingSnap = true;
						}
						else
						{
							_hasSurfaceHit = true;
							_surfacePos = potentialPosition;
							_surfaceNormal = hit.normal;
						}
					}
					else if (ToothSegmentationManager.Instance.IsScanInActiveContext(_hoveredScan))
					{
						// Allow clicking directly onto the paired partner jaw (or advancing past a closed loop)
						_hasSurfaceHit = true;
						_surfacePos = hit.point + (hit.normal * scaledSurfaceOffset);
						_surfaceNormal = hit.normal;
					}
				}
			}
			else if (!analysisActive && !segActive)
			{
				Transform hitParent = hit.collider.transform.parent;
				if (hitParent != null)
				{
					IReadOnlyList<AnnotationManager> splines = AnnotationManager.ActiveInstances;
					for (int i = 0; i < splines.Count; i++)
					{
						AnnotationManager spline = splines[i];
						if (spline != null && spline.role == AnnotationManager.SplineRole.GumSkirt && spline.transform.IsChildOf(hitParent))
						{
							_currentSpline = spline;
							break;
						}
					}
				}

				if (_currentSpline != null && (IsMarkingPlanes || !_currentSpline.bClosed))
				{
					Vector3 potentialPosition = hit.point + (hit.normal * scaledSurfaceOffset);
					if (!IsMarkingPlanes && _currentSpline.WillSnapToStart(potentialPosition, out Vector3 snapPos, out Vector3 snapNorm))
					{
						_hasSurfaceHit = true;
						_surfacePos = snapPos;
						_surfaceNormal = snapNorm;
						_surfaceIsClosingSnap = true;
					}
					else
					{
						_hasSurfaceHit = true;
						_surfacePos = potentialPosition;
						_surfaceNormal = hit.normal;
					}
				}
			}
		}

		// Check if aiming at any unoccluded movable placed point (BaseBuilder planes/gum outline OR Segmentation Stage 1/3 points)
		bool foundEditable = TryFindHoveredEditablePoint(
			currentOrigin.position,
			currentOrigin.forward,
			analysisActive,
			segActive,
			segStage,
			hasOcclusionHit,
			hasOcclusionHit ? occlusionHit.distance : Config.Instance.raycastMaxDistance,
			surfaceScaleRatio,
			out EditablePointTarget hoveredPt);

		// Ignore a freshly placed point until the pointer leaves it once (eliminates instant bloat/laggy feel)
		if (_ignoredUntilLeftMarkObj != null)
		{
			if (!foundEditable || hoveredPt.markObj != _ignoredUntilLeftMarkObj)
			{
				_ignoredUntilLeftMarkObj = null;
			}
			else
			{
				foundEditable = false;
				hoveredPt = default;
			}
		}

		if (foundEditable)
		{
			if (_hoveredScan == null) _hoveredScan = hoveredPt.scan;
			if (_currentSpline == null)
			{
				if (hoveredPt.kind == EditablePointKind.BaseGumSpline)
					_currentSpline = hoveredPt.spline;
				else if (hoveredPt.kind == EditablePointKind.SegToothMargin &&
					ToothSegmentationManager.Instance != null &&
					hoveredPt.fdiNumber == ToothSegmentationManager.Instance.CurrentToothFDI)
					_currentSpline = hoveredPt.spline;
			}

			// If hovering Point 0 of an active open spline (3+ pts), treat single-click Trigger as loop close
			// while still allowing Trigger+Undo to move Point 0!
			bool isHoveringActiveSplineStart =
				(hoveredPt.kind == EditablePointKind.SegToothMargin || hoveredPt.kind == EditablePointKind.BaseGumSpline) &&
				hoveredPt.spline != null &&
				hoveredPt.spline == _currentSpline &&
				hoveredPt.pointIndex == 0 &&
				!_currentSpline.bClosed &&
				_currentSpline.PointCount >= 3;

			if (isHoveringActiveSplineStart && _currentSpline.TryGetPointWorldPose(0, out Vector3 startWorldPos, out Vector3 startWorldNorm))
			{
				_hasSurfaceHit = true;
				_surfacePos = startWorldPos;
				_surfaceNormal = startWorldNorm;
				_surfaceIsClosingSnap = true;

				SetHoveredEditablePoint(hoveredPt, enlargeMark: false);
				float roleScale = (_currentSpline.role == AnnotationManager.SplineRole.ToothMargin)
					? Config.Instance.toothSplineRadiusMult
					: 1f;
				float markWorldDia = hoveredPt.markObj != null
					? hoveredPt.markObj.transform.lossyScale.x
					: ((Config.Instance.markPrefab != null ? Config.Instance.markPrefab.transform.localScale.x : 0.002f) * _currentSpline.transform.lossyScale.x * roleScale);

				_ghostMark.SetActive(false);
				ShowCloseLoopVisual(_currentSpline, startWorldPos, startWorldNorm, markWorldDia);
				UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, startWorldPos, RayCloseLoopColor);
				return;
			}

			// If hovering the last point of an active Analysis Polyline (2+ pts), single-click Trigger finishes it
			// with the Teal-Green halo + ping-pong pulse while Trigger+Undo still moves the point!
			if (analysisActive &&
				hoveredPt.kind == EditablePointKind.AnalysisPoint &&
				OrthodonticAnalysisManager.Instance.IsActivePolylineEndPoint(
					hoveredPt.analysisAnnotationId, hoveredPt.pointIndex, out Vector3 polyEndPos, out Vector3 polyEndNorm))
			{
				_hasSurfaceHit = true;
				_surfacePos = polyEndPos;
				_surfaceNormal = polyEndNorm;
				_surfaceIsClosingSnap = true;

				SetHoveredEditablePoint(hoveredPt, enlargeMark: false);
				float markWorldDia = hoveredPt.markObj != null
					? hoveredPt.markObj.transform.lossyScale.x
					: 0.002f;

				_ghostMark.SetActive(false);
				ShowCloseLoopVisual(null, polyEndPos, polyEndNorm, markWorldDia, pulseAnalysisPolyline: true);
				UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, polyEndPos, RayCloseLoopColor);
				return;
			}

			// Hovering a placed point to edit/move -> Warm Amber diamond crosshair reticle + Warm Amber ray
			_surfaceIsClosingSnap = false;
			SetHoveredEditablePoint(hoveredPt, enlargeMark: true);
			_ghostMark.SetActive(false);
			ShowEditReticleVisual(hoveredPt.markObj, isDragging: false);
			UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, hoveredPt.markObj.transform.position, RayEditHoverColor);
			return;
		}

		ClearHoveredEditablePoint();
		HideEditReticleVisual();

		// Standard non-hovered visuals
		if (analysisActive)
		{
			if (_hoveredScan != null && _hasSurfaceHit && OrthodonticAnalysisManager.Instance.IsPointerPlacementToolActive)
			{
				float pointMult = Config.Instance != null ? Config.Instance.analysisPointScaleMult : 0.50f;
				_ghostMark.transform.localScale = Config.Instance.ghostMarkPrefab.transform.localScale * (_hoveredScan.transform.lossyScale.x * pointMult * 1.15f);

				if (_surfaceIsClosingSnap)
				{
					float markWorldDia = (Config.Instance.markPrefab != null ? Config.Instance.markPrefab.transform.localScale.x : 0.002f) * (_hoveredScan.transform.lossyScale.x * pointMult);
					_ghostMark.SetActive(false);
					ShowCloseLoopVisual(null, _surfacePos, _surfaceNormal, markWorldDia, pulseAnalysisPolyline: true);
					UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, _surfacePos, RayCloseLoopColor);
					return;
				}

				HideCloseLoopVisual();
				if (!_surfacePlacementValid)
				{
					_ghostMark.SetActive(false);
					UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, rawHitPoint, RayInvalidColor);
					return;
				}
				_ghostMark.SetActive(true);
				_ghostMark.transform.SetPositionAndRotation(_surfacePos, Quaternion.LookRotation(_surfaceNormal));
				UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, rawHitPoint, RayIdleColor);
				return;
			}

			HideCloseLoopVisual();
			_ghostMark.SetActive(false);
			UpdatePointerRayVisual(currentOrigin, false, Vector3.zero, Vector3.zero, RayIdleColor);
			return;
		}

		if (segActive && _hoveredScan != null)
		{
			if (segStage == SegmentationStage.MarkPairs || segStage == SegmentationStage.EditAxes)
			{
				HideCloseLoopVisual();
				_ghostMark.transform.localScale = Config.Instance.ghostMarkPrefab.transform.localScale * (_hoveredScan.transform.lossyScale.x * 0.65f);
				_ghostMark.SetActive(true);
				_ghostMark.transform.SetPositionAndRotation(_surfacePos, Quaternion.LookRotation(_surfaceNormal));
				UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, rawHitPoint, RayIdleColor);
				return;
			}

			if (segStage == SegmentationStage.DefineBounds)
			{
				if (_hasSurfaceHit)
				{
					float roleScale = Config.Instance.toothSplineRadiusMult;
					float hostScale = (_currentSpline != null ? _currentSpline.transform.lossyScale.x : _hoveredScan.transform.lossyScale.x);
					_ghostMark.transform.localScale = Config.Instance.ghostMarkPrefab.transform.localScale * (hostScale * roleScale);

					if (_surfaceIsClosingSnap)
					{
						float markWorldDia = (Config.Instance.markPrefab != null ? Config.Instance.markPrefab.transform.localScale.x : 0.002f) * hostScale * roleScale;
						_ghostMark.SetActive(false);
						ShowCloseLoopVisual(_currentSpline, _surfacePos, _surfaceNormal, markWorldDia);
						UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, _surfacePos, RayCloseLoopColor);
						return;
					}
					else
					{
						HideCloseLoopVisual();
						_ghostMark.SetActive(true);
						_ghostMark.transform.SetPositionAndRotation(_surfacePos, Quaternion.LookRotation(_surfaceNormal));
						UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, rawHitPoint, RayIdleColor);
						return;
					}
				}

				HideCloseLoopVisual();
				_ghostMark.SetActive(false);
				UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, rawHitPoint, RayIdleColor);
				return;
			}

			// Stage 4 (ExtractedMeshes): restore normal ray so user can grab individual teeth freely
			HideCloseLoopVisual();
			_ghostMark.SetActive(false);
			UpdatePointerRayVisual(currentOrigin, false, Vector3.zero, Vector3.zero, RayIdleColor);
			return;
		}

		// Standard BaseBuilder Planes & GumSkirt Spline
		if (!segActive && _currentSpline != null && _hasSurfaceHit)
		{
			float hostScale = _currentSpline.transform.lossyScale.x;
			_ghostMark.transform.localScale = Config.Instance.ghostMarkPrefab.transform.localScale * hostScale;

			if (_surfaceIsClosingSnap)
			{
				float markWorldDia = (Config.Instance.markPrefab != null ? Config.Instance.markPrefab.transform.localScale.x : 0.002f) * hostScale;
				_ghostMark.SetActive(false);
				ShowCloseLoopVisual(_currentSpline, _surfacePos, _surfaceNormal, markWorldDia);
				UpdatePointerRayVisual(currentOrigin, true, currentOrigin.position, _surfacePos, RayCloseLoopColor);
			}
			else
			{
				HideCloseLoopVisual();
				_ghostMark.SetActive(true);
				_ghostMark.transform.SetPositionAndRotation(_surfacePos, Quaternion.LookRotation(_surfaceNormal));
				UpdatePointerRayVisual(currentOrigin, false, Vector3.zero, Vector3.zero, RayIdleColor);
			}
			return;
		}

		HideCloseLoopVisual();
		UpdatePointerRayVisual(currentOrigin, false, Vector3.zero, Vector3.zero, RayIdleColor);
		_ghostMark.SetActive(false);
	}

	// =========================================================================
	// INPUT HANDLERS (SINGLE PRESS VS DUAL-BUTTON HOLD TO MOVE HOVERED POINT)
	// =========================================================================

	private void OnTriggerPressed(InputAction.CallbackContext context)
	{
		if (_suppressInputsUntilBothReleased || _isDraggingPoint) return;

		if (IsAnalyzing && _hoveredCrossSectionHandle && OrthodonticAnalysisManager.Instance.IsCrossSectionPlaneHandleInteractive)
		{
			Transform curOrigin = ActivePointerOrigin;
			Vector3 ptrWorld = curOrigin != null ? curOrigin.position + (curOrigin.forward * _crossSectionDragDistance) : Vector3.zero;
			_draggingCrossSectionHandle = true;
			OrthodonticAnalysisManager.Instance.BeginCrossSectionPlaneHandleDrag(ptrWorld);
			return;
		}

		if (IsSegmentingTeeth && ToothSegmentationManager.Instance.CurrentStage == SegmentationStage.EditAxes && _hoveredAxisHandle != null)
		{
			_draggedAxisHandle = _hoveredAxisHandle;
			ToothSegmentationManager.Instance.BeginAxisHandleDrag(_draggedAxisHandle.Scan, _draggedAxisHandle.FdiNumber);
			return;
		}

		// If Undo was just pressed while hovering a point, immediately enter dual-button drag
		if (_pendingHoverAction == PendingHoverAction.Undo && _pendingPointTarget.IsValid)
		{
			EditablePointTarget target = _pendingPointTarget;
			_pendingHoverAction = PendingHoverAction.None;
			_pendingPointTarget = default;
			StartDraggingPoint(target);
			return;
		}

		if (_hoveredPoint.IsValid)
		{
			if (IsUndoHeld)
			{
				StartDraggingPoint(_hoveredPoint);
				return;
			}

			// Start brief chord window so pressing Trigger + Undo moves the point instead of placing/closing
			_pendingHoverAction = PendingHoverAction.Trigger;
			_pendingHoverTimer = dualButtonChordWindow;
			_pendingPointTarget = _hoveredPoint;
			_pendingHasSurfaceHit = _hasSurfaceHit;
			_pendingSurfacePos = _surfacePos;
			_pendingSurfaceNormal = _surfaceNormal;
			_pendingIsClosingSnap = _surfaceIsClosingSnap;
			_pendingScan = _hoveredScan;
			_pendingCollider = _surfaceCollider;
			_pendingSpline = _currentSpline;
			_pendingSegActive = !IsAnalyzing && IsSegmentingTeeth;
			_pendingAnalysisActive = IsAnalyzing;
			return;
		}

		ExecuteTriggerAction(IsAnalyzing, !IsAnalyzing && IsSegmentingTeeth, _hasSurfaceHit, _surfacePos, _surfaceNormal, _surfaceIsClosingSnap, _hoveredScan, _surfaceCollider, _currentSpline);
	}

	private void OnTriggerReleased(InputAction.CallbackContext context)
	{
		if (_draggingCrossSectionHandle)
		{
			_draggingCrossSectionHandle = false;
			OrthodonticAnalysisManager.Instance?.EndCrossSectionPlaneHandleDrag();
		}

		if (_draggedAxisHandle != null)
		{
			_draggedAxisHandle = null;
			ToothSegmentationManager.Instance?.EndAxisHandleDrag();
		}

		if (_isDraggingPoint)
		{
			StopDraggingPoint();
			_suppressInputsUntilBothReleased = true;
			return;
		}

		// Quick tap on Trigger while hovering a point (e.g. snapping to 1st point to close loop) executes immediately on release
		if (_pendingHoverAction == PendingHoverAction.Trigger)
		{
			_pendingHoverAction = PendingHoverAction.None;
			_pendingPointTarget = default;
			ExecutePendingTriggerAction();
		}
	}

	private void OnUndoPressed(InputAction.CallbackContext context)
	{
		if (_suppressInputsUntilBothReleased || _isDraggingPoint) return;

		// If Trigger was just pressed while hovering a point, immediately enter dual-button drag
		if (_pendingHoverAction == PendingHoverAction.Trigger && _pendingPointTarget.IsValid)
		{
			EditablePointTarget target = _pendingPointTarget;
			_pendingHoverAction = PendingHoverAction.None;
			_pendingPointTarget = default;
			StartDraggingPoint(target);
			return;
		}

		if (_hoveredPoint.IsValid)
		{
			if (IsTriggerHeld)
			{
				StartDraggingPoint(_hoveredPoint);
				return;
			}

			// Start brief chord window so pressing Undo + Trigger moves the point instead of deleting the last one
			_pendingHoverAction = PendingHoverAction.Undo;
			_pendingHoverTimer = dualButtonChordWindow;
			_pendingPointTarget = _hoveredPoint;
			return;
		}

		ExecuteNormalUndoAction();
	}

	private void OnUndoReleased(InputAction.CallbackContext context)
	{
		if (_isDraggingPoint)
		{
			StopDraggingPoint();
			_suppressInputsUntilBothReleased = true;
			return;
		}

		if (_pendingHoverAction == PendingHoverAction.Undo)
		{
			_pendingHoverAction = PendingHoverAction.None;
			_pendingPointTarget = default;
			ExecuteNormalUndoAction();
		}
	}

	private void ExecutePendingTriggerAction()
	{
		ExecuteTriggerAction(_pendingAnalysisActive, _pendingSegActive, _pendingHasSurfaceHit, _pendingSurfacePos, _pendingSurfaceNormal, _pendingIsClosingSnap, _pendingScan, _pendingCollider, _pendingSpline);
	}

	private void ExecuteTriggerAction(bool analysisActive, bool segActive, bool hasSurface, Vector3 pos, Vector3 normal, bool forceCloseLoop, ScanController scan, Collider hitCollider, AnnotationManager spline)
	{
		if (!hasSurface) return;

		if (analysisActive)
		{
			if (scan != null && OrthodonticAnalysisManager.Instance != null)
			{
				OrthodonticAnalysisManager.Instance.HandlePointerTrigger(pos, normal, scan, forceCloseLoop, hitCollider);
				_ignoredUntilLeftMarkObj = forceCloseLoop ? null : OrthodonticAnalysisManager.Instance.LastPlacedAnnotationMarkObj;
			}
			return;
		}

		if (segActive)
		{
			if (scan != null)
			{
				SegmentationStage stage = ToothSegmentationManager.Instance.CurrentStage;
				ToothSegmentationManager.Instance.HandlePointerTrigger(pos, normal, scan, forceCloseLoop);

				if (stage == SegmentationStage.MarkPairs)
				{
					_ignoredUntilLeftMarkObj = ToothSegmentationManager.Instance.LastPlacedPairMarkObj;
				}
				else if (stage == SegmentationStage.DefineBounds && !forceCloseLoop)
				{
					AnnotationManager activeSpline = spline != null ? spline : ToothSegmentationManager.Instance.GetOrCreateActiveToothSpline(scan);
					_ignoredUntilLeftMarkObj = (activeSpline != null && !activeSpline.bClosed) ? activeSpline.LastPlacedMarkObj : null;
				}
			}
			return;
		}

		if (spline != null)
		{
			if (IsMarkingPlanes)
			{
				BaseBuilder.Instance.AddPlanarPoint(pos, normal, spline.transform);
				_ignoredUntilLeftMarkObj = BaseBuilder.Instance.LastPlacedMarkObj;
			}
			else if (!spline.bClosed)
			{
				if (forceCloseLoop && spline.PointCount >= 3)
				{
					spline.ForceCloseLoop();
					_ignoredUntilLeftMarkObj = null;
				}
				else
				{
					spline.AddSplinePoint(pos, normal);
					_ignoredUntilLeftMarkObj = spline.bClosed ? null : spline.LastPlacedMarkObj;
				}
			}
		}
	}

	private void ExecuteNormalUndoAction()
	{
		_ignoredUntilLeftMarkObj = null;

		if (IsAnalyzing)
		{
			OrthodonticAnalysisManager.Instance.UndoLastAnnotationAction();
		}
		else if (IsSegmentingTeeth)
		{
			ToothSegmentationManager.Instance.UndoLastPoint();
		}
		else if (IsMarkingPlanes)
		{
			BaseBuilder.Instance.RemoveLastPlanarPoint();
		}
		else if (_currentSpline != null)
		{
			_currentSpline.RemoveLastSplinePoint();
		}
	}
}
