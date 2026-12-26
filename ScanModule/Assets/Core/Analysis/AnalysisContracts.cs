using System;
using UnityEngine;

public enum MeasurementScaleRatio
{
	Ratio1To1    = 0, // 1:1
	Ratio1To10   = 1, // 1:10
	Ratio1To100  = 2, // 1:100
	Ratio1To1000 = 3  // 1:1000
}

public enum AnatomicalPlane
{
	Occlusal = 0, // Horizontal plane separating upper and lower arches (normal = superior)
	Sagittal = 1, // Midline vertical plane dividing left and right (normal = lateral)
	Frontal  = 2  // Coronal plane locked to the ABO base back wall (normal = anterior)
}

public enum ProjectionPlaneMode
{
	None3D   = 0, // True 3D measurement
	Occlusal = 1, // Flattened onto Occlusal plane (ignores superior/vertical component)
	Sagittal = 2, // Flattened onto Sagittal plane (ignores lateral component)
	Frontal  = 3  // Flattened onto Frontal plane (ignores anterior-posterior component)
}

public enum AnalysisToolMode
{
	None                 = 0,
	DistancePair         = 1,
	DistancePolyline     = 2,
	DistancePointToPlane = 3,
	AngleTriplePoint     = 4,
	AngleQuadSegment     = 5,
	AngleLineToPlane     = 6,
	Overjet              = 7,
	Overbite             = 8,
	WalaOptionA          = 9,
	WalaOptionB          = 10,
	WalaOptionC          = 11
}

public enum WalaAnalysisOption
{
	OptionA_Teeth    = 0, // Upper 16/26 mesial-palatal cusps vs Lower 46/36 central fossae
	OptionB_TrueWala = 1, // Andrews Element III: Upper 16/26 buccal FA vs Lower 46/36 WALA ridge
	OptionC_Hybrid   = 2  // Upper 16/26 mesial-palatal cusps vs normalized Lower 46/36 WALA ridge
}

public enum AnalysisPoseMode
{
	Occluded       = 0, // Standard closed occlusion (ideal for Overjet/Overbite cross-sections)
	BookOpenFaceUp = 1  // Both casts rotated face-up with flush back walls (ideal for occlusal widths & WALA)
}

public enum CrossSectionPlaneManipulationMode
{
	Locked                     = 0, // Plane cannot move or rotate while placing/editing points
	SlideMesialDistal          = 1, // Slide plane strictly along the tooth's Mesial-Distal vector (rotation locked)
	RotateAroundOcclusalNormal = 2  // Rotate plane strictly around the Occlusal vertical axis (position locked)
}

[Flags]
public enum AnalysisVisualComponents
{
	None                   = 0,
	ReferencePlanes        = 1 << 0, // Occlusal, Sagittal & Frontal translucent planes
	DistanceAnnotations    = 1 << 1, // Pair, Polyline & Point-to-Plane 3D lines/markers
	AngleAnnotations       = 1 << 2, // Triple, Quad & Line-to-Plane 3D angle arcs/lines
	CrossSectionSlicePlane = 1 << 3, // Active incisor 3D slicing plane & contour overlay
	OverjetOverbiteVisuals = 1 << 4, // Overjet & Overbite points and right-triangle legs
	WalaRidgeVisuals       = 1 << 5, // WALA Ridge transversal landmarks & width lines
	MeasurementLabels3D    = 1 << 6, // World-space floating measurement value labels
	Everything             = ~0
}

/// <summary>
/// Persisted scan-local anatomical coordinate system computed when BaseBuilder finishes an ABO base.
/// Stored in raw scan-local space so planes and projections remain exact regardless of VR grab, rotation, or scaling.
/// </summary>
[Serializable]
public struct AnatomicalReferenceFrame
{
	public bool isValid;
	public ScanController.JawType baseBuiltJawType;

	public Quaternion baseRotationLocal;

	public Vector3 occlusalOriginLocal;
	public Vector3 sagittalOriginLocal;
	public Vector3 frontalOriginLocal;

	// Orthonormal right/left-handed basis in scan-local space
	public Vector3 superiorAxisLocal; // Normal of Occlusal plane (points Lower -> Upper)
	public Vector3 anteriorAxisLocal; // Normal of Frontal plane (points Back Wall -> Incisors)
	public Vector3 lateralAxisLocal;  // Normal of Sagittal plane (perpendicular to midline)

	// Base footprint metrics in raw scan-local units (used to size reference plane visuals cleanly)
	public float backWallMinZInBaseSpace;
	public float footprintWidthLocal;
	public float footprintDepthLocal;

