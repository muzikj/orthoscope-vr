using System;
using System.Collections.Generic;
using ScanModule.Segmentation;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace ScanModule.Analysis
{
	/// <summary>
	/// Owns the WALA Ridge transversal analysis workflow across three independently stored options:
	///   - Option A (Teeth): Upper 16/26 mesial-palatal cusps vs Lower 46/36 central fossae
	///   - Option B (True WALA / Andrews Element III): Upper 16/26 buccal FA vs Lower 46/36 WALA ridge
	///   - Option C (Hybrid): Upper 16/26 mesial-palatal cusps vs normalized Lower 46/36 WALA ridge (W_WALA - 13)
	/// All clinical offsets, occlusal-plane projection, and jaw/segmented-tooth placement guards come from Config.
	/// </summary>
	public sealed class WalaRidgeController : IDisposable
	{
		// Landmark slots: 0 = UpperRight (16), 1 = UpperLeft (26), 2 = LowerRight (46/WALA R), 3 = LowerLeft (36/WALA L)
		public const int SlotUpperRight = 0;
		public const int SlotUpperLeft  = 1;
		public const int SlotLowerRight = 2;
		public const int SlotLowerLeft  = 3;

		private sealed class OptionState
		{
			public WalaAnalysisOption option;
			public bool projectOntoOcclusalPlane;
			public readonly bool[] hasPoint = new bool[4];
			public readonly Vector3[] localPos = new Vector3[4];    // Stored in owning scan's local space (0,1 -> Upper; 2,3 -> Lower)
			public readonly Vector3[] localNormal = new Vector3[4];
			public bool isComplete;
			public float upperWidthMm;
			public float lowerWidthMm;
			public float normalizedTargetMm;
			public float deltaMm;
			public float recommendedExpansionMm;
			public string interpretation = string.Empty;
		}

		private readonly AnalysisVisualResources _resources;
		private readonly Dictionary<WalaAnalysisOption, OptionState> _states = new();

		private ScanController _upperScan;
		private ScanController _lowerScan;

		private WalaAnalysisOption _activeOption = WalaAnalysisOption.OptionA_Teeth;
		private bool _isToolActive;

		// Pooled 3D visuals parented separately to UpperScan and LowerScan so Book-Open / Occluded poses stay exact
		private GameObject _upperRootObj;
		private GameObject _lowerRootObj;
		private readonly GameObject[] _pointObjs = new GameObject[4];
		private GameObject _upperWidthRod;
		private GameObject _upperDropRod;
		private GameObject _lowerWidthRod;
		private GameObject _lowerDropRod;
		private TextMeshPro _upperLabel;
		private TextMeshPro _lowerLabel;
		private TextMeshPro _deltaLabel;

		private Material _upperMat;
		private Material _lowerMat;
		private Material _deltaMat;

		public event Action OnWalaDataChanged;

		public WalaAnalysisOption ActiveOption => _activeOption;
		public GameObject LastPlacedMarkObj { get; private set; }

		public WalaRidgeController(AnalysisVisualResources resources)
		{
			_resources = resources ?? throw new ArgumentNullException(nameof(resources));
		}

		public static bool IsWalaTool(AnalysisToolMode mode) =>
			mode == AnalysisToolMode.WalaOptionA ||
			mode == AnalysisToolMode.WalaOptionB ||
			mode == AnalysisToolMode.WalaOptionC;

		public static WalaAnalysisOption ToolToOption(AnalysisToolMode mode)
		{
			return mode switch
			{
				AnalysisToolMode.WalaOptionB => WalaAnalysisOption.OptionB_TrueWala,
				AnalysisToolMode.WalaOptionC => WalaAnalysisOption.OptionC_Hybrid,
				_                            => WalaAnalysisOption.OptionA_Teeth
			};
		}

		public static AnalysisToolMode OptionToTool(WalaAnalysisOption option)
		{
			return option switch
			{
				WalaAnalysisOption.OptionB_TrueWala => AnalysisToolMode.WalaOptionB,
				WalaAnalysisOption.OptionC_Hybrid   => AnalysisToolMode.WalaOptionC,
				_                                   => AnalysisToolMode.WalaOptionA
			};
		}

		public static string GetOptionShortName(WalaAnalysisOption option)
		{
			return option switch
			{
				WalaAnalysisOption.OptionA_Teeth    => "Option A (Palatal - Fossa)",
				WalaAnalysisOption.OptionB_TrueWala => "Option B (Andrews FA - WALA)",
				WalaAnalysisOption.OptionC_Hybrid   => "Option C (Hybrid Palatal - WALA)",
				_                                   => "WALA"
			};
		}

		public void SetActiveScans(ScanController upperScan, ScanController lowerScan)
		{
			if (_upperScan != upperScan || _lowerScan != lowerScan)
			{
				ClearAll();
				_upperScan = upperScan;
				_lowerScan = lowerScan;
				InitializeStates();
			}
			_resources.EnsureInitialized();
		}

		private void InitializeStates()
		{
			_states.Clear();
			bool defaultProj = Config.Instance == null || Config.Instance.walaProjectOntoOcclusalPlane;
			_states[WalaAnalysisOption.OptionA_Teeth]    = new OptionState { option = WalaAnalysisOption.OptionA_Teeth,    projectOntoOcclusalPlane = defaultProj };
			_states[WalaAnalysisOption.OptionB_TrueWala] = new OptionState { option = WalaAnalysisOption.OptionB_TrueWala, projectOntoOcclusalPlane = defaultProj };
			_states[WalaAnalysisOption.OptionC_Hybrid]   = new OptionState { option = WalaAnalysisOption.OptionC_Hybrid,   projectOntoOcclusalPlane = defaultProj };
		}

		public void OnToolModeChanged(AnalysisToolMode mode, bool isAnalysisActive)
		{
			_isToolActive = isAnalysisActive && IsWalaTool(mode);
			if (!_isToolActive)
			{
				SetVisualsVisible(false);
				return;
			}

			_activeOption = ToolToOption(mode);
			RecalculateOption(_states[_activeOption]);
			Refresh3DVisuals();
			OnWalaDataChanged?.Invoke();
		}

		public void ToggleOcclusalProjection(out string message)
		{
			message = null;
			if (!_states.TryGetValue(_activeOption, out OptionState st)) return;

			st.projectOntoOcclusalPlane = !st.projectOntoOcclusalPlane;
			RecalculateOption(st);
			Refresh3DVisuals();
			OnWalaDataChanged?.Invoke();

			string projState = st.projectOntoOcclusalPlane ? "ON (Occlusal-flattened)" : "OFF (True 3D)";
			message = $"{GetOptionShortName(_activeOption)}: Occlusal projection {projState}.";
		}

		public void ClearActiveOption(out string message)
		{
			message = null;
			if (!_states.TryGetValue(_activeOption, out OptionState st)) return;

			for (int i = 0; i < 4; i++) st.hasPoint[i] = false;
			RecalculateOption(st);
			Refresh3DVisuals();
			OnWalaDataChanged?.Invoke();

			message = $"Cleared {GetOptionShortName(_activeOption)} landmarks.";
		}

		// =========================================================================
		// PRE-CLICK VALIDATION (NO JOLTING; COLORED POINTER GUIDANCE)
		// =========================================================================

		public bool ValidateHoverOrPlacement(
			ScanController hitScan,
			Collider hitCollider,
			int? explicitSlotIndex,
			out string blockedReason)
		{
			blockedReason = null;

			if (_upperScan == null || _lowerScan == null || hitScan == null)
			{
				blockedReason = "Paired Upper & Lower casts are required.";
				return false;
			}

			if (!ValidateJawConsistency(out string jawErr))
			{
				blockedReason = jawErr;
				return false;
			}

			if (!_states.TryGetValue(_activeOption, out OptionState st))
				return false;

			int slot = explicitSlotIndex ?? GetNextMissingSlot(st);
			if (slot < 0)
			{
				// All 4 placed: allow re-clicking either valid jaw (updates nearest slot on that jaw)
				return hitScan == _upperScan || hitScan == _lowerScan;
			}

			bool expectUpper = (slot == SlotUpperRight || slot == SlotUpperLeft);
			bool restrictJaw = Config.Instance == null || Config.Instance.analysisRestrictToValidJaw;
			if (restrictJaw)
			{
				if (expectUpper && hitScan != _upperScan)
				{
					blockedReason = $"Target {GetSlotLabel(_activeOption, slot)} must be placed on the UPPER cast.";
					return false;
				}
				if (!expectUpper && hitScan != _lowerScan)
				{
					blockedReason = $"Target {GetSlotLabel(_activeOption, slot)} must be placed on the LOWER cast.";
					return false;
				}
			}

			// Optional Stage 4 segmented-tooth collider enforcement for tooth landmarks (never restricts gingiva WALA ridge!)
			bool restrictTeeth = Config.Instance != null && Config.Instance.analysisRestrictToSegmentedToothColliders;
			if (restrictTeeth && IsSlotToothLandmark(_activeOption, slot, out int requiredFdi))
			{
				if (AreRequiredTeethSegmentedForOption(_activeOption))
				{
					SegmentedToothController segTooth = hitCollider != null
						? hitCollider.GetComponentInParent<SegmentedToothController>()
						: null;

					if (segTooth == null || segTooth.FdiNumber != requiredFdi)
					{
						blockedReason = $"Segmented tooth restriction active: place this landmark directly on Tooth {requiredFdi}.";
						return false;
					}
				}
			}

			return true;
		}

		public void Handle3DPointerTrigger(
			ScanController hitScan,
			Collider hitCollider,
			Vector3 worldPos,
			Vector3 worldNormal,
			out string feedbackMessage)
		{
			feedbackMessage = null;
			LastPlacedMarkObj = null;

			if (!_isToolActive || !_states.TryGetValue(_activeOption, out OptionState st))
				return;

			if (!ValidateHoverOrPlacement(hitScan, hitCollider, explicitSlotIndex: null, out string blocked))
			{
				feedbackMessage = $"Blocked: {blocked}";
				return;
			}

			int slot = GetNextMissingSlot(st);
			if (slot < 0)
			{
				// All 4 already placed: update the closer landmark on the clicked jaw
				slot = ResolveClosestSlotOnJaw(st, hitScan, worldPos);
				if (slot < 0) return;

				if (!ValidateHoverOrPlacement(hitScan, hitCollider, explicitSlotIndex: slot, out string reBlock))
				{
					feedbackMessage = $"Blocked: {reBlock}";
					return;
				}
			}

			SetSlotFromWorld(st, slot, worldPos, worldNormal);
			RecalculateOption(st);
			Refresh3DVisuals();
			LastPlacedMarkObj = _pointObjs[slot];
			OnWalaDataChanged?.Invoke();

			feedbackMessage = BuildFeedbackMessage(st);
		}

		// =========================================================================
		// XR RAYCAST, DRAG & UNDO (NO LOCAL FUNCTIONS CAPTURING OUT PARAMS!)
		// =========================================================================

		public bool TryRaycastPoint(
			Vector3 rayOrigin,
			Vector3 rayDir,
			float maxDist,
			out int bestSlotIndex,
			out ScanController bestOwnerScan,
			out float bestDist,
			out float bestPerpSq,
			out GameObject bestMarkObj)
		{
			int foundSlot = -1;
			ScanController foundScan = null;
			float foundDist = float.MaxValue;
			float foundPerpSq = float.MaxValue;
			GameObject foundObj = null;

			if (_isToolActive)
			{
				Vector3 dir = rayDir.normalized;
				float hoverMult = Config.Instance != null ? Config.Instance.pointHoverThresholdMult : 0.85f;

				for (int i = 0; i < 4; i++)
				{
					GameObject obj = _pointObjs[i];
					if (obj == null || !obj.activeInHierarchy) continue;

					Vector3 center = obj.transform.position;
					float hitRadius = Mathf.Max(obj.transform.lossyScale.x * hoverMult, 0.0005f);
					Vector3 oc = center - rayOrigin;
					float proj = Vector3.Dot(oc, dir);
					if (proj < 0f || proj > maxDist) continue;

					float perpSq = oc.sqrMagnitude - (proj * proj);
					if (perpSq <= hitRadius * hitRadius)
					{
						bool isBetter = foundSlot == -1
							|| (Mathf.Abs(proj - foundDist) < 0.025f ? perpSq < foundPerpSq : proj < foundDist);
						if (isBetter)
						{
							foundSlot = i;
							foundScan = (i == SlotUpperRight || i == SlotUpperLeft) ? _upperScan : _lowerScan;
							foundDist = proj;
							foundPerpSq = perpSq;
							foundObj = obj;
						}
					}
				}
			}

			bestSlotIndex = foundSlot;
			bestOwnerScan = foundScan;
			bestDist = foundDist;
			bestPerpSq = foundPerpSq;
			bestMarkObj = foundObj;
			return foundSlot != -1;
		}

		public void MovePoint(int slotIndex, ScanController hitScan, Collider hitCollider, Vector3 worldPos, Vector3 worldNormal)
		{
			if (!_isToolActive || slotIndex < 0 || slotIndex > 3 || !_states.TryGetValue(_activeOption, out OptionState st))
				return;

			if (!ValidateHoverOrPlacement(hitScan, hitCollider, explicitSlotIndex: slotIndex, out _))
				return;

			SetSlotFromWorld(st, slotIndex, worldPos, worldNormal);
			RecalculateOption(st);
			Refresh3DVisuals();
			OnWalaDataChanged?.Invoke();
		}

		public string EndMovePoint()
		{
			if (!_states.TryGetValue(_activeOption, out OptionState st)) return null;
			RecalculateOption(st);
			Refresh3DVisuals();
			OnWalaDataChanged?.Invoke();
			return BuildFeedbackMessage(st);
		}

		public bool UndoLastPoint(out string message)
		{
			message = null;
			if (!_states.TryGetValue(_activeOption, out OptionState st)) return false;

			for (int i = 3; i >= 0; i--)
			{
				if (st.hasPoint[i])
				{
					st.hasPoint[i] = false;
					RecalculateOption(st);
					Refresh3DVisuals();
					OnWalaDataChanged?.Invoke();
					message = $"Undid {GetSlotLabel(_activeOption, i)} on {GetOptionShortName(_activeOption)}.";
					return true;
				}
			}

			message = $"No landmarks placed yet on {GetOptionShortName(_activeOption)}.";
			return false;
		}

		public void RefreshAllVisuals(bool isToolActive)
		{
			_isToolActive = isToolActive;
			_resources.EnsureInitialized();
			RefreshMaterialsFromConfig();

			foreach (var kvp in _states)
			{
				RecalculateOption(kvp.Value);
			}

			if (_isToolActive)
				Refresh3DVisuals();
			else
				SetVisualsVisible(false);

			OnWalaDataChanged?.Invoke();
		}

		public void SyncToReport(OrthodonticAnalysisReport report)
		{
			if (report == null) return;
			report.walaRidge.Clear();

			WalaAnalysisOption[] order =
			{
				WalaAnalysisOption.OptionA_Teeth,
				WalaAnalysisOption.OptionB_TrueWala,
				WalaAnalysisOption.OptionC_Hybrid
			};

			for (int i = 0; i < order.Length; i++)
			{
				if (!_states.TryGetValue(order[i], out OptionState st)) continue;
				bool hasAny = st.hasPoint[0] || st.hasPoint[1] || st.hasPoint[2] || st.hasPoint[3];
				if (!hasAny) continue;

				report.walaRidge.Add(new WalaAnalysisEntry
				{
					option = st.option,
					projectOntoOcclusalPlane = st.projectOntoOcclusalPlane,
					hasUpperRightPoint = st.hasPoint[SlotUpperRight],
					hasUpperLeftPoint  = st.hasPoint[SlotUpperLeft],
					hasLowerRightPoint = st.hasPoint[SlotLowerRight],
					hasLowerLeftPoint  = st.hasPoint[SlotLowerLeft],
					upperRightLocal = st.localPos[SlotUpperRight],
					upperLeftLocal  = st.localPos[SlotUpperLeft],
					lowerRightLocal = st.localPos[SlotLowerRight],
					lowerLeftLocal  = st.localPos[SlotLowerLeft],
					isComplete = st.isComplete,
					upperWidthMm = st.upperWidthMm,
					lowerWidthMm = st.lowerWidthMm,
					normalizedTargetMm = st.normalizedTargetMm,
					deltaMm = st.deltaMm,
					recommendedExpansionMm = st.recommendedExpansionMm,
					interpretation = st.interpretation
				});
			}
		}

		public string GetCurrentStepPrompt()
		{
			if (!_states.TryGetValue(_activeOption, out OptionState st))
				return "Select a WALA Ridge option (A, B, or C).";

			int next = GetNextMissingSlot(st);
			string optName = GetOptionShortName(_activeOption);
			if (next >= 0)
			{
				return $"[{optName}] Step {next + 1}/4: Mark {GetSlotLabel(_activeOption, next)}.";
			}

			return BuildFeedbackMessage(st);
		}

		public void ClearAll()
		{
			_states.Clear();
			_isToolActive = false;
			LastPlacedMarkObj = null;

			if (_upperRootObj != null) { UnityEngine.Object.Destroy(_upperRootObj); _upperRootObj = null; }
			if (_lowerRootObj != null) { UnityEngine.Object.Destroy(_lowerRootObj); _lowerRootObj = null; }

			for (int i = 0; i < 4; i++) _pointObjs[i] = null;
			_upperWidthRod = null;
			_upperDropRod = null;
			_lowerWidthRod = null;
			_lowerDropRod = null;
			_upperLabel = null;
			_lowerLabel = null;
			_deltaLabel = null;
		}

		public void Dispose()
		{
			ClearAll();
			DestroyObj(ref _upperMat);
			DestroyObj(ref _lowerMat);
			DestroyObj(ref _deltaMat);
			_upperScan = null;
			_lowerScan = null;
		}

		// =========================================================================
		// CLINICAL CALCULATIONS
		// =========================================================================

		private void RecalculateOption(OptionState st)
		{
			if (st == null) return;

			bool hasUpper = st.hasPoint[SlotUpperRight] && st.hasPoint[SlotUpperLeft];
			bool hasLower = st.hasPoint[SlotLowerRight] && st.hasPoint[SlotLowerLeft];

			st.upperWidthMm = hasUpper
				? ComputePairWidthMm(_upperScan, st.localPos[SlotUpperRight], st.localPos[SlotUpperLeft], st.projectOntoOcclusalPlane)
				: 0f;

			st.lowerWidthMm = hasLower
				? ComputePairWidthMm(_lowerScan, st.localPos[SlotLowerRight], st.localPos[SlotLowerLeft], st.projectOntoOcclusalPlane)
				: 0f;

			st.isComplete = hasUpper && hasLower;
			if (!st.isComplete)
			{
				st.normalizedTargetMm = 0f;
				st.deltaMm = 0f;
				st.recommendedExpansionMm = 0f;
				st.interpretation = string.Empty;
				return;
			}

			float bManOffset = Config.Instance != null ? Config.Instance.walaOptionBManOffsetMm : 4.0f;
			float bMaxOffset = Config.Instance != null ? Config.Instance.walaOptionBMaxOffsetMm : 5.0f;
			float cNormOffset = Config.Instance != null ? Config.Instance.walaOptionCNormalizationOffsetMm : 13.0f;

			switch (st.option)
			{
				case WalaAnalysisOption.OptionA_Teeth:
					// Delta = W_max_palatals - W_man_fossa
					st.normalizedTargetMm = st.lowerWidthMm;
					st.deltaMm = st.upperWidthMm - st.normalizedTargetMm;
					break;

				case WalaAnalysisOption.OptionB_TrueWala:
					// Ideal W_max_FA = (W_WALA - 4) + 5; Delta = W_max_FA - ideal
					st.normalizedTargetMm = (st.lowerWidthMm - bManOffset) + bMaxOffset;
					st.deltaMm = st.upperWidthMm - st.normalizedTargetMm;
					break;

				case WalaAnalysisOption.OptionC_Hybrid:
					// Normalized fossa target = W_WALA - 13; Delta = W_max_palatals - (W_WALA - 13)
					st.normalizedTargetMm = st.lowerWidthMm - cNormOffset;
					st.deltaMm = st.upperWidthMm - st.normalizedTargetMm;
					break;
			}

			st.recommendedExpansionMm = Mathf.Max(0f, -st.deltaMm);
			st.interpretation = BuildInterpretation(st.deltaMm, st.recommendedExpansionMm);
		}

		private static float ComputePairWidthMm(ScanController ownerScan, Vector3 localA, Vector3 localB, bool projectOntoOcclusal)
		{
			Vector3 delta = localB - localA;
			if (projectOntoOcclusal && ownerScan != null && ownerScan.ReferenceFrame.isValid)
			{
				delta = Vector3.ProjectOnPlane(delta, ownerScan.ReferenceFrame.superiorAxisLocal);
			}
			return MeasurementUnits.RawLocalToMillimeters(delta.magnitude);
		}

		private static string BuildInterpretation(float deltaMm, float recommendedExpansionMm)
		{
			float tol = Config.Instance != null ? Mathf.Max(0.05f, Config.Instance.walaIdealToleranceMm) : 0.5f;

			if (Mathf.Abs(deltaMm) <= tol)
				return "Ideal transversal arch harmony (within norm).";

			if (deltaMm < -tol)
				return $"Narrow maxilla (transversal deficit): recommend {MeasurementUnits.FormatLengthFromMm(recommendedExpansionMm)} expansion.";

			return $"Wide maxilla relative to mandible (+{MeasurementUnits.FormatLengthFromMm(deltaMm)}; evaluate for scissor-bite tendency).";
		}

		private string BuildFeedbackMessage(OptionState st)
		{
			if (!st.isComplete)
				return GetCurrentStepPrompt();

			string projTag = st.projectOntoOcclusalPlane ? "Occl" : "3D";
			return $"{GetOptionShortName(st.option)} [{projTag}]: \u0394 = {MeasurementUnits.FormatLengthFromMm(st.deltaMm, includeSign: true)} | " +
				$"Expand: {MeasurementUnits.FormatLengthFromMm(st.recommendedExpansionMm)}\n{st.interpretation}";
		}

		// =========================================================================
		// 3D VISUALS (GLUED TO UPPER & LOWER CASTS INDEPENDENTLY)
		// =========================================================================

		private void Ensure3DVisuals()
		{
			if (_upperScan == null || _lowerScan == null) return;
			_resources.EnsureInitialized();

			Shader lit = Shader.Find("Universal Render Pipeline/Simple Lit")
				?? Shader.Find("Universal Render Pipeline/Lit")
				?? Shader.Find("Standard");
			Shader unlit = Shader.Find("Universal Render Pipeline/Unlit")
				?? Shader.Find("Sprites/Default")
				?? Shader.Find("Unlit/Color");

			_upperMat ??= CreateOpaqueMat(lit, "WalaMat_Upper");
			_lowerMat ??= CreateOpaqueMat(lit, "WalaMat_Lower");
			_deltaMat ??= CreateOpaqueMat(unlit, "WalaMat_Delta");
			RefreshMaterialsFromConfig();

			if (_upperRootObj == null || _upperRootObj.transform.parent != _upperScan.transform)
			{
				if (_upperRootObj != null) UnityEngine.Object.Destroy(_upperRootObj);
				_upperRootObj = new GameObject("WalaRidge_UpperVisuals");
				_upperRootObj.transform.SetParent(_upperScan.transform, false);
				_upperRootObj.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
				_upperRootObj.transform.localScale = Vector3.one;

				_pointObjs[SlotUpperRight] = CreateMeshObj(_upperRootObj.transform, "WalaPt_Upper16", _resources.SharedSphereMesh, _upperMat);
				_pointObjs[SlotUpperLeft]  = CreateMeshObj(_upperRootObj.transform, "WalaPt_Upper26", _resources.SharedSphereMesh, _upperMat);
				_upperWidthRod = CreateMeshObj(_upperRootObj.transform, "WalaRod_UpperWidth", _resources.SharedRodMesh, _upperMat);
				_upperDropRod  = CreateMeshObj(_upperRootObj.transform, "WalaRod_UpperDrop",  _resources.SharedRodMesh, _resources.HelperLineMaterial);
				_upperLabel = Create3DLabel(_upperRootObj.transform, "WalaLabel_UpperWidth");
				_deltaLabel = Create3DLabel(_upperRootObj.transform, "WalaLabel_Delta");
			}

			if (_lowerRootObj == null || _lowerRootObj.transform.parent != _lowerScan.transform)
			{
				if (_lowerRootObj != null) UnityEngine.Object.Destroy(_lowerRootObj);
				_lowerRootObj = new GameObject("WalaRidge_LowerVisuals");
				_lowerRootObj.transform.SetParent(_lowerScan.transform, false);
				_lowerRootObj.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
				_lowerRootObj.transform.localScale = Vector3.one;

				_pointObjs[SlotLowerRight] = CreateMeshObj(_lowerRootObj.transform, "WalaPt_Lower46", _resources.SharedSphereMesh, _lowerMat);
				_pointObjs[SlotLowerLeft]  = CreateMeshObj(_lowerRootObj.transform, "WalaPt_Lower36", _resources.SharedSphereMesh, _lowerMat);
				_lowerWidthRod = CreateMeshObj(_lowerRootObj.transform, "WalaRod_LowerWidth", _resources.SharedRodMesh, _lowerMat);
				_lowerDropRod  = CreateMeshObj(_lowerRootObj.transform, "WalaRod_LowerDrop",  _resources.SharedRodMesh, _resources.HelperLineMaterial);
				_lowerLabel = Create3DLabel(_lowerRootObj.transform, "WalaLabel_LowerWidth");
			}
		}

		private void Refresh3DVisuals()
		{
			if (!_isToolActive || _upperScan == null || _lowerScan == null || !_states.TryGetValue(_activeOption, out OptionState st))
			{
				SetVisualsVisible(false);
				return;
			}

			Ensure3DVisuals();

			AnalysisVisualComponents mask = Config.Instance != null ? Config.Instance.analysisVisuals : AnalysisVisualComponents.Everything;
			bool showWala = (mask & AnalysisVisualComponents.WalaRidgeVisuals) != 0;
			bool showLabels = (mask & AnalysisVisualComponents.MeasurementLabels3D) != 0;

			SetVisualsVisible(showWala);
			if (!showWala) return;

			float ptDia = AnalysisVisualResources.GetPointLocalDiameter();
			float mainR = AnalysisVisualResources.GetMainLineLocalRadius() * 1.15f;
			float helperR = AnalysisVisualResources.GetHelperLineLocalRadius();

			// Place landmark spheres
			for (int i = 0; i < 4; i++)
			{
				GameObject obj = _pointObjs[i];
				if (obj == null) continue;
				obj.SetActive(st.hasPoint[i]);
				if (st.hasPoint[i])
				{
					Vector3 safeN = st.localNormal[i].sqrMagnitude > 1e-6f ? st.localNormal[i].normalized : Vector3.up;
					obj.transform.SetLocalPositionAndRotation(st.localPos[i], Quaternion.LookRotation(safeN));
					obj.transform.localScale = Vector3.one * ptDia;
				}
			}

			string projTag = st.projectOntoOcclusalPlane ? " [Occl]" : " [3D]";

			// Upper transversal bar
			bool hasUpper = st.hasPoint[SlotUpperRight] && st.hasPoint[SlotUpperLeft];
			if (hasUpper)
			{
				Vector3 a = st.localPos[SlotUpperRight];
				Vector3 b = st.localPos[SlotUpperLeft];
				Vector3 delta = b - a;
				if (st.projectOntoOcclusalPlane && _upperScan.ReferenceFrame.isValid)
				{
					Vector3 projDelta = Vector3.ProjectOnPlane(delta, _upperScan.ReferenceFrame.superiorAxisLocal);
					Vector3 bProj = a + projDelta;
					PlaceRod(_upperWidthRod, a, bProj, mainR, _upperMat);
					PlaceRod(_upperDropRod, bProj, b, helperR, _resources.HelperLineMaterial);
					b = bProj;
				}
				else
				{
					PlaceRod(_upperWidthRod, a, b, mainR, _upperMat);
					if (_upperDropRod != null) _upperDropRod.SetActive(false);
				}

				Vector3 lift = _upperScan.ReferenceFrame.isValid ? -_upperScan.ReferenceFrame.superiorAxisLocal : Vector3.down;
				string uPrefix = _activeOption == WalaAnalysisOption.OptionB_TrueWala ? "W_max FA" : "W_max Palatal";
				Update3DLabel(_upperLabel, showLabels, ((a + b) * 0.5f) + (lift * MeasurementUnits.MillimetersToRawLocal(2.4f)),
					$"{uPrefix}: {MeasurementUnits.FormatLengthFromMm(st.upperWidthMm)}{projTag}",
					scaleFactor: 0.95f,
					colorOverride: null);

				if (st.isComplete)
				{
					float tol = Config.Instance != null ? Config.Instance.walaIdealToleranceMm : 0.5f;
					Color deltaCol = st.deltaMm < -tol
						? (Config.Instance != null ? Config.Instance.walaDeltaDeficitColor : new Color(0.92f, 0.28f, 0.25f, 1f))
						: (st.deltaMm > tol
							? (Config.Instance != null ? Config.Instance.walaDeltaExcessColor : new Color(0.95f, 0.62f, 0.08f, 1f))
							: (Config.Instance != null ? Config.Instance.walaDeltaIdealColor : new Color(0.00f, 0.72f, 0.58f, 1f)));

					string dText = st.recommendedExpansionMm > 0.01f
						? $"\u0394 = {MeasurementUnits.FormatLengthFromMm(st.deltaMm, includeSign: true)} | Expand {MeasurementUnits.FormatLengthFromMm(st.recommendedExpansionMm)}"
						: $"\u0394 = {MeasurementUnits.FormatLengthFromMm(st.deltaMm, includeSign: true)} (Ideal / Wide)";
					Update3DLabel(_deltaLabel, showLabels, ((a + b) * 0.5f) + (lift * MeasurementUnits.MillimetersToRawLocal(5.5f)),
						dText, scaleFactor: 1.05f, colorOverride: deltaCol);
				}
				else if (_deltaLabel != null)
				{
					_deltaLabel.gameObject.SetActive(false);
				}
			}
			else
			{
				if (_upperWidthRod != null) _upperWidthRod.SetActive(false);
				if (_upperDropRod != null) _upperDropRod.SetActive(false);
				if (_upperLabel != null) _upperLabel.gameObject.SetActive(false);
				if (_deltaLabel != null) _deltaLabel.gameObject.SetActive(false);
			}

			// Lower transversal bar
			bool hasLower = st.hasPoint[SlotLowerRight] && st.hasPoint[SlotLowerLeft];
			if (hasLower)
			{
				Vector3 a = st.localPos[SlotLowerRight];
				Vector3 b = st.localPos[SlotLowerLeft];
				Vector3 delta = b - a;
				if (st.projectOntoOcclusalPlane && _lowerScan.ReferenceFrame.isValid)
				{
					Vector3 projDelta = Vector3.ProjectOnPlane(delta, _lowerScan.ReferenceFrame.superiorAxisLocal);
					Vector3 bProj = a + projDelta;
					PlaceRod(_lowerWidthRod, a, bProj, mainR, _lowerMat);
					PlaceRod(_lowerDropRod, bProj, b, helperR, _resources.HelperLineMaterial);
					b = bProj;
				}
				else
				{
					PlaceRod(_lowerWidthRod, a, b, mainR, _lowerMat);
					if (_lowerDropRod != null) _lowerDropRod.SetActive(false);
				}

				Vector3 lift = _lowerScan.ReferenceFrame.isValid ? _lowerScan.ReferenceFrame.superiorAxisLocal : Vector3.up;
				string lPrefix = _activeOption == WalaAnalysisOption.OptionA_Teeth ? "W_man Fossa" : "W_WALA";
				Update3DLabel(_lowerLabel, showLabels, ((a + b) * 0.5f) + (lift * MeasurementUnits.MillimetersToRawLocal(2.4f)),
					$"{lPrefix}: {MeasurementUnits.FormatLengthFromMm(st.lowerWidthMm)}{projTag}",
					scaleFactor: 0.95f,
					colorOverride: null);
			}
			else
			{
				if (_lowerWidthRod != null) _lowerWidthRod.SetActive(false);
				if (_lowerDropRod != null) _lowerDropRod.SetActive(false);
				if (_lowerLabel != null) _lowerLabel.gameObject.SetActive(false);
			}
		}

		private void SetVisualsVisible(bool visible)
		{
			if (_upperRootObj != null) _upperRootObj.SetActive(visible);
			if (_lowerRootObj != null) _lowerRootObj.SetActive(visible);
		}

		private void RefreshMaterialsFromConfig()
		{
			Color uCol = Config.Instance != null ? Config.Instance.walaUpperColor : new Color(0.10f, 0.45f, 0.91f, 1.00f);
			Color lCol = Config.Instance != null ? Config.Instance.walaLowerColor : new Color(0.00f, 0.72f, 0.58f, 1.00f);
			ApplyColor(_upperMat, uCol);
			ApplyColor(_lowerMat, lCol);
		}

		private void Update3DLabel(TextMeshPro tmp, bool visible, Vector3 localPos, string text, float scaleFactor, Color? colorOverride)
		{
			if (tmp == null) return;
			tmp.gameObject.SetActive(visible);
			if (!visible) return;

			tmp.transform.localPosition = localPos;
			bool dirty = tmp.text != text;
			if (dirty) tmp.text = text;

			float baseMm = Config.Instance != null ? Config.Instance.analysisLabelFontSizeMult : 22f;
			float rawFont = Mathf.Max(MeasurementUnits.MillimetersToRawLocal(baseMm) * scaleFactor, 0.5f);
			if (!Mathf.Approximately(tmp.fontSize, rawFont))
			{
				tmp.fontSize = rawFont;
				dirty = true;
			}

			tmp.color = colorOverride ?? (Config.Instance != null ? Config.Instance.fdiNumberTextColor : Color.white);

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

		// =========================================================================
		// HELPERS
		// =========================================================================

		private void SetSlotFromWorld(OptionState st, int slot, Vector3 worldPos, Vector3 worldNormal)
		{
			ScanController owner = (slot == SlotUpperRight || slot == SlotUpperLeft) ? _upperScan : _lowerScan;
			if (owner == null) return;

			st.hasPoint[slot] = true;
			st.localPos[slot] = owner.transform.InverseTransformPoint(worldPos);
			Vector3 ln = owner.transform.InverseTransformDirection(worldNormal).normalized;
			st.localNormal[slot] = ln.sqrMagnitude > 1e-6f ? ln : Vector3.up;
		}

		private bool ValidateJawConsistency(out string error)
		{
			error = null;
			if (_upperScan == null || _lowerScan == null)
			{
				error = "Paired Upper & Lower casts are required.";
				return false;
			}
			if (!_upperScan.ReferenceFrame.isValid || !_lowerScan.ReferenceFrame.isValid ||
				_upperScan.jawType != _upperScan.ReferenceFrame.baseBuiltJawType ||
				_lowerScan.jawType != _lowerScan.ReferenceFrame.baseBuiltJawType ||
				_upperScan.jawType != ScanController.JawType.Upper ||
				_lowerScan.jawType != ScanController.JawType.Lower)
			{
				error = "Upper/Lower jaw labels differ between Base Builder and Segmentation.";
				return false;
			}
			return true;
		}

		private static int GetNextMissingSlot(OptionState st)
		{
			for (int i = 0; i < 4; i++)
			{
				if (!st.hasPoint[i]) return i;
			}
			return -1;
		}

		private int ResolveClosestSlotOnJaw(OptionState st, ScanController hitScan, Vector3 worldPos)
		{
			if (hitScan == _upperScan)
			{
				Vector3 lp = _upperScan.transform.InverseTransformPoint(worldPos);
				float dR = (lp - st.localPos[SlotUpperRight]).sqrMagnitude;
				float dL = (lp - st.localPos[SlotUpperLeft]).sqrMagnitude;
				return dR <= dL ? SlotUpperRight : SlotUpperLeft;
			}
			if (hitScan == _lowerScan)
			{
				Vector3 lp = _lowerScan.transform.InverseTransformPoint(worldPos);
				float dR = (lp - st.localPos[SlotLowerRight]).sqrMagnitude;
				float dL = (lp - st.localPos[SlotLowerLeft]).sqrMagnitude;
				return dR <= dL ? SlotLowerRight : SlotLowerLeft;
			}
			return -1;
		}

		private static bool IsSlotToothLandmark(WalaAnalysisOption option, int slot, out int requiredFdi)
		{
			requiredFdi = -1;
			if (slot == SlotUpperRight) { requiredFdi = 16; return true; }
			if (slot == SlotUpperLeft)  { requiredFdi = 26; return true; }

			if (option == WalaAnalysisOption.OptionA_Teeth)
			{
				if (slot == SlotLowerRight) { requiredFdi = 46; return true; }
				if (slot == SlotLowerLeft)  { requiredFdi = 36; return true; }
			}

			// Lower slots in Options B & C are mucogingival WALA Ridge points on gingiva (not tooth crowns)
			return false;
		}

		private bool AreRequiredTeethSegmentedForOption(WalaAnalysisOption option)
		{
			bool upperReady = IsToothSegmented(_upperScan, 16) && IsToothSegmented(_upperScan, 26);
			if (!upperReady) return false;
			if (option == WalaAnalysisOption.OptionA_Teeth)
				return IsToothSegmented(_lowerScan, 46) && IsToothSegmented(_lowerScan, 36);
			return true;
		}

		private static bool IsToothSegmented(ScanController scan, int fdi)
		{
			return scan != null && scan.TeethData != null &&
				scan.TeethData.TryGetValue(fdi, out ToothData t) &&
				t != null && t.IsSegmented;
		}

		public static string GetSlotLabel(WalaAnalysisOption option, int slot)
		{
			return option switch
			{
				WalaAnalysisOption.OptionA_Teeth => slot switch
				{
					SlotUpperRight => "Upper 16 Mesial-Palatal Cusp",
					SlotUpperLeft  => "Upper 26 Mesial-Palatal Cusp",
					SlotLowerRight => "Lower 46 Central Fossa",
					SlotLowerLeft  => "Lower 36 Central Fossa",
					_              => "WALA Landmark"
				},
				WalaAnalysisOption.OptionB_TrueWala => slot switch
				{
					SlotUpperRight => "Upper 16 Buccal FA Point",
					SlotUpperLeft  => "Upper 26 Buccal FA Point",
					SlotLowerRight => "Lower Right WALA Ridge (below 46)",
					SlotLowerLeft  => "Lower Left WALA Ridge (below 36)",
					_              => "WALA Landmark"
				},
				_ => slot switch
				{
					SlotUpperRight => "Upper 16 Mesial-Palatal Cusp",
					SlotUpperLeft  => "Upper 26 Mesial-Palatal Cusp",
					SlotLowerRight => "Lower Right WALA Ridge (below 46)",
					SlotLowerLeft  => "Lower Left WALA Ridge (below 36)",
					_              => "WALA Landmark"
				}
			};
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
			obj.AddComponent<FdiLabelBillboard>();
			TextMeshPro tmp = obj.AddComponent<TextMeshPro>();
			tmp.alignment = TextAlignmentOptions.Center;
			tmp.sortingOrder = 22;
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

		private static Material CreateOpaqueMat(Shader shader, string name)
		{
			Material mat = new(shader) { name = name };
			if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 0f);
			if (mat.HasProperty("_SpecularHighlights")) mat.SetFloat("_SpecularHighlights", 0f);
			if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.22f);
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
