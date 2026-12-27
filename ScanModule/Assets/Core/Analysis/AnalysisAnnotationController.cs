using System;
using System.Collections.Generic;
using ScanModule.Segmentation;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace ScanModule.Analysis
{
	/// <summary>
	/// Manages all 3D Distance (Pair, Polyline, Point-to-Plane) and Angle (Triple-Point,
	/// Quad-Segment, Line-to-Plane) annotations in Orthodontic Analysis mode.
	/// Handles point placement, XR hover/drag editing, magnetic polyline finish + pulse,
	/// live projection/target plane switching, acute/obtuse supplement flipping, and report syncing.
	/// </summary>
	public sealed class AnalysisAnnotationController : IDisposable
	{
		private sealed class PointAnchor
		{
			public ScanController ownerScan;
			public Vector3 localPos;
			public Vector3 localNormal;
			public GameObject markObj;
			public MeshFilter markFilter;
			public MeshRenderer markRenderer;

			public Vector3 WorldPos => ownerScan != null ? ownerScan.transform.TransformPoint(localPos) : localPos;
			public Vector3 WorldNormal => ownerScan != null ? ownerScan.transform.TransformDirection(localNormal).normalized : localNormal.normalized;
		}

		private sealed class RuntimeAnnotation
		{
			public string id;
			public string displayName;
			public bool isAngle;
			public AnalysisToolMode mode;
			public ProjectionPlaneMode projectionPlane;
			public AnatomicalPlane targetPlane;
			public bool isComplete;
			public bool useObtuseAngle;

			public readonly List<PointAnchor> points = new();

			// Cached measurement results
			public readonly List<float> segmentLengthsMm = new();
			public float totalLengthMm;
			public float signedDistanceMm;
			public float acuteAngleDegrees;
			public float obtuseAngleDegrees;
			public float activeAngleDegrees;

			// Pooled scene visual objects (owned & destroyed cleanly)
			public GameObject visualsRoot;
			public readonly List<GameObject> mainRods = new();
			public readonly List<GameObject> helperRods = new();
			public readonly List<TextMeshPro> labels = new();
			public GameObject planeFootDisk;
			public GameObject angleArcObj;
			public Mesh angleArcMesh;
		}

		private readonly AnalysisVisualResources _resources;
		private readonly List<RuntimeAnnotation> _annotations = new();

		private ScanController _upperScan;
		private ScanController _lowerScan;

		private int _nextDistanceCounter = 1;
		private int _nextAngleCounter = 1;

		private RuntimeAnnotation _activeInProgress;
		private RuntimeAnnotation _selected;
		private RuntimeAnnotation _pulsingPolyline;
		private float _currentPulseScale = 1f;

		private Matrix4x4 _lastUpperMatrix;
		private Matrix4x4 _lastLowerMatrix;
		private bool _hasCachedMatrices;

		public string SelectedAnnotationId => _selected != null ? _selected.id : null;
		public GameObject LastPlacedMarkObj { get; private set; }
		public bool HasActiveInProgressPolyline =>
			_activeInProgress != null &&
			!_activeInProgress.isComplete &&
			_activeInProgress.mode == AnalysisToolMode.DistancePolyline;

		public AnalysisAnnotationController(AnalysisVisualResources resources)
		{
			_resources = resources ?? throw new ArgumentNullException(nameof(resources));
		}

		public void SetActiveScans(ScanController upperScan, ScanController lowerScan)
		{
			if (_upperScan != upperScan || _lowerScan != lowerScan)
			{
				ClearAll();
				_upperScan = upperScan;
				_lowerScan = lowerScan;
				_hasCachedMatrices = false;
			}
			_resources.EnsureInitialized();
		}

		public void OnToolModeChanged(AnalysisToolMode newMode)
		{
			SetActivePolylinePulse(1f);

			// Auto-finalize an open polyline (>= 2 pts) or drop a single dangling point when switching tools
			if (_activeInProgress != null && !_activeInProgress.isComplete && _activeInProgress.mode != newMode)
			{
				FinalizeOrDiscardInProgress();
			}
		}

		public bool FinishActiveAnnotation(out string message)
		{
			message = null;
			SetActivePolylinePulse(1f);

			if (_activeInProgress == null || _activeInProgress.isComplete)
			{
				return false;
			}

			if (_activeInProgress.mode == AnalysisToolMode.DistancePolyline)
			{
				if (_activeInProgress.points.Count >= 2)
				{
					RuntimeAnnotation done = _activeInProgress;
					done.isComplete = true;
					_activeInProgress = null;
					_selected = done;
					RebuildAnnotation(done);
					message = $"{done.displayName} finished: {MeasurementUnits.FormatLengthFromMm(done.totalLengthMm)} ({done.points.Count} pts).";
					return true;
				}

				string discardedName = _activeInProgress.displayName;
				RemoveAnnotation(_activeInProgress);
				message = $"{discardedName} cancelled (need at least 2 points).";
				return true;
			}

			return false;
		}

		public void HandlePointerTrigger(
			AnalysisToolMode toolMode,
			ProjectionPlaneMode projectionPlane,
			AnatomicalPlane targetPlane,
			ScanController hitScan,
			Vector3 worldPos,
			Vector3 worldNormal,
			bool finishPolylineSnap,
			out string feedbackMessage)
		{
			feedbackMessage = null;
			LastPlacedMarkObj = null;

			if (hitScan == null || (_upperScan == null && _lowerScan == null)) return;
			if (!IsAnnotationTool(toolMode)) return;

			_resources.EnsureInitialized();

			// Magnetic finish on active polyline last point
			if (toolMode == AnalysisToolMode.DistancePolyline && HasActiveInProgressPolyline && finishPolylineSnap)
			{
				FinishActiveAnnotation(out feedbackMessage);
				return;
			}

			// Start a new annotation if none in progress or tool mode changed
			if (_activeInProgress == null || _activeInProgress.isComplete || _activeInProgress.mode != toolMode)
			{
				if (_activeInProgress != null && !_activeInProgress.isComplete)
					FinalizeOrDiscardInProgress();

				_activeInProgress = CreateNewAnnotation(toolMode, projectionPlane, targetPlane);
				_selected = _activeInProgress;
			}

			RuntimeAnnotation ann = _activeInProgress;

			// Also check distance-based magnetic snap on polyline last point even if not directly hovered
			if (ann.mode == AnalysisToolMode.DistancePolyline && ann.points.Count >= 2 &&
				WillSnapToActivePolylineEnd(worldPos, out _, out _))
			{
				FinishActiveAnnotation(out feedbackMessage);
				return;
			}

			PointAnchor anchor = SpawnPointAnchor(ann, hitScan, worldPos, worldNormal);
			ann.points.Add(anchor);
			LastPlacedMarkObj = anchor.markObj;

			int requiredPoints = GetRequiredPointCount(ann.mode);
			if (requiredPoints > 0 && ann.points.Count >= requiredPoints)
			{
				ann.isComplete = true;
				_activeInProgress = null;
				_selected = ann;
			}

			RebuildAnnotation(ann);
			feedbackMessage = BuildPlacementFeedback(ann);
		}

		public bool WillSnapToActivePolylineEnd(Vector3 worldPos, out Vector3 snapPos, out Vector3 snapNorm)
		{
			snapPos = worldPos;
			snapNorm = Vector3.up;

			if (!HasActiveInProgressPolyline || _activeInProgress.points.Count < 2)
				return false;

			PointAnchor last = _activeInProgress.points[^1];
			if (last == null || last.ownerScan == null || last.markObj == null)
				return false;

			Vector3 lastWorld = last.WorldPos;
			float markWorldSize = last.markObj.transform.lossyScale.x;
			float snapMult = Config.Instance != null ? Config.Instance.closeLoopSnappingThresholdMult : 0.9f;
			float threshold = Mathf.Max(markWorldSize * snapMult, 0.0015f);

			if (Vector3.Distance(worldPos, lastWorld) <= threshold)
			{
				snapPos = lastWorld;
				snapNorm = last.WorldNormal;
				return true;
			}
			return false;
		}

		public bool IsActivePolylineEndPoint(string annotationId, int pointIndex, out Vector3 worldPos, out Vector3 worldNorm)
		{
			worldPos = Vector3.zero;
			worldNorm = Vector3.up;

			if (!HasActiveInProgressPolyline || _activeInProgress.points.Count < 2)
				return false;

			if (_activeInProgress.id != annotationId || pointIndex != _activeInProgress.points.Count - 1)
				return false;

			PointAnchor last = _activeInProgress.points[pointIndex];
			if (last == null || last.ownerScan == null) return false;

			worldPos = last.WorldPos;
			worldNorm = last.WorldNormal;
			return true;
		}

		public void SetActivePolylinePulse(float radiusScale)
		{
			radiusScale = Mathf.Max(0.1f, radiusScale);
			RuntimeAnnotation target = HasActiveInProgressPolyline ? _activeInProgress : null;

			if (_pulsingPolyline != null && _pulsingPolyline != target)
			{
				ApplyRodPulseScale(_pulsingPolyline, 1f);
				_pulsingPolyline = null;
				_currentPulseScale = 1f;
			}

			if (target == null)
			{
				if (_pulsingPolyline != null)
				{
					ApplyRodPulseScale(_pulsingPolyline, 1f);
					_pulsingPolyline = null;
				}
				_currentPulseScale = 1f;
				return;
			}

			if (_pulsingPolyline == target && Mathf.Approximately(radiusScale, _currentPulseScale))
				return;

			_pulsingPolyline = target;
			_currentPulseScale = radiusScale;
			ApplyRodPulseScale(target, radiusScale);
		}

		private static void ApplyRodPulseScale(RuntimeAnnotation ann, float mult)
		{
			if (ann == null || ann.mainRods.Count == 0) return;
			float baseR = AnalysisVisualResources.GetMainLineLocalRadius() * mult;
			for (int i = 0; i < ann.mainRods.Count; i++)
			{
				GameObject rod = ann.mainRods[i];
				if (rod == null || !rod.activeSelf) continue;
				Vector3 s = rod.transform.localScale;
				rod.transform.localScale = new Vector3(baseR, s.y, baseR);
			}
		}

		public bool TryRaycastPoint(
			Vector3 rayOrigin,
			Vector3 rayDir,
			float maxDist,
			out string bestAnnotationId,
			out int bestPointIndex,
			out ScanController bestOwnerScan,
			out float bestDist,
			out float bestPerpSq,
			out GameObject bestMarkObj)
		{
			bestAnnotationId = null;
			bestPointIndex = -1;
			bestOwnerScan = null;
			bestDist = float.MaxValue;
			bestPerpSq = float.MaxValue;
			bestMarkObj = null;

			if (_annotations.Count == 0) return false;

			Vector3 dir = rayDir.normalized;
			float hoverMult = Config.Instance != null ? Config.Instance.pointHoverThresholdMult : 0.85f;

			for (int a = 0; a < _annotations.Count; a++)
			{
				RuntimeAnnotation ann = _annotations[a];
				for (int p = 0; p < ann.points.Count; p++)
				{
					PointAnchor pt = ann.points[p];
					if (pt == null || pt.markObj == null || !pt.markObj.activeInHierarchy) continue;

					Vector3 center = pt.markObj.transform.position;
					float hitRadius = Mathf.Max(pt.markObj.transform.lossyScale.x * hoverMult, 0.0004f);

					Vector3 oc = center - rayOrigin;
					float proj = Vector3.Dot(oc, dir);
					if (proj < 0f || proj > maxDist) continue;

					float perpSq = oc.sqrMagnitude - (proj * proj);
					if (perpSq <= hitRadius * hitRadius)
					{
						bool isBetter = bestAnnotationId == null
							|| (Mathf.Abs(proj - bestDist) < 0.025f ? perpSq < bestPerpSq : proj < bestDist);
						if (isBetter)
						{
							bestAnnotationId = ann.id;
							bestPointIndex = p;
							bestOwnerScan = pt.ownerScan;
							bestDist = proj;
							bestPerpSq = perpSq;
							bestMarkObj = pt.markObj;
						}
					}
				}
			}

			return bestAnnotationId != null;
		}

		public void SelectAnnotation(string annotationId)
		{
			RuntimeAnnotation prev = _selected;
			_selected = FindById(annotationId);
			if (prev != null && prev != _selected) RebuildAnnotation(prev);
			if (_selected != null) RebuildAnnotation(_selected);
		}

		public void BeginMovePoint(string annotationId, int pointIndex)
		{
			SetActivePolylinePulse(1f);
			SelectAnnotation(annotationId);
		}

		public void MovePoint(string annotationId, int pointIndex, ScanController hitScan, Vector3 worldPos, Vector3 worldNormal)
		{
			RuntimeAnnotation ann = FindById(annotationId);
			if (ann == null || pointIndex < 0 || pointIndex >= ann.points.Count) return;

			PointAnchor pt = ann.points[pointIndex];
			ScanController targetScan = (hitScan != null && (hitScan == _upperScan || hitScan == _lowerScan))
				? hitScan
				: pt.ownerScan;
			if (targetScan == null) return;

			if (pt.ownerScan != targetScan)
			{
				pt.ownerScan = targetScan;
				if (pt.markObj != null)
					pt.markObj.transform.SetParent(targetScan.transform, true);
			}

			pt.localPos = targetScan.transform.InverseTransformPoint(worldPos);
			pt.localNormal = targetScan.transform.InverseTransformDirection(worldNormal).normalized;
			if (pt.localNormal.sqrMagnitude < 1e-6f) pt.localNormal = Vector3.up;

			if (pt.markObj != null)
			{
				pt.markObj.transform.SetLocalPositionAndRotation(pt.localPos, Quaternion.LookRotation(pt.localNormal));
			}

			RebuildAnnotation(ann);
		}

		public string EndMovePoint(string annotationId)
		{
			RuntimeAnnotation ann = FindById(annotationId);
			if (ann == null) return null;
			RebuildAnnotation(ann);
			return BuildSummaryLine(ann);
		}

		public bool ApplyProjectionPlaneToSelected(ProjectionPlaneMode planeMode, out string message)
		{
			message = null;
			RuntimeAnnotation target = _activeInProgress ?? _selected;
			if (target == null) return false;
			if (target.mode == AnalysisToolMode.DistancePointToPlane) return false;

			target.projectionPlane = planeMode;
			RebuildAnnotation(target);
			message = $"{target.displayName} projection -> {planeMode}: {BuildPrimaryValueText(target)}";
			return true;
		}

		public bool ApplyTargetPlaneToSelected(AnatomicalPlane plane, out string message)
		{
			message = null;
			RuntimeAnnotation target = _activeInProgress ?? _selected;
			if (target == null) return false;
			if (target.mode != AnalysisToolMode.DistancePointToPlane && target.mode != AnalysisToolMode.AngleLineToPlane)
				return false;

			target.targetPlane = plane;
			RebuildAnnotation(target);
			message = $"{target.displayName} plane -> {plane}: {BuildPrimaryValueText(target)}";
			return true;
		}

		public bool FlipSelectedAngleSupplement(out string message)
		{
			message = null;
			RuntimeAnnotation target = (_selected != null && _selected.isAngle)
				? _selected
				: FindLastAngle();

			if (target == null)
			{
				message = "No angle measurement available to flip.";
				return false;
			}

			target.useObtuseAngle = !target.useObtuseAngle;
			_selected = target;
			RebuildAnnotation(target);
			string kind = target.useObtuseAngle ? "Obtuse" : "Acute";
			message = $"{target.displayName} flipped to {kind}: {MeasurementUnits.FormatAngleFromDegrees(target.activeAngleDegrees)}";
			return true;
		}

		public bool UndoLastAction(out string message)
		{
			message = null;
			SetActivePolylinePulse(1f);

			RuntimeAnnotation target = _activeInProgress ?? _selected ?? (_annotations.Count > 0 ? _annotations[^1] : null);
			if (target == null)
			{
				message = "Nothing to undo in Analysis.";
				return false;
			}

			// Re-open a completed polyline first before deleting its last point (mirrors AnnotationManager)
			if (target.mode == AnalysisToolMode.DistancePolyline && target.isComplete)
			{
				target.isComplete = false;
				_activeInProgress = target;
				_selected = target;
				RebuildAnnotation(target);
				message = $"Re-opened {target.displayName} ({target.points.Count} pts).";
				return true;
			}

			if (target.points.Count > 0)
			{
				PointAnchor removed = target.points[^1];
				target.points.RemoveAt(target.points.Count - 1);
				if (removed?.markObj != null) UnityEngine.Object.Destroy(removed.markObj);
			}

			if (target.points.Count == 0)
			{
				string name = target.displayName;
				RemoveAnnotation(target);
				message = $"Removed {name}.";
				return true;
			}

			target.isComplete = false;
			_activeInProgress = target;
			_selected = target;
			RebuildAnnotation(target);
			message = $"Undid last point on {target.displayName} ({target.points.Count} pt(s) left).";
			return true;
		}

		public bool DeleteSelected(out string message)
		{
			message = null;
			RuntimeAnnotation target = _selected ?? _activeInProgress;
			if (target == null)
			{
				message = "No analysis measurement selected to delete.";
				return false;
			}

			string name = target.displayName;
			RemoveAnnotation(target);
			message = $"Deleted {name}.";
			return true;
		}

		public void ClearAll()
		{
			SetActivePolylinePulse(1f);
			for (int i = _annotations.Count - 1; i >= 0; i--)
			{
				DestroyAnnotationVisuals(_annotations[i]);
			}
			_annotations.Clear();
			_activeInProgress = null;
			_selected = null;
			LastPlacedMarkObj = null;
		}

		public void RefreshAllVisuals()
		{
			_resources.EnsureInitialized();
			_resources.RefreshColorsFromConfig();

			for (int i = 0; i < _annotations.Count; i++)
			{
				RebuildAnnotation(_annotations[i]);
			}
			CacheScanMatrices();
		}

		public void RefreshDynamicVisualsIfScansMoved()
		{
			if (_annotations.Count == 0 || _upperScan == null) return;

			Matrix4x4 uMat = _upperScan.transform.localToWorldMatrix;
			Matrix4x4 lMat = _lowerScan != null ? _lowerScan.transform.localToWorldMatrix : Matrix4x4.identity;

			if (_hasCachedMatrices && uMat == _lastUpperMatrix && lMat == _lastLowerMatrix)
				return;

			_lastUpperMatrix = uMat;
			_lastLowerMatrix = lMat;
			_hasCachedMatrices = true;

			for (int i = 0; i < _annotations.Count; i++)
			{
				RebuildAnnotation(_annotations[i]);
			}
		}

		public void ApplyVisibility(AnalysisVisualComponents mask)
		{
			bool showDist   = (mask & AnalysisVisualComponents.DistanceAnnotations) != 0;
			bool showAngle  = (mask & AnalysisVisualComponents.AngleAnnotations) != 0;
			bool showLabels = (mask & AnalysisVisualComponents.MeasurementLabels3D) != 0;

			for (int i = 0; i < _annotations.Count; i++)
			{
				RuntimeAnnotation ann = _annotations[i];
				bool visible = ann.isAngle ? showAngle : showDist;

				if (ann.visualsRoot != null) ann.visualsRoot.SetActive(visible);
				for (int p = 0; p < ann.points.Count; p++)
				{
					if (ann.points[p]?.markObj != null)
						ann.points[p].markObj.SetActive(visible);
				}

				for (int l = 0; l < ann.labels.Count; l++)
				{
					if (ann.labels[l] != null)
						ann.labels[l].gameObject.SetActive(visible && showLabels && !string.IsNullOrEmpty(ann.labels[l].text));
				}
			}
		}

		public void SyncToReport(OrthodonticAnalysisReport report)
		{
			if (report == null) return;

			report.distances.Clear();
			report.angles.Clear();

			for (int i = 0; i < _annotations.Count; i++)
			{
				RuntimeAnnotation ann = _annotations[i];
				if (!ann.isAngle)
				{
					var rec = new DistanceMeasurementRecord
					{
						id = ann.id,
						displayName = ann.displayName,
						mode = ann.mode,
						projectionPlane = ann.projectionPlane,
						targetPlane = ann.targetPlane,
						isComplete = ann.isComplete,
						totalLengthMm = ann.totalLengthMm,
						signedDistanceMm = ann.signedDistanceMm
					};
					for (int p = 0; p < ann.points.Count; p++)
						rec.pointsUpperLocal.Add(ToUpperLocal(ann.points[p]));
					for (int s = 0; s < ann.segmentLengthsMm.Count; s++)
						rec.segmentLengthsMm.Add(ann.segmentLengthsMm[s]);
					report.distances.Add(rec);
				}
				else
				{
					var rec = new AngleMeasurementRecord
					{
						id = ann.id,
						displayName = ann.displayName,
						mode = ann.mode,
						projectionPlane = ann.projectionPlane,
						targetPlane = ann.targetPlane,
						isComplete = ann.isComplete,
						useObtuseAngle = ann.useObtuseAngle,
						acuteAngleDegrees = ann.acuteAngleDegrees,
						obtuseAngleDegrees = ann.obtuseAngleDegrees,
						activeAngleDegrees = ann.activeAngleDegrees
					};
					for (int p = 0; p < ann.points.Count; p++)
						rec.pointsUpperLocal.Add(ToUpperLocal(ann.points[p]));
					report.angles.Add(rec);
				}
			}
		}

		public void Dispose()
		{
			ClearAll();
			_upperScan = null;
			_lowerScan = null;
		}

		// =========================================================================
		// INTERNAL CONSTRUCTION & GEOMETRY REBUILD
		// =========================================================================

		private RuntimeAnnotation CreateNewAnnotation(
			AnalysisToolMode mode,
			ProjectionPlaneMode projectionPlane,
			AnatomicalPlane targetPlane)
		{
			bool isAngle = mode == AnalysisToolMode.AngleTriplePoint
				|| mode == AnalysisToolMode.AngleQuadSegment
				|| mode == AnalysisToolMode.AngleLineToPlane;

			int num = isAngle ? _nextAngleCounter++ : _nextDistanceCounter++;
			string prefix = mode switch
			{
				AnalysisToolMode.DistancePair         => "Distance",
				AnalysisToolMode.DistancePolyline     => "Polyline",
				AnalysisToolMode.DistancePointToPlane => "Pt-Plane",
				AnalysisToolMode.AngleTriplePoint     => "Angle",
				AnalysisToolMode.AngleQuadSegment     => "Quad Angle",
				AnalysisToolMode.AngleLineToPlane     => "Line-Plane",
				_                                     => "Measure"
			};

			var ann = new RuntimeAnnotation
			{
				id = Guid.NewGuid().ToString("N").Substring(0, 8),
				displayName = $"{prefix} {num}",
				isAngle = isAngle,
				mode = mode,
				projectionPlane = projectionPlane,
				targetPlane = targetPlane,
				isComplete = false,
				useObtuseAngle = false
			};

			Transform host = _upperScan != null ? _upperScan.transform : (_lowerScan != null ? _lowerScan.transform : null);
			ann.visualsRoot = new GameObject($"AnalysisAnn_{ann.id}_{prefix}");
			if (host != null)
			{
				ann.visualsRoot.transform.SetParent(host, false);
				ann.visualsRoot.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
				ann.visualsRoot.transform.localScale = Vector3.one;
			}

			_annotations.Add(ann);
			return ann;
		}

		private PointAnchor SpawnPointAnchor(RuntimeAnnotation ann, ScanController ownerScan, Vector3 worldPos, Vector3 worldNormal)
		{
			Vector3 localPos = ownerScan.transform.InverseTransformPoint(worldPos);
			Vector3 localNorm = ownerScan.transform.InverseTransformDirection(worldNormal).normalized;
			if (localNorm.sqrMagnitude < 1e-6f) localNorm = Vector3.up;

			GameObject markObj = new($"AnnPt_{ann.id}_{ann.points.Count}");
			markObj.transform.SetParent(ownerScan.transform, false);
			markObj.transform.SetLocalPositionAndRotation(localPos, Quaternion.LookRotation(localNorm));
			markObj.transform.localScale = Vector3.one * AnalysisVisualResources.GetPointLocalDiameter();

			MeshFilter mf = markObj.AddComponent<MeshFilter>();
			mf.sharedMesh = _resources.SharedSphereMesh;

			MeshRenderer mr = markObj.AddComponent<MeshRenderer>();
			mr.sharedMaterial = ann.isAngle ? _resources.AnglePointMaterial : _resources.DistancePointMaterial;
			mr.shadowCastingMode = ShadowCastingMode.Off;
			mr.receiveShadows = false;

			return new PointAnchor
			{
				ownerScan = ownerScan,
				localPos = localPos,
				localNormal = localNorm,
				markObj = markObj,
				markFilter = mf,
				markRenderer = mr
			};
		}

		private void RebuildAnnotation(RuntimeAnnotation ann)
		{
			if (ann == null || ann.visualsRoot == null) return;

			// Choose best host scan: LowerScan if all points are on LowerScan AND not referencing UpperScan's planes
			bool usesUpperRefPlane = ann.mode == AnalysisToolMode.DistancePointToPlane || ann.mode == AnalysisToolMode.AngleLineToPlane;
			ScanController hostScan = (!usesUpperRefPlane && AllPointsOnLowerScan(ann) && _lowerScan != null)
				? _lowerScan
				: (_upperScan != null ? _upperScan : _lowerScan);

			if (hostScan == null) return;

			if (ann.visualsRoot.transform.parent != hostScan.transform)
			{
				ann.visualsRoot.transform.SetParent(hostScan.transform, false);
				ann.visualsRoot.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
				ann.visualsRoot.transform.localScale = Vector3.one;
			}

			// Reset pooled visuals inactive; re-enable only what this frame needs
			DeactivateAllPooledVisuals(ann);

			bool isSelected = (ann == _selected);
			Material lineMat = ann.isAngle
				? (isSelected ? _resources.AngleSelectedMaterial : _resources.AngleLineMaterial)
				: (isSelected ? _resources.DistanceSelectedMaterial : _resources.DistanceLineMaterial);

			// Refresh point meshes/materials/scales (highlight terminal point of an active polyline!)
			float ptDia = AnalysisVisualResources.GetPointLocalDiameter();
			bool isActiveOpenPoly = (ann == _activeInProgress && !ann.isComplete && ann.mode == AnalysisToolMode.DistancePolyline && ann.points.Count >= 2);
			for (int i = 0; i < ann.points.Count; i++)
			{
				PointAnchor pt = ann.points[i];
				if (pt?.markObj == null) continue;

				bool isPolyTerminal = isActiveOpenPoly && (i == ann.points.Count - 1);
				if (pt.markFilter != null)
					pt.markFilter.sharedMesh = isPolyTerminal ? _resources.SharedDiamondMesh : _resources.SharedSphereMesh;
				if (pt.markRenderer != null)
				{
					pt.markRenderer.sharedMaterial = isPolyTerminal
						? _resources.PolylineTerminalMaterial
						: (ann.isAngle ? _resources.AnglePointMaterial : _resources.DistancePointMaterial);
				}
				pt.markObj.transform.localScale = Vector3.one * (isPolyTerminal ? ptDia * 1.15f : ptDia);
			}

			AnatomicalReferenceFrame rf = hostScan.ReferenceFrame;
			float mainR = AnalysisVisualResources.GetMainLineLocalRadius();
			float helperR = AnalysisVisualResources.GetHelperLineLocalRadius();

			ann.segmentLengthsMm.Clear();
			ann.totalLengthMm = 0f;
			ann.signedDistanceMm = 0f;
			ann.acuteAngleDegrees = 0f;
			ann.obtuseAngleDegrees = 0f;
			ann.activeAngleDegrees = 0f;

			int rodIdx = 0;
			int helperIdx = 0;
			int labelIdx = 0;

			switch (ann.mode)
			{
				case AnalysisToolMode.DistancePair:
					RebuildDistancePair(ann, hostScan, rf, lineMat, mainR, helperR, ref rodIdx, ref helperIdx, ref labelIdx);
					break;
				case AnalysisToolMode.DistancePolyline:
					RebuildDistancePolyline(ann, hostScan, rf, lineMat, mainR, ref rodIdx, ref labelIdx);
					break;
				case AnalysisToolMode.DistancePointToPlane:
					RebuildDistancePointToPlane(ann, hostScan, rf, lineMat, mainR, ref rodIdx, ref labelIdx);
					break;
				case AnalysisToolMode.AngleTriplePoint:
					RebuildAngleTriplePoint(ann, hostScan, rf, lineMat, mainR, ref rodIdx, ref labelIdx);
					break;
				case AnalysisToolMode.AngleQuadSegment:
					RebuildAngleQuadSegment(ann, hostScan, rf, lineMat, mainR, helperR, ref rodIdx, ref helperIdx, ref labelIdx);
					break;
				case AnalysisToolMode.AngleLineToPlane:
					RebuildAngleLineToPlane(ann, hostScan, rf, lineMat, mainR, helperR, ref rodIdx, ref helperIdx, ref labelIdx);
					break;
			}

			// Re-apply visibility mask
			AnalysisVisualComponents visMask = Config.Instance != null ? Config.Instance.analysisVisuals : AnalysisVisualComponents.Everything;
			bool showThis = ann.isAngle
				? (visMask & AnalysisVisualComponents.AngleAnnotations) != 0
				: (visMask & AnalysisVisualComponents.DistanceAnnotations) != 0;
			bool showLabels = (visMask & AnalysisVisualComponents.MeasurementLabels3D) != 0;

			ann.visualsRoot.SetActive(showThis);
			for (int p = 0; p < ann.points.Count; p++)
			{
				if (ann.points[p]?.markObj != null)
					ann.points[p].markObj.SetActive(showThis);
			}
			for (int i = 0; i < ann.labels.Count; i++)
			{
				if (ann.labels[i] != null && ann.labels[i].gameObject.activeSelf && !showLabels)
					ann.labels[i].gameObject.SetActive(false);
			}
		}

		private void RebuildDistancePair(
			RuntimeAnnotation ann, ScanController hostScan, AnatomicalReferenceFrame rf,
			Material lineMat, float mainR, float helperR,
			ref int rodIdx, ref int helperIdx, ref int labelIdx)
		{
			if (ann.points.Count < 2) return;

			Vector3 a = ToHostLocal(ann.points[0], hostScan);
			Vector3 b = ToHostLocal(ann.points[1], hostScan);
			Vector3 delta = b - a;
			Vector3 projDelta = rf.isValid ? rf.ProjectVectorLocal(delta, ann.projectionPlane) : delta;

			float lenMm = MeasurementUnits.RawLocalToMillimeters(projDelta.magnitude);
			ann.segmentLengthsMm.Add(lenMm);
			ann.totalLengthMm = lenMm;

			Vector3 labelAnchor;
			if (ann.projectionPlane != ProjectionPlaneMode.None3D && rf.isValid)
			{
				Vector3 bProj = a + projDelta;
				PlaceRod(GetOrCreateRod(ann.mainRods, ann.visualsRoot.transform, "MainRod", ref rodIdx), a, bProj, mainR, lineMat);
				PlaceRod(GetOrCreateRod(ann.helperRods, ann.visualsRoot.transform, "HelperRod", ref helperIdx), bProj, b, helperR, _resources.HelperLineMaterial);
				labelAnchor = (a + bProj) * 0.5f;
			}
			else
			{
				PlaceRod(GetOrCreateRod(ann.mainRods, ann.visualsRoot.transform, "MainRod", ref rodIdx), a, b, mainR, lineMat);
				labelAnchor = (a + b) * 0.5f;
			}

			Vector3 liftDir = GetLabelLiftDirectionLocal(ann.points[0], ann.points[1], hostScan, rf);
			string tag = GetProjectionTag(ann.projectionPlane);
			PlaceLabel(GetOrCreateLabel(ann, ref labelIdx), labelAnchor + (liftDir * GetLabelLiftLocal()),
				$"{MeasurementUnits.FormatLengthFromMm(lenMm)}{tag}");
		}

		private void RebuildDistancePolyline(
			RuntimeAnnotation ann, ScanController hostScan, AnatomicalReferenceFrame rf,
			Material lineMat, float mainR,
			ref int rodIdx, ref int labelIdx)
		{
			if (ann.points.Count < 2) return;

			float totalMm = 0f;
			Vector3 lastLocal = Vector3.zero;
			for (int i = 0; i < ann.points.Count - 1; i++)
			{
				Vector3 a = ToHostLocal(ann.points[i], hostScan);
				Vector3 b = ToHostLocal(ann.points[i + 1], hostScan);
				lastLocal = b;

				Vector3 delta = b - a;
				Vector3 projDelta = rf.isValid ? rf.ProjectVectorLocal(delta, ann.projectionPlane) : delta;
				float segMm = MeasurementUnits.RawLocalToMillimeters(projDelta.magnitude);
				ann.segmentLengthsMm.Add(segMm);
				totalMm += segMm;

				PlaceRod(GetOrCreateRod(ann.mainRods, ann.visualsRoot.transform, "MainRod", ref rodIdx), a, b, mainR, lineMat);

				Vector3 segLift = GetLabelLiftDirectionLocal(ann.points[i], ann.points[i + 1], hostScan, rf);
				PlaceLabel(GetOrCreateLabel(ann, ref labelIdx), ((a + b) * 0.5f) + (segLift * GetLabelLiftLocal() * 0.85f),
					MeasurementUnits.FormatLengthFromMm(segMm), scaleFactor: 0.82f);
			}

			ann.totalLengthMm = totalMm;

			// Show overall total length above the last point whenever there are 2+ segments (or while active)
			if (ann.points.Count >= 3 || !ann.isComplete)
			{
				Vector3 endLift = GetPointLiftDirectionLocal(ann.points[^1], hostScan, rf);
				string tag = GetProjectionTag(ann.projectionPlane);
				string statusSuffix = ann.isComplete ? "" : " (snap end to stop)";
				PlaceLabel(GetOrCreateLabel(ann, ref labelIdx), lastLocal + (endLift * GetLabelLiftLocal() * 1.85f),
					$"Total: {MeasurementUnits.FormatLengthFromMm(totalMm)}{tag}{statusSuffix}", scaleFactor: 1.05f);
			}
		}

		private void RebuildDistancePointToPlane(
			RuntimeAnnotation ann, ScanController hostScan, AnatomicalReferenceFrame rf,
			Material lineMat, float mainR,
			ref int rodIdx, ref int labelIdx)
		{
			if (ann.points.Count < 1 || !rf.isValid) return;

			Vector3 p = ToHostLocal(ann.points[0], hostScan);
			float signedRaw = rf.SignedDistanceToPlaneLocal(p, ann.targetPlane);
			Vector3 foot = rf.ProjectPointOntoPlaneLocal(p, ann.targetPlane);

			float signedMm = MeasurementUnits.RawLocalToMillimeters(signedRaw);
			ann.signedDistanceMm = signedMm;
			ann.totalLengthMm = Mathf.Abs(signedMm);
			ann.segmentLengthsMm.Add(ann.totalLengthMm);

			PlaceRod(GetOrCreateRod(ann.mainRods, ann.visualsRoot.transform, "MainRod", ref rodIdx), p, foot, mainR, lineMat);

			// Small plane-foot disk lying flat on the target plane
			if (ann.planeFootDisk == null)
			{
				ann.planeFootDisk = new GameObject("PlaneFootDisk");
				ann.planeFootDisk.transform.SetParent(ann.visualsRoot.transform, false);
				MeshFilter mf = ann.planeFootDisk.AddComponent<MeshFilter>();
				mf.sharedMesh = _resources.SharedDiskMesh;
				MeshRenderer mr = ann.planeFootDisk.AddComponent<MeshRenderer>();
				mr.shadowCastingMode = ShadowCastingMode.Off;
				mr.receiveShadows = false;
			}
			rf.GetPlaneLocal(ann.targetPlane, out _, out Vector3 planeNorm);
			ann.planeFootDisk.SetActive(true);
			ann.planeFootDisk.transform.SetLocalPositionAndRotation(foot, Quaternion.FromToRotation(Vector3.up, planeNorm));
			ann.planeFootDisk.transform.localScale = Vector3.one * (AnalysisVisualResources.GetPointLocalDiameter() * 1.45f);
			if (ann.planeFootDisk.TryGetComponent<MeshRenderer>(out var footMr))
				footMr.sharedMaterial = lineMat;

			Vector3 labelOffset = (p - foot).sqrMagnitude > 1e-6f
				? Vector3.Cross((p - foot).normalized, rf.lateralAxisLocal).sqrMagnitude > 1e-4f
					? rf.lateralAxisLocal
					: rf.anteriorAxisLocal
				: planeNorm;
			string pTag = GetPlaneShortTag(ann.targetPlane);
			PlaceLabel(GetOrCreateLabel(ann, ref labelIdx), ((p + foot) * 0.5f) + (labelOffset.normalized * GetLabelLiftLocal()),
				$"{MeasurementUnits.FormatLengthFromMm(signedMm, includeSign: true)} [{pTag}]");
		}

		private void RebuildAngleTriplePoint(
			RuntimeAnnotation ann, ScanController hostScan, AnatomicalReferenceFrame rf,
			Material lineMat, float mainR,
			ref int rodIdx, ref int labelIdx)
		{
			if (ann.points.Count < 2) return;

			Vector3 p0 = ToHostLocal(ann.points[0], hostScan);
			Vector3 p1 = ToHostLocal(ann.points[1], hostScan); // Vertex
			PlaceRod(GetOrCreateRod(ann.mainRods, ann.visualsRoot.transform, "MainRod", ref rodIdx), p0, p1, mainR, lineMat);

			if (ann.points.Count < 3) return;

			Vector3 p2 = ToHostLocal(ann.points[2], hostScan);
			PlaceRod(GetOrCreateRod(ann.mainRods, ann.visualsRoot.transform, "MainRod", ref rodIdx), p1, p2, mainR, lineMat);

			Vector3 v1 = p0 - p1;
			Vector3 v2 = p2 - p1;
			if (rf.isValid && ann.projectionPlane != ProjectionPlaneMode.None3D)
			{
				v1 = rf.ProjectVectorLocal(v1, ann.projectionPlane);
				v2 = rf.ProjectVectorLocal(v2, ann.projectionPlane);
			}

			if (v1.sqrMagnitude < 1e-8f || v2.sqrMagnitude < 1e-8f) return;

			Vector3 u1 = v1.normalized;
			Vector3 u2 = v2.normalized;
			float rawDeg = Vector3.Angle(u1, u2);
			float suppDeg = Mathf.Clamp(180f - rawDeg, 0f, 180f);
			ann.acuteAngleDegrees = rawDeg;
			ann.obtuseAngleDegrees = suppDeg;
			ann.activeAngleDegrees = ann.useObtuseAngle ? suppDeg : rawDeg;

			float shorterArm = Mathf.Min(Vector3.Distance(p0, p1), Vector3.Distance(p2, p1));
			float arcRadius = Mathf.Min(GetArcRadiusLocal(), shorterArm * 0.48f);
			Vector3 arcDir2 = ann.useObtuseAngle ? -u2 : u2;

			UpdateAngleArcMesh(ann, p1, u1, arcDir2, arcRadius);

			Vector3 bisector = (u1 + arcDir2).sqrMagnitude > 1e-5f
				? (u1 + arcDir2).normalized
				: GetPointLiftDirectionLocal(ann.points[1], hostScan, rf);
			string tag = GetProjectionTag(ann.projectionPlane);
			PlaceLabel(GetOrCreateLabel(ann, ref labelIdx), p1 + (bisector * (arcRadius * 1.35f)),
				$"{MeasurementUnits.FormatAngleFromDegrees(ann.activeAngleDegrees)}{tag}");
		}

		private void RebuildAngleQuadSegment(
			RuntimeAnnotation ann, ScanController hostScan, AnatomicalReferenceFrame rf,
			Material lineMat, float mainR, float helperR,
			ref int rodIdx, ref int helperIdx, ref int labelIdx)
		{
			if (ann.points.Count < 2) return;

			Vector3 a = ToHostLocal(ann.points[0], hostScan);
			Vector3 b = ToHostLocal(ann.points[1], hostScan);
			PlaceRod(GetOrCreateRod(ann.mainRods, ann.visualsRoot.transform, "MainRod", ref rodIdx), a, b, mainR, lineMat);

			if (ann.points.Count < 4) return;

			Vector3 c = ToHostLocal(ann.points[2], hostScan);
			Vector3 d = ToHostLocal(ann.points[3], hostScan);
			PlaceRod(GetOrCreateRod(ann.mainRods, ann.visualsRoot.transform, "MainRod", ref rodIdx), c, d, mainR, lineMat);

			Vector3 d1 = b - a;
			Vector3 d2 = d - c;
			if (rf.isValid && ann.projectionPlane != ProjectionPlaneMode.None3D)
			{
				d1 = rf.ProjectVectorLocal(d1, ann.projectionPlane);
				d2 = rf.ProjectVectorLocal(d2, ann.projectionPlane);
			}
			if (d1.sqrMagnitude < 1e-8f || d2.sqrMagnitude < 1e-8f) return;

			Vector3 u1 = d1.normalized;
			Vector3 u2 = d2.normalized;
			float rawDeg = Vector3.Angle(u1, u2);
			ann.acuteAngleDegrees = Mathf.Min(rawDeg, 180f - rawDeg);
			ann.obtuseAngleDegrees = 180f - ann.acuteAngleDegrees;
			ann.activeAngleDegrees = ann.useObtuseAngle ? ann.obtuseAngleDegrees : ann.acuteAngleDegrees;

			// Compute a visually grounded pivot (closest point between lines if nearby, else midpoint of midpoints)
			Vector3 mid1 = (a + b) * 0.5f;
			Vector3 mid2 = (c + d) * 0.5f;
			Vector3 fallbackPivot = (mid1 + mid2) * 0.5f;
			float maxSpan = Mathf.Max(Vector3.Distance(a, b), Vector3.Distance(c, d), Vector3.Distance(mid1, mid2)) * 1.8f;

			Vector3 pivot = fallbackPivot;
			if (TryClosestMidpointBetweenLines(a, (b - a).normalized, c, (d - c).normalized, out Vector3 linePivot, out Vector3 onL1, out Vector3 onL2) &&
				Vector3.Distance(linePivot, fallbackPivot) <= maxSpan)
			{
				pivot = linePivot;
				// Subtle extension helpers from nearer endpoint of each segment to the intersection pivot
				Vector3 near1 = (Vector3.Distance(a, onL1) < Vector3.Distance(b, onL1)) ? a : b;
				Vector3 near2 = (Vector3.Distance(c, onL2) < Vector3.Distance(d, onL2)) ? c : d;
				if (!IsPointOnSegment(onL1, a, b))
					PlaceRod(GetOrCreateRod(ann.helperRods, ann.visualsRoot.transform, "HelperRod", ref helperIdx), near1, pivot, helperR, _resources.HelperLineMaterial);
				if (!IsPointOnSegment(onL2, c, d))
					PlaceRod(GetOrCreateRod(ann.helperRods, ann.visualsRoot.transform, "HelperRod", ref helperIdx), near2, pivot, helperR, _resources.HelperLineMaterial);
			}

			Vector3 acuteU2 = Vector3.Dot(u1, u2) >= 0f ? u2 : -u2;
			Vector3 arcDir2 = ann.useObtuseAngle ? -acuteU2 : acuteU2;
			float arcRadius = GetArcRadiusLocal();
			UpdateAngleArcMesh(ann, pivot, u1, arcDir2, arcRadius);

			Vector3 bisector = (u1 + arcDir2).sqrMagnitude > 1e-5f
				? (u1 + arcDir2).normalized
				: (rf.isValid ? rf.superiorAxisLocal : Vector3.up);

			bool showDual = Config.Instance == null || Config.Instance.analysisShowDualAngleSupplement;
			string primaryStr = MeasurementUnits.FormatAngleFromDegrees(ann.activeAngleDegrees);
			float secondaryDeg = ann.useObtuseAngle ? ann.acuteAngleDegrees : ann.obtuseAngleDegrees;
			string dualStr = showDual ? $" ({MeasurementUnits.FormatAngleFromDegrees(secondaryDeg)})" : "";
			string tag = GetProjectionTag(ann.projectionPlane);

			PlaceLabel(GetOrCreateLabel(ann, ref labelIdx), pivot + (bisector * (arcRadius * 1.35f)),
				$"{primaryStr}{dualStr}{tag}");
		}

		private void RebuildAngleLineToPlane(
			RuntimeAnnotation ann, ScanController hostScan, AnatomicalReferenceFrame rf,
			Material lineMat, float mainR, float helperR,
			ref int rodIdx, ref int helperIdx, ref int labelIdx)
		{
			if (ann.points.Count < 2 || !rf.isValid) return;

			Vector3 a = ToHostLocal(ann.points[0], hostScan);
			Vector3 b = ToHostLocal(ann.points[1], hostScan);
			PlaceRod(GetOrCreateRod(ann.mainRods, ann.visualsRoot.transform, "MainRod", ref rodIdx), a, b, mainR, lineMat);

			rf.GetPlaneLocal(ann.targetPlane, out _, out Vector3 planeNormal);
			Vector3 d = b - a;
			bool applyExtraProj = ann.projectionPlane != ProjectionPlaneMode.None3D &&
				ToAnatomicalPlane(ann.projectionPlane) != ann.targetPlane;
			if (applyExtraProj)
			{
				d = rf.ProjectVectorLocal(d, ann.projectionPlane);
			}
			if (d.sqrMagnitude < 1e-8f) return;

			Vector3 dNorm = d.normalized;
			float sinTheta = Mathf.Clamp01(Mathf.Abs(Vector3.Dot(dNorm, planeNormal)));
			ann.acuteAngleDegrees = Mathf.Asin(sinTheta) * Mathf.Rad2Deg;
			ann.obtuseAngleDegrees = 180f - ann.acuteAngleDegrees;
			ann.activeAngleDegrees = ann.useObtuseAngle ? ann.obtuseAngleDegrees : ann.acuteAngleDegrees;

			// Shadow projection of B onto the plane parallel to targetPlane passing through A
			Vector3 bShadow = b - (planeNormal * Vector3.Dot(b - a, planeNormal));
			PlaceRod(GetOrCreateRod(ann.helperRods, ann.visualsRoot.transform, "HelperRod", ref helperIdx), a, bShadow, helperR, _resources.HelperLineMaterial);
			PlaceRod(GetOrCreateRod(ann.helperRods, ann.visualsRoot.transform, "HelperRod", ref helperIdx), bShadow, b, helperR, _resources.HelperLineMaterial);

			Vector3 shadowDir = (bShadow - a).sqrMagnitude > 1e-6f
				? (bShadow - a).normalized
				: (Mathf.Abs(Vector3.Dot(planeNormal, rf.anteriorAxisLocal)) < 0.9f ? rf.anteriorAxisLocal : rf.lateralAxisLocal);
			Vector3 arcDir2 = ann.useObtuseAngle ? -shadowDir : shadowDir;

			float segLen = Vector3.Distance(a, b);
			float arcRadius = Mathf.Min(GetArcRadiusLocal(), segLen * 0.55f);
			UpdateAngleArcMesh(ann, a, (b - a).normalized, arcDir2, arcRadius);

			Vector3 bisector = ((b - a).normalized + arcDir2).sqrMagnitude > 1e-5f
				? ((b - a).normalized + arcDir2).normalized
				: planeNormal;
			string pTag = GetPlaneShortTag(ann.targetPlane);
			string extraTag = applyExtraProj ? GetProjectionTag(ann.projectionPlane) : "";
			PlaceLabel(GetOrCreateLabel(ann, ref labelIdx), a + (bisector * (arcRadius * 1.4f)),
				$"{MeasurementUnits.FormatAngleFromDegrees(ann.activeAngleDegrees)} [{pTag}]{extraTag}");
		}

		private void UpdateAngleArcMesh(RuntimeAnnotation ann, Vector3 centerLocal, Vector3 dir1, Vector3 dir2, float radiusLocal)
		{
			if (radiusLocal < 1e-5f) return;

			if (ann.angleArcObj == null)
			{
				ann.angleArcMesh = new Mesh { name = $"AnalysisAngleArc_{ann.id}" };
				ann.angleArcMesh.MarkDynamic();

				ann.angleArcObj = new GameObject("AngleArcFan");
				ann.angleArcObj.transform.SetParent(ann.visualsRoot.transform, false);
				MeshFilter mf = ann.angleArcObj.AddComponent<MeshFilter>();
				mf.sharedMesh = ann.angleArcMesh;
				MeshRenderer mr = ann.angleArcObj.AddComponent<MeshRenderer>();
				mr.sharedMaterial = _resources.AngleArcFillMaterial;
				mr.shadowCastingMode = ShadowCastingMode.Off;
				mr.receiveShadows = false;
			}

			dir1.Normalize();
			dir2.Normalize();
			float totalAngleDeg = Vector3.Angle(dir1, dir2);
			if (totalAngleDeg < 0.1f)
			{
				ann.angleArcObj.SetActive(false);
				return;
			}

			Vector3 rotAxis = Vector3.Cross(dir1, dir2);
			if (rotAxis.sqrMagnitude < 1e-6f)
			{
				rotAxis = Mathf.Abs(Vector3.Dot(dir1, Vector3.up)) < 0.9f ? Vector3.Cross(dir1, Vector3.up) : Vector3.Cross(dir1, Vector3.right);
			}
			rotAxis.Normalize();

			const int segs = 24;
			Vector3[] verts = new Vector3[segs + 2];
			int[] tris = new int[segs * 6];
			verts[0] = Vector3.zero;

			for (int i = 0; i <= segs; i++)
			{
				float frac = i / (float)segs;
				Vector3 d = Quaternion.AngleAxis(totalAngleDeg * frac, rotAxis) * dir1;
				verts[i + 1] = d * radiusLocal;
			}

			int t = 0;
			for (int i = 0; i < segs; i++)
			{
				tris[t++] = 0; tris[t++] = i + 1; tris[t++] = i + 2;
				tris[t++] = 0; tris[t++] = i + 2; tris[t++] = i + 1;
			}

			ann.angleArcMesh.Clear();
			ann.angleArcMesh.SetVertices(verts);
			ann.angleArcMesh.SetTriangles(tris, 0);
			ann.angleArcMesh.RecalculateNormals();
			ann.angleArcMesh.RecalculateBounds();

			ann.angleArcObj.SetActive(true);
			ann.angleArcObj.transform.SetLocalPositionAndRotation(centerLocal, Quaternion.identity);
			ann.angleArcObj.transform.localScale = Vector3.one;
		}

		// =========================================================================
		// POOLED VISUAL HELPERS
		// =========================================================================

		private GameObject GetOrCreateRod(List<GameObject> pool, Transform parent, string prefix, ref int idx)
		{
			while (pool.Count <= idx)
			{
				GameObject rod = new($"{prefix}_{pool.Count}");
				rod.transform.SetParent(parent, false);
				MeshFilter mf = rod.AddComponent<MeshFilter>();
				mf.sharedMesh = _resources.SharedRodMesh;
				MeshRenderer mr = rod.AddComponent<MeshRenderer>();
				mr.shadowCastingMode = ShadowCastingMode.Off;
				mr.receiveShadows = false;
				pool.Add(rod);
			}

			GameObject obj = pool[idx++];
			obj.SetActive(true);
			return obj;
		}

		private static void PlaceRod(GameObject rod, Vector3 aLocal, Vector3 bLocal, float radiusLocal, Material mat)
		{
			if (rod == null) return;
			Vector3 diff = bLocal - aLocal;
			float len = diff.magnitude;
			if (len < 1e-6f)
			{
				rod.SetActive(false);
				return;
			}

			rod.transform.SetLocalPositionAndRotation((aLocal + bLocal) * 0.5f, Quaternion.FromToRotation(Vector3.up, diff / len));
			rod.transform.localScale = new Vector3(radiusLocal, len, radiusLocal);
			if (rod.TryGetComponent<MeshRenderer>(out var mr))
				mr.sharedMaterial = mat;
		}

		private TextMeshPro GetOrCreateLabel(RuntimeAnnotation ann, ref int idx)
		{
			while (ann.labels.Count <= idx)
			{
				GameObject lblObj = new($"AnnLabel_{ann.id}_{ann.labels.Count}");
				lblObj.transform.SetParent(ann.visualsRoot.transform, false);
				lblObj.AddComponent<FdiLabelBillboard>();

				TextMeshPro tmp = lblObj.AddComponent<TextMeshPro>();
				tmp.alignment = TextAlignmentOptions.Center;
				tmp.sortingOrder = 20;
				tmp.textWrappingMode = TextWrappingModes.NoWrap;
				ann.labels.Add(tmp);
			}

			TextMeshPro result = ann.labels[idx++];
			result.gameObject.SetActive(true);
			return result;
		}

		private void PlaceLabel(TextMeshPro tmp, Vector3 localPos, string text, float scaleFactor = 1f)
		{
			if (tmp == null) return;
			tmp.transform.localPosition = localPos;

			bool dirty = tmp.text != text;
			if (dirty) tmp.text = text;

			float baseMm = Config.Instance != null ? Config.Instance.analysisLabelFontSizeMult : 22f;
			float rawFontSize = Mathf.Max(MeasurementUnits.MillimetersToRawLocal(baseMm) * scaleFactor, 0.5f);
			if (!Mathf.Approximately(tmp.fontSize, rawFontSize))
			{
				tmp.fontSize = rawFontSize;
				dirty = true;
			}

			tmp.color = Config.Instance != null ? Config.Instance.fdiNumberTextColor : Color.white;

			Material srcMat = (tmp.font != null && tmp.font.material != null) ? tmp.font.material : tmp.fontSharedMaterial;
			Material runMat = _resources.GetOrCreateLabelRuntimeMaterial(srcMat);
			if (runMat != null && tmp.fontSharedMaterial != runMat)
			{
				tmp.fontSharedMaterial = runMat;
				dirty = true;
			}

			if (dirty)
			{
				tmp.UpdateMeshPadding();
				tmp.ForceMeshUpdate(true, true);
			}
		}

		private static void DeactivateAllPooledVisuals(RuntimeAnnotation ann)
		{
			for (int i = 0; i < ann.mainRods.Count; i++) if (ann.mainRods[i] != null) ann.mainRods[i].SetActive(false);
			for (int i = 0; i < ann.helperRods.Count; i++) if (ann.helperRods[i] != null) ann.helperRods[i].SetActive(false);
			for (int i = 0; i < ann.labels.Count; i++) if (ann.labels[i] != null) ann.labels[i].gameObject.SetActive(false);
			if (ann.planeFootDisk != null) ann.planeFootDisk.SetActive(false);
			if (ann.angleArcObj != null) ann.angleArcObj.SetActive(false);
		}

		private void FinalizeOrDiscardInProgress()
		{
			if (_activeInProgress == null) return;
			if (_activeInProgress.mode == AnalysisToolMode.DistancePolyline && _activeInProgress.points.Count >= 2)
			{
				_activeInProgress.isComplete = true;
				RebuildAnnotation(_activeInProgress);
				_activeInProgress = null;
			}
			else if (!_activeInProgress.isComplete)
			{
				RemoveAnnotation(_activeInProgress);
			}
		}

		private void RemoveAnnotation(RuntimeAnnotation ann)
		{
			if (ann == null) return;
			if (_pulsingPolyline == ann) _pulsingPolyline = null;
			if (_activeInProgress == ann) _activeInProgress = null;
			if (_selected == ann) _selected = null;

			DestroyAnnotationVisuals(ann);
			_annotations.Remove(ann);

			if (_selected == null && _annotations.Count > 0)
				_selected = _annotations[^1];
		}

		private static void DestroyAnnotationVisuals(RuntimeAnnotation ann)
		{
			if (ann == null) return;
			for (int i = 0; i < ann.points.Count; i++)
			{
				if (ann.points[i]?.markObj != null)
					UnityEngine.Object.Destroy(ann.points[i].markObj);
			}
			ann.points.Clear();

			if (ann.angleArcMesh != null)
			{
				UnityEngine.Object.Destroy(ann.angleArcMesh);
				ann.angleArcMesh = null;
			}
			if (ann.visualsRoot != null)
			{
				UnityEngine.Object.Destroy(ann.visualsRoot);
				ann.visualsRoot = null;
			}
			ann.mainRods.Clear();
			ann.helperRods.Clear();
			ann.labels.Clear();
			ann.planeFootDisk = null;
			ann.angleArcObj = null;
		}

		// =========================================================================
		// UTILITY MATH & FORMATTING
		// =========================================================================

		private void CacheScanMatrices()
		{
			if (_upperScan == null) return;
			_lastUpperMatrix = _upperScan.transform.localToWorldMatrix;
			_lastLowerMatrix = _lowerScan != null ? _lowerScan.transform.localToWorldMatrix : Matrix4x4.identity;
			_hasCachedMatrices = true;
		}

		private bool AllPointsOnLowerScan(RuntimeAnnotation ann)
		{
			if (ann.points.Count == 0 || _lowerScan == null) return false;
			for (int i = 0; i < ann.points.Count; i++)
			{
				if (ann.points[i].ownerScan != _lowerScan) return false;
			}
			return true;
		}

		private Vector3 ToUpperLocal(PointAnchor pt)
		{
			if (pt == null) return Vector3.zero;
			if (_upperScan == null || pt.ownerScan == _upperScan) return pt.localPos;
			return _upperScan.transform.InverseTransformPoint(pt.WorldPos);
		}

		private static Vector3 ToHostLocal(PointAnchor pt, ScanController hostScan)
		{
			if (pt == null) return Vector3.zero;
			if (hostScan == null || pt.ownerScan == hostScan) return pt.localPos;
			return hostScan.transform.InverseTransformPoint(pt.WorldPos);
		}

		private static Vector3 GetPointLiftDirectionLocal(PointAnchor pt, ScanController hostScan, AnatomicalReferenceFrame rf)
		{
			Vector3 worldN = pt.WorldNormal;
			Vector3 localN = hostScan != null ? hostScan.transform.InverseTransformDirection(worldN).normalized : worldN;
			return localN.sqrMagnitude > 1e-4f ? localN : (rf.isValid ? rf.superiorAxisLocal : Vector3.up);
		}

		private static Vector3 GetLabelLiftDirectionLocal(PointAnchor a, PointAnchor b, ScanController hostScan, AnatomicalReferenceFrame rf)
		{
			Vector3 avgWorldN = a.WorldNormal + b.WorldNormal;
			Vector3 localN = hostScan != null ? hostScan.transform.InverseTransformDirection(avgWorldN) : avgWorldN;
			return localN.sqrMagnitude > 1e-4f ? localN.normalized : (rf.isValid ? rf.superiorAxisLocal : Vector3.up);
		}

		private static float GetLabelLiftLocal()
		{
			return MeasurementUnits.MillimetersToRawLocal(2.2f);
		}

		private static float GetArcRadiusLocal()
		{
			float mm = Config.Instance != null ? Config.Instance.analysisAngleArcRadiusMm : 3.5f;
			return MeasurementUnits.MillimetersToRawLocal(Mathf.Max(0.5f, mm));
		}

		private static bool TryClosestMidpointBetweenLines(
			Vector3 p1, Vector3 d1, Vector3 p2, Vector3 d2,
			out Vector3 midpoint, out Vector3 closestOn1, out Vector3 closestOn2)
		{
			midpoint = Vector3.zero;
			closestOn1 = p1;
			closestOn2 = p2;

			Vector3 r = p1 - p2;
			float a = Vector3.Dot(d1, d1);
			float e = Vector3.Dot(d2, d2);
			float b = Vector3.Dot(d1, d2);
			float denom = (a * e) - (b * b);
			if (Mathf.Abs(denom) < 1e-5f) return false;

			float c = Vector3.Dot(d1, r);
			float f = Vector3.Dot(d2, r);
			float s = (b * f - c * e) / denom;
			float t = (a * f - b * c) / denom;

			closestOn1 = p1 + (d1 * s);
			closestOn2 = p2 + (d2 * t);
			midpoint = (closestOn1 + closestOn2) * 0.5f;
			return true;
		}

		private static bool IsPointOnSegment(Vector3 pt, Vector3 a, Vector3 b)
		{
			Vector3 ab = b - a;
			float lenSq = ab.sqrMagnitude;
			if (lenSq < 1e-8f) return true;
			float t = Vector3.Dot(pt - a, ab) / lenSq;
			return t >= 0f && t <= 1f;
		}

		private RuntimeAnnotation FindById(string id)
		{
			if (string.IsNullOrEmpty(id)) return null;
			for (int i = 0; i < _annotations.Count; i++)
			{
				if (_annotations[i].id == id) return _annotations[i];
			}
			return null;
		}

		private RuntimeAnnotation FindLastAngle()
		{
			for (int i = _annotations.Count - 1; i >= 0; i--)
			{
				if (_annotations[i].isAngle) return _annotations[i];
			}
			return null;
		}

		public static bool IsAnnotationTool(AnalysisToolMode mode)
		{
			return mode == AnalysisToolMode.DistancePair
				|| mode == AnalysisToolMode.DistancePolyline
				|| mode == AnalysisToolMode.DistancePointToPlane
				|| mode == AnalysisToolMode.AngleTriplePoint
				|| mode == AnalysisToolMode.AngleQuadSegment
				|| mode == AnalysisToolMode.AngleLineToPlane;
		}

		private static int GetRequiredPointCount(AnalysisToolMode mode)
		{
			return mode switch
			{
				AnalysisToolMode.DistancePair         => 2,
				AnalysisToolMode.DistancePolyline     => 0, // open-ended until stopped
				AnalysisToolMode.DistancePointToPlane => 1,
				AnalysisToolMode.AngleTriplePoint     => 3,
				AnalysisToolMode.AngleQuadSegment     => 4,
				AnalysisToolMode.AngleLineToPlane     => 2,
				_                                     => 0
			};
		}

		private static AnatomicalPlane ToAnatomicalPlane(ProjectionPlaneMode mode)
		{
			return mode switch
			{
				ProjectionPlaneMode.Sagittal => AnatomicalPlane.Sagittal,
				ProjectionPlaneMode.Frontal  => AnatomicalPlane.Frontal,
				_                            => AnatomicalPlane.Occlusal
			};
		}

		private static string GetProjectionTag(ProjectionPlaneMode mode)
		{
			return mode switch
			{
				ProjectionPlaneMode.Occlusal => " [Occl]",
				ProjectionPlaneMode.Sagittal => " [Sag]",
				ProjectionPlaneMode.Frontal  => " [Frnt]",
				_                            => ""
			};
		}

		private static string GetPlaneShortTag(AnatomicalPlane plane)
		{
			return plane switch
			{
				AnatomicalPlane.Sagittal => "Sag",
				AnatomicalPlane.Frontal  => "Frnt",
				_                        => "Occl"
			};
		}

		private static string BuildPrimaryValueText(RuntimeAnnotation ann)
		{
			if (ann.mode == AnalysisToolMode.DistancePointToPlane)
				return MeasurementUnits.FormatLengthFromMm(ann.signedDistanceMm, includeSign: true);
			if (!ann.isAngle)
				return MeasurementUnits.FormatLengthFromMm(ann.totalLengthMm);
			return MeasurementUnits.FormatAngleFromDegrees(ann.activeAngleDegrees);
		}

		private static string BuildSummaryLine(RuntimeAnnotation ann)
		{
			return $"{ann.displayName}: {BuildPrimaryValueText(ann)}";
		}

		private static string BuildPlacementFeedback(RuntimeAnnotation ann)
		{
			if (ann.isComplete)
			{
				return $"{ann.displayName}: {BuildPrimaryValueText(ann)}";
			}

			int req = GetRequiredPointCount(ann.mode);
			if (ann.mode == AnalysisToolMode.DistancePolyline)
			{
				return ann.points.Count >= 2
					? $"{ann.displayName} ({ann.points.Count} pts): {MeasurementUnits.FormatLengthFromMm(ann.totalLengthMm)}.\nClick last point again or press Stop to finish."
					: $"{ann.displayName}: Point 1 placed. Continue placing points.";
			}

			return $"{ann.displayName}: Point {ann.points.Count}/{req} placed.";
		}
	}
}
