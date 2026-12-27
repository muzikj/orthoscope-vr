using System;
using System.Collections.Generic;
using System.Globalization;
using ScanModule.Segmentation;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace ScanModule.Analysis
{
	/// <summary>
	/// Owns the Incisor 2D Cross-Section + Overjet/Overbite clinical workflow.
	/// Stores independent plane offsets and Overjet/Overbite pairs for each upper incisor (11, 12, 21, 22),
	/// runs asynchronous mesh slicing, renders the synced 3D slicing plane + manipulation handle + right-triangle
	/// legs on the casts, and synchronizes live edits between the 3D scan and the 2D Cross-Section VR panel.
	/// </summary>
	public sealed class OverjetOverbiteController : IDisposable
	{
		public static readonly int[] SupportedIncisors = { 12, 11, 21, 22 };
		public static readonly int[] PreferredDefaultOrder = { 21, 11, 22, 12 };

		private sealed class IncisorState
		{
			public int fdi;
			public bool isRotatedPerpendicularToMd;
			public float slideOffsetMm;
			public float yawOffsetDegrees;
			public readonly OverjetOverbiteMeasurementPair overjet = new();
			public readonly OverjetOverbiteMeasurementPair overbite = new();
		}

		private readonly AnalysisVisualResources _resources;
		private readonly CrossSectionSlicer _slicer = new();
		private readonly Dictionary<int, IncisorState> _states = new();

		private ScanController _upperScan;
		private ScanController _lowerScan;

		private int _activeIncisorFdi = 21;
		private bool _isOverbiteMode = false;
		private CrossSectionPlaneManipulationMode _planeMode = CrossSectionPlaneManipulationMode.Locked;
		private bool _is2DPanelDragging = false;

		private CrossSectionPlaneFrame _currentPlaneFrame;
		private CrossSectionSliceResult _latestSlice;
		private int _sliceRequestVersion = 0;
		private bool _isSlicing = false;
		private bool _resliceQueued = false;

		private Matrix4x4 _lastUpperMatrix;
		private Matrix4x4 _lastLowerMatrix;
		private bool _hasCachedMatrices;

		// 3D Scene Visuals (owned & destroyed cleanly)
		private GameObject _rootObj;
		private GameObject _slicePlaneObj;
		private GameObject _planeHandleObj;
		private Mesh _sliceQuadMesh;
		private Material _slicePlaneMat;
		private Material _planeHandleIdleMat;
		private Material _planeHandleActiveMat;
		private bool _planeHandleHovered;
		private bool _planeHandleDragging;

		private GameObject _upperPointObj;
		private GameObject _lowerPointObj;
		private GameObject _horizLegRod;
		private GameObject _vertLegRod;
		private GameObject _hypoLegRod;
		private TextMeshPro _horizLabel;
		private TextMeshPro _vertLabel;
		private TextMeshPro _hypoLabel;

		private Material _upperPtMat;
		private Material _lowerPtMat;
		private Material _criticalLegMat;
		private Material _secondaryLegMat;
		private Material _hypoLegMat;

		// Handle drag anchor state
		private Vector3 _dragStartHandleWorld;
		private Vector3 _dragStartSlideAxisWorld;
		private Vector3 _dragStartOriginWorld;
		private Vector3 _dragStartSuperiorWorld;
		private float _dragStartSlideMm;
		private float _dragStartYawDeg;
		private Vector3 _dragStartRadialDir;

		public event Action OnCrossSectionDataChanged;

		public int ActiveIncisorFdi => _activeIncisorFdi;
		public bool IsOverbiteMode => _isOverbiteMode;
		public CrossSectionPlaneManipulationMode PlaneManipulationMode => _planeMode;
		public CrossSectionPlaneFrame CurrentPlaneFrame => _currentPlaneFrame;
		public CrossSectionSliceResult LatestSlice => _latestSlice;
		public bool IsSlicing => _isSlicing;
		public bool Is2DPanelDragging
		{
			get => _is2DPanelDragging;
			set => _is2DPanelDragging = value;
		}
		public GameObject LastPlacedMarkObj { get; private set; }
		public GameObject PlaneHandleObject => _planeHandleObj;
		public bool IsPlaneHandleInteractive =>
			_planeMode != CrossSectionPlaneManipulationMode.Locked &&
			_planeHandleObj != null &&
			_planeHandleObj.activeInHierarchy;

		public OverjetOverbiteController(AnalysisVisualResources resources)
		{
			_resources = resources ?? throw new ArgumentNullException(nameof(resources));
		}

		public static bool IsSupportedIncisor(int fdi) => fdi == 11 || fdi == 12 || fdi == 21 || fdi == 22;
		public static bool IsCentralIncisor(int fdi) => fdi == 11 || fdi == 21;
		public static bool IsOverjetOrOverbiteTool(AnalysisToolMode mode) =>
			mode == AnalysisToolMode.Overjet || mode == AnalysisToolMode.Overbite;

		public void SetActiveScans(ScanController upperScan, ScanController lowerScan)
		{
			if (_upperScan != upperScan || _lowerScan != lowerScan)
			{
				ClearAll();
				_upperScan = upperScan;
				_lowerScan = lowerScan;
				_hasCachedMatrices = false;
				_slicer.InvalidateCache();
				InitializeIncisorStates();
			}

			_resources.EnsureInitialized();
		}

		private void InitializeIncisorStates()
		{
			_states.Clear();
			for (int i = 0; i < SupportedIncisors.Length; i++)
			{
				int fdi = SupportedIncisors[i];
				_states[fdi] = new IncisorState
				{
					fdi = fdi,
					isRotatedPerpendicularToMd = !IsCentralIncisor(fdi), // Implicit: non-rotated on centrals (11/21), rotated on laterals (12/22)
					slideOffsetMm = 0f,
					yawOffsetDegrees = 0f
				};
			}

			// Pick first available marked incisor in preferred clinical order
			for (int i = 0; i < PreferredDefaultOrder.Length; i++)
			{
				if (HasMarkedIncisorPair(PreferredDefaultOrder[i]))
				{
					_activeIncisorFdi = PreferredDefaultOrder[i];
					break;
				}
			}
		}

		public bool HasMarkedIncisorPair(int fdi)
		{
			if (_upperScan == null || !IsSupportedIncisor(fdi)) return false;
			return _upperScan.TeethData != null &&
				_upperScan.TeethData.TryGetValue(fdi, out ToothData t) &&
				t != null &&
				t.status != ToothStatus.Missing &&
				t.HasWidthPair;
		}

		public OverjetOverbiteMeasurementPair GetActivePair()
		{
			if (!_states.TryGetValue(_activeIncisorFdi, out IncisorState st)) return null;
			return _isOverbiteMode ? st.overbite : st.overjet;
		}

		public bool GetActiveIncisorPlaneInfo(out bool isRotatedPerpMd, out float slideMm, out float yawDeg)
		{
			if (_states.TryGetValue(_activeIncisorFdi, out IncisorState st))
			{
				isRotatedPerpMd = st.isRotatedPerpendicularToMd;
				slideMm = st.slideOffsetMm;
				yawDeg = st.yawOffsetDegrees;
				return true;
			}
			isRotatedPerpMd = false;
			slideMm = 0f;
			yawDeg = 0f;
			return false;
		}

		public void OnToolModeChanged(AnalysisToolMode mode, bool isAnalysisActive)
		{
			if (!isAnalysisActive || !IsOverjetOrOverbiteTool(mode))
			{
				SetVisualsVisible(false);
				_planeHandleHovered = false;
				_planeHandleDragging = false;
				return;
			}

			_isOverbiteMode = (mode == AnalysisToolMode.Overbite);

			// Ensure active incisor has a valid width pair
			if (!HasMarkedIncisorPair(_activeIncisorFdi))
			{
				for (int i = 0; i < PreferredDefaultOrder.Length; i++)
				{
					if (HasMarkedIncisorPair(PreferredDefaultOrder[i]))
					{
						_activeIncisorFdi = PreferredDefaultOrder[i];
						break;
					}
				}
			}

			RecomputePlaneAndTriggerSlice(forceMeshRefresh: true);
			Refresh3DVisuals();
			OnCrossSectionDataChanged?.Invoke();
		}

		public bool SelectIncisor(int fdi, out string message)
		{
			message = null;
			if (!IsSupportedIncisor(fdi))
			{
				message = $"Incisor {fdi} is not supported for Overjet/Overbite (choose 11, 12, 21, or 22).";
				return false;
			}

			if (!HasMarkedIncisorPair(fdi))
			{
				message = $"Blocked: Upper tooth {fdi} is missing or has no Stage 1 Mesial/Distal width pair.";
				return false;
			}

			_activeIncisorFdi = fdi;
			RecomputePlaneAndTriggerSlice(forceMeshRefresh: false);
			Refresh3DVisuals();
			OnCrossSectionDataChanged?.Invoke();

			string modeName = _isOverbiteMode ? "Overbite" : "Overjet";
			string orient = _states[fdi].isRotatedPerpendicularToMd ? "Perp to M-D" : "Sagittal Parallel";
			message = $"{modeName} -> Tooth {fdi} ({GetIncisorShortName(fdi)}, {orient}).";
			return true;
		}

		public void SetPlaneManipulationMode(CrossSectionPlaneManipulationMode mode, out string message)
		{
			_planeMode = mode;
			_planeHandleHovered = false;
			_planeHandleDragging = false;
			Refresh3DVisuals();
			OnCrossSectionDataChanged?.Invoke();

			message = mode switch
			{
				CrossSectionPlaneManipulationMode.SlideMesialDistal =>
					"Slice Plane UNLOCKED: Slide along Mesial-Distal axis (rotation locked). Drag plane handle with Trigger (N).",
				CrossSectionPlaneManipulationMode.RotateAroundOcclusalNormal =>
					"Slice Plane UNLOCKED: Rotate around vertical axis (position locked). Drag plane handle with Trigger (N).",
				_ => "Slice Plane LOCKED."
			};
		}

		public void TogglePerpendicularToMesialDistal(out string message)
		{
			message = null;
			if (!_states.TryGetValue(_activeIncisorFdi, out IncisorState st)) return;

			st.isRotatedPerpendicularToMd = !st.isRotatedPerpendicularToMd;
			st.yawOffsetDegrees = 0f; // Reset manual yaw delta when switching base orientation
			RecomputePlaneAndTriggerSlice(forceMeshRefresh: false);
			Refresh3DVisuals();
			OnCrossSectionDataChanged?.Invoke();

			string label = st.isRotatedPerpendicularToMd
				? "Perpendicular to Mesial-Distal (rotated around Occlusal normal)"
				: "Parallel to Sagittal Plane (non-rotated)";
			message = $"Tooth {_activeIncisorFdi} slice plane -> {label}.";
		}

		public void ResetActivePlaneToDefault(out string message)
		{
			message = null;
			if (!_states.TryGetValue(_activeIncisorFdi, out IncisorState st)) return;

			st.isRotatedPerpendicularToMd = !IsCentralIncisor(_activeIncisorFdi);
			st.slideOffsetMm = 0f;
			st.yawOffsetDegrees = 0f;
			_planeMode = CrossSectionPlaneManipulationMode.Locked;

			RecomputePlaneAndTriggerSlice(forceMeshRefresh: false);
			Refresh3DVisuals();
			OnCrossSectionDataChanged?.Invoke();

			message = $"Reset Tooth {_activeIncisorFdi} slice plane to default & locked.";
		}

		public void NudgeSlideMm(float deltaMm)
		{
			if (!_states.TryGetValue(_activeIncisorFdi, out IncisorState st)) return;
			float maxSlide = Config.Instance != null ? Config.Instance.crossSectionMaxSlideOffsetMm : 12f;
			st.slideOffsetMm = Mathf.Clamp(st.slideOffsetMm + deltaMm, -maxSlide, maxSlide);
			RecomputePlaneAndTriggerSlice(forceMeshRefresh: false);
			Refresh3DVisuals();
			OnCrossSectionDataChanged?.Invoke();
		}

		public void NudgeRotateDegrees(float deltaDegrees)
		{
			if (!_states.TryGetValue(_activeIncisorFdi, out IncisorState st)) return;
			float maxYaw = Config.Instance != null ? Config.Instance.crossSectionMaxYawDegrees : 75f;
			st.yawOffsetDegrees = Mathf.Clamp(st.yawOffsetDegrees + deltaDegrees, -maxYaw, maxYaw);
			RecomputePlaneAndTriggerSlice(forceMeshRefresh: false);
			Refresh3DVisuals();
			OnCrossSectionDataChanged?.Invoke();
		}

		// =========================================================================
		// 3D SLICE PLANE HANDLE INTERACTION (AnnotationXRMarker API)
		// =========================================================================

		public bool TryRaycastPlaneHandle(Vector3 rayOrigin, Vector3 rayDir, float maxDist, out float bestDist)
		{
			bestDist = float.MaxValue;
			if (!IsPlaneHandleInteractive || _planeHandleObj == null) return false;

			Vector3 dir = rayDir.normalized;
			Vector3 center = _planeHandleObj.transform.position;
			float radius = Mathf.Max(_planeHandleObj.transform.lossyScale.x * 1.15f, 0.008f);

			Vector3 oc = center - rayOrigin;
			float proj = Vector3.Dot(oc, dir);
			if (proj < 0f || proj > maxDist) return false;

			float perpSq = oc.sqrMagnitude - (proj * proj);
			if (perpSq <= radius * radius)
			{
				bestDist = proj;
				return true;
			}
			return false;
		}

		public void SetPlaneHandleHovered(bool hovered)
		{
			if (_planeHandleHovered == hovered) return;
			_planeHandleHovered = hovered;
			RefreshPlaneHandleAppearance();
		}

		public void BeginPlaneHandleDrag(Vector3 pointerTargetWorld)
		{
			if (!IsPlaneHandleInteractive || _upperScan == null || !_states.TryGetValue(_activeIncisorFdi, out IncisorState st))
				return;

			_planeHandleDragging = true;
			_dragStartHandleWorld = _planeHandleObj.transform.position;
			_dragStartSlideAxisWorld = _upperScan.transform.TransformDirection(_currentPlaneFrame.slideAxisLocal).normalized;
			_dragStartOriginWorld = _upperScan.transform.TransformPoint(_currentPlaneFrame.originLocal);
			_dragStartSuperiorWorld = _upperScan.transform.TransformDirection(_currentPlaneFrame.superiorAxisLocal).normalized;
			_dragStartSlideMm = st.slideOffsetMm;
			_dragStartYawDeg = st.yawOffsetDegrees;

			Vector3 radial = Vector3.ProjectOnPlane(pointerTargetWorld - _dragStartOriginWorld, _dragStartSuperiorWorld);
			_dragStartRadialDir = radial.sqrMagnitude > 1e-6f
				? radial.normalized
				: _upperScan.transform.TransformDirection(_currentPlaneFrame.anteriorAxisLocal).normalized;

			RefreshPlaneHandleAppearance();
		}

		public void DragPlaneHandleTowardWorldPoint(Vector3 targetWorldPos)
		{
			if (!_planeHandleDragging || _upperScan == null || !_states.TryGetValue(_activeIncisorFdi, out IncisorState st))
				return;

			if (_planeMode == CrossSectionPlaneManipulationMode.SlideMesialDistal)
			{
				float worldDelta = Vector3.Dot(targetWorldPos - _dragStartHandleWorld, _dragStartSlideAxisWorld);
				float lossyS = Mathf.Max(_upperScan.transform.lossyScale.x, 1e-6f);
				float rawLocalDelta = worldDelta / lossyS;
				float deltaMm = MeasurementUnits.RawLocalToMillimeters(rawLocalDelta);

				float maxSlide = Config.Instance != null ? Config.Instance.crossSectionMaxSlideOffsetMm : 12f;
				st.slideOffsetMm = Mathf.Clamp(_dragStartSlideMm + deltaMm, -maxSlide, maxSlide);
			}
			else if (_planeMode == CrossSectionPlaneManipulationMode.RotateAroundOcclusalNormal)
			{
				Vector3 curRadial = Vector3.ProjectOnPlane(targetWorldPos - _dragStartOriginWorld, _dragStartSuperiorWorld);
				if (curRadial.sqrMagnitude > 1e-6f)
				{
					float signedAngle = Vector3.SignedAngle(_dragStartRadialDir, curRadial.normalized, _dragStartSuperiorWorld);
					float maxYaw = Config.Instance != null ? Config.Instance.crossSectionMaxYawDegrees : 75f;
					st.yawOffsetDegrees = Mathf.Clamp(_dragStartYawDeg + signedAngle, -maxYaw, maxYaw);
				}
			}

			RecomputePlaneAndTriggerSlice(forceMeshRefresh: false);
			Refresh3DVisuals();
			OnCrossSectionDataChanged?.Invoke();
		}

		public void EndPlaneHandleDrag()
		{
			if (!_planeHandleDragging) return;
			_planeHandleDragging = false;
			RefreshPlaneHandleAppearance();
			OnCrossSectionDataChanged?.Invoke();
		}

		// =========================================================================
		// POINT PLACEMENT & SYNCED 3D <-> 2D EDITING
		// =========================================================================

		public void Handle3DPointerTrigger(ScanController hitScan, Vector3 worldPos, out string feedbackMessage)
		{
			feedbackMessage = null;
			LastPlacedMarkObj = null;

			if (_upperScan == null || _lowerScan == null || hitScan == null || !_currentPlaneFrame.isValid)
				return;

			if (!ValidateJawConsistency(out string jawErr))
			{
				feedbackMessage = jawErr;
				return;
			}

			OverjetOverbiteMeasurementPair pair = GetActivePair();
			if (pair == null) return;

			bool placingUpper = !pair.hasUpperPoint;
			if (pair.hasUpperPoint && pair.hasLowerPoint)
			{
				// Both already placed: update whichever jaw the user clicked on
				placingUpper = (hitScan == _upperScan);
			}

			bool restrictJaw = Config.Instance == null || Config.Instance.analysisRestrictToValidJaw;
			if (restrictJaw)
			{
				if (placingUpper && hitScan != _upperScan)
				{
					feedbackMessage = $"Step 1/2: Mark the UPPER Incisor {_activeIncisorFdi} edge on the Upper cast.";
					return;
				}
				if (!placingUpper && hitScan != _lowerScan)
				{
					string targetDesc = _isOverbiteMode ? "lower incisal edge" : "lower incisor labial surface";
					feedbackMessage = $"Step 2/2: Mark the {targetDesc} on the Lower cast.";
					return;
				}
			}

			Vector3 upperLocal = _upperScan.transform.InverseTransformPoint(worldPos);
			Vector3 snappedLocal = SnapUpperLocalToActiveSlice(upperLocal, placingUpper);

			SetPointInternal(pair, placingUpper, snappedLocal);
			LastPlacedMarkObj = placingUpper ? _upperPointObj : _lowerPointObj;

			Refresh3DVisuals();
			OnCrossSectionDataChanged?.Invoke();
			feedbackMessage = BuildPairFeedback(pair);
		}

		public void Handle2DPanelClickOrDrag(Vector2 click2DMm, bool isDrag, bool dragIsUpper, out bool resolvedIsUpper, out string feedbackMessage)
		{
			feedbackMessage = null;
			resolvedIsUpper = dragIsUpper;

			if (_upperScan == null || _lowerScan == null || !_currentPlaneFrame.isValid)
				return;

			if (!ValidateJawConsistency(out string jawErr))
			{
				feedbackMessage = jawErr;
				return;
			}

			OverjetOverbiteMeasurementPair pair = GetActivePair();
			if (pair == null) return;

			if (!isDrag)
			{
				if (!pair.hasUpperPoint)
				{
					resolvedIsUpper = true;
				}
				else if (!pair.hasLowerPoint)
				{
					resolvedIsUpper = false;
				}
				else
				{
					// Both exist: pick whichever outline is closer to the click
					float dU = float.MaxValue, dL = float.MaxValue;
					if (_latestSlice != null)
					{
						_latestSlice.TrySnapToNearestOutline(click2DMm, true, out _, out _, out dU);
						_latestSlice.TrySnapToNearestOutline(click2DMm, false, out _, out _, out dL);
					}
					resolvedIsUpper = dU <= dL;
				}
			}

			Vector3 snappedUpperLocal;
			if (_latestSlice != null &&
				_latestSlice.TrySnapToNearestOutline(click2DMm, resolvedIsUpper, out _, out Vector3 outlineLocal, out _))
			{
				snappedUpperLocal = outlineLocal;
			}
			else
			{
				snappedUpperLocal = _currentPlaneFrame.Mm2DToUpperLocal(click2DMm);
			}

			SetPointInternal(pair, resolvedIsUpper, snappedUpperLocal);
			Refresh3DVisuals();
			OnCrossSectionDataChanged?.Invoke();

			if (!isDrag)
				feedbackMessage = BuildPairFeedback(pair);
		}

		public bool TryRaycast3DPoint(
			Vector3 rayOrigin,
			Vector3 rayDir,
			float maxDist,
			out bool isUpperPoint,
			out float bestDist,
			out float bestPerpSq,
			out GameObject bestMarkObj)
		{
			bool foundUpper = true;
			float foundDist = float.MaxValue;
			float foundPerpSq = float.MaxValue;
			GameObject foundMarkObj = null;
			bool found = false;

			if (!_is2DPanelDragging) // 2D panel always takes priority during dual-hand collision
			{
				Vector3 dir = rayDir.normalized;
				float hoverMult = Config.Instance != null ? Config.Instance.pointHoverThresholdMult : 0.85f;

				void CheckMark(GameObject obj, bool upperFlag)
				{
					if (obj == null || !obj.activeInHierarchy) return;
					Vector3 center = obj.transform.position;
					float hitRadius = Mathf.Max(obj.transform.lossyScale.x * hoverMult, 0.0005f);
					Vector3 oc = center - rayOrigin;
					float proj = Vector3.Dot(oc, dir);
					if (proj < 0f || proj > maxDist) return;

					float perpSq = oc.sqrMagnitude - (proj * proj);
					if (perpSq <= hitRadius * hitRadius)
					{
						bool isBetter = !found || (Mathf.Abs(proj - foundDist) < 0.025f ? perpSq < foundPerpSq : proj < foundDist);
						if (isBetter)
						{
							found = true;
							foundUpper = upperFlag;
							foundDist = proj;
							foundPerpSq = perpSq;
							foundMarkObj = obj;
						}
					}
				}

				CheckMark(_upperPointObj, true);
				CheckMark(_lowerPointObj, false);
			}

			isUpperPoint = foundUpper;
			bestDist = foundDist;
			bestPerpSq = foundPerpSq;
			bestMarkObj = foundMarkObj;
			return found;
		}

		public void Move3DPoint(bool isUpperPoint, Vector3 worldPos)
		{
			if (_is2DPanelDragging || _upperScan == null || !_currentPlaneFrame.isValid) return;

			OverjetOverbiteMeasurementPair pair = GetActivePair();
			if (pair == null) return;

			Vector3 upperLocal = _upperScan.transform.InverseTransformPoint(worldPos);
			Vector3 snappedLocal = SnapUpperLocalToActiveSlice(upperLocal, isUpperPoint);

			SetPointInternal(pair, isUpperPoint, snappedLocal);
			Refresh3DVisuals();
			OnCrossSectionDataChanged?.Invoke();
		}

		public string EndMove3DPoint()
		{
			OverjetOverbiteMeasurementPair pair = GetActivePair();
			Refresh3DVisuals();
			OnCrossSectionDataChanged?.Invoke();
			return pair != null ? BuildPairFeedback(pair) : null;
		}

		public bool UndoLastPoint(out string message)
		{
			message = null;
			OverjetOverbiteMeasurementPair pair = GetActivePair();
			if (pair == null) return false;

			string modeName = _isOverbiteMode ? "Overbite" : "Overjet";
			if (pair.hasLowerPoint)
			{
				pair.hasLowerPoint = false;
				RecalculatePairMetrics(pair, _isOverbiteMode);
				Refresh3DVisuals();
				OnCrossSectionDataChanged?.Invoke();
				message = $"Undid Lower point on {modeName} (Tooth {_activeIncisorFdi}).";
				return true;
			}
			if (pair.hasUpperPoint)
			{
				pair.hasUpperPoint = false;
				RecalculatePairMetrics(pair, _isOverbiteMode);
				Refresh3DVisuals();
				OnCrossSectionDataChanged?.Invoke();
				message = $"Undid Upper point on {modeName} (Tooth {_activeIncisorFdi}).";
				return true;
			}

			message = $"No points placed yet on {modeName} (Tooth {_activeIncisorFdi}).";
			return false;
		}

		public void ClearCurrentModePoints(out string message)
		{
			OverjetOverbiteMeasurementPair pair = GetActivePair();
			string modeName = _isOverbiteMode ? "Overbite" : "Overjet";
			if (pair != null)
			{
				pair.hasUpperPoint = false;
				pair.hasLowerPoint = false;
				RecalculatePairMetrics(pair, _isOverbiteMode);
			}
			Refresh3DVisuals();
			OnCrossSectionDataChanged?.Invoke();
			message = $"Cleared {modeName} points for Tooth {_activeIncisorFdi}.";
		}

		public void RefreshIfScansMoved(bool isToolActive)
		{
			if (!isToolActive || _upperScan == null || _lowerScan == null) return;

			Matrix4x4 uMat = _upperScan.transform.localToWorldMatrix;
			Matrix4x4 lMat = _lowerScan.transform.localToWorldMatrix;
			if (_hasCachedMatrices && uMat == _lastUpperMatrix && lMat == _lastLowerMatrix)
				return;

			_lastUpperMatrix = uMat;
			_lastLowerMatrix = lMat;
			_hasCachedMatrices = true;

			// If casts moved relative to each other (e.g., snapped back to occlusion), refresh slice
			RecomputePlaneAndTriggerSlice(forceMeshRefresh: true);
			Refresh3DVisuals();
		}

		public void RefreshAllVisuals(bool isToolActive)
		{
			_resources.EnsureInitialized();
			RefreshMaterialsFromConfig();
			RecalculateAllStoredPairs();

			if (isToolActive)
			{
				RecomputePlaneAndTriggerSlice(forceMeshRefresh: false);
				Refresh3DVisuals();
			}
			else
			{
				SetVisualsVisible(false);
			}

			OnCrossSectionDataChanged?.Invoke();
		}

		public void SyncToReport(OrthodonticAnalysisReport report)
		{
			if (report == null) return;
			report.overjetOverbite.Clear();

			for (int i = 0; i < SupportedIncisors.Length; i++)
			{
				int fdi = SupportedIncisors[i];
				if (!_states.TryGetValue(fdi, out IncisorState st)) continue;

				bool hasAnyData = st.overjet.hasUpperPoint || st.overjet.hasLowerPoint ||
					st.overbite.hasUpperPoint || st.overbite.hasLowerPoint;
				if (!hasAnyData) continue;

				report.overjetOverbite.Add(new OverjetOverbiteEntry
				{
					incisorFdi = st.fdi,
					planeSlideOffsetMm = st.slideOffsetMm,
					planeYawOffsetDegrees = st.yawOffsetDegrees,
					isRotatedPerpendicularToMesialDistal = st.isRotatedPerpendicularToMd,
					overjet = ClonePair(st.overjet),
					overbite = ClonePair(st.overbite)
				});
			}
		}

		public void ClearAll()
		{
			_states.Clear();
			_latestSlice = null;
			_currentPlaneFrame = default;
			_planeMode = CrossSectionPlaneManipulationMode.Locked;
			_is2DPanelDragging = false;
			_planeHandleHovered = false;
			_planeHandleDragging = false;
			LastPlacedMarkObj = null;

			if (_rootObj != null)
			{
				UnityEngine.Object.Destroy(_rootObj);
				_rootObj = null;
			}
			_slicePlaneObj = null;
			_planeHandleObj = null;
			_upperPointObj = null;
			_lowerPointObj = null;
			_horizLegRod = null;
			_vertLegRod = null;
			_hypoLegRod = null;
			_horizLabel = null;
			_vertLabel = null;
			_hypoLabel = null;
		}

		public void Dispose()
		{
			ClearAll();
			_slicer.InvalidateCache();

			DestroyObj(ref _sliceQuadMesh);
			DestroyObj(ref _slicePlaneMat);
			DestroyObj(ref _planeHandleIdleMat);
			DestroyObj(ref _planeHandleActiveMat);
			DestroyObj(ref _upperPtMat);
			DestroyObj(ref _lowerPtMat);
			DestroyObj(ref _criticalLegMat);
			DestroyObj(ref _secondaryLegMat);
			DestroyObj(ref _hypoLegMat);

			_upperScan = null;
			_lowerScan = null;
		}

		// =========================================================================
		// PLANE MATH & ASYNC SLICING
		// =========================================================================

		private CrossSectionPlaneFrame BuildPlaneFrameForState(IncisorState st)
		{
			if (st == null || _upperScan == null || !_upperScan.ReferenceFrame.isValid)
				return default;

			AnatomicalReferenceFrame rf = _upperScan.ReferenceFrame;
			Vector3 superior = rf.superiorAxisLocal.normalized;
			Vector3 baseAnterior = rf.anteriorAxisLocal.normalized;
			Vector3 baseLateral = rf.lateralAxisLocal.normalized;

			Vector3 toothCenterLocal = rf.sagittalOriginLocal;
			Vector3 mdSlideAxis = baseLateral;

			if (_upperScan.TeethData != null &&
				_upperScan.TeethData.TryGetValue(st.fdi, out ToothData tooth) &&
				tooth != null && tooth.HasWidthPair)
			{
				Vector3 m = tooth.mesialPointLocal.Value;
				Vector3 d = tooth.distalPointLocal.Value;
				toothCenterLocal = (m + d) * 0.5f;

				Vector3 mdProj = Vector3.ProjectOnPlane(d - m, superior);
				if (mdProj.sqrMagnitude > 1e-6f)
				{
					mdSlideAxis = mdProj.normalized;
					// Keep consistent left-to-right sign relative to baseLateral
					if (Vector3.Dot(mdSlideAxis, baseLateral) < 0f)
						mdSlideAxis = -mdSlideAxis;
				}
			}

			// Base slice normal (lateral to the slice): either parallel to Sagittal OR perpendicular to M-D projection
			Vector3 baseNormal = st.isRotatedPerpendicularToMd ? mdSlideAxis : baseLateral;
			Quaternion yawRot = Quaternion.AngleAxis(st.yawOffsetDegrees, superior);
			Vector3 finalNormal = (yawRot * baseNormal).normalized;

			// Anterior axis lying inside the slice plane (orthogonal to both superior and finalNormal)
			Vector3 finalAnterior = Vector3.Cross(finalNormal, superior).normalized;
			if (Vector3.Dot(finalAnterior, baseAnterior) < 0f)
				finalAnterior = -finalAnterior;

			float slideRaw = MeasurementUnits.MillimetersToRawLocal(st.slideOffsetMm);
			Vector3 finalOrigin = toothCenterLocal + (mdSlideAxis * slideRaw);

			return new CrossSectionPlaneFrame
			{
				isValid = true,
				originLocal = finalOrigin,
				normalLocal = finalNormal,
				anteriorAxisLocal = finalAnterior,
				superiorAxisLocal = superior,
				slideAxisLocal = mdSlideAxis,
				rawToMmFactor = MeasurementUnits.GetRawLocalToMillimetersFactor()
			};
		}

		private void RecomputePlaneAndTriggerSlice(bool forceMeshRefresh)
		{
			if (_upperScan == null || _lowerScan == null || !_upperScan.ReferenceFrame.isValid)
			{
				_currentPlaneFrame = default;
				return;
			}

			if (!_states.TryGetValue(_activeIncisorFdi, out IncisorState st))
				return;

			_currentPlaneFrame = BuildPlaneFrameForState(st);

			_slicer.CaptureOrRefreshMeshSnapshots(_upperScan, _lowerScan, forceMeshRefresh);
			_lastUpperMatrix = _upperScan.transform.localToWorldMatrix;
			_lastLowerMatrix = _lowerScan.transform.localToWorldMatrix;
			_hasCachedMatrices = true;

			TriggerAsyncSlice();
		}

		private async void TriggerAsyncSlice()
		{
			if (_isSlicing)
			{
				_resliceQueued = true;
				return;
			}

			_isSlicing = true;
			try
			{
				do
				{
					_resliceQueued = false;
					int version = ++_sliceRequestVersion;
					CrossSectionPlaneFrame frameSnapshot = _currentPlaneFrame;
					int fdiSnapshot = _activeIncisorFdi;

					CrossSectionSliceResult slice = await _slicer.SliceAsync(fdiSnapshot, frameSnapshot, version);

					// Guard against Manager destruction while background thread ran
					if (_upperScan == null || _lowerScan == null) return;

					if (slice != null && slice.requestVersion == _sliceRequestVersion)
					{
						_latestSlice = slice;
						OnCrossSectionDataChanged?.Invoke();
					}
				}
				while (_resliceQueued);
			}
			catch (Exception ex)
			{
				Debug.LogException(ex);
			}
			finally
			{
				_isSlicing = false;
			}
		}

		// =========================================================================
		// PAIR CALCULATIONS & VALIDATION
		// =========================================================================

		private bool ValidateJawConsistency(out string error)
		{
			error = null;
			if (_upperScan == null || _lowerScan == null)
			{
				error = "Blocked: Paired Upper & Lower casts are required.";
				return false;
			}
			if (!_upperScan.ReferenceFrame.isValid || !_lowerScan.ReferenceFrame.isValid ||
				_upperScan.jawType != _upperScan.ReferenceFrame.baseBuiltJawType ||
				_lowerScan.jawType != _lowerScan.ReferenceFrame.baseBuiltJawType ||
				_upperScan.jawType != ScanController.JawType.Upper ||
				_lowerScan.jawType != ScanController.JawType.Lower)
			{
				error = "Blocked: Upper/Lower jaw labels differ between Base Builder and Segmentation. Cannot mark Overjet/Overbite.";
				return false;
			}
			return true;
		}

		private Vector3 SnapUpperLocalToActiveSlice(Vector3 upperLocal, bool isUpperJaw)
		{
			Vector3 onPlane = _currentPlaneFrame.ProjectUpperLocalOntoPlane(upperLocal);
			Vector2 pt2D = _currentPlaneFrame.UpperLocalTo2DMm(onPlane);

			if (_latestSlice != null &&
				_latestSlice.TrySnapToNearestOutline(pt2D, isUpperJaw, out _, out Vector3 snappedLocal, out _))
			{
				return snappedLocal;
			}
			return onPlane;
		}

		private void SetPointInternal(OverjetOverbiteMeasurementPair pair, bool isUpper, Vector3 upperLocal)
		{
			if (isUpper)
			{
				pair.hasUpperPoint = true;
				pair.upperPointLocal = upperLocal;
			}
			else
			{
				pair.hasLowerPoint = true;
				pair.lowerPointLocal = upperLocal;
			}

			RecalculatePairMetrics(pair, _isOverbiteMode);
		}

		private void RecalculateAllStoredPairs()
		{
			foreach (var kvp in _states)
			{
				CrossSectionPlaneFrame frame = BuildPlaneFrameForState(kvp.Value);
				RecalculatePairMetrics(kvp.Value.overjet, frame, isOverbite: false);
				RecalculatePairMetrics(kvp.Value.overbite, frame, isOverbite: true);
			}
		}

		private void RecalculatePairMetrics(OverjetOverbiteMeasurementPair pair, bool isOverbite)
		{
			RecalculatePairMetrics(pair, _currentPlaneFrame, isOverbite);
		}

		private void RecalculatePairMetrics(OverjetOverbiteMeasurementPair pair, CrossSectionPlaneFrame planeFrame, bool isOverbite)
		{
			if (pair == null || !pair.hasUpperPoint || !pair.hasLowerPoint || !planeFrame.isValid)
			{
				if (pair != null)
				{
					pair.signedHorizontalMm = 0f;
					pair.signedVerticalMm = 0f;
					pair.hypotenuseMm = 0f;
					pair.interpretation = "";
				}
				return;
			}

			float toMm = MeasurementUnits.GetRawLocalToMillimetersFactor();
			Vector3 ant = planeFrame.anteriorAxisLocal;
			Vector3 sup = planeFrame.superiorAxisLocal;

			// Positive Overjet: upper incisal edge is ANTERIOR to lower labial surface
			pair.signedHorizontalMm = Vector3.Dot(pair.upperPointLocal - pair.lowerPointLocal, ant) * toMm;

			// Positive Overbite: upper incisal edge overlaps INFERIORLY below lower incisal edge (lower is more superior)
			pair.signedVerticalMm = Vector3.Dot(pair.lowerPointLocal - pair.upperPointLocal, sup) * toMm;

			pair.hypotenuseMm = Mathf.Sqrt(
				(pair.signedHorizontalMm * pair.signedHorizontalMm) +
				(pair.signedVerticalMm * pair.signedVerticalMm));

			pair.interpretation = isOverbite
				? InterpretOverbite(pair.signedVerticalMm)
				: InterpretOverjet(pair.signedHorizontalMm);
		}

		public static string InterpretOverjet(float signedHorizontalMm)
		{
			float minNorm = Config.Instance != null ? Config.Instance.overjetNormalMinMm : 1.0f;
			float maxNorm = Config.Instance != null ? Config.Instance.overjetNormalMaxMm : 4.0f;

			if (signedHorizontalMm < -0.25f) return "Anterior crossbite (negative overjet)";
			if (signedHorizontalMm < minNorm) return "Edge-to-edge / reduced overjet";
			if (signedHorizontalMm <= maxNorm) return "Normal overjet";
			return "Increased overjet";
		}

		public static string InterpretOverbite(float signedVerticalMm)
		{
			float minNorm = Config.Instance != null ? Config.Instance.overbiteNormalMinMm : 1.0f;
			float maxNorm = Config.Instance != null ? Config.Instance.overbiteNormalMaxMm : 4.0f;

			if (signedVerticalMm < -0.25f) return "Anterior open bite (negative overbite)";
			if (signedVerticalMm < minNorm) return "Edge-to-edge / reduced overbite";
			if (signedVerticalMm <= maxNorm) return "Normal overbite";
			return "Deep bite (increased overbite)";
		}

		public static string GetIncisorShortName(int fdi)
		{
			return fdi switch
			{
				11 => "Upper Right Central",
				12 => "Upper Right Lateral",
				21 => "Upper Left Central",
				22 => "Upper Left Lateral",
				_  => $"Tooth {fdi}"
			};
		}

		public string GetCurrentStepPrompt()
		{
			OverjetOverbiteMeasurementPair pair = GetActivePair();
			string modeName = _isOverbiteMode ? "Overbite" : "Overjet";
			if (pair == null) return $"Select an upper incisor (11, 12, 21, 22).";

			if (!pair.hasUpperPoint)
				return $"[{modeName} {ActiveIncisorFdi}] Step 1/2: Mark UPPER incisal edge (on 3D scan or 2D cross-section).";
			if (!pair.hasLowerPoint)
				return _isOverbiteMode
					? $"[{modeName} {ActiveIncisorFdi}] Step 2/2: Mark LOWER incisal edge."
					: $"[{modeName} {ActiveIncisorFdi}] Step 2/2: Mark LOWER labial tooth surface.";

			return BuildPairFeedback(pair);
		}

		private string BuildPairFeedback(OverjetOverbiteMeasurementPair pair)
		{
			string modeName = _isOverbiteMode ? "Overbite" : "Overjet";
			if (!pair.hasUpperPoint || !pair.hasLowerPoint)
				return GetCurrentStepPrompt();

			float primary = _isOverbiteMode ? pair.signedVerticalMm : pair.signedHorizontalMm;
			return $"{modeName} ({_activeIncisorFdi}): {MeasurementUnits.FormatLengthFromMm(primary, includeSign: true)} — {pair.interpretation}";
		}

		// =========================================================================
		// 3D VISUALS ON THE CAST (SLICE PLANE, HANDLE, POINTS & RIGHT TRIANGLE)
		// =========================================================================

		private void Ensure3DVisuals()
		{
			if (_upperScan == null) return;
			_resources.EnsureInitialized();

			if (_sliceQuadMesh == null)
				_sliceQuadMesh = BuildDoubleSidedSliceQuad("CrossSection_SliceQuad");

			Shader unlit = Shader.Find("Universal Render Pipeline/Unlit")
				?? Shader.Find("Sprites/Default")
				?? Shader.Find("Unlit/Color");
			Shader lit = Shader.Find("Universal Render Pipeline/Simple Lit")
				?? Shader.Find("Universal Render Pipeline/Lit")
				?? Shader.Find("Standard");

			_slicePlaneMat        ??= CreateTranslucentMat(unlit, "CrossSectionMat_SlicePlane");
			_planeHandleIdleMat   ??= CreateOpaqueMat(lit, "CrossSectionMat_HandleIdle");
			_planeHandleActiveMat ??= CreateOpaqueMat(lit, "CrossSectionMat_HandleActive");
			_upperPtMat           ??= CreateOpaqueMat(lit, "CrossSectionMat_UpperPt");
			_lowerPtMat           ??= CreateOpaqueMat(lit, "CrossSectionMat_LowerPt");
			_criticalLegMat       ??= CreateOpaqueMat(unlit, "CrossSectionMat_CriticalLeg");
			_secondaryLegMat      ??= CreateOpaqueMat(unlit, "CrossSectionMat_SecondaryLeg");
			_hypoLegMat           ??= CreateTranslucentMat(unlit, "CrossSectionMat_Hypotenuse");

			RefreshMaterialsFromConfig();

			if (_rootObj == null || _rootObj.transform.parent != _upperScan.transform)
			{
				if (_rootObj != null) UnityEngine.Object.Destroy(_rootObj);

				_rootObj = new GameObject("OverjetOverbite_3DVisuals");
				_rootObj.transform.SetParent(_upperScan.transform, false);
				_rootObj.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
				_rootObj.transform.localScale = Vector3.one;

				// Translucent 3D slicing plane
				_slicePlaneObj = new GameObject("CrossSection_SlicePlane");
				_slicePlaneObj.transform.SetParent(_rootObj.transform, false);
				_slicePlaneObj.AddComponent<MeshFilter>().sharedMesh = _sliceQuadMesh;
				MeshRenderer planeMr = _slicePlaneObj.AddComponent<MeshRenderer>();
				planeMr.sharedMaterial = _slicePlaneMat;
				planeMr.shadowCastingMode = ShadowCastingMode.Off;
				planeMr.receiveShadows = false;

				// 3D Plane manipulation handle (no collider so XR Grab moves casts cleanly; raycasted analytically)
				_planeHandleObj = new GameObject("CrossSection_PlaneHandle");
				_planeHandleObj.transform.SetParent(_rootObj.transform, false);
				_planeHandleObj.AddComponent<MeshFilter>().sharedMesh = _resources.SharedDiamondMesh;
				MeshRenderer handleMr = _planeHandleObj.AddComponent<MeshRenderer>();
				handleMr.sharedMaterial = _planeHandleIdleMat;
				handleMr.shadowCastingMode = ShadowCastingMode.Off;
				handleMr.receiveShadows = false;

				// Upper & Lower landmark spheres
				_upperPointObj = CreateMeshObj(_rootObj.transform, "OverjetOverbite_UpperPt", _resources.SharedSphereMesh, _upperPtMat);
				_lowerPointObj = CreateMeshObj(_rootObj.transform, "OverjetOverbite_LowerPt", _resources.SharedSphereMesh, _lowerPtMat);

				// Right-triangle legs
				_horizLegRod = CreateMeshObj(_rootObj.transform, "OverjetOverbite_HorizLeg", _resources.SharedRodMesh, _criticalLegMat);
				_vertLegRod  = CreateMeshObj(_rootObj.transform, "OverjetOverbite_VertLeg",  _resources.SharedRodMesh, _secondaryLegMat);
				_hypoLegRod  = CreateMeshObj(_rootObj.transform, "OverjetOverbite_HypoLeg",  _resources.SharedRodMesh, _hypoLegMat);

				// Floating 3D leg readouts
				_horizLabel = Create3DLabel(_rootObj.transform, "OverjetOverbite_HorizLabel");
				_vertLabel  = Create3DLabel(_rootObj.transform, "OverjetOverbite_VertLabel");
				_hypoLabel  = Create3DLabel(_rootObj.transform, "OverjetOverbite_HypoLabel");
			}
		}

		private void Refresh3DVisuals()
		{
			if (_upperScan == null || !_currentPlaneFrame.isValid)
			{
				SetVisualsVisible(false);
				return;
			}

			Ensure3DVisuals();
			if (_rootObj == null) return;

			AnalysisVisualComponents mask = Config.Instance != null ? Config.Instance.analysisVisuals : AnalysisVisualComponents.Everything;
			bool showSlicePlane = (mask & AnalysisVisualComponents.CrossSectionSlicePlane) != 0;
			bool showOjob       = (mask & AnalysisVisualComponents.OverjetOverbiteVisuals) != 0;
			bool showLabels     = (mask & AnalysisVisualComponents.MeasurementLabels3D) != 0;

			_rootObj.SetActive(showSlicePlane || showOjob);

			// 1. Slicing plane quad oriented in (anteriorAxis, superiorAxis), normal = normalLocal
			AnatomicalReferenceFrame rf = _upperScan.ReferenceFrame;
			float planeDepth  = Mathf.Max(rf.footprintDepthLocal * 1.10f, MeasurementUnits.MillimetersToRawLocal(55f));
			float planeHeight = Mathf.Max(rf.footprintWidthLocal * 0.65f, MeasurementUnits.MillimetersToRawLocal(38f));

			if (_slicePlaneObj != null)
			{
				_slicePlaneObj.SetActive(showSlicePlane);
				// Quad lies in XY (X = anterior, Y = superior, Z = normal)
				Quaternion planeRot = Quaternion.LookRotation(_currentPlaneFrame.normalLocal, _currentPlaneFrame.superiorAxisLocal);
				_slicePlaneObj.transform.SetLocalPositionAndRotation(_currentPlaneFrame.originLocal, planeRot);
				_slicePlaneObj.transform.localScale = new Vector3(planeDepth, planeHeight, 1f);
			}

			// 2. Plane handle perched cleanly at labial-anterior front edge of the slicing plane (visible when unlocked)
			if (_planeHandleObj != null)
			{
				bool showHandle = showSlicePlane && _planeMode != CrossSectionPlaneManipulationMode.Locked;
				_planeHandleObj.SetActive(showHandle);
				if (showHandle)
				{
					float frontLift = MeasurementUnits.MillimetersToRawLocal(9f);
					float upLift    = MeasurementUnits.MillimetersToRawLocal(6f);
					Vector3 handleLocalPos = _currentPlaneFrame.originLocal
						+ (_currentPlaneFrame.anteriorAxisLocal * frontLift)
						+ (_currentPlaneFrame.superiorAxisLocal * upLift);
					Quaternion handleRot = Quaternion.LookRotation(_currentPlaneFrame.normalLocal, _currentPlaneFrame.superiorAxisLocal);
					_planeHandleObj.transform.SetLocalPositionAndRotation(handleLocalPos, handleRot);
					RefreshPlaneHandleAppearance();
				}
			}

			// 3. Active Overjet or Overbite points & right-triangle legs
			OverjetOverbiteMeasurementPair pair = GetActivePair();
			float ptDia = AnalysisVisualResources.GetPointLocalDiameter() * 0.92f;

			if (_upperPointObj != null)
			{
				bool showU = showOjob && pair != null && pair.hasUpperPoint;
				_upperPointObj.SetActive(showU);
				if (showU)
				{
					_upperPointObj.transform.SetLocalPositionAndRotation(pair.upperPointLocal, Quaternion.LookRotation(_currentPlaneFrame.anteriorAxisLocal));
					_upperPointObj.transform.localScale = Vector3.one * ptDia;
				}
			}

			if (_lowerPointObj != null)
			{
				bool showL = showOjob && pair != null && pair.hasLowerPoint;
				_lowerPointObj.SetActive(showL);
				if (showL)
				{
					_lowerPointObj.transform.SetLocalPositionAndRotation(pair.lowerPointLocal, Quaternion.LookRotation(_currentPlaneFrame.anteriorAxisLocal));
					_lowerPointObj.transform.localScale = Vector3.one * ptDia;
				}
			}

			bool hasBoth = showOjob && pair != null && pair.hasUpperPoint && pair.hasLowerPoint;
			if (!hasBoth)
			{
				if (_horizLegRod != null) _horizLegRod.SetActive(false);
				if (_vertLegRod != null)  _vertLegRod.SetActive(false);
				if (_hypoLegRod != null)  _hypoLegRod.SetActive(false);
				if (_horizLabel != null)  _horizLabel.gameObject.SetActive(false);
				if (_vertLabel != null)   _vertLabel.gameObject.SetActive(false);
				if (_hypoLabel != null)   _hypoLabel.gameObject.SetActive(false);
				return;
			}

			// Compute right-triangle corner in the slicing plane:
			// Upper point -> corner (same superior height as Upper, same anterior position as Lower) -> Lower point
			Vector3 pU = pair.upperPointLocal;
			Vector3 pL = pair.lowerPointLocal;
			float antDiff = Vector3.Dot(pL - pU, _currentPlaneFrame.anteriorAxisLocal);
			Vector3 corner = pU + (_currentPlaneFrame.anteriorAxisLocal * antDiff);

			float criticalR  = AnalysisVisualResources.GetMainLineLocalRadius() * 1.35f;
			float secondaryR = AnalysisVisualResources.GetMainLineLocalRadius() * 0.72f;
			float hypoR      = AnalysisVisualResources.GetHelperLineLocalRadius() * 0.80f;

			// Critical leg: Horizontal for Overjet, Vertical for Overbite
			float horizR = _isOverbiteMode ? secondaryR : criticalR;
			float vertR  = _isOverbiteMode ? criticalR  : secondaryR;
			Material horizMat = _isOverbiteMode ? _secondaryLegMat : _criticalLegMat;
			Material vertMat  = _isOverbiteMode ? _criticalLegMat  : _secondaryLegMat;

			PlaceRod(_horizLegRod, pU, corner, horizR, horizMat);
			PlaceRod(_vertLegRod, corner, pL, vertR, vertMat);

			bool showHypo = Config.Instance == null || Config.Instance.showOverjetOverbiteHypotenuse;
			if (_hypoLegRod != null)
			{
				if (showHypo) PlaceRod(_hypoLegRod, pU, pL, hypoR, _hypoLegMat);
				else _hypoLegRod.SetActive(false);
			}

			Vector3 labelShift = _currentPlaneFrame.normalLocal * MeasurementUnits.MillimetersToRawLocal(1.4f);
			Update3DLabel(_horizLabel, showLabels, ((pU + corner) * 0.5f) + labelShift,
				MeasurementUnits.FormatLengthFromMm(pair.signedHorizontalMm, includeSign: true),
				scaleFactor: _isOverbiteMode ? 0.72f : 1.05f, screenUpMult: 1.0f);

			Update3DLabel(_vertLabel, showLabels, ((corner + pL) * 0.5f) + labelShift,
				MeasurementUnits.FormatLengthFromMm(pair.signedVerticalMm, includeSign: true),
				scaleFactor: _isOverbiteMode ? 1.05f : 0.72f, screenUpMult: 0.0f);

			Update3DLabel(_hypoLabel, showLabels && showHypo, ((pU + pL) * 0.5f) - labelShift,
				MeasurementUnits.FormatLengthFromMm(pair.hypotenuseMm),
				scaleFactor: 0.60f, screenUpMult: -1.0f);
		}

		private void RefreshPlaneHandleAppearance()
		{
			if (_planeHandleObj == null) return;
			float baseDia = AnalysisVisualResources.GetPointLocalDiameter() * 2.1f;
			float mult = _planeHandleDragging ? 1.35f : (_planeHandleHovered ? 1.20f : 1.0f);
			_planeHandleObj.transform.localScale = Vector3.one * (baseDia * mult);

			if (_planeHandleObj.TryGetComponent<MeshRenderer>(out var mr))
			{
				mr.sharedMaterial = (_planeHandleDragging || _planeHandleHovered)
					? _planeHandleActiveMat
					: _planeHandleIdleMat;
			}
		}

		private void SetVisualsVisible(bool visible)
		{
			if (_rootObj != null) _rootObj.SetActive(visible);
		}

		private void RefreshMaterialsFromConfig()
		{
			Color sliceCol    = Config.Instance != null ? Config.Instance.crossSectionSlicePlaneColor   : new Color(0.10f, 0.45f, 0.91f, 0.18f);
			Color handleIdle  = Config.Instance != null ? Config.Instance.analysisPolylineTerminalColor : new Color(0.00f, 0.72f, 0.58f, 1.00f);
			Color handleAct   = Config.Instance != null ? Config.Instance.analysisDistanceSelectedColor : new Color(0.22f, 0.74f, 0.97f, 1.00f);
			Color upperCol    = Config.Instance != null ? Config.Instance.crossSectionUpperPointColor   : new Color(0.10f, 0.45f, 0.91f, 1.00f);
			Color lowerCol    = Config.Instance != null ? Config.Instance.crossSectionLowerPointColor   : new Color(0.90f, 0.54f, 0.00f, 1.00f);
			Color critCol     = Config.Instance != null ? Config.Instance.crossSectionCriticalLegColor  : new Color(0.00f, 0.72f, 0.58f, 1.00f);
			Color secCol      = Config.Instance != null ? Config.Instance.crossSectionSecondaryLegColor : new Color(0.39f, 0.45f, 0.55f, 1.00f);
			Color hypoCol     = Config.Instance != null ? Config.Instance.crossSectionHypotenuseColor   : new Color(0.58f, 0.64f, 0.72f, 0.70f);

			ApplyColor(_slicePlaneMat, sliceCol);
			ApplyColor(_planeHandleIdleMat, handleIdle);
			ApplyColor(_planeHandleActiveMat, handleAct);
			ApplyColor(_upperPtMat, upperCol);
			ApplyColor(_lowerPtMat, lowerCol);
			ApplyColor(_criticalLegMat, critCol);
			ApplyColor(_secondaryLegMat, secCol);
			ApplyColor(_hypoLegMat, hypoCol);
		}

		private void Update3DLabel(TextMeshPro tmp, bool visible, Vector3 localPos, string text, float scaleFactor, float screenUpMult = 1.0f)
		{
			if (tmp == null) return;
			tmp.gameObject.SetActive(visible);
			if (!visible) return;

			if (tmp.TryGetComponent<AnalysisLabelBillboard>(out var billboard))
				billboard.SetAnchor(localPos, screenUpMult, cameraPullMult: 1.0f);
			else
				tmp.transform.localPosition = localPos;

			bool dirty = tmp.text != text;
			if (dirty) tmp.text = text;

			float baseMm = Config.Instance != null ? Config.Instance.analysisLabelFontSizeMult : 14f;
			float rawFont = Mathf.Max(MeasurementUnits.MillimetersToRawLocal(baseMm) * scaleFactor, 0.5f);
			if (!Mathf.Approximately(tmp.fontSize, rawFont))
			{
				tmp.fontSize = rawFont;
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

		private static GameObject CreateMeshObj(Transform parent, string name, Mesh mesh, Material mat)
		{
			GameObject obj = new(name);
			obj.transform.SetParent(parent, false);
			obj.AddComponent<MeshFilter>().sharedMesh = mesh;
			MeshRenderer mr = obj.AddComponent<MeshRenderer>();
			mr.sharedMaterial = mat;
			mr.shadowCastingMode = ShadowCastingMode.Off;
			mr.receiveShadows = false;
			obj.SetActive(false);
			return obj;
		}

		private static TextMeshPro Create3DLabel(Transform parent, string name)
		{
			GameObject obj = new(name);
			obj.transform.SetParent(parent, false);
			obj.AddComponent<AnalysisLabelBillboard>();
			TextMeshPro tmp = obj.AddComponent<TextMeshPro>();
			tmp.alignment = TextAlignmentOptions.Center;
			tmp.sortingOrder = 50;
			tmp.textWrappingMode = TextWrappingModes.NoWrap;
			obj.SetActive(false);
			return tmp;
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
			rod.SetActive(true);
			rod.transform.SetLocalPositionAndRotation((aLocal + bLocal) * 0.5f, Quaternion.FromToRotation(Vector3.up, diff / len));
			rod.transform.localScale = new Vector3(radiusLocal, len, radiusLocal);
			if (rod.TryGetComponent<MeshRenderer>(out var mr))
				mr.sharedMaterial = mat;
		}

		private static OverjetOverbiteMeasurementPair ClonePair(OverjetOverbiteMeasurementPair src)
		{
			return new OverjetOverbiteMeasurementPair
			{
				hasUpperPoint = src.hasUpperPoint,
				hasLowerPoint = src.hasLowerPoint,
				upperPointLocal = src.upperPointLocal,
				lowerPointLocal = src.lowerPointLocal,
				signedHorizontalMm = src.signedHorizontalMm,
				signedVerticalMm = src.signedVerticalMm,
				hypotenuseMm = src.hypotenuseMm,
				interpretation = src.interpretation
			};
		}

		private static Mesh BuildDoubleSidedSliceQuad(string meshName)
		{
			Vector3[] verts =
			{
				new(-0.5f, -0.5f, 0f),
				new( 0.5f, -0.5f, 0f),
				new( 0.5f,  0.5f, 0f),
				new(-0.5f,  0.5f, 0f)
			};
			int[] tris = { 0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2 };
			Mesh m = new() { name = meshName, vertices = verts, triangles = tris };
			m.RecalculateNormals();
			m.RecalculateBounds();
			return m;
		}

		private static Material CreateOpaqueMat(Shader shader, string name)
		{
			Material mat = new(shader) { name = name };
			if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 0f);
			if (mat.HasProperty("_SpecularHighlights")) mat.SetFloat("_SpecularHighlights", 0f);
			if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.22f);
			return mat;
		}

		private static Material CreateTranslucentMat(Shader shader, string name)
		{
			Material mat = new(shader) { name = name };
			if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
			if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
			if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
			if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
			if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
			if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", (float)CullMode.Off);
			if (mat.HasProperty("_RenderFace")) mat.SetFloat("_RenderFace", 0f);
			mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
			mat.SetOverrideTag("RenderType", "Transparent");
			mat.renderQueue = (int)RenderQueue.Transparent;
			return mat;
		}

		private static void ApplyColor(Material mat, Color c)
		{
			if (mat == null) return;
			mat.color = c;
			if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", c);
			if (mat.HasProperty("_Color")) mat.SetColor("_Color", c);
		}

		private static void DestroyObj<T>(ref T obj) where T : UnityEngine.Object
		{
			if (obj != null)
			{
				UnityEngine.Object.Destroy(obj);
				obj = null;
			}
		}
	}
}
