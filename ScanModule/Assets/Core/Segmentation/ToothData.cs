using System;
using UnityEngine;

public enum SegmentationStage
{
	Inactive = 0,
	MarkPairs = 1,       // Stage 1: Place Mesial & Distal width points + disks
	EditAxes = 2,        // Stage 2: Adjust Tooth Long Axis (Red Point)
	DefineBounds = 3,    // Stage 3: Trace closed margin spline (Manual or Sentis AI)
	ExtractedMeshes = 4  // Stage 4: Separate disjoint tooth meshes in place
}

public enum ToothStatus
{
	Unmarked,   // Needs action in current stage
	InProgress, // Partially completed in current stage (1/2 points, editing axis, or open spline)
	Marked,     // Completed in current stage (2/2 points, axis ready, or closed spline)
	Missing,    // Flagged as missing (wisdom/baby/extracted tooth)
	Segmented   // Final 3D tooth mesh extracted
}

[Serializable]
public class ToothData
{
	public int fdiNumber;
	public ToothStatus status = ToothStatus.Unmarked;

	// --- STAGE 1: MESIAL & DISTAL WIDTH PAIR (Scan Local Space) ---
	public Vector3? mesialPointLocal;
	public Vector3? mesialNormalLocal;
	public Vector3? distalPointLocal;
	public Vector3? distalNormalLocal;
	public float crownTopHeightLocal; // Highest cusp offset above pair midpoint along tooth axis
	public GameObject mesialMarkObj;
	public GameObject distalMarkObj;
	public GameObject pairVisualsRoot; // Holds 2 translucent disks, caliper rectangle, and FDI label
	public GameObject mesialDiskObj;
	public GameObject distalDiskObj;
	public GameObject caliperLeftArmObj;
	public GameObject caliperTopBarObj;
	public GameObject caliperRightArmObj;
	public GameObject fdiLabelObj;

	// --- STAGE 2: TOOTH LONG AXIS (Scan Local Space) ---
	public Vector3? crownSurfacePointLocal;    // Anchor point raycasted onto crown center
	public Vector3? axisDirectionLocal;        // Current unit axis direction (Crown -> Red Arrow)
	public Vector3? defaultAxisDirectionLocal; // Initial auto-computed axis direction for Undo/Reset
	public GameObject axisVisualsRoot;         // Holds crown anchor dot, axis rod, red handle, and arrowhead
	public GameObject crownAnchorDotObj;
	public GameObject axisRodObj;
	public GameObject axisArrowHeadObj;
	public GameObject axisRedHandleObj;
	public ToothAxisHandle axisHandleComponent;

	// --- STAGE 3: BOUNDARY CUT SPLINE ---
	public AnnotationManager marginSpline;

	// --- STAGE 4: EXTRACTED DISJOINT TOOTH MESH ---
	public GameObject segmentedToothObject;

	public bool HasWidthPair => mesialPointLocal.HasValue && distalPointLocal.HasValue;
	public bool HasAxis => crownSurfacePointLocal.HasValue && axisDirectionLocal.HasValue;
	public bool HasClosedLoop => marginSpline != null && marginSpline.bClosed;
	public bool IsSegmented => segmentedToothObject != null;

	public void ClearPairData()
	{
		if (mesialMarkObj != null) UnityEngine.Object.Destroy(mesialMarkObj);
		if (distalMarkObj != null) UnityEngine.Object.Destroy(distalMarkObj);
		if (pairVisualsRoot != null) UnityEngine.Object.Destroy(pairVisualsRoot);

		mesialPointLocal = null;
		mesialNormalLocal = null;
		distalPointLocal = null;
		distalNormalLocal = null;
		crownTopHeightLocal = 0f;
		mesialDiskObj = null;
		distalDiskObj = null;
		caliperLeftArmObj = null;
		caliperTopBarObj = null;
		caliperRightArmObj = null;
		fdiLabelObj = null;
	}

	public void ClearAxisData()
	{
		if (axisVisualsRoot != null) UnityEngine.Object.Destroy(axisVisualsRoot);
		crownSurfacePointLocal = null;
		axisDirectionLocal = null;
		defaultAxisDirectionLocal = null;
		crownAnchorDotObj = null;
		axisRodObj = null;
		axisArrowHeadObj = null;
		axisRedHandleObj = null;
		axisHandleComponent = null;
	}

	public void ClearBoundsData()
	{
		if (marginSpline != null)
		{
			marginSpline.ClearSplineMarks();
			marginSpline.gameObject.SetActive(true);
		}
	}

	public void ClearSegmentedMesh()
	{
		if (segmentedToothObject != null)
		{
			Mesh ownedVisualMesh = null;
			Mesh ownedColliderMesh = null;

			if (segmentedToothObject.TryGetComponent<MeshFilter>(out var mf))
			{
				ownedVisualMesh = mf.sharedMesh;
				mf.sharedMesh = null;
			}
			if (segmentedToothObject.TryGetComponent<MeshCollider>(out var mc))
			{
				ownedColliderMesh = mc.sharedMesh;
				mc.sharedMesh = null;
			}

			UnityEngine.Object.Destroy(segmentedToothObject);
			if (ownedColliderMesh != null && ownedColliderMesh != ownedVisualMesh)
			{
				UnityEngine.Object.Destroy(ownedColliderMesh);
			}
			if (ownedVisualMesh != null)
			{
				UnityEngine.Object.Destroy(ownedVisualMesh);
			}
			segmentedToothObject = null;
		}
	}

	public void ClearAll(bool keepMissingStatus = true)
	{
		ClearPairData();
		ClearAxisData();
		ClearBoundsData();
		ClearSegmentedMesh();

		if (!keepMissingStatus || status != ToothStatus.Missing)
			status = ToothStatus.Unmarked;
	}
}

public static class DentalAnatomyDatabase
{
	public static readonly int[] UpperArchOrder = { 18, 17, 16, 15, 14, 13, 12, 11, 21, 22, 23, 24, 25, 26, 27, 28 };
	public static readonly int[] LowerArchOrder = { 48, 47, 46, 45, 44, 43, 42, 41, 31, 32, 33, 34, 35, 36, 37, 38 };
}