	public static AnatomicalReferenceFrame CreateFromBaseBuilder(
		ScanController.JawType builtJawType,
		Quaternion baseRotation,
		Vector3 occlusalCentroidLocal,
		Vector3 sagittalMidpointLocal,
		float masterMinX,
		float masterMaxX,
		float masterMinZ,
		float masterMaxZ)
	{
		// In BaseBuilder, baseRotation * Vector3.up points inferiorly (toward lower jaw) before the 180-deg X flip.
		// Negating it yields the anatomical superior axis (pointing toward the upper palate/skull).
		Vector3 superior = -(baseRotation * Vector3.up).normalized;
		Vector3 anterior = (baseRotation * Vector3.forward).normalized;
		Vector3 lateral = Vector3.Cross(superior, anterior).normalized;
		if (lateral.sqrMagnitude < 1e-6f) lateral = Vector3.right;
		anterior = Vector3.Cross(lateral, superior).normalized;

		Quaternion invBase = Quaternion.Inverse(baseRotation);
		float midX = 0.5f * (masterMinX + masterMaxX);
		float occlY = (invBase * occlusalCentroidLocal).y;
		Vector3 frontalOrigin = baseRotation * new Vector3(midX, occlY, masterMinZ);

		float width = Mathf.Abs(masterMaxX - masterMinX);
		float depth = Mathf.Abs(masterMaxZ - masterMinZ);

		return new AnatomicalReferenceFrame
		{
			isValid = true,
			baseBuiltJawType = builtJawType,
			baseRotationLocal = baseRotation,
			occlusalOriginLocal = occlusalCentroidLocal,
			sagittalOriginLocal = sagittalMidpointLocal,
			frontalOriginLocal = frontalOrigin,
			superiorAxisLocal = superior,
			anteriorAxisLocal = anterior,
			lateralAxisLocal = lateral,
			backWallMinZInBaseSpace = masterMinZ,
			footprintWidthLocal = width > 1e-4f ? width : 70f,
			footprintDepthLocal = depth > 1e-4f ? depth : 70f
		};
	}

	public void GetPlaneLocal(AnatomicalPlane plane, out Vector3 originLocal, out Vector3 normalLocal)
	{
		switch (plane)
		{
			case AnatomicalPlane.Occlusal:
				originLocal = occlusalOriginLocal;
				normalLocal = superiorAxisLocal;
				break;
			case AnatomicalPlane.Sagittal:
				originLocal = sagittalOriginLocal;
				normalLocal = lateralAxisLocal;
				break;
			case AnatomicalPlane.Frontal:
				originLocal = frontalOriginLocal;
				normalLocal = anteriorAxisLocal;
				break;
			default:
				originLocal = occlusalOriginLocal;
				normalLocal = superiorAxisLocal;
				break;
		}
	}

	public void GetPlaneWorld(Transform scanTransform, AnatomicalPlane plane, out Vector3 originWorld, out Vector3 normalWorld)
	{
		GetPlaneLocal(plane, out Vector3 originLocal, out Vector3 normalLocal);
		if (scanTransform == null)
		{
			originWorld = originLocal;
			normalWorld = normalLocal.normalized;
			return;
		}

		originWorld = scanTransform.TransformPoint(originLocal);
		normalWorld = scanTransform.TransformDirection(normalLocal).normalized;
	}

	public Vector3 ProjectVectorLocal(Vector3 deltaLocal, ProjectionPlaneMode mode)
	{
		return mode switch
		{
			ProjectionPlaneMode.Occlusal => Vector3.ProjectOnPlane(deltaLocal, superiorAxisLocal),
			ProjectionPlaneMode.Sagittal => Vector3.ProjectOnPlane(deltaLocal, lateralAxisLocal),
			ProjectionPlaneMode.Frontal  => Vector3.ProjectOnPlane(deltaLocal, anteriorAxisLocal),
			_                            => deltaLocal
		};
	}

	public Vector3 ProjectPointOntoPlaneLocal(Vector3 pointLocal, AnatomicalPlane plane)
	{
		GetPlaneLocal(plane, out Vector3 originLocal, out Vector3 normalLocal);
		float signedDist = Vector3.Dot(pointLocal - originLocal, normalLocal);
		return pointLocal - (normalLocal * signedDist);
	}

	public float SignedDistanceToPlaneLocal(Vector3 pointLocal, AnatomicalPlane plane)
	{
		GetPlaneLocal(plane, out Vector3 originLocal, out Vector3 normalLocal);
		return Vector3.Dot(pointLocal - originLocal, normalLocal);
	}
}
