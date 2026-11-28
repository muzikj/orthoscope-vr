using System;
using System.Collections.Generic;
using UnityEngine;

[Serializable]
public class ToothDebugSnapshot
{
	public int fdiNumber;
	public bool isMissing;

	// Stage 1: Mesial & Distal width pair (scan local space)
	public bool hasMesial;
	public Vector3 mesialPointLocal;
	public Vector3 mesialNormalLocal;

	public bool hasDistal;
	public Vector3 distalPointLocal;
	public Vector3 distalNormalLocal;

	// Stage 2: Tooth Long Axis (scan local space)
	public bool hasAxis;
	public Vector3 crownSurfacePointLocal;
	public Vector3 axisDirectionLocal;
	public Vector3 defaultAxisDirectionLocal;

	// Stage 3: Raw boundary cut spline control points (scan local space)
	public bool hasBoundsLoop;
	public bool isBoundsClosed;
	public List<Vector3> marginControlPointsLocal = new();
	public List<Vector3> marginControlNormalsLocal = new();
}

[CreateAssetMenu(fileName = "SegDebugPreset", menuName = "Dental VR/Segmentation Debug Preset")]
public class SegmentationDebugPreset : ScriptableObject
{
	[Tooltip("Which jaw arch this preset belongs to (Upper or Lower).")]
	public ScanController.JawType jawType = ScanController.JawType.Unassigned;

	[Tooltip("Original scan GameObject name when this snapshot was captured.")]
	public string sourceScanName;

	[Tooltip("Saved per-tooth Stage 1 (pairs/missing), Stage 2 (axes), and Stage 3 (margin splines) data in scan local space.")]
	public List<ToothDebugSnapshot> teeth = new();
}
