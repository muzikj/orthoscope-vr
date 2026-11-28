using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using static Config;

public struct ExtractedToothMeshData
{
	public int fdiNumber;
	public Vector3[] vertices;
	public Vector3[] normals;
	public Vector2[] uvs;
	public int[] triangles;
	public Color[] colors;
	public Vector3 localCentroid;
}

public enum ToothSkipReason
{
	LoopTooSmall,
	OutsideWidthPair,
	NoMeshInsideLoop,
	OverlappedByNeighbor,
	TooFewTriangles
}

public struct SkippedToothInfo
{
	public int fdiNumber;
	public ToothSkipReason reason;
}

public struct SegmentationBatchResult
{
	public List<ExtractedToothMeshData> extractedTeeth;
	public List<SkippedToothInfo> skippedTeeth;
	public Vector3[] remainingGingivaVertices;
	public Vector3[] remainingGingivaNormals;
	public Vector2[] remainingGingivaUvs;
	public int[] remainingGingivaTriangles;
	public Color[] remainingGingivaColors;
	public int[] vertexFdiLabels;
}

public interface IToothSegmenter
{
	Task<SegmentationBatchResult> SegmentJawAsync(ScanController scan);
}

/// <summary>
/// Keeps FDI tooth badges readable from any VR viewing angle without clipping into the crown.
/// </summary>
public class FdiLabelBillboard : MonoBehaviour
{
	private void LateUpdate()
	{
		Camera cam = Camera.main;
		if (cam == null) return;
		Vector3 toLabel = transform.position - cam.transform.position;
		if (toLabel.sqrMagnitude > 1e-6f)
		{
			transform.rotation = Quaternion.LookRotation(toLabel, cam.transform.up);
		}
	}
}

public class ToothSegmentationManager : MonoBehaviour, IToothSegmenter
{
	public static ToothSegmentationManager Instance { get; private set; }

	public bool IsActive { get; private set; } = false;
	public SegmentationStage CurrentStage { get; private set; } = SegmentationStage.Inactive;
	public int CurrentToothFDI { get; private set; } = -1;
	public GameObject LastPlacedPairMarkObj { get; private set; }

	// Active editing context: either 1 scan (_activeScan, _pairedSecondaryScan == null)
	// or a paired Upper + Lower set sharing the same segmentation stage.
	private ScanController _activeScan;
	private ScanController _pairedSecondaryScan;
	private bool _isProcessing = false;
	private int _hoveredAxisFdi = -1;

	public bool IsPairedContext => _activeScan != null && _pairedSecondaryScan != null;

	private static readonly int[] WisdomTeethFDI = { 18, 28, 38, 48 };

	// Backup of the intact scan mesh before Stage 4 cuts out the teeth, enabling unlocking & recalculation
	private class OriginalScanBackup
	{
		public Vector3[] vertices;
		public int[] triangles;
		public Vector3[] normals;
		public Vector2[] uvs;
		public Color[] colors;
		public Material originalMaterial;
		public Material doubleSidedOriginalMaterial;
		public Vector3 archUpLocal;
		public MeshCollider tightGrabCollider;
		public XRBaseInteractable.MovementType originalMovementType;
		public bool hasSavedMovementType;
	}

	private readonly Dictionary<ScanController, OriginalScanBackup> _scanBackups = new();

	// Runtime fallback materials & shared procedural meshes
	private Material _fallbackDiskMat;
	private Material _fallbackDiskSelectedMat;
	private Material _fallbackCaliperMat;
	private Material _fallbackCaliperSelectedMat;
	private Material _fallbackAxisMat;
	private Material _fallbackCrownDotMat;
	private Material _fallbackTeethWhiteMat;
	private Material _fallbackGingivaPinkMat;
	private Material _fallbackSelectedCyanMat;
	private Material _doubleSidedToothMatCache;
	private Material _doubleSidedToothMatSource;
	private Material _doubleSidedHighlightMatCache;
	private Material _doubleSidedHighlightMatSource;
	private Material _doubleSidedGingivaMatCache;
	private Material _doubleSidedGingivaMatSource;
	private Material _fdiLabelRuntimeMat;
	private Material _fdiLabelRuntimeMatSource;
	private Mesh _sharedDiskMesh;
	private Mesh _sharedArrowheadMesh;

    private struct DisjointToothJobInput
    {
        public int fdiNumber;
        public bool hasCrownSurfacePoint;
        public Vector3 crownCenterLocal;
        public Vector3 pairMidpointLocal;
        public float halfWidthLocal;     // Half of Stage 1 Mesial-Distal width (weights interproximal splits by tooth size)
        public Vector3 xMdLocal;         // Mesial -> Distal unit axis
        public Vector3 yAxisLocal;       // Stage 2 Tooth Long Axis (Crown -> Arrow Head)
        public Vector3 zBlLocal;         // Buccolingual unit axis

        public Vector3 loopCentroid3DLocal;
        public float loopMaxRadius3DLocal;
        public float minMarginY;
        public float maxMarginY;
        public float polyMinX;
        public float polyMaxX;
        public float polyMinZ;
        public float polyMaxZ;
        public Vector3[] denseSpline3DLocal;
        public Vector2[] loopPoly2D;
    }

    private void Awake()
	{
		if (Instance != null && Instance != this) Destroy(gameObject);
		else Instance = this;
	}

	private void OnEnable()
	{
		UIEvents.OnToggleSegmentationModeRequested += HandleToggleMode;
		UIEvents.OnSelectToothRequested += HandleSelectTooth;
		UIEvents.OnMarkToothMissingRequested += HandleMarkToothMissing;
		UIEvents.OnToggleCurrentToothMissingRequested += HandleToggleCurrentToothMissing;
		UIEvents.OnClearCurrentToothRequested += HandleClearCurrentTooth;
		UIEvents.OnExecuteSegmentationRequested += HandleAdvanceStageRequested;
		UIEvents.OnUnlockPreviousSegmentationStageRequested += HandleUnlockPreviousStageRequested;
		UIEvents.OnSetSegmentationStageRequested += HandleSetStageRequested;
		UIEvents.OnSetSelectedScansJawTypeRequested += HandleSetSelectedScansJawType;
		UIEvents.OnPairSelectedScansRequested += HandlePairSelectedScans;
		UIEvents.OnUnpairSelectedScansRequested += HandleUnpairSelectedScans;
		UIEvents.OnRepaintSegmentationUIRequested += HandleRepaintSegmentationUI;
		Config.OnVisualConfigChanged += HandleVisualConfigChanged;
	}

	private void OnDisable()
	{
		UIEvents.OnToggleSegmentationModeRequested -= HandleToggleMode;
		UIEvents.OnSelectToothRequested -= HandleSelectTooth;
		UIEvents.OnMarkToothMissingRequested -= HandleMarkToothMissing;
		UIEvents.OnToggleCurrentToothMissingRequested -= HandleToggleCurrentToothMissing;
		UIEvents.OnClearCurrentToothRequested -= HandleClearCurrentTooth;
		UIEvents.OnExecuteSegmentationRequested -= HandleAdvanceStageRequested;
		UIEvents.OnUnlockPreviousSegmentationStageRequested -= HandleUnlockPreviousStageRequested;
		UIEvents.OnSetSegmentationStageRequested -= HandleSetStageRequested;
		UIEvents.OnSetSelectedScansJawTypeRequested -= HandleSetSelectedScansJawType;
		UIEvents.OnPairSelectedScansRequested -= HandlePairSelectedScans;
		UIEvents.OnUnpairSelectedScansRequested -= HandleUnpairSelectedScans;
		UIEvents.OnRepaintSegmentationUIRequested -= HandleRepaintSegmentationUI;
		Config.OnVisualConfigChanged -= HandleVisualConfigChanged;
	}

	private void OnDestroy()
	{
		if (_fdiLabelRuntimeMat != null) Destroy(_fdiLabelRuntimeMat);
	}

	// ACTIVE CONTEXT, JAW ASSIGNMENT, PAIRING & REPAINT
	private List<ScanController> GetActiveScans()
	{
		List<ScanController> list = new(2);
		if (_activeScan != null) list.Add(_activeScan);
		if (_pairedSecondaryScan != null && _pairedSecondaryScan != _activeScan) list.Add(_pairedSecondaryScan);
		return list;
	}

	public bool IsScanInActiveContext(ScanController scan)
	{
		return scan != null && (scan == _activeScan || scan == _pairedSecondaryScan);
	}

	public ScanController GetScanForFdi(int fdiNumber)
	{
		if (_activeScan == null || fdiNumber <= 0) return null;

		bool isLowerFdi = fdiNumber >= 30;

		if (_pairedSecondaryScan != null)
		{
			if (_activeScan.jawType == ScanController.JawType.Upper && _pairedSecondaryScan.jawType == ScanController.JawType.Lower)
				return isLowerFdi ? _pairedSecondaryScan : _activeScan;
			if (_activeScan.jawType == ScanController.JawType.Lower && _pairedSecondaryScan.jawType == ScanController.JawType.Upper)
				return isLowerFdi ? _activeScan : _pairedSecondaryScan;
			return _activeScan;
		}

		if (_activeScan.jawType == ScanController.JawType.Upper)
			return isLowerFdi ? null : _activeScan;
		if (_activeScan.jawType == ScanController.JawType.Lower)
			return isLowerFdi ? _activeScan : null;

		// Unassigned scan allows all 32 FDIs
		return _activeScan;
	}

	public bool IsFdiAllowedInActiveContext(int fdiNumber) => GetScanForFdi(fdiNumber) != null;

	private static List<ScanController> GetAllScansOrderedByImport()
	{
		ScanController[] raw = FindObjectsByType<ScanController>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
		List<ScanController> list = new(raw);
		list.Sort((a, b) => a.ImportOrder.CompareTo(b.ImportOrder));
		return list;
	}

	private static List<ScanController> GetSelectedScansOrderedByImport()
	{
		List<ScanController> all = GetAllScansOrderedByImport();
		List<ScanController> selected = new();
		foreach (var s in all)
			if (s.Selected) selected.Add(s);
		return selected;
	}

	private static void NormalizePairOrder(ScanController a, ScanController b, out ScanController primary, out ScanController secondary)
	{
		if (a != null && b != null && a.jawType == ScanController.JawType.Lower && b.jawType == ScanController.JawType.Upper)
		{
			primary = b;
			secondary = a;
		}
		else
		{
			primary = a;
			secondary = b;
		}
	}

	/// <summary>
	/// Resolves the valid editing/UI context from current scene selection:
	/// - 0 selected: implicitly uses the first imported scan (plus its paired partner if paired).
	/// - 1 selected: valid for Unassigned, Upper, or Lower (plus its paired partner if paired).
	/// - 2 selected: valid ONLY if those 2 scans are paired with each other.
	/// - 3+ selected: illegal.
	/// </summary>
	private bool TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out string errorMessage)
	{
		primary = null;
		secondary = null;
		errorMessage = null;

		List<ScanController> allScans = GetAllScansOrderedByImport();
		if (allScans.Count == 0)
		{
			errorMessage = "No scans found in the scene! Import a scan first.";
			return false;
		}

		List<ScanController> selected = new();
		foreach (var s in allScans)
			if (s.Selected) selected.Add(s);

		if (selected.Count == 0)
		{
			ScanController first = allScans[0];
			if (first.PairedScan != null)
				NormalizePairOrder(first, first.PairedScan, out primary, out secondary);
			else
				primary = first;
			return true;
		}

		if (selected.Count == 1)
		{
			ScanController single = selected[0];
			if (single.PairedScan != null)
				NormalizePairOrder(single, single.PairedScan, out primary, out secondary);
			else
				primary = single;
			return true;
		}

		if (selected.Count == 2)
		{
			ScanController a = selected[0];
			ScanController b = selected[1];
			if (a.PairedScan == b && b.PairedScan == a)
			{
				NormalizePairOrder(a, b, out primary, out secondary);
				return true;
			}

			errorMessage = $"Illegal selection: '{a.name}' ({a.jawType}) and '{b.name}' ({b.jawType}) are not paired together!\nPair them first or select 1 scan.";
			return false;
		}

		errorMessage = $"Illegal selection: {selected.Count} scans selected.\nSelect 1 scan or 1 paired Upper+Lower set.";
		return false;
	}

	private void SetActiveContext(ScanController primary, ScanController secondary)
	{
		if (secondary == primary) secondary = null;

		List<ScanController> previousScans = GetActiveScans();

		_activeScan = primary;
		_pairedSecondaryScan = secondary;
		_hoveredAxisFdi = -1;

		// Release collider/handle overrides on scans leaving the active context
		foreach (var oldScan in previousScans)
		{
			if (oldScan == null || IsScanInActiveContext(oldScan)) continue;
			SetAxisHandlesInteractable(oldScan, false);
			if (!ScanHasAnySegmentedTeeth(oldScan))
			{
				SetScanTightMeshGrabCollider(oldScan, false);
			}
		}

		List<ScanController> currentScans = GetActiveScans();
		foreach (var scan in currentScans)
		{
			EnsureScanInitialized(scan);
		}

		if (IsActive && currentScans.Count > 0)
		{
			bool needsTightGrab = (CurrentStage == SegmentationStage.EditAxes || CurrentStage == SegmentationStage.ExtractedMeshes);
			foreach (var scan in currentScans)
			{
				SetScanTightMeshGrabCollider(scan, needsTightGrab || ScanHasAnySegmentedTeeth(scan));
				if (CurrentStage == SegmentationStage.EditAxes)
				{
					GenerateOrRefreshAllToothAxes(scan);
				}
				ApplyStageVisualVisibility(scan);
			}

			if (CurrentToothFDI == -1 || !IsFdiAllowedInActiveContext(CurrentToothFDI))
			{
				if (CurrentStage == SegmentationStage.EditAxes)
				{
					AutoSelectFirstAvailableTooth();
				}
				else if (CurrentStage == SegmentationStage.MarkPairs || CurrentStage == SegmentationStage.DefineBounds)
				{
					if (!TrySelectNextIncompleteToothInCurrentStage(showMessage: false))
					{
						CurrentToothFDI = -1;
					}
				}
				else
				{
					CurrentToothFDI = -1;
				}
			}
		}

		RefreshOdontogramColorsForCurrentStage();
	}

	public void HandleScanDestroyed(ScanController scan)
	{
		if (scan == null) return;
		_scanBackups.Remove(scan);

		if (scan == _activeScan || scan == _pairedSecondaryScan)
		{
			ScanController remaining = (scan == _activeScan) ? _pairedSecondaryScan : _activeScan;
			_activeScan = remaining;
			_pairedSecondaryScan = null;
			if (_activeScan == null)
			{
				IsActive = false;
				CurrentStage = SegmentationStage.Inactive;
				CurrentToothFDI = -1;
			}
			RefreshOdontogramColorsForCurrentStage();
		}
	}

	private void HandleSetSelectedScansJawType(ScanController.JawType targetType)
	{
		if (_isProcessing) return;

		List<ScanController> selected = GetSelectedScansOrderedByImport();
		if (selected.Count == 0)
		{
			UIEvents.RequestUIMessage($"Select at least one scan first to mark as {targetType}!");
			return;
		}

		List<string> updatedNames = new();
		List<string> unpairWarnings = new();
		List<string> conflictErrors = new();
		bool activeContextChanged = false;

		foreach (var scan in selected)
		{
			EnsureScanInitialized(scan);

			// Conflict check: ignore Missing completely; check only actual placed data in the opposite arch
			if (targetType == ScanController.JawType.Upper && scan.HasPlacedDataInArch(upperArch: false))
			{
				conflictErrors.Add($"'{scan.name}' has placed Lower tooth data");
				continue;
			}
			if (targetType == ScanController.JawType.Lower && scan.HasPlacedDataInArch(upperArch: true))
			{
				conflictErrors.Add($"'{scan.name}' has placed Upper tooth data");
				continue;
			}

			if (scan.jawType == targetType)
			{
				updatedNames.Add(scan.name);
				continue;
			}

			if (scan.PairedScan != null)
			{
				ScanController oldPartner = scan.PairedScan;
				scan.ClearPairedScan();
				oldPartner.ClearPairedScan();
				unpairWarnings.Add($"Unpaired '{scan.name}' from '{oldPartner.name}'");

				if (IsScanInActiveContext(scan) || IsScanInActiveContext(oldPartner))
					activeContextChanged = true;
			}

			scan.jawType = targetType;
			updatedNames.Add(scan.name);

			if (IsScanInActiveContext(scan))
				activeContextChanged = true;
		}

		// Keep UI in sync immediately
		if (selected.Count == 1 && conflictErrors.Count == 0)
		{
			SetActiveContext(selected[0], selected[0].PairedScan);
		}
		else if (activeContextChanged)
		{
			ScanController newPrimary = _activeScan;
			ScanController newSecondary = (newPrimary != null) ? newPrimary.PairedScan : null;
			SetActiveContext(newPrimary, newSecondary);
		}

		List<string> messageLines = new();
		if (updatedNames.Count > 0)
		{
			messageLines.Add($"Set {string.Join(", ", updatedNames)} -> {targetType}.");
		}
		if (unpairWarnings.Count > 0)
		{
			messageLines.Add($"Warning: {string.Join("; ", unpairWarnings)} (jaw type changed).");
		}
		if (conflictErrors.Count > 0)
		{
			messageLines.Add($"Blocked ({targetType}): {string.Join("; ", conflictErrors)}.");
		}

		UIEvents.RequestUIMessage(string.Join("\n", messageLines));
	}

	private void HandlePairSelectedScans()
	{
		if (_isProcessing) return;

		List<ScanController> selected = GetSelectedScansOrderedByImport();
		if (selected.Count != 2)
		{
			UIEvents.RequestUIMessage($"Select exactly 2 scans (1 Upper + 1 Lower) to pair/unpair! ({selected.Count} selected)");
			return;
		}

		ScanController a = selected[0];
		ScanController b = selected[1];

		// Toggle off if these exact two scans are already paired with each other
		if (a.PairedScan == b && b.PairedScan == a)
		{
			a.ClearPairedScan();
			b.ClearPairedScan();

			if (IsScanInActiveContext(a) || IsScanInActiveContext(b))
			{
				ScanController keepScan = (_activeScan == b) ? b : a;
				SetActiveContext(keepScan, null);
			}

			UIEvents.RequestUIMessage($"Warning: Unpaired '{a.name}' and '{b.name}'.");
			return;
		}

		bool validUpperLower =
			(a.jawType == ScanController.JawType.Upper && b.jawType == ScanController.JawType.Lower) ||
			(a.jawType == ScanController.JawType.Lower && b.jawType == ScanController.JawType.Upper);

		if (!validUpperLower)
		{
			UIEvents.RequestUIMessage($"Cannot pair '{a.name}' ({a.jawType}) and '{b.name}' ({b.jawType}).\nMust select 1 Upper and 1 Lower scan!");
			return;
		}

		NormalizePairOrder(a, b, out ScanController upper, out ScanController lower);

		List<string> repairWarnings = new();
		if (upper.PairedScan != null)
		{
			ScanController oldU = upper.PairedScan;
			oldU.ClearPairedScan();
			upper.ClearPairedScan();
			repairWarnings.Add($"Unpaired '{upper.name}' from '{oldU.name}'");
		}
		if (lower.PairedScan != null)
		{
			ScanController oldL = lower.PairedScan;
			oldL.ClearPairedScan();
			lower.ClearPairedScan();
			repairWarnings.Add($"Unpaired '{lower.name}' from '{oldL.name}'");
		}

		upper.SetPairedScan(lower);
		lower.SetPairedScan(upper);

		SetActiveContext(upper, lower);

		if (repairWarnings.Count > 0)
		{
			UIEvents.RequestUIMessage($"Warning: Re-paired! {string.Join("; ", repairWarnings)}.\nPaired Upper '{upper.name}' + Lower '{lower.name}'.");
		}
		else
		{
			UIEvents.RequestUIMessage($"Paired Upper '{upper.name}' + Lower '{lower.name}'! UI showing all 32 teeth.");
		}
	}

	private void HandleUnpairSelectedScans()
	{
		if (_isProcessing) return;

		List<ScanController> selected = GetSelectedScansOrderedByImport();
		if (selected.Count == 0)
		{
			UIEvents.RequestUIMessage("Select a paired scan first to unpair!");
			return;
		}

		List<string> notices = new();
		bool affectedActive = false;

		foreach (var scan in selected)
		{
			if (scan.PairedScan == null) continue;
			ScanController partner = scan.PairedScan;
			scan.ClearPairedScan();
			partner.ClearPairedScan();
			notices.Add($"'{scan.name}' <-> '{partner.name}'");

			if (IsScanInActiveContext(scan) || IsScanInActiveContext(partner))
				affectedActive = true;
		}

		if (notices.Count == 0)
		{
			UIEvents.RequestUIMessage("None of the selected scans are currently paired.");
			return;
		}

		if (affectedActive)
		{
			SetActiveContext(_activeScan, _activeScan != null ? _activeScan.PairedScan : null);
		}

		UIEvents.RequestUIMessage($"Warning: Unpaired {string.Join(", ", notices)}.");
	}

	private void HandleRepaintSegmentationUI()
	{
		if (_isProcessing) return;

		if (!TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out string error))
		{
			UIEvents.RequestUIMessage(error);
			return;
		}

		SetActiveContext(primary, secondary);

		if (secondary != null)
		{
			UIEvents.RequestUIMessage($"UI Repainted: Paired Upper '{primary.name}' + Lower '{secondary.name}' (32 teeth).");
		}
		else
		{
			string countInfo = primary.jawType == ScanController.JawType.Unassigned ? "32 teeth" : "16 teeth";
			UIEvents.RequestUIMessage($"UI Repainted: '{primary.name}' ({primary.jawType}, {countInfo}).");
		}
	}

	// INITIALIZATION, INTACT MESH BACKUP & COLLIDER MODE SWITCHING
	private void EnsureScanInitialized(ScanController scan)
	{
		if (scan == null) return;
		bool isFirstInit = scan.TeethData.Count == 0;
		if (isFirstInit)
			scan.InitializeTeethDictionary();

		foreach (int fdi in DentalAnatomyDatabase.UpperArchOrder)
			if (!scan.TeethData.ContainsKey(fdi)) scan.TeethData[fdi] = new ToothData { fdiNumber = fdi };
		foreach (int fdi in DentalAnatomyDatabase.LowerArchOrder)
			if (!scan.TeethData.ContainsKey(fdi)) scan.TeethData[fdi] = new ToothData { fdiNumber = fdi };

		// Default wisdom teeth (18, 28, 38, 48) to Missing so workflow starts on the 7th tooth (17 or 47)
		if (isFirstInit)
		{
			foreach (int wisdomFdi in WisdomTeethFDI)
			{
				if (scan.TeethData.TryGetValue(wisdomFdi, out ToothData wt) && wt.status == ToothStatus.Unmarked)
				{
					wt.status = ToothStatus.Missing;
				}
			}
		}

		if (!_scanBackups.ContainsKey(scan))
		{
			MeshFilter mf = scan.GetComponent<MeshFilter>();
			MeshRenderer mr = scan.GetComponent<MeshRenderer>();
			if (mf != null && mf.sharedMesh != null)
			{
				Mesh m = mf.sharedMesh;
				if (m.normals == null || m.normals.Length != m.vertexCount)
					m.RecalculateNormals();

				Vector3[] v = m.vertices;
				Vector3[] n = m.normals;
				Material trueOrigMat = (scan.modelTheme != null && scan.modelTheme.defaultMaterial != null)
					? scan.modelTheme.defaultMaterial
					: (mr != null ? mr.sharedMaterial : null);

				_scanBackups[scan] = new OriginalScanBackup
				{
					vertices = v,
					triangles = m.triangles,
					normals = n,
					uvs = m.uv,
					colors = m.colors,
					originalMaterial = trueOrigMat,
					doubleSidedOriginalMaterial = CreateDoubleSidedMaterialClone(trueOrigMat),
					archUpLocal = ComputeTrueArchOcclusalUpLocal(scan, m, v, n)
				};
			}
		}
	}

	private static bool ScanHasAnySegmentedTeeth(ScanController scan)
	{
		if (scan == null) return false;
		foreach (var kvp in scan.TeethData)
			if (kvp.Value.IsSegmented) return true;
		return false;
	}

	private void SetScanTightMeshGrabCollider(ScanController scan, bool useTightMeshCollider)
	{
		if (scan == null || !_scanBackups.TryGetValue(scan, out OriginalScanBackup backup)) return;

		BoxCollider boxCol = scan.GetComponent<BoxCollider>();
		XRGrabInteractable scanGrab = scan.GetComponent<XRGrabInteractable>();
		MeshFilter mf = scan.GetComponent<MeshFilter>();

		if (useTightMeshCollider)
		{
			if (boxCol != null) boxCol.enabled = false;

			if (backup.tightGrabCollider == null)
			{
				backup.tightGrabCollider = scan.gameObject.AddComponent<MeshCollider>();
				backup.tightGrabCollider.convex = false;
			}

			if (mf != null && mf.sharedMesh != null)
			{
				backup.tightGrabCollider.sharedMesh = null;
				backup.tightGrabCollider.sharedMesh = mf.sharedMesh;
			}
			backup.tightGrabCollider.enabled = true;

			if (scanGrab != null)
			{
				if (!backup.hasSavedMovementType)
				{
					backup.originalMovementType = scanGrab.movementType;
					backup.hasSavedMovementType = true;
				}
				scanGrab.movementType = XRBaseInteractable.MovementType.Instantaneous;

				scanGrab.colliders.Clear();
				scanGrab.colliders.Add(backup.tightGrabCollider);

				Transform baseChild = scan.transform.Find("Ortho_Upper_Final") ?? scan.transform.Find("Ortho_Lower_Final");
				if (baseChild != null && baseChild.TryGetComponent<Collider>(out var baseCol) && baseCol.enabled)
				{
					scanGrab.colliders.Add(baseCol);
				}

				if (scanGrab.enabled)
				{
					scanGrab.enabled = false;
					scanGrab.enabled = true;
				}
			}
		}
		else
		{
			if (backup.tightGrabCollider != null)
			{
				backup.tightGrabCollider.enabled = false;
			}

			if (boxCol != null) boxCol.enabled = true;

			if (scanGrab != null)
			{
				if (backup.hasSavedMovementType)
				{
					scanGrab.movementType = backup.originalMovementType;
				}

				scanGrab.colliders.Clear();
				if (boxCol != null) scanGrab.colliders.Add(boxCol);

				if (scanGrab.enabled)
				{
					scanGrab.enabled = false;
					scanGrab.enabled = true;
				}
			}
		}
	}

	private async Task RestoreIntactScanMeshAsync(ScanController scan)
	{
		if (scan == null || !_scanBackups.TryGetValue(scan, out OriginalScanBackup backup)) return;

		foreach (var kvp in scan.TeethData)
		{
			kvp.Value.ClearSegmentedMesh();
		}

		MeshFilter mf = scan.GetComponent<MeshFilter>();
		MeshRenderer mr = scan.GetComponent<MeshRenderer>();
		if (mf != null && mf.mesh != null)
		{
			Mesh m = mf.mesh;
			m.Clear();
			m.indexFormat = backup.vertices.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
			m.SetVertices(backup.vertices);
			if (backup.colors != null && backup.colors.Length == backup.vertices.Length)
				m.SetColors(backup.colors);
			if (backup.normals != null && backup.normals.Length == backup.vertices.Length)
				m.SetNormals(backup.normals);
			if (backup.uvs != null && backup.uvs.Length == backup.vertices.Length)
				m.SetUVs(0, backup.uvs);
			m.SetTriangles(backup.triangles, 0);
			m.RecalculateBounds();

			EntityId meshId = m.GetEntityId();
			await Task.Run(() => Physics.BakeMesh(meshId, false));
			MeshCollider col = GetScanRaycastCollider(scan);
			if (col != null) col.sharedMesh = m;
		}

		if (mr != null && backup.originalMaterial != null)
		{
			mr.sharedMaterial = backup.originalMaterial;
		}
	}

	// STAGE STATE MACHINE (SHARED STAGE ACROSS SINGLE SCAN OR PAIRED JAWS)
	private void HandleToggleMode(bool active)
	{
		if (!active)
		{
			IsActive = false;
			foreach (var scan in GetActiveScans())
			{
				SetAxisHandlesInteractable(scan, false);
				if (CurrentStage != SegmentationStage.ExtractedMeshes && !ScanHasAnySegmentedTeeth(scan))
				{
					SetScanTightMeshGrabCollider(scan, false);
				}
			}
			_hoveredAxisFdi = -1;
			CurrentStage = SegmentationStage.Inactive;
			CurrentToothFDI = -1;
			foreach (var scan in GetActiveScans())
				ApplyStageVisualVisibility(scan);
			RefreshOdontogramColorsForCurrentStage();
			UIEvents.RequestUIMessage("Tooth segmentation mode OFF.");
			return;
		}

		if (!TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out string error))
		{
			IsActive = false;
			CurrentStage = SegmentationStage.Inactive;
			UIEvents.RequestUIMessage(error);
			return;
		}

		SetActiveContext(primary, secondary);
		EnterStage(SegmentationStage.MarkPairs);
	}

	private void EnterStage(SegmentationStage newStage)
	{
		List<ScanController> activeScans = GetActiveScans();
		if (activeScans.Count == 0) return;

		CurrentStage = newStage;
		IsActive = (newStage != SegmentationStage.Inactive);
		_hoveredAxisFdi = -1;

		bool needsTightGrab = (newStage == SegmentationStage.EditAxes || newStage == SegmentationStage.ExtractedMeshes);
		foreach (var scan in activeScans)
		{
			SetScanTightMeshGrabCollider(scan, needsTightGrab || ScanHasAnySegmentedTeeth(scan));
		}

		switch (newStage)
		{
			case SegmentationStage.MarkPairs:
				foreach (var scan in activeScans) ApplyStageVisualVisibility(scan);
				RefreshOdontogramColorsForCurrentStage();
				AutoSelectNextIncompleteToothInCurrentStage();
				UIEvents.RequestUIMessage($"[Stage 1/3: Width Pairs] Unlocked.\nPlace Distal & Mesial points on Tooth {CurrentToothFDI}.");
				break;

			case SegmentationStage.EditAxes:
				foreach (var scan in activeScans)
				{
					GenerateOrRefreshAllToothAxes(scan);
					ApplyStageVisualVisibility(scan);
				}
				RefreshOdontogramColorsForCurrentStage();
				AutoSelectFirstAvailableTooth();
				UIEvents.RequestUIMessage("[Stage 2/3: Tooth Axes] Pairs locked!\nHold Trigger (N) on any Axis Handle to tilt. Grab (G) moves the scan.");
				break;

			case SegmentationStage.DefineBounds:
				HighlightActiveToothAxis(-1);
				foreach (var scan in activeScans) ApplyStageVisualVisibility(scan);
				RefreshOdontogramColorsForCurrentStage();
				if (Config.Instance.segmentationMode == ToothSegmentationMode.AutoSentis)
				{
					UIEvents.RequestUIMessage("[Stage 3/3: Bounds (Sentis AI)] Axes locked!\nClick Advance/Execute to run AI segmentation.");
				}
				else
				{
					AutoSelectNextIncompleteToothInCurrentStage();
					UIEvents.RequestUIMessage($"[Stage 3/3: Cut Bounds] Axes locked!\nTrace closed spline loop around Tooth {CurrentToothFDI}.");
				}
				break;

			case SegmentationStage.ExtractedMeshes:
				foreach (var scan in activeScans) ApplyStageVisualVisibility(scan);
				RefreshOdontogramColorsForCurrentStage();
				break;
		}
	}

	private async void HandleAdvanceStageRequested()
	{
		if (_isProcessing) return;

		if (_activeScan == null)
		{
			if (!TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out string error))
			{
				UIEvents.RequestUIMessage(error);
				return;
			}
			SetActiveContext(primary, secondary);
		}

		List<ScanController> activeScans = GetActiveScans();
		foreach (var s in activeScans) EnsureScanInitialized(s);

		if (CurrentStage == SegmentationStage.Inactive)
		{
			EnterStage(SegmentationStage.MarkPairs);
			return;
		}

		if (CurrentStage == SegmentationStage.MarkPairs)
		{
			int totalPairs = 0;
			foreach (var s in activeScans) totalPairs += CountTeethWithPairs(s);
			if (totalPairs == 0)
			{
				UIEvents.RequestUIMessage("Place Mesial & Distal point pairs on at least one tooth before advancing!");
				return;
			}
			EnterStage(SegmentationStage.EditAxes);
		}
		else if (CurrentStage == SegmentationStage.EditAxes)
		{
			EnterStage(SegmentationStage.DefineBounds);
		}
		else if (CurrentStage == SegmentationStage.DefineBounds)
		{
			_isProcessing = true;
			int totalClosedLoops = 0;
			int totalExtracted = 0;
			int scansProcessed = 0;
			List<SkippedToothInfo> allSkipped = new();
			List<int> unclosedLoopFdis = new();

			foreach (var scan in activeScans)
			{
				CollectUnclosedLoopFdis(scan, unclosedLoopFdis);

				int closedOnScan = CountTeethWithClosedLoops(scan);
				totalClosedLoops += closedOnScan;

				if (closedOnScan == 0 && Config.Instance.segmentationMode == ToothSegmentationMode.Manual)
					continue;

				SegmentationBatchResult batch = await SegmentJawAsync(scan);
				if (batch.skippedTeeth != null && batch.skippedTeeth.Count > 0)
				{
					allSkipped.AddRange(batch.skippedTeeth);
				}

				if (batch.extractedTeeth != null && batch.extractedTeeth.Count > 0)
				{
					await ApplySegmentationBatchToSceneAsync(scan, batch);
					totalExtracted += batch.extractedTeeth.Count;
					scansProcessed++;
				}
			}

			if (allSkipped.Count > 0)
			{
				Debug.LogWarning($"[ToothSegmentationManager] Skipped {allSkipped.Count} tooth/teeth during segmentation: {FormatSkippedTeethSummary(allSkipped)}");
			}
			if (unclosedLoopFdis.Count > 0)
			{
				Debug.LogWarning($"[ToothSegmentationManager] Unclosed cut loops ignored during segmentation: {string.Join(", ", unclosedLoopFdis)}");
			}

			if (totalExtracted > 0)
			{
				EnterStage(SegmentationStage.ExtractedMeshes);

				if (allSkipped.Count == 0 && unclosedLoopFdis.Count == 0)
				{
					UIEvents.RequestUIMessage($"[Stage 4: Segmented] Split {totalExtracted} complete teeth across {scansProcessed} jaw(s)!\nGrab any tooth in VR to move it independently.");
				}
				else
				{
					List<string> lines = new()
					{
						$"Warning: Split {totalExtracted}/{totalClosedLoops} closed teeth."
					};
					if (allSkipped.Count > 0)
						lines.Add($"Skipped: {FormatSkippedTeethSummary(allSkipped)}.");
					if (unclosedLoopFdis.Count > 0)
						lines.Add($"Unclosed (not split): {string.Join(", ", unclosedLoopFdis)}.");
					lines.Add("Unlock Stage 3 to fix skipped/unclosed teeth.");
					UIEvents.RequestUIMessage(string.Join("\n", lines));
				}
			}
			else if (Config.Instance.segmentationMode == ToothSegmentationMode.Manual)
			{
				if (totalClosedLoops == 0)
				{
					if (unclosedLoopFdis.Count > 0)
						UIEvents.RequestUIMessage($"Warning: No closed cut loops! Close open loop(s) on Tooth {string.Join(", ", unclosedLoopFdis)} first.");
					else
						UIEvents.RequestUIMessage("No closed tooth cut splines found! Trace and close at least one tooth loop first.");
				}
				else
				{
					List<string> lines = new()
					{
						$"Warning: Segmentation failed (0/{totalClosedLoops} split)!"
					};
					if (allSkipped.Count > 0)
						lines.Add($"Skipped: {FormatSkippedTeethSummary(allSkipped)}.");
					if (unclosedLoopFdis.Count > 0)
						lines.Add($"Unclosed: {string.Join(", ", unclosedLoopFdis)}.");
					lines.Add("Ensure each cut loop surrounds its matching Stage 1 width pair.");
					UIEvents.RequestUIMessage(string.Join("\n", lines));
				}
			}

			_isProcessing = false;
		}
		else if (CurrentStage == SegmentationStage.ExtractedMeshes)
		{
			UIEvents.RequestUIMessage("Meshes are already segmented! Click Unlock Previous Stage if you want to edit & recalculate.");
		}
	}

	private async void HandleUnlockPreviousStageRequested()
	{
		if (_isProcessing || _activeScan == null) return;

		if (CurrentStage == SegmentationStage.ExtractedMeshes)
		{
			_isProcessing = true;
			foreach (var scan in GetActiveScans())
			{
				await RestoreIntactScanMeshAsync(scan);
			}
			_isProcessing = false;
			EnterStage(SegmentationStage.DefineBounds);
		}
		else if (CurrentStage == SegmentationStage.DefineBounds)
		{
			EnterStage(SegmentationStage.EditAxes);
		}
		else if (CurrentStage == SegmentationStage.EditAxes)
		{
			HighlightActiveToothAxis(-1);
			EnterStage(SegmentationStage.MarkPairs);
		}
		else
		{
			UIEvents.RequestUIMessage("Already at Stage 1 (Mark Width Pairs).");
		}
	}

	private async void HandleSetStageRequested(SegmentationStage targetStage)
	{
		if (_isProcessing || _activeScan == null || targetStage == CurrentStage) return;

		if (CurrentStage == SegmentationStage.ExtractedMeshes && targetStage < SegmentationStage.ExtractedMeshes)
		{
			_isProcessing = true;
			foreach (var scan in GetActiveScans())
			{
				await RestoreIntactScanMeshAsync(scan);
			}
			_isProcessing = false;
		}

		EnterStage(targetStage);
	}

	// LIVE CONFIG SYNC (VISIBILITY DROPDOWNS, MATERIALS & SIZING)
	public SegmentationVisualComponents GetActiveStageVisualMask()
	{
		if (Config.Instance == null) return SegmentationVisualComponents.Everything;
		return CurrentStage switch
		{
			SegmentationStage.MarkPairs       => Config.Instance.stage1PairsVisuals,
			SegmentationStage.EditAxes        => Config.Instance.stage2AxesVisuals,
			SegmentationStage.DefineBounds    => Config.Instance.stage3BoundsVisuals,
			SegmentationStage.ExtractedMeshes => Config.Instance.stage4ExtractedVisuals,
			_                                 => SegmentationVisualComponents.None
		};
	}

	private void ApplyStageVisualVisibility(ScanController scan)
	{
		if (scan == null) return;

		SegmentationVisualComponents mask = GetActiveStageVisualMask();

		bool showPairPoints = (mask & SegmentationVisualComponents.MesialDistalPoints) != 0;
		bool showDisks      = (mask & SegmentationVisualComponents.SeparatingDisks) != 0;
		bool showCaliper    = (mask & SegmentationVisualComponents.CaliperBracket) != 0;
		bool showNumbers    = (mask & SegmentationVisualComponents.FdiNumbers) != 0;
		bool showCrownDot   = (mask & SegmentationVisualComponents.CrownAnchorDot) != 0;
		bool showAxisRod    = (mask & SegmentationVisualComponents.AxisRod) != 0;
		bool showAxisHandle = (mask & SegmentationVisualComponents.AxisHandle) != 0;
		bool showAxisArrow  = (mask & SegmentationVisualComponents.AxisArrowHead) != 0;
		bool showSplines    = (mask & SegmentationVisualComponents.MarginSplines) != 0;

		bool anyPairRootChild = showDisks || showCaliper || showNumbers;
		bool anyAxisRootChild = showCrownDot || showAxisRod || showAxisHandle || showAxisArrow;
		bool handlesInteractable = (CurrentStage == SegmentationStage.EditAxes) && showAxisHandle;

		foreach (var kvp in scan.TeethData)
		{
			ToothData t = kvp.Value;

			if (t.mesialMarkObj != null) t.mesialMarkObj.SetActive(showPairPoints);
			if (t.distalMarkObj != null) t.distalMarkObj.SetActive(showPairPoints);

			if (t.pairVisualsRoot != null) t.pairVisualsRoot.SetActive(anyPairRootChild);
			if (t.mesialDiskObj != null) t.mesialDiskObj.SetActive(showDisks);
			if (t.distalDiskObj != null) t.distalDiskObj.SetActive(showDisks);
			if (t.caliperLeftArmObj != null) t.caliperLeftArmObj.SetActive(showCaliper);
			if (t.caliperTopBarObj != null) t.caliperTopBarObj.SetActive(showCaliper);
			if (t.caliperRightArmObj != null) t.caliperRightArmObj.SetActive(showCaliper);
			if (t.fdiLabelObj != null) t.fdiLabelObj.SetActive(showNumbers);

			if (t.axisVisualsRoot != null) t.axisVisualsRoot.SetActive(anyAxisRootChild);
			if (t.crownAnchorDotObj != null) t.crownAnchorDotObj.SetActive(showCrownDot);
			if (t.axisRodObj != null) t.axisRodObj.SetActive(showAxisRod);
			if (t.axisRedHandleObj != null) t.axisRedHandleObj.SetActive(showAxisHandle);
			if (t.axisArrowHeadObj != null) t.axisArrowHeadObj.SetActive(showAxisArrow);

			t.axisHandleComponent?.SetInteractable(handlesInteractable);

			if (t.marginSpline != null) t.marginSpline.gameObject.SetActive(showSplines);
		}
	}

	private void HandleVisualConfigChanged()
	{
		if (Config.Instance == null) return;
		List<ScanController> activeScans = GetActiveScans();
		if (activeScans.Count == 0) return;

		EnsureFallbackMaterialsAndMeshes();
		float markBaseScale = GetMarkBaseScale();

		foreach (var scan in activeScans)
		{
			Vector3 archUp = _scanBackups.TryGetValue(scan, out var b) ? b.archUpLocal : Vector3.up;

			foreach (var kvp in scan.TeethData)
			{
				ToothData t = kvp.Value;

				if (t.mesialMarkObj != null)
				{
					t.mesialMarkObj.transform.localScale = Vector3.one * (markBaseScale * Config.Instance.toothPairMarkScaleMult);
					SetRendererMaterial(t.mesialMarkObj, Config.Instance.toothMesialMat != null ? Config.Instance.toothMesialMat : Config.Instance.markProgressMat);
				}
				if (t.distalMarkObj != null)
				{
					t.distalMarkObj.transform.localScale = Vector3.one * (markBaseScale * Config.Instance.toothPairMarkScaleMult);
					SetRendererMaterial(t.distalMarkObj, Config.Instance.toothDistalMat != null ? Config.Instance.toothDistalMat : Config.Instance.markCompleteMat);
				}

				if (t.HasWidthPair)
				{
					float width = Vector3.Distance(t.mesialPointLocal.Value, t.distalPointLocal.Value);
					float diskRadius = width * Config.Instance.toothDiskRadiusMult;
					if (t.mesialDiskObj != null) t.mesialDiskObj.transform.localScale = Vector3.one * diskRadius;
					if (t.distalDiskObj != null) t.distalDiskObj.transform.localScale = Vector3.one * diskRadius;

					if (t.fdiLabelObj != null && t.fdiLabelObj.TryGetComponent<TextMeshPro>(out var tmp))
					{
						ApplyFdiLabelStyle(tmp, width);
					}

					Vector3 axisDir = (t.axisDirectionLocal ?? archUp).normalized;
					if (t.HasAxis)
					{
						UpdateAxisAndDiskTransformsInPlace(scan, t);
					}
					else
					{
						UpdateCaliperAndLabelTransforms(t, axisDir);
					}
				}

				if (t.crownAnchorDotObj != null)
				{
					t.crownAnchorDotObj.transform.localScale = Vector3.one * (markBaseScale * Config.Instance.crownAnchorDotScaleMult);
					SetRendererMaterial(t.crownAnchorDotObj, Config.Instance.toothCrownAnchorMat != null ? Config.Instance.toothCrownAnchorMat : _fallbackCrownDotMat);
				}

				RefreshAxisHandleAppearance(t);
			}

			ApplyStageVisualVisibility(scan);
		}
	}

	private static float GetMarkBaseScale()
	{
		return Config.Instance.markPrefab != null
			? Config.Instance.markPrefab.transform.localScale.x
			: (0.002f / Config.Instance.scanScale);
	}

	// REUSING THE 32 TOOTH UI BUTTONS ACROSS ALL 4 STAGES
	public void HandleSelectTooth(int fdiNumber)
	{
		if (_activeScan == null)
		{
			if (!TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out string error))
			{
				UIEvents.RequestUIMessage(error);
				return;
			}
			SetActiveContext(primary, secondary);
		}

		ScanController owner = GetScanForFdi(fdiNumber);
		if (owner == null)
		{
			UIEvents.RequestUIMessage($"Tooth {fdiNumber} does not belong to the active scan(s).");
			return;
		}

		EnsureScanInitialized(owner);

		if (CurrentStage == SegmentationStage.Inactive)
		{
			CurrentStage = SegmentationStage.MarkPairs;
			IsActive = true;
			foreach (var s in GetActiveScans()) ApplyStageVisualVisibility(s);
		}

		if (!owner.TeethData.TryGetValue(fdiNumber, out ToothData tooth)) return;

		CurrentToothFDI = fdiNumber;

		switch (CurrentStage)
		{
			case SegmentationStage.MarkPairs:
				if (tooth.status == ToothStatus.Missing)
				{
					UIEvents.RequestUIMessage($"[Stage 1: Pairs] Tooth {fdiNumber} is Missing. Click Toggle Missing to restore.");
				}
				else
				{
					int pts = tooth.HasWidthPair ? 2 : (tooth.mesialPointLocal.HasValue ? 1 : 0);
					UIEvents.RequestUIMessage($"[Stage 1: Pairs] Tooth {fdiNumber} ({pts}/2 points). Place Distal & Mesial edges.");
				}
				break;

			case SegmentationStage.EditAxes:
				if (!tooth.HasWidthPair)
				{
					UIEvents.RequestUIMessage($"[Stage 2: Axes] Tooth {fdiNumber} has no width pair (unlock Stage 1 to add it).");
					return;
				}
				HighlightActiveToothAxis(fdiNumber);
				RefreshOdontogramColorsForCurrentStage();
				UIEvents.RequestUIMessage($"[Stage 2: Axes] Adjusting Tooth {fdiNumber} Axis.\nHold Trigger (N) on the Axis Handle to tilt, or Undo (B) to reset.");
				break;

			case SegmentationStage.DefineBounds:
				if (!tooth.HasWidthPair)
				{
					UIEvents.RequestUIMessage($"[Stage 3: Bounds] Tooth {fdiNumber} has no width pair.");
					return;
				}
				int sPts = tooth.marginSpline != null ? tooth.marginSpline.PointCount : 0;
				UIEvents.RequestUIMessage(tooth.HasClosedLoop
					? $"[Stage 3: Bounds] Tooth {fdiNumber} loop is closed. Press Undo or Clear Tooth to re-trace."
					: $"[Stage 3: Bounds] Tracing Tooth {fdiNumber} ({sPts} pts). Circle tooth & snap to 1st point.");
				break;

			case SegmentationStage.ExtractedMeshes:
				HighlightSelectedSegmentedTooth(fdiNumber);
				UIEvents.RequestUIMessage($"[Stage 4: Segmented] Selected Tooth {fdiNumber}. Grab tooth in VR to move.");
				break;
		}
	}

	private void HandleToggleCurrentToothMissing()
	{
		if (CurrentStage != SegmentationStage.MarkPairs && CurrentStage != SegmentationStage.Inactive)
		{
			UIEvents.RequestUIMessage("Teeth can only be marked Missing in Stage 1 (Width Pairs). Unlock Stage 1 first.");
			return;
		}

		if (_activeScan == null)
		{
			if (!TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out string error))
			{
				UIEvents.RequestUIMessage(error);
				return;
			}
			SetActiveContext(primary, secondary);
		}

		if (CurrentToothFDI == -1 || !IsFdiAllowedInActiveContext(CurrentToothFDI))
		{
			AutoSelectNextIncompleteToothInCurrentStage();
			if (CurrentToothFDI == -1) return;
		}

		ScanController owner = GetScanForFdi(CurrentToothFDI);
		if (owner == null || !owner.TeethData.TryGetValue(CurrentToothFDI, out ToothData tooth))
			return;

		bool nextMissing = tooth.status != ToothStatus.Missing;
		HandleMarkToothMissing(CurrentToothFDI, nextMissing);
	}

	public void HandleMarkToothMissing(int fdiNumber, bool isMissing)
	{
		if (CurrentStage != SegmentationStage.MarkPairs && CurrentStage != SegmentationStage.Inactive)
		{
			UIEvents.RequestUIMessage("Teeth can only be marked Missing in Stage 1 (Width Pairs). Unlock Stage 1 first.");
			return;
		}

		if (_activeScan == null)
		{
			if (!TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out _))
				return;
			SetActiveContext(primary, secondary);
		}

		ScanController owner = GetScanForFdi(fdiNumber);
		if (owner == null) return;
		EnsureScanInitialized(owner);

		if (!owner.TeethData.TryGetValue(fdiNumber, out ToothData tooth)) return;

		tooth.ClearAll(keepMissingStatus: false);
		tooth.status = isMissing ? ToothStatus.Missing : ToothStatus.Unmarked;
		UIEvents.NotifyToothStatusUpdated(fdiNumber, tooth.status);

		if (isMissing)
		{
			UIEvents.RequestUIMessage($"Tooth {fdiNumber} marked as Missing.");
			if (CurrentToothFDI == fdiNumber)
				AutoSelectNextIncompleteToothInCurrentStage();
		}
		else
		{
			CurrentToothFDI = fdiNumber;
			UIEvents.RequestUIMessage($"Tooth {fdiNumber} restored! Place 2 width points.");
		}

		RefreshOdontogramColorsForCurrentStage();
	}

	private void HandleClearCurrentTooth()
	{
		ScanController owner = GetScanForFdi(CurrentToothFDI);
		if (owner == null || !owner.TeethData.TryGetValue(CurrentToothFDI, out ToothData tooth)) return;

		if (CurrentStage == SegmentationStage.MarkPairs)
		{
			tooth.ClearPairData();
			tooth.ClearAxisData();
			tooth.ClearBoundsData();
			tooth.status = ToothStatus.Unmarked;
			RefreshOdontogramColorsForCurrentStage();
			UIEvents.RequestUIMessage($"[Stage 1] Cleared width pair for Tooth {CurrentToothFDI}.");
		}
		else if (CurrentStage == SegmentationStage.EditAxes)
		{
			if (tooth.HasAxis && tooth.defaultAxisDirectionLocal.HasValue)
			{
				tooth.axisDirectionLocal = tooth.defaultAxisDirectionLocal.Value;
				UpdateAxisAndDiskTransformsInPlace(owner, tooth);
				UIEvents.RequestUIMessage($"[Stage 2] Reset Tooth {CurrentToothFDI} axis to default.");
			}
		}
		else if (CurrentStage == SegmentationStage.DefineBounds)
		{
			tooth.ClearBoundsData();
			RefreshOdontogramColorsForCurrentStage();
			UIEvents.RequestUIMessage($"[Stage 3] Cleared cut spline for Tooth {CurrentToothFDI}.");
		}
		else
		{
			UIEvents.RequestUIMessage("Current stage is locked! Click Unlock Previous Stage to edit.");
		}
	}

	// POINTER ROUTING PER STAGE (STAGE 1: PAIRS, STAGE 2: AXES, STAGE 3: BOUNDS)
	public void HandlePointerTrigger(Vector3 worldPos, Vector3 worldNormal, ScanController hitScan, bool forceCloseSplineLoop = false)
	{
		if (!IsActive || _isProcessing || hitScan == null) return;

		if (!IsScanInActiveContext(hitScan))
		{
			UIEvents.RequestUIMessage($"'{hitScan.name}' is not in the active segmentation view. Select it & click Repaint.");
			return;
		}

		EnsureScanInitialized(hitScan);

		switch (CurrentStage)
		{
			case SegmentationStage.MarkPairs:
				AddStage1PairPoint(hitScan, worldPos, worldNormal);
				break;

			case SegmentationStage.EditAxes:
				AdjustStage2ToothAxisFromPointer(hitScan, worldPos);
				break;

			case SegmentationStage.DefineBounds:
				AddStage3ManualSplinePoint(hitScan, worldPos, worldNormal, forceCloseSplineLoop);
				break;

			case SegmentationStage.ExtractedMeshes:
				UIEvents.RequestUIMessage("Stage 4 is locked. Unlock Previous Stage to edit bounds or axes.");
				break;
		}
	}

	public void UndoLastPoint()
	{
		if (!IsActive) return;
		ScanController owner = GetScanForFdi(CurrentToothFDI);
		if (owner == null || !owner.TeethData.TryGetValue(CurrentToothFDI, out ToothData tooth))
			return;

		if (CurrentStage == SegmentationStage.MarkPairs)
		{
			if (tooth.distalPointLocal.HasValue)
			{
				if (tooth.distalMarkObj != null) Destroy(tooth.distalMarkObj);
				if (tooth.pairVisualsRoot != null) Destroy(tooth.pairVisualsRoot);
				tooth.mesialDiskObj = null;
				tooth.distalDiskObj = null;
				tooth.caliperLeftArmObj = null;
				tooth.caliperTopBarObj = null;
				tooth.caliperRightArmObj = null;
				tooth.fdiLabelObj = null;
				tooth.crownTopHeightLocal = 0f;
				tooth.ClearAxisData();
				tooth.distalPointLocal = null;
				tooth.distalNormalLocal = null;
				tooth.status = ToothStatus.InProgress;
				RefreshOdontogramColorsForCurrentStage();
				UIEvents.RequestUIMessage($"[Stage 1] Tooth {CurrentToothFDI}: Removed 2nd point (1/2).");
			}
			else if (tooth.mesialPointLocal.HasValue)
			{
				if (tooth.mesialMarkObj != null) Destroy(tooth.mesialMarkObj);
				tooth.mesialPointLocal = null;
				tooth.mesialNormalLocal = null;
				tooth.status = ToothStatus.Unmarked;
				RefreshOdontogramColorsForCurrentStage();
				UIEvents.RequestUIMessage($"[Stage 1] Tooth {CurrentToothFDI}: Removed 1st point (0/2).");
			}
		}
		else if (CurrentStage == SegmentationStage.EditAxes)
		{
			HandleClearCurrentTooth();
		}
		else if (CurrentStage == SegmentationStage.DefineBounds)
		{
			if (tooth.marginSpline == null || tooth.marginSpline.PointCount == 0) return;
			tooth.marginSpline.RemoveLastSplinePoint();
			RefreshOdontogramColorsForCurrentStage();
			UIEvents.RequestUIMessage($"[Stage 3] Tooth {CurrentToothFDI}: Undid spline point ({tooth.marginSpline.PointCount} pts).");
		}
	}

	// STAGE 1 IMPLEMENTATION: MESIAL/DISTAL PAIRS, DISKS, CALIPER & FDI LABELS
	private void AddStage1PairPoint(ScanController targetScan, Vector3 worldPos, Vector3 worldNormal)
	{
		LastPlacedPairMarkObj = null;

		ScanController currentOwner = GetScanForFdi(CurrentToothFDI);
		ToothData tooth = null;

		if (currentOwner != null && currentOwner != targetScan)
		{
			// User clicked on the partner jaw in a paired Upper+Lower setup
			if (currentOwner.TeethData.TryGetValue(CurrentToothFDI, out ToothData otherTooth) &&
				otherTooth.mesialPointLocal.HasValue && !otherTooth.HasWidthPair)
			{
				UIEvents.RequestUIMessage($"Finish Tooth {CurrentToothFDI} (1/2) on '{currentOwner.name}' first, or select a tooth on '{targetScan.name}'!");
				return;
			}

			if (!TrySelectNextIncompleteToothOnScan(targetScan, showMessage: false))
			{
				UIEvents.RequestUIMessage($"All teeth on '{targetScan.name}' already have pairs! Hold N+B on a point to move it.");
				return;
			}
		}

		if (!targetScan.TeethData.TryGetValue(CurrentToothFDI, out tooth) || tooth.status == ToothStatus.Missing)
		{
			if (!TrySelectNextIncompleteToothOnScan(targetScan, showMessage: false) ||
				!targetScan.TeethData.TryGetValue(CurrentToothFDI, out tooth) ||
				tooth.status == ToothStatus.Missing)
			{
				UIEvents.RequestUIMessage("Select a valid non-missing tooth in the UI first!");
				return;
			}
		}

		// Never destroy an already-completed pair on click: advance cleanly to the next incomplete tooth instead
		if (tooth.HasWidthPair)
		{
			if (!TrySelectNextIncompleteToothOnScan(targetScan, showMessage: false) ||
				!targetScan.TeethData.TryGetValue(CurrentToothFDI, out tooth) ||
				tooth.HasWidthPair)
			{
				UIEvents.RequestUIMessage($"[Stage 1 Complete] All teeth on '{targetScan.name}' already have pairs! Hold N+B on a point to move it, or Clear Tooth to redo.");
				return;
			}
		}

		Vector3 localPos = targetScan.transform.InverseTransformPoint(worldPos);
		Vector3 localNormal = targetScan.transform.InverseTransformDirection(worldNormal);

		GameObject mark = null;
		if (Config.Instance.markPrefab != null)
		{
			mark = Instantiate(Config.Instance.markPrefab, worldPos, Quaternion.LookRotation(worldNormal));
			mark.transform.SetParent(targetScan.transform, true);
			mark.transform.localScale = Config.Instance.markPrefab.transform.localScale * Config.Instance.toothPairMarkScaleMult;
			LastPlacedPairMarkObj = mark;
		}

		if (!tooth.mesialPointLocal.HasValue)
		{
			tooth.mesialPointLocal = localPos;
			tooth.mesialNormalLocal = localNormal;
			tooth.mesialMarkObj = mark;
			tooth.status = ToothStatus.InProgress;
			SetRendererMaterial(mark, Config.Instance.toothMesialMat != null ? Config.Instance.toothMesialMat : Config.Instance.markProgressMat);

			ApplyStageVisualVisibility(targetScan);
			RefreshOdontogramColorsForCurrentStage();
			UIEvents.RequestUIMessage($"[Stage 1] Tooth {CurrentToothFDI}: 1/2 point placed. Place opposite width point.");
		}
		else
		{
			tooth.distalPointLocal = localPos;
			tooth.distalNormalLocal = localNormal;
			tooth.distalMarkObj = mark;
			tooth.status = ToothStatus.Marked;
			SetRendererMaterial(mark, Config.Instance.toothDistalMat != null ? Config.Instance.toothDistalMat : Config.Instance.markCompleteMat);

			BuildOrUpdatePairVisuals(targetScan, tooth);
			ApplyStageVisualVisibility(targetScan);

			RefreshOdontogramColorsForCurrentStage();
			UIEvents.RequestUIMessage($"[Stage 1] Tooth {CurrentToothFDI}: 2/2 pair complete!");

			AutoSelectNextIncompleteToothInCurrentStage();
		}
	}

	private float ComputeToothCrownTopOffsetLocal(ScanController scan, ToothData tooth, Vector3 yAxis)
	{
		Vector3 p1 = tooth.mesialPointLocal.Value;
		Vector3 p2 = tooth.distalPointLocal.Value;
		Vector3 mid = (p1 + p2) * 0.5f;
		float width = Vector3.Distance(p1, p2);

		Vector3 xMd = Vector3.ProjectOnPlane(p2 - p1, yAxis).normalized;
		if (xMd.sqrMagnitude < 1e-4f) xMd = (p2 - p1).normalized;
		Vector3 zBl = Vector3.Cross(xMd, yAxis).normalized;
		if (zBl.sqrMagnitude < 1e-4f) zBl = Vector3.forward;

		float maxHeight = Mathf.Max(
			Vector3.Dot(p1 - mid, yAxis),
			Vector3.Dot(p2 - mid, yAxis)
		);

		if (tooth.crownSurfacePointLocal.HasValue)
		{
			maxHeight = Mathf.Max(maxHeight, Vector3.Dot(tooth.crownSurfacePointLocal.Value - mid, yAxis));
		}

		MeshCollider raycastCol = GetScanRaycastCollider(scan);
		if (raycastCol != null)
		{
			Transform scanT = scan.transform;
			Vector3 rayDirWorld = scanT.TransformDirection(-yAxis).normalized;
			float maxDistWorld = width * 3.5f * scanT.lossyScale.x;
			float[] offsets = { -0.30f, 0f, 0.30f };

			foreach (float ox in offsets)
			{
				foreach (float oz in offsets)
				{
					Vector3 sampleBase = mid + (xMd * (ox * width)) + (zBl * (oz * width));
					Vector3 rayOriginWorld = scanT.TransformPoint(sampleBase + (yAxis * (width * 2.0f)));
					if (raycastCol.Raycast(new Ray(rayOriginWorld, rayDirWorld), out RaycastHit hit, maxDistWorld))
					{
						Vector3 hitLocal = scanT.InverseTransformPoint(hit.point);
						float h = Vector3.Dot(hitLocal - mid, yAxis);
						if (h > maxHeight && h < width * 1.6f)
						{
							maxHeight = h;
						}
					}
				}
			}
		}

		if (_scanBackups.TryGetValue(scan, out OriginalScanBackup backup) && backup.vertices != null)
		{
			float radSq = (width * 0.44f) * (width * 0.44f);
			float maxAllowedY = width * 1.6f;
			float minAllowedY = -width * 0.6f;
			Vector3[] verts = backup.vertices;

			for (int i = 0; i < verts.Length; i++)
			{
				Vector3 rel = verts[i] - mid;
				float y = Vector3.Dot(rel, yAxis);
				if (y <= maxHeight || y > maxAllowedY || y < minAllowedY) continue;

				Vector3 radial = rel - (yAxis * y);
				if (radial.sqrMagnitude <= radSq)
				{
					maxHeight = y;
				}
			}
		}

		return maxHeight;
	}

	private static MeshCollider GetScanRaycastCollider(ScanController scan)
	{
		if (scan == null) return null;
		Transform hitBox = scan.transform.Find("RaycastHitBox");
		if (hitBox != null && hitBox.TryGetComponent<MeshCollider>(out var col))
			return col;
		return scan.GetComponentInChildren<MeshCollider>();
	}

	private void BuildOrUpdatePairVisuals(ScanController scan, ToothData tooth)
	{
		if (!tooth.HasWidthPair) return;
		if (tooth.pairVisualsRoot != null) Destroy(tooth.pairVisualsRoot);

		EnsureFallbackMaterialsAndMeshes();

		Transform scanT = scan.transform;
		Vector3 p1 = tooth.mesialPointLocal.Value;
		Vector3 p2 = tooth.distalPointLocal.Value;
		float width = Vector3.Distance(p1, p2);
		if (width < 1e-4f) return;

		Vector3 archUp = _scanBackups.TryGetValue(scan, out var b) ? b.archUpLocal : Vector3.up;
		Vector3 yAxis = (tooth.axisDirectionLocal ?? archUp).normalized;

		tooth.crownTopHeightLocal = ComputeToothCrownTopOffsetLocal(scan, tooth, yAxis);

		Vector3 xMd = (p2 - p1).normalized;
		Vector3 zBl = Vector3.Cross(xMd, yAxis).normalized;
		if (zBl.sqrMagnitude < 1e-4f) zBl = Vector3.forward;
		Vector3 diskNormal = Vector3.Cross(yAxis, zBl).normalized;

		GameObject root = new($"ToothPairVisuals_{tooth.fdiNumber}");
		root.transform.SetParent(scanT, false);
		tooth.pairVisualsRoot = root;

		float diskRadius = width * Config.Instance.toothDiskRadiusMult;
		tooth.mesialDiskObj = SpawnInterproximalDisk(root.transform, "Disk_Mesial", p1, diskNormal, yAxis, diskRadius);
		tooth.distalDiskObj = SpawnInterproximalDisk(root.transform, "Disk_Distal", p2, diskNormal, yAxis, diskRadius);

		Material bracketMat = Config.Instance.toothCaliperBracketMat != null ? Config.Instance.toothCaliperBracketMat : _fallbackCaliperMat;
		tooth.caliperLeftArmObj = CreateThinBar(root.transform, "Caliper_LeftArm", bracketMat);
		tooth.caliperTopBarObj = CreateThinBar(root.transform, "Caliper_TopBar", bracketMat);
		tooth.caliperRightArmObj = CreateThinBar(root.transform, "Caliper_RightArm", bracketMat);

		GameObject labelObj = new($"FDI_Label_{tooth.fdiNumber}");
		labelObj.transform.SetParent(root.transform, false);
		labelObj.AddComponent<FdiLabelBillboard>();
		tooth.fdiLabelObj = labelObj;

		TextMeshPro tmp = labelObj.AddComponent<TextMeshPro>();
		tmp.text = tooth.fdiNumber.ToString();
		tmp.alignment = TextAlignmentOptions.Center;
		tmp.sortingOrder = 15;
		ApplyFdiLabelStyle(tmp, width);

		UpdateCaliperAndLabelTransforms(tooth, yAxis);
		RefreshAxisHandleAppearance(tooth);
	}

	private void ApplyFdiLabelStyle(TextMeshPro tmp, float toothWidth)
	{
		if (tmp == null || Config.Instance == null) return;

		ShaderUtilities.GetShaderPropertyIDs();
		tmp.fontSize = toothWidth * Config.Instance.fdiNumberFontSizeMult;

		Material customMat = Config.Instance.fdiNumberTextMaterial;
		bool customIsTmp = customMat != null && customMat.shader != null &&
			customMat.shader.name.IndexOf("TextMeshPro", StringComparison.OrdinalIgnoreCase) >= 0;

		Material sourceTmpMat = customIsTmp
			? customMat
			: (tmp.font != null && tmp.font.material != null ? tmp.font.material : tmp.fontSharedMaterial);

		if (sourceTmpMat != null)
		{
			if (_fdiLabelRuntimeMat == null || _fdiLabelRuntimeMatSource != sourceTmpMat)
			{
				if (_fdiLabelRuntimeMat != null) Destroy(_fdiLabelRuntimeMat);
				_fdiLabelRuntimeMatSource = sourceTmpMat;
				_fdiLabelRuntimeMat = new Material(sourceTmpMat)
				{
					name = sourceTmpMat.name + "_FdiOutlineRuntime"
				};
			}

			float outlineW = Mathf.Clamp01(Config.Instance.fdiNumberOutlineWidth);
			if (outlineW > 0.001f)
				_fdiLabelRuntimeMat.EnableKeyword("OUTLINE_ON");
			else
				_fdiLabelRuntimeMat.DisableKeyword("OUTLINE_ON");

			if (_fdiLabelRuntimeMat.HasProperty(ShaderUtilities.ID_OutlineWidth))
				_fdiLabelRuntimeMat.SetFloat(ShaderUtilities.ID_OutlineWidth, outlineW);
			if (_fdiLabelRuntimeMat.HasProperty(ShaderUtilities.ID_OutlineColor))
				_fdiLabelRuntimeMat.SetColor(ShaderUtilities.ID_OutlineColor, Config.Instance.fdiNumberOutlineColor);

			tmp.fontSharedMaterial = _fdiLabelRuntimeMat;
		}

		if (customMat != null && !customIsTmp)
		{
			Color matColor = customMat.HasProperty("_BaseColor")
				? customMat.GetColor("_BaseColor")
				: (customMat.HasProperty("_Color") ? customMat.GetColor("_Color") : Config.Instance.fdiNumberTextColor);
			tmp.color = matColor;
		}
		else
		{
			tmp.color = Config.Instance.fdiNumberTextColor;
		}

		tmp.UpdateMeshPadding();
		tmp.ForceMeshUpdate(true, true);
	}

	private static GameObject CreateThinBar(Transform parent, string name, Material mat)
	{
		GameObject bar = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
		Destroy(bar.GetComponent<Collider>());
		bar.name = name;
		bar.transform.SetParent(parent, false);
		SetRendererMaterial(bar, mat);
		return bar;
	}

	private static void PositionCylinderBetween(GameObject bar, Vector3 a, Vector3 b, float thickness)
	{
		if (bar == null) return;
		Vector3 diff = b - a;
		float len = diff.magnitude;
		if (len < 1e-6f)
		{
			bar.SetActive(false);
			return;
		}
		bar.transform.localPosition = (a + b) * 0.5f;
		bar.transform.localRotation = Quaternion.FromToRotation(Vector3.up, diff / len);
		bar.transform.localScale = new Vector3(thickness, len * 0.5f, thickness);
	}

	private void UpdateCaliperAndLabelTransforms(ToothData tooth, Vector3 axisDir)
	{
		if (!tooth.HasWidthPair) return;

		Vector3 p1 = tooth.mesialPointLocal.Value;
		Vector3 p2 = tooth.distalPointLocal.Value;
		Vector3 mid = (p1 + p2) * 0.5f;
		float width = Vector3.Distance(p1, p2);
		axisDir = axisDir.normalized;

		float h1 = Vector3.Dot(p1 - mid, axisDir);
		float h2 = Vector3.Dot(p2 - mid, axisDir);
		float topPlaneOffset = Mathf.Max(h1, h2, tooth.crownTopHeightLocal) + (width * Config.Instance.caliperCrownClearanceMult);

		Vector3 topP1 = p1 + (axisDir * (topPlaneOffset - h1));
		Vector3 topP2 = p2 + (axisDir * (topPlaneOffset - h2));

		float barThickness = (Config.Instance.splineRadius * Config.Instance.caliperBarThicknessMult) / Config.Instance.scanScale;
		PositionCylinderBetween(tooth.caliperLeftArmObj, p1, topP1, barThickness);
		PositionCylinderBetween(tooth.caliperTopBarObj, topP1, topP2, barThickness);
		PositionCylinderBetween(tooth.caliperRightArmObj, p2, topP2, barThickness);

		if (tooth.fdiLabelObj != null)
		{
			float labelOffset = Mathf.Max(tooth.crownTopHeightLocal, Mathf.Max(h1, h2)) + (width * Config.Instance.fdiNumberExtraOffsetMult);
			tooth.fdiLabelObj.transform.localPosition = mid + (axisDir * labelOffset);
		}
	}

	private GameObject SpawnInterproximalDisk(Transform parent, string name, Vector3 localPos, Vector3 normalLocal, Vector3 upLocal, float radius)
	{
		GameObject diskObj = new(name);
		diskObj.transform.SetParent(parent, false);
		diskObj.transform.localPosition = localPos;
		diskObj.transform.localRotation = Quaternion.LookRotation(normalLocal, upLocal);
		diskObj.transform.localScale = Vector3.one * radius;

		MeshFilter mf = diskObj.AddComponent<MeshFilter>();
		mf.sharedMesh = _sharedDiskMesh;

		MeshRenderer mr = diskObj.AddComponent<MeshRenderer>();
		mr.sharedMaterial = Config.Instance.toothDiskMat != null ? Config.Instance.toothDiskMat : _fallbackDiskMat;
		return diskObj;
	}

	public bool TryRaycastPairPoint(
		Vector3 rayOrigin, Vector3 rayDir, float maxDist,
		out ScanController hitScan, out int bestFdi, out bool bestIsDistal,
		out float bestDist, out float bestPerpSq, out GameObject bestMarkObj)
	{
		ScanController foundScan = null;
		int foundFdi = -1;
		bool foundIsDistal = false;
		float foundDist = float.MaxValue;
		float foundPerpSq = float.MaxValue;
		GameObject foundMarkObj = null;

		if (CurrentStage == SegmentationStage.MarkPairs)
		{
			Vector3 dir = rayDir.normalized;
			float hoverMult = Config.Instance != null ? Config.Instance.pointHoverThresholdMult : 0.85f;

			void TestMark(ScanController scan, int fdi, bool isDistal, GameObject mark)
			{
				if (mark == null || !mark.activeInHierarchy) return;

				Vector3 center = mark.transform.position;
				float hitRadius = Mathf.Max(mark.transform.lossyScale.x * hoverMult, 0.0002f);

				Vector3 oc = center - rayOrigin;
				float proj = Vector3.Dot(oc, dir);
				if (proj < 0f || proj > maxDist) return;

				float perpSq = oc.sqrMagnitude - (proj * proj);
				if (perpSq <= hitRadius * hitRadius)
				{
					bool isBetter = foundFdi == -1
						|| (Mathf.Abs(proj - foundDist) < 0.025f ? perpSq < foundPerpSq : proj < foundDist);
					if (isBetter)
					{
						foundScan = scan;
						foundFdi = fdi;
						foundIsDistal = isDistal;
						foundDist = proj;
						foundPerpSq = perpSq;
						foundMarkObj = mark;
					}
				}
			}

			foreach (var scan in GetActiveScans())
			{
				foreach (var kvp in scan.TeethData)
				{
					ToothData t = kvp.Value;
					if (t.status == ToothStatus.Missing) continue;
					TestMark(scan, kvp.Key, false, t.mesialMarkObj);
					TestMark(scan, kvp.Key, true, t.distalMarkObj);
				}
			}
		}

		hitScan = foundScan;
		bestFdi = foundFdi;
		bestIsDistal = foundIsDistal;
		bestDist = foundDist;
		bestPerpSq = foundPerpSq;
		bestMarkObj = foundMarkObj;
		return foundFdi != -1;
	}

	public void BeginMovePairPoint(ScanController scan, int fdiNumber, bool isDistal)
	{
		if (scan == null || CurrentStage != SegmentationStage.MarkPairs) return;
		if (CurrentToothFDI == -1) CurrentToothFDI = fdiNumber;
	}

	public void MovePairPoint(ScanController scan, int fdiNumber, bool isDistal, Vector3 worldPos, Vector3 worldNormal)
	{
		if (scan == null || CurrentStage != SegmentationStage.MarkPairs) return;
		if (!scan.TeethData.TryGetValue(fdiNumber, out ToothData tooth)) return;

		Vector3 localPos = scan.transform.InverseTransformPoint(worldPos);
		Vector3 localNormal = scan.transform.InverseTransformDirection(worldNormal).normalized;

		if (!isDistal)
		{
			tooth.mesialPointLocal = localPos;
			tooth.mesialNormalLocal = localNormal;
			if (tooth.mesialMarkObj != null)
				tooth.mesialMarkObj.transform.SetPositionAndRotation(worldPos, Quaternion.LookRotation(worldNormal));
		}
		else
		{
			tooth.distalPointLocal = localPos;
			tooth.distalNormalLocal = localNormal;
			if (tooth.distalMarkObj != null)
				tooth.distalMarkObj.transform.SetPositionAndRotation(worldPos, Quaternion.LookRotation(worldNormal));
		}

		if (tooth.HasAxis)
		{
			tooth.ClearAxisData();
		}

		if (tooth.HasWidthPair)
		{
			UpdatePairVisualsInPlace(scan, tooth);
		}
	}

	private void UpdatePairVisualsInPlace(ScanController scan, ToothData tooth)
	{
		if (!tooth.HasWidthPair) return;
		if (tooth.pairVisualsRoot == null)
		{
			BuildOrUpdatePairVisuals(scan, tooth);
			ApplyStageVisualVisibility(scan);
			return;
		}

		Vector3 p1 = tooth.mesialPointLocal.Value;
		Vector3 p2 = tooth.distalPointLocal.Value;
		float width = Vector3.Distance(p1, p2);
		if (width < 1e-4f) return;

		Vector3 archUp = _scanBackups.TryGetValue(scan, out var b) ? b.archUpLocal : Vector3.up;
		Vector3 yAxis = (tooth.axisDirectionLocal ?? archUp).normalized;
		Vector3 xMd = (p2 - p1).normalized;
		Vector3 zBl = Vector3.Cross(xMd, yAxis).normalized;
		if (zBl.sqrMagnitude < 1e-4f) zBl = Vector3.forward;
		Vector3 diskNormal = Vector3.Cross(yAxis, zBl).normalized;
		Quaternion diskRot = Quaternion.LookRotation(diskNormal, yAxis);
		float diskRadius = width * Config.Instance.toothDiskRadiusMult;

		if (tooth.mesialDiskObj != null)
		{
			tooth.mesialDiskObj.transform.SetLocalPositionAndRotation(p1, diskRot);
			tooth.mesialDiskObj.transform.localScale = Vector3.one * diskRadius;
		}
		if (tooth.distalDiskObj != null)
		{
			tooth.distalDiskObj.transform.SetLocalPositionAndRotation(p2, diskRot);
			tooth.distalDiskObj.transform.localScale = Vector3.one * diskRadius;
		}
		if (tooth.fdiLabelObj != null && tooth.fdiLabelObj.TryGetComponent<TextMeshPro>(out var tmp))
		{
			tmp.fontSize = width * Config.Instance.fdiNumberFontSizeMult;
		}

		UpdateCaliperAndLabelTransforms(tooth, yAxis);
	}

	public void EndMovePairPoint(ScanController scan, int fdiNumber)
	{
		if (scan == null || !scan.TeethData.TryGetValue(fdiNumber, out ToothData tooth)) return;

		if (tooth.HasWidthPair)
		{
			Vector3 archUp = _scanBackups.TryGetValue(scan, out var b) ? b.archUpLocal : Vector3.up;
			Vector3 yAxis = (tooth.axisDirectionLocal ?? archUp).normalized;
			tooth.crownTopHeightLocal = ComputeToothCrownTopOffsetLocal(scan, tooth, yAxis);
			UpdatePairVisualsInPlace(scan, tooth);
		}

		if (CurrentToothFDI != -1 && CurrentToothFDI != fdiNumber)
			UIEvents.RequestUIMessage($"[Stage 1] Moved width point on Tooth {fdiNumber}. Continuing Tooth {CurrentToothFDI}.");
		else
			UIEvents.RequestUIMessage($"[Stage 1] Moved width point on Tooth {fdiNumber}.");
	}

	// STAGE 2 IMPLEMENTATION: TOOTH LONG AXIS, ARROW HEAD & BOX HANDLE
	private void GenerateOrRefreshAllToothAxes(ScanController scan)
	{
		EnsureScanInitialized(scan);
		Vector3 archUp = _scanBackups[scan].archUpLocal;
		MeshCollider raycastCol = GetScanRaycastCollider(scan);
		Transform scanT = scan.transform;

		foreach (var kvp in scan.TeethData)
		{
			ToothData tooth = kvp.Value;
			if (!tooth.HasWidthPair || tooth.status == ToothStatus.Missing) continue;

			if (!tooth.HasAxis)
			{
				Vector3 p1 = tooth.mesialPointLocal.Value;
				Vector3 p2 = tooth.distalPointLocal.Value;
				Vector3 mid = (p1 + p2) * 0.5f;
				float width = Vector3.Distance(p1, p2);

				Vector3 xMd = (p2 - p1).normalized;
				Vector3 defaultAxis = Vector3.ProjectOnPlane(archUp, xMd).normalized;
				if (defaultAxis.sqrMagnitude < 1e-4f) defaultAxis = archUp;

				Vector3 crownSurfaceLocal = mid;
				if (raycastCol != null)
				{
					Vector3 rayOriginWorld = scanT.TransformPoint(mid + defaultAxis * (width * 1.5f));
					Vector3 rayDirWorld = scanT.TransformDirection(-defaultAxis).normalized;
					float maxDistWorld = width * 3.0f * scanT.lossyScale.x;

					if (raycastCol.Raycast(new Ray(rayOriginWorld, rayDirWorld), out RaycastHit hit, maxDistWorld))
					{
						crownSurfaceLocal = scanT.InverseTransformPoint(hit.point);
					}
					else
					{
						Vector3 flipOrigin = scanT.TransformPoint(mid - defaultAxis * (width * 1.5f));
						if (raycastCol.Raycast(new Ray(flipOrigin, -rayDirWorld), out RaycastHit flipHit, maxDistWorld))
						{
							defaultAxis = -defaultAxis;
							crownSurfaceLocal = scanT.InverseTransformPoint(flipHit.point);
						}
					}
				}

				tooth.crownSurfacePointLocal = crownSurfaceLocal;
				tooth.axisDirectionLocal = defaultAxis;
				tooth.defaultAxisDirectionLocal = defaultAxis;
			}

			BuildOrUpdatePairVisuals(scan, tooth);
			BuildOrUpdateAxisVisuals(scan, tooth);
		}
	}

	private void ComputeAxisDistances(ToothData tooth, Vector3 axisDir, out float handleDist, out float arrowBaseDist, out float coneLength)
	{
		Vector3 p1 = tooth.mesialPointLocal.Value;
		Vector3 p2 = tooth.distalPointLocal.Value;
		Vector3 mid = (p1 + p2) * 0.5f;
		float width = Vector3.Distance(p1, p2);
		Vector3 crownPt = tooth.crownSurfacePointLocal.Value;

		float h1 = Vector3.Dot(p1 - mid, axisDir);
		float h2 = Vector3.Dot(p2 - mid, axisDir);
		float topPlaneOffset = Mathf.Max(h1, h2, tooth.crownTopHeightLocal) + (width * Config.Instance.caliperCrownClearanceMult);
		float crownOffset = Vector3.Dot(crownPt - mid, axisDir);
		float distToCaliperBar = Mathf.Max(topPlaneOffset - crownOffset, width * 0.25f);

		handleDist = distToCaliperBar + (width * Config.Instance.axisHandleHeightMult);
		coneLength = width * Config.Instance.axisArrowConeLengthMult;
		arrowBaseDist = handleDist + (width * Config.Instance.axisArrowHeightAboveHandleMult);
	}

	private void BuildOrUpdateAxisVisuals(ScanController scan, ToothData tooth)
	{
		if (!tooth.HasAxis || !tooth.HasWidthPair) return;
		if (tooth.axisVisualsRoot != null) Destroy(tooth.axisVisualsRoot);

		EnsureFallbackMaterialsAndMeshes();

		Vector3 p1 = tooth.mesialPointLocal.Value;
		Vector3 p2 = tooth.distalPointLocal.Value;
		float width = Vector3.Distance(p1, p2);
		Vector3 crownPt = tooth.crownSurfacePointLocal.Value;
		Vector3 axisDir = tooth.axisDirectionLocal.Value.normalized;

		Vector3 xMd = (p2 - p1).normalized;
		Vector3 zBl = Vector3.Cross(xMd, axisDir).normalized;
		if (zBl.sqrMagnitude < 1e-4f) zBl = Vector3.forward;
		Quaternion handleRot = Quaternion.LookRotation(zBl, axisDir);

		ComputeAxisDistances(tooth, axisDir, out float handleDist, out float arrowBaseDist, out float coneLength);

		GameObject root = new($"ToothAxis_{tooth.fdiNumber}");
		root.transform.SetParent(scan.transform, false);
		tooth.axisVisualsRoot = root;

		float markBaseScale = GetMarkBaseScale();
		Material rodMat = Config.Instance.toothAxisMat != null ? Config.Instance.toothAxisMat : _fallbackAxisMat;
		Material crownDotMat = Config.Instance.toothCrownAnchorMat != null ? Config.Instance.toothCrownAnchorMat : _fallbackCrownDotMat;
		Material coneMat = Config.Instance.toothAxisArrowConeMat != null ? Config.Instance.toothAxisArrowConeMat : rodMat;

		// 1. Crown Surface Anchor Dot
		GameObject crownDot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
		Destroy(crownDot.GetComponent<Collider>());
		crownDot.name = "CrownAnchorDot";
		crownDot.transform.SetParent(root.transform, false);
		crownDot.transform.localPosition = crownPt;
		crownDot.transform.localScale = Vector3.one * (markBaseScale * Config.Instance.crownAnchorDotScaleMult);
		SetRendererMaterial(crownDot, crownDotMat);
		tooth.crownAnchorDotObj = crownDot;

		// 2. Long Axis Rod extending from crownPt to the base of the Arrow Head
		GameObject shaft = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
		Destroy(shaft.GetComponent<Collider>());
		shaft.name = "AxisRod";
		shaft.transform.SetParent(root.transform, false);
		float rodThickness = (Config.Instance.splineRadius * Config.Instance.axisRodThicknessMult) / Config.Instance.scanScale;
		shaft.transform.localPosition = crownPt + (axisDir * (arrowBaseDist * 0.5f));
		shaft.transform.localRotation = Quaternion.FromToRotation(Vector3.up, axisDir);
		shaft.transform.localScale = new Vector3(rodThickness, arrowBaseDist * 0.5f, rodThickness);
		SetRendererMaterial(shaft, rodMat);
		tooth.axisRodObj = shaft;

		// 3. Sharp 3D Conical Arrow Head pointing outward along the Tooth Long Axis
		GameObject arrowHead = new("AxisArrowHead");
		arrowHead.transform.SetParent(root.transform, false);
		arrowHead.transform.localPosition = crownPt + (axisDir * arrowBaseDist);
		arrowHead.transform.localRotation = Quaternion.FromToRotation(Vector3.up, axisDir);
		float coneRadius = width * Config.Instance.axisArrowConeRadiusMult;
		arrowHead.transform.localScale = new Vector3(coneRadius, coneLength, coneRadius);

		MeshFilter arrowMf = arrowHead.AddComponent<MeshFilter>();
		arrowMf.sharedMesh = _sharedArrowheadMesh;
		MeshRenderer arrowMr = arrowHead.AddComponent<MeshRenderer>();
		arrowMr.sharedMaterial = coneMat;
		tooth.axisArrowHeadObj = arrowHead;

		// 4. Axis Handle Box (3D cube; NO Collider / NO XRGrabInteractable so G moves the whole scan cleanly!)
		GameObject axisHandle = GameObject.CreatePrimitive(PrimitiveType.Cube);
		Destroy(axisHandle.GetComponent<Collider>());
		axisHandle.name = $"AxisHandle_{tooth.fdiNumber}";
		axisHandle.transform.SetParent(root.transform, false);
		axisHandle.transform.SetLocalPositionAndRotation(crownPt + (axisDir * handleDist), handleRot);

		ToothAxisHandle handleComp = axisHandle.AddComponent<ToothAxisHandle>();
		handleComp.Initialize(scan, tooth.fdiNumber);
		handleComp.SetInteractable(CurrentStage == SegmentationStage.EditAxes);

		tooth.axisRedHandleObj = axisHandle;
		tooth.axisHandleComponent = handleComp;

		RefreshAxisHandleAppearance(tooth);
	}

	private void UpdateAxisAndDiskTransformsInPlace(ScanController scan, ToothData tooth)
	{
		if (!tooth.HasAxis || !tooth.HasWidthPair) return;

		Vector3 p1 = tooth.mesialPointLocal.Value;
		Vector3 p2 = tooth.distalPointLocal.Value;
		float width = Vector3.Distance(p1, p2);
		Vector3 crownPt = tooth.crownSurfacePointLocal.Value;
		Vector3 axisDir = tooth.axisDirectionLocal.Value.normalized;

		Vector3 xMd = (p2 - p1).normalized;
		Vector3 zBl = Vector3.Cross(xMd, axisDir).normalized;
		if (zBl.sqrMagnitude < 1e-4f) zBl = Vector3.forward;
		Quaternion handleRot = Quaternion.LookRotation(zBl, axisDir);

		ComputeAxisDistances(tooth, axisDir, out float handleDist, out float arrowBaseDist, out float coneLength);
		float rodThickness = (Config.Instance.splineRadius * Config.Instance.axisRodThicknessMult) / Config.Instance.scanScale;

		if (tooth.axisRodObj != null)
		{
			tooth.axisRodObj.transform.localPosition = crownPt + (axisDir * (arrowBaseDist * 0.5f));
			tooth.axisRodObj.transform.localRotation = Quaternion.FromToRotation(Vector3.up, axisDir);
			tooth.axisRodObj.transform.localScale = new Vector3(rodThickness, arrowBaseDist * 0.5f, rodThickness);
		}

		if (tooth.axisArrowHeadObj != null)
		{
			float coneRadius = width * Config.Instance.axisArrowConeRadiusMult;
			tooth.axisArrowHeadObj.transform.localPosition = crownPt + (axisDir * arrowBaseDist);
			tooth.axisArrowHeadObj.transform.localRotation = Quaternion.FromToRotation(Vector3.up, axisDir);
			tooth.axisArrowHeadObj.transform.localScale = new Vector3(coneRadius, coneLength, coneRadius);
		}

		if (tooth.axisRedHandleObj != null)
		{
			tooth.axisRedHandleObj.transform.SetLocalPositionAndRotation(crownPt + (axisDir * handleDist), handleRot);
		}

		Vector3 diskNormal = Vector3.Cross(axisDir, zBl).normalized;
		Quaternion diskRot = Quaternion.LookRotation(diskNormal, axisDir);

		if (tooth.mesialDiskObj != null) tooth.mesialDiskObj.transform.localRotation = diskRot;
		if (tooth.distalDiskObj != null) tooth.distalDiskObj.transform.localRotation = diskRot;

		UpdateCaliperAndLabelTransforms(tooth, axisDir);
	}

	public bool TryRaycastAxisHandle(Vector3 rayOrigin, Vector3 rayDir, float maxDist, out ToothAxisHandle bestHandle, out float bestDist)
	{
		bestHandle = null;
		bestDist = float.MaxValue;
		if (CurrentStage != SegmentationStage.EditAxes) return false;

		Vector3 dir = rayDir.normalized;
		foreach (var scan in GetActiveScans())
		{
			foreach (var kvp in scan.TeethData)
			{
				ToothData t = kvp.Value;
				if (t.axisRedHandleObj == null || t.axisHandleComponent == null ||
					!t.axisHandleComponent.IsInteractable || !t.axisRedHandleObj.activeInHierarchy)
					continue;

				float handleHitRadius = Mathf.Max(t.axisRedHandleObj.transform.lossyScale.x * 1.15f, 0.011f);
				if (RayIntersectsSphere(rayOrigin, dir, t.axisRedHandleObj.transform.position, handleHitRadius, maxDist, out float dHandle) && dHandle < bestDist)
				{
					bestDist = dHandle;
					bestHandle = t.axisHandleComponent;
				}

				if (t.axisArrowHeadObj != null && t.axisArrowHeadObj.activeInHierarchy)
				{
					float arrowHitRadius = Mathf.Max(t.axisArrowHeadObj.transform.lossyScale.y * 0.65f, 0.010f);
					if (RayIntersectsSphere(rayOrigin, dir, t.axisArrowHeadObj.transform.position, arrowHitRadius, maxDist, out float dArrow) && dArrow < bestDist)
					{
						bestDist = dArrow;
						bestHandle = t.axisHandleComponent;
					}
				}
			}
		}
		return bestHandle != null;
	}

	private static bool RayIntersectsSphere(Vector3 rayOrigin, Vector3 rayDirNorm, Vector3 center, float radius, float maxDist, out float hitDist)
	{
		hitDist = 0f;
		Vector3 oc = center - rayOrigin;
		float proj = Vector3.Dot(oc, rayDirNorm);
		if (proj < 0f || proj > maxDist) return false;

		float distSq = oc.sqrMagnitude - (proj * proj);
		if (distSq <= radius * radius)
		{
			hitDist = proj;
			return true;
		}
		return false;
	}

	public void SetHoveredAxisHandle(int fdiNumber)
	{
		if (_hoveredAxisFdi == fdiNumber) return;
		_hoveredAxisFdi = fdiNumber;
		HighlightActiveToothAxis(CurrentToothFDI);
	}

	public void BeginAxisHandleDrag(ScanController scan, int fdiNumber)
	{
		if (scan == null || CurrentStage != SegmentationStage.EditAxes) return;
		CurrentToothFDI = fdiNumber;
		HighlightActiveToothAxis(fdiNumber);
		RefreshOdontogramColorsForCurrentStage();
	}

	public void DragToothAxisTowardWorldPoint(ScanController scan, int fdiNumber, Vector3 targetWorldPos)
	{
		if (scan == null || CurrentStage != SegmentationStage.EditAxes) return;
		if (!scan.TeethData.TryGetValue(fdiNumber, out ToothData tooth) || !tooth.HasWidthPair || !tooth.HasAxis) return;

		Vector3 targetLocal = scan.transform.InverseTransformPoint(targetWorldPos);
		ApplyAxisDirectionFromLocalTarget(scan, tooth, targetLocal, showBannerMessage: false);
	}

	public void EndAxisHandleDrag()
	{
		ScanController owner = GetScanForFdi(CurrentToothFDI);
		if (owner == null || !owner.TeethData.TryGetValue(CurrentToothFDI, out ToothData tooth) || !tooth.HasAxis)
			return;

		float tilt = Vector3.Angle(tooth.defaultAxisDirectionLocal.Value, tooth.axisDirectionLocal.Value);
		UIEvents.RequestUIMessage($"[Stage 2: Axes] Tooth {CurrentToothFDI} tilted {tilt:0.0}°.");
	}

	private void AdjustStage2ToothAxisFromPointer(ScanController targetScan, Vector3 worldPos)
	{
		ScanController owner = GetScanForFdi(CurrentToothFDI);
		if (owner != targetScan)
		{
			if (!TrySelectFirstAvailableToothOnScan(targetScan))
			{
				UIEvents.RequestUIMessage($"No width pairs found on '{targetScan.name}'!");
				return;
			}
			owner = targetScan;
		}

		if (owner == null || !owner.TeethData.TryGetValue(CurrentToothFDI, out ToothData tooth) || !tooth.HasWidthPair || !tooth.HasAxis)
		{
			UIEvents.RequestUIMessage("Select a tooth with a width pair in the UI first!");
			return;
		}

		Vector3 clickLocal = owner.transform.InverseTransformPoint(worldPos);
		Vector3 crownPt = tooth.crownSurfacePointLocal.Value;
		Vector3 defaultAxis = tooth.defaultAxisDirectionLocal.Value;
		ComputeAxisDistances(tooth, defaultAxis, out float handleDist, out _, out _);

		Vector3 lateral = Vector3.ProjectOnPlane(clickLocal - crownPt, defaultAxis);
		Vector3 targetLocal = crownPt + (defaultAxis * handleDist) + lateral;

		ApplyAxisDirectionFromLocalTarget(owner, tooth, targetLocal, showBannerMessage: true);
	}

	private void ApplyAxisDirectionFromLocalTarget(ScanController scan, ToothData tooth, Vector3 targetLocal, bool showBannerMessage)
	{
		Vector3 p1 = tooth.mesialPointLocal.Value;
		Vector3 p2 = tooth.distalPointLocal.Value;
		Vector3 crownPt = tooth.crownSurfacePointLocal.Value;
		Vector3 defaultAxis = tooth.defaultAxisDirectionLocal.Value.normalized;
		float maxTilt = Config.Instance.maxAxisTiltDegrees;

		Vector3 delta = targetLocal - crownPt;
		if (delta.sqrMagnitude < 1e-6f) return;

		Vector3 newAxis;
		if (Config.Instance.constrainAxisTiltToMesialDistal)
		{
			Vector3 xMd = (p2 - p1).normalized;
			Vector3 zBl = Vector3.Cross(xMd, defaultAxis).normalized;
			Vector3 inPlane = Vector3.ProjectOnPlane(delta, zBl);
			if (inPlane.sqrMagnitude < 1e-6f) return;

			float signedAngle = Vector3.SignedAngle(defaultAxis, inPlane.normalized, zBl);
			float clamped = Mathf.Clamp(signedAngle, -maxTilt, maxTilt);
			newAxis = (Quaternion.AngleAxis(clamped, zBl) * defaultAxis).normalized;
		}
		else
		{
			Vector3 candidate = delta.normalized;
			float angle = Vector3.Angle(defaultAxis, candidate);
			if (angle > maxTilt)
			{
				Vector3 rotAxis = Vector3.Cross(defaultAxis, candidate).normalized;
				newAxis = rotAxis.sqrMagnitude > 1e-6f
					? (Quaternion.AngleAxis(maxTilt, rotAxis) * defaultAxis).normalized
					: defaultAxis;
			}
			else
			{
				newAxis = candidate;
			}
		}

		tooth.axisDirectionLocal = newAxis;
		UpdateAxisAndDiskTransformsInPlace(scan, tooth);

		if (showBannerMessage)
		{
			float tilt = Vector3.Angle(defaultAxis, newAxis);
			UIEvents.RequestUIMessage($"[Stage 2: Axes] Tooth {tooth.fdiNumber} tilted {tilt:0.0}°.");
		}
	}

	private void SetAxisHandlesInteractable(ScanController scan, bool interactable)
	{
		if (scan == null) return;
		foreach (var kvp in scan.TeethData)
		{
			kvp.Value.axisHandleComponent?.SetInteractable(interactable);
		}
	}

	private void HighlightActiveToothAxis(int activeFdi)
	{
		foreach (var scan in GetActiveScans())
		{
			foreach (var kvp in scan.TeethData)
			{
				RefreshAxisHandleAppearance(kvp.Value);
			}
		}
	}

	private void RefreshAxisHandleAppearance(ToothData t)
	{
		EnsureFallbackMaterialsAndMeshes();

		bool isSelected = (CurrentStage == SegmentationStage.EditAxes && t.fdiNumber == CurrentToothFDI);
		bool isHovered = (CurrentStage == SegmentationStage.EditAxes && t.fdiNumber == _hoveredAxisFdi);
		bool isHighlighted = isHovered || isSelected;

		Material rodMat = Config.Instance.toothAxisMat != null ? Config.Instance.toothAxisMat : _fallbackAxisMat;
		Material handleMat = Config.Instance.toothAxisHandleMat != null ? Config.Instance.toothAxisHandleMat : rodMat;
		Material coneMat = Config.Instance.toothAxisArrowConeMat != null ? Config.Instance.toothAxisArrowConeMat : rodMat;
		Material hiMat = Config.Instance.toothAxisHoverHighlightMat != null
			? Config.Instance.toothAxisHoverHighlightMat
			: (Config.Instance.selectedToothHighlightMaterial != null ? Config.Instance.selectedToothHighlightMaterial : _fallbackSelectedCyanMat);

		if (t.axisRodObj != null)
		{
			SetRendererMaterial(t.axisRodObj, rodMat);
		}

		if (t.axisRedHandleObj != null)
		{
			float markBaseScale = GetMarkBaseScale();
			float scaleMult = isHovered
				? Config.Instance.axisHandleHoveredScaleMult
				: (isSelected ? Config.Instance.axisHandleSelectedScaleMult : Config.Instance.axisHandleScaleMult);
			t.axisRedHandleObj.transform.localScale = Vector3.one * (markBaseScale * scaleMult);
			SetRendererMaterial(t.axisRedHandleObj, isHighlighted ? hiMat : handleMat);
		}

		if (t.axisArrowHeadObj != null)
		{
			SetRendererMaterial(t.axisArrowHeadObj, isHighlighted ? hiMat : coneMat);
		}

		Material diskNormalMat = Config.Instance.toothDiskMat != null ? Config.Instance.toothDiskMat : _fallbackDiskMat;
		Material diskSelMat = Config.Instance.toothDiskSelectedMat != null ? Config.Instance.toothDiskSelectedMat : _fallbackDiskSelectedMat;
		Material diskMat = isHighlighted ? diskSelMat : diskNormalMat;
		SetRendererMaterial(t.mesialDiskObj, diskMat);
		SetRendererMaterial(t.distalDiskObj, diskMat);

		Material caliperNormalMat = Config.Instance.toothCaliperBracketMat != null ? Config.Instance.toothCaliperBracketMat : _fallbackCaliperMat;
		Material caliperSelMat = Config.Instance.toothCaliperBracketSelectedMat != null ? Config.Instance.toothCaliperBracketSelectedMat : _fallbackCaliperSelectedMat;
		Material caliperMat = isHighlighted ? caliperSelMat : caliperNormalMat;
		SetRendererMaterial(t.caliperLeftArmObj, caliperMat);
		SetRendererMaterial(t.caliperTopBarObj, caliperMat);
		SetRendererMaterial(t.caliperRightArmObj, caliperMat);
	}

	// STAGE 3 IMPLEMENTATION: MANUAL SPLINE BOUNDS (OR SENTIS AI STUB)
	private AnnotationManager GetOrCreateToothSpline(ScanController scan, ToothData tooth)
	{
		if (scan == null || tooth == null) return null;

		if (tooth.marginSpline == null)
		{
			GameObject splineObj = new($"ToothSpline_{tooth.fdiNumber}");
			splineObj.transform.SetParent(scan.transform, false);
			splineObj.AddComponent<AnnotationTube>();
			MeshRenderer mr = splineObj.GetComponent<MeshRenderer>();
			if (Config.Instance != null && Config.Instance.splineMaterial != null)
				mr.sharedMaterial = Config.Instance.splineMaterial;

			tooth.marginSpline = splineObj.AddComponent<AnnotationManager>();
			tooth.marginSpline.role = AnnotationManager.SplineRole.ToothMargin;

			bool showSplines = (GetActiveStageVisualMask() & SegmentationVisualComponents.MarginSplines) != 0;
			splineObj.SetActive(showSplines);
		}

		return tooth.marginSpline;
	}

	public AnnotationManager GetOrCreateActiveToothSpline(ScanController scan)
	{
		if (!IsActive || CurrentStage != SegmentationStage.DefineBounds || scan == null || CurrentToothFDI == -1)
			return null;
		if (Config.Instance.segmentationMode != ToothSegmentationMode.Manual)
			return null;
		if (GetScanForFdi(CurrentToothFDI) != scan)
			return null;

		EnsureScanInitialized(scan);
		if (!scan.TeethData.TryGetValue(CurrentToothFDI, out ToothData tooth)) return null;
		if (!tooth.HasWidthPair || tooth.status == ToothStatus.Missing) return null;

		return GetOrCreateToothSpline(scan, tooth);
	}

	private void AddStage3ManualSplinePoint(ScanController targetScan, Vector3 worldPos, Vector3 worldNormal, bool forceCloseLoop = false)
	{
		if (Config.Instance.segmentationMode == ToothSegmentationMode.AutoSentis)
		{
			UIEvents.RequestUIMessage("Auto (Sentis AI) mode active. Click Advance/Execute to run AI.");
			return;
		}

		ScanController currentOwner = GetScanForFdi(CurrentToothFDI);
		if (currentOwner != null && currentOwner != targetScan)
		{
			// If the active tooth on the other jaw has an open in-progress spline, warn instead of silently jumping
			if (currentOwner.TeethData.TryGetValue(CurrentToothFDI, out ToothData otherTooth) &&
				otherTooth.marginSpline != null && otherTooth.marginSpline.PointCount > 0 && !otherTooth.HasClosedLoop)
			{
				UIEvents.RequestUIMessage($"Finish closing Tooth {CurrentToothFDI}'s spline on '{currentOwner.name}' first, or select a tooth on '{targetScan.name}'!");
				return;
			}

			if (!TrySelectNextIncompleteToothOnScan(targetScan, showMessage: false))
			{
				UIEvents.RequestUIMessage($"All teeth on '{targetScan.name}' already have closed loops! Hold N+B on a point to move it.");
				return;
			}
		}

		if (!targetScan.TeethData.TryGetValue(CurrentToothFDI, out ToothData tooth) || !tooth.HasWidthPair)
		{
			if (!TrySelectNextIncompleteToothOnScan(targetScan, showMessage: false) ||
				!targetScan.TeethData.TryGetValue(CurrentToothFDI, out tooth) ||
				!tooth.HasWidthPair)
			{
				UIEvents.RequestUIMessage("Select a tooth with a width pair in the UI first!");
				return;
			}
		}

		AnnotationManager spline = GetOrCreateActiveToothSpline(targetScan);
		if (spline != null && spline.bClosed)
		{
			if (!TrySelectNextIncompleteToothOnScan(targetScan, showMessage: false))
			{
				UIEvents.RequestUIMessage($"[Stage 3 Complete] All teeth on '{targetScan.name}' already have closed loops! Hold N+B on a point to move it, or Advance Stage.");
				return;
			}
			spline = GetOrCreateActiveToothSpline(targetScan);
		}

		if (spline == null || spline.bClosed) return;

		if (forceCloseLoop && spline.PointCount >= 3)
		{
			spline.ForceCloseLoop();
		}
		else
		{
			spline.AddSplinePoint(worldPos, worldNormal, spawnVisualMark: true);
		}

		RefreshOdontogramColorsForCurrentStage();

		if (spline.bClosed)
		{
			UIEvents.RequestUIMessage($"[Stage 3: Bounds] Tooth {CurrentToothFDI} loop closed! Advancing to next tooth.");
			AutoSelectNextIncompleteToothInCurrentStage();
		}
		else
		{
			UIEvents.RequestUIMessage($"[Stage 3: Bounds] Tooth {CurrentToothFDI}: {spline.PointCount} pts. Snap to 1st point to close.");
		}
	}

	public bool TryRaycastToothMarginPoint(
		Vector3 rayOrigin, Vector3 rayDir, float maxDist,
		out ScanController hitScan, out int bestFdi, out AnnotationManager bestSpline,
		out int bestIndex, out float bestDist, out float bestPerpSq, out GameObject bestMarkObj)
	{
		hitScan = null;
		bestFdi = -1;
		bestSpline = null;
		bestIndex = -1;
		bestDist = float.MaxValue;
		bestPerpSq = float.MaxValue;
		bestMarkObj = null;

		if (CurrentStage != SegmentationStage.DefineBounds)
			return false;

		foreach (var scan in GetActiveScans())
		{
			foreach (var kvp in scan.TeethData)
			{
				ToothData t = kvp.Value;
				if (t.marginSpline == null || !t.marginSpline.gameObject.activeInHierarchy) continue;

				if (t.marginSpline.TryRaycastPoint(rayOrigin, rayDir, maxDist, out int idx, out float dist, out float perpSq, out GameObject markObj))
				{
					bool isBetter = bestIndex == -1
						|| (Mathf.Abs(dist - bestDist) < 0.025f ? perpSq < bestPerpSq : dist < bestDist);
					if (isBetter)
					{
						hitScan = scan;
						bestFdi = kvp.Key;
						bestSpline = t.marginSpline;
						bestIndex = idx;
						bestDist = dist;
						bestPerpSq = perpSq;
						bestMarkObj = markObj;
					}
				}
			}
		}

		return bestIndex != -1;
	}

	public void BeginMoveToothMarginPoint(ScanController scan, int fdiNumber)
	{
		if (scan == null || CurrentStage != SegmentationStage.DefineBounds) return;
		if (CurrentToothFDI == -1) CurrentToothFDI = fdiNumber;
	}

	public void EndMoveToothMarginPoint(int fdiNumber)
	{
		if (CurrentToothFDI != -1 && CurrentToothFDI != fdiNumber)
			UIEvents.RequestUIMessage($"[Stage 3: Bounds] Moved bound point on Tooth {fdiNumber}. Continuing Tooth {CurrentToothFDI}.");
		else
			UIEvents.RequestUIMessage($"[Stage 3: Bounds] Moved bound point on Tooth {fdiNumber}.");
	}

	// STAGE 4 IMPLEMENTATION: IN-PLACE DISJOINT FACE SPLITTING (COMPLETE MESH)
	public async Task<SegmentationBatchResult> SegmentJawAsync(ScanController scan)
	{
		EnsureScanInitialized(scan);

		return Config.Instance.segmentationMode switch
		{
			ToothSegmentationMode.Manual => await SegmentFromManualSplinesAndAxesAsync(scan),
			ToothSegmentationMode.AutoSentis => await SegmentWithSentisAIAsync(scan),
			_ => default
		};
	}

	private async Task<SegmentationBatchResult> SegmentWithSentisAIAsync(ScanController scan)
	{
		await Task.Yield();
		UIEvents.RequestUIMessage("Auto (Sentis AI) segmentation stub ready for next semester.\nSwitch Segmentation Mode to Manual in Config.");
		Debug.LogWarning("[ToothSegmentationManager] AutoSentis mode called (stub ready for Unity Sentis).");
		return default;
	}

    private async Task<SegmentationBatchResult> SegmentFromManualSplinesAndAxesAsync(ScanController scan)
    {
        OriginalScanBackup backup = _scanBackups[scan];
        Vector3[] rawVerts = backup.vertices;
        Vector3[] rawNormals = backup.normals;
        Vector2[] rawUvs = backup.uvs;
        int[] rawTris = backup.triangles;
        Color[] rawColors = backup.colors;

        bool hasNormals = rawNormals != null && rawNormals.Length == rawVerts.Length;
        bool hasUvs = rawUvs != null && rawUvs.Length == rawVerts.Length;
        bool hasColors = rawColors != null && rawColors.Length == rawVerts.Length;
        bool capBottoms = Config.Instance.capExtractedToothBottoms;

        float barrierRadiusLocal = Config.Instance.toothMarginCutRadius / Config.Instance.scanScale;
        List<DisjointToothJobInput> jobs = new();
        List<SkippedToothInfo> preSkipped = new();

        foreach (var kvp in scan.TeethData)
        {
            ToothData tooth = kvp.Value;
            if (!tooth.HasWidthPair || !tooth.HasClosedLoop || tooth.status == ToothStatus.Missing) continue;

            List<Vector3> rawLoopPts = tooth.marginSpline.GetSplinePoints();
            if (rawLoopPts == null || rawLoopPts.Count < 4)
            {
                preSkipped.Add(new SkippedToothInfo { fdiNumber = tooth.fdiNumber, reason = ToothSkipReason.LoopTooSmall });
                continue;
            }

            List<Vector3> denseLoop = DensifyClosedLoop(rawLoopPts, barrierRadiusLocal * 0.45f);

            Vector3 pM = tooth.mesialPointLocal.Value;
            Vector3 pD = tooth.distalPointLocal.Value;
            Vector3 pairMid = (pM + pD) * 0.5f;
            Vector3 yAxis = (tooth.axisDirectionLocal ?? backup.archUpLocal).normalized;
            bool hasCrownSurface = tooth.crownSurfacePointLocal.HasValue;
            Vector3 crownCenter = tooth.crownSurfacePointLocal ?? pairMid;

            Vector3 xMd = Vector3.ProjectOnPlane(pD - pM, yAxis).normalized;
            if (xMd.sqrMagnitude < 1e-4f) xMd = (pD - pM).normalized;
            Vector3 zBl = Vector3.Cross(xMd, yAxis).normalized;
            xMd = Vector3.Cross(yAxis, zBl).normalized;

            float halfWidth = Mathf.Max(Vector3.Distance(pM, pD) * 0.5f, 1e-4f);

            Vector2[] poly2D = new Vector2[denseLoop.Count];
            Vector3 loopCentroid3D = Vector3.zero;
            float minY = float.MaxValue;
            float maxY = float.MinValue;
            float polyMinX = float.MaxValue;
            float polyMaxX = float.MinValue;
            float polyMinZ = float.MaxValue;
            float polyMaxZ = float.MinValue;

            for (int i = 0; i < denseLoop.Count; i++)
            {
                Vector3 pt = denseLoop[i];
                loopCentroid3D += pt;

                Vector3 rel = pt - crownCenter;
                float x = Vector3.Dot(rel, xMd);
                float y = Vector3.Dot(rel, yAxis);
                float z = Vector3.Dot(rel, zBl);

                poly2D[i] = new Vector2(x, z);
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
                if (x < polyMinX) polyMinX = x;
                if (x > polyMaxX) polyMaxX = x;
                if (z < polyMinZ) polyMinZ = z;
                if (z > polyMaxZ) polyMaxZ = z;
            }

            loopCentroid3D /= denseLoop.Count;
            float loopMaxRadiusSq = 0f;
            for (int i = 0; i < denseLoop.Count; i++)
            {
                float dSq = (denseLoop[i] - loopCentroid3D).sqrMagnitude;
                if (dSq > loopMaxRadiusSq) loopMaxRadiusSq = dSq;
            }
            float loopMaxRadius = Mathf.Max(Mathf.Sqrt(loopMaxRadiusSq), halfWidth * 0.5f);

            // One-time sanity check: verify this cut loop actually surrounds its own Stage 1 tooth
            // (3D bounding sphere handles steep Stage 2 axis tilts without letting wrong-tooth loops pass).
            bool loopOverlapsPair =
                (pairMid - loopCentroid3D).sqrMagnitude <= (loopMaxRadius * loopMaxRadius) ||
                MeshTopologyUtil.IsPointInPolygon2D(Vector2.zero, poly2D) ||
                IsPointInsideProjectedLoop(pairMid, crownCenter, xMd, zBl, poly2D) ||
                IsPointInsideProjectedLoop(Vector3.Lerp(pM, pD, 0.25f), crownCenter, xMd, zBl, poly2D) ||
                IsPointInsideProjectedLoop(Vector3.Lerp(pM, pD, 0.75f), crownCenter, xMd, zBl, poly2D);

            if (!loopOverlapsPair)
            {
                preSkipped.Add(new SkippedToothInfo { fdiNumber = tooth.fdiNumber, reason = ToothSkipReason.OutsideWidthPair });
                continue;
            }

            jobs.Add(new DisjointToothJobInput
            {
                fdiNumber = tooth.fdiNumber,
                hasCrownSurfacePoint = hasCrownSurface,
                crownCenterLocal = crownCenter,
                pairMidpointLocal = pairMid,
                halfWidthLocal = halfWidth,
                xMdLocal = xMd,
                yAxisLocal = yAxis,
                zBlLocal = zBl,
                loopCentroid3DLocal = loopCentroid3D,
                loopMaxRadius3DLocal = loopMaxRadius,
                minMarginY = minY,
                maxMarginY = maxY,
                polyMinX = polyMinX,
                polyMaxX = polyMaxX,
                polyMinZ = polyMinZ,
                polyMaxZ = polyMaxZ,
                denseSpline3DLocal = denseLoop.ToArray(),
                loopPoly2D = poly2D
            });
        }

        if (jobs.Count == 0)
        {
            return new SegmentationBatchResult
            {
                extractedTeeth = new List<ExtractedToothMeshData>(),
                skippedTeeth = preSkipped
            };
        }

        UIEvents.RequestUIMessage($"Splitting {jobs.Count} teeth on '{scan.name}'...");

        SegmentationBatchResult result = await Task.Run(() =>
            ExtractDisjointTeethThreaded(
                rawVerts, rawNormals, hasNormals, rawUvs, hasUvs,
                rawTris, rawColors, hasColors, jobs, barrierRadiusLocal, capBottoms)
        );

        if (preSkipped.Count > 0)
        {
            result.skippedTeeth ??= new List<SkippedToothInfo>();
            result.skippedTeeth.InsertRange(0, preSkipped);
        }

        return result;
    }

    private struct EdgeTriPair
    {
        public int t0;
        public int t1;
    }

    private struct VertEdge
    {
        public int target;
        public float length;
    }

    private struct UniqueEdgeRecord
    {
        public int a;
        public int b;
        public float length;
    }

    private struct GridCellSpan
    {
        public int start;
        public int count;
    }

    private struct FlatSpatialGrid
    {
        public Dictionary<long, GridCellSpan> cells;
        public int[] items;
        public float cellSize;
        public float invCellSize;
    }

    private sealed class ToothWorkerScratch
    {
        public readonly float[] gScore;
        public readonly int[] parent;
        public readonly int[] stamp;
        public int stampCounter;
        public readonly AStarMinHeap openHeap = new();
        public readonly HashSet<ulong> barrierEdges = new();
        public readonly HashSet<int> barrierVerts = new();

        public ToothWorkerScratch(int numVerts)
        {
            gScore = new float[numVerts];
            parent = new int[numVerts];
            stamp = new int[numVerts];
        }
    }

    private struct ToothPhase1Result
    {
        public HashSet<int> candidateTris;
        public bool hadNoSeed;
        public bool hadCandidates;
    }

    private sealed class AStarMinHeap
    {
        private readonly List<(float priority, int node)> _items = new(256);
        public int Count => _items.Count;

        public void Clear() => _items.Clear();

        public void Push(float priority, int node)
        {
            _items.Add((priority, node));
            int i = _items.Count - 1;
            while (i > 0)
            {
                int parent = (i - 1) >> 1;
                if (_items[parent].priority <= _items[i].priority) break;
                (_items[parent], _items[i]) = (_items[i], _items[parent]);
                i = parent;
            }
        }

        public (float priority, int node) Pop()
        {
            var top = _items[0];
            int last = _items.Count - 1;
            _items[0] = _items[last];
            _items.RemoveAt(last);

            int i = 0;
            int count = _items.Count;
            while (true)
            {
                int left = (i << 1) + 1;
                int right = left + 1;
                int smallest = i;

                if (left < count && _items[left].priority < _items[smallest].priority) smallest = left;
                if (right < count && _items[right].priority < _items[smallest].priority) smallest = right;
                if (smallest == i) break;

                (_items[i], _items[smallest]) = (_items[smallest], _items[i]);
                i = smallest;
            }

            return top;
        }
    }

    private static ulong MakeEdgeKey(int a, int b)
    {
        return a < b
            ? (((ulong)(uint)a << 32) | (uint)b)
            : (((ulong)(uint)b << 32) | (uint)a);
    }

    private static long PackCellKey(int cx, int cy, int cz)
    {
        const long bias = 1L << 20;
        const long mask = (1L << 21) - 1L;
        return (((cx + bias) & mask) << 42) | (((cy + bias) & mask) << 21) | ((cz + bias) & mask);
    }

    private static FlatSpatialGrid BuildFlatSpatialGrid(Vector3[] points, int[] itemComp, float cellSize)
    {
        float invCellSize = 1f / cellSize;
        int n = points.Length;
        int[] itemCellId = new int[n];
        Dictionary<long, int> keyToCellId = new(n / 4 + 16);
        List<long> cellKeys = new(n / 4 + 16);
        List<int> cellCounts = new(n / 4 + 16);
        int validCount = 0;

        for (int i = 0; i < n; i++)
        {
            if (itemComp != null && itemComp[i] < 0)
            {
                itemCellId[i] = -1;
                continue;
            }

            Vector3 p = points[i];
            long key = PackCellKey(
                Mathf.FloorToInt(p.x * invCellSize),
                Mathf.FloorToInt(p.y * invCellSize),
                Mathf.FloorToInt(p.z * invCellSize));

            if (!keyToCellId.TryGetValue(key, out int cid))
            {
                cid = cellKeys.Count;
                keyToCellId[key] = cid;
                cellKeys.Add(key);
                cellCounts.Add(1);
            }
            else
            {
                cellCounts[cid]++;
            }

            itemCellId[i] = cid;
            validCount++;
        }

        int numCells = cellKeys.Count;
        Dictionary<long, GridCellSpan> cells = new(numCells);
        int[] cellCursors = new int[numCells];
        int offset = 0;
        for (int c = 0; c < numCells; c++)
        {
            int cnt = cellCounts[c];
            cells[cellKeys[c]] = new GridCellSpan { start = offset, count = cnt };
            cellCursors[c] = offset;
            offset += cnt;
        }

        int[] items = new int[validCount];
        for (int i = 0; i < n; i++)
        {
            int cid = itemCellId[i];
            if (cid < 0) continue;
            items[cellCursors[cid]++] = i;
        }

        return new FlatSpatialGrid
        {
            cells = cells,
            items = items,
            cellSize = cellSize,
            invCellSize = invCellSize
        };
    }

    private static float DistancePointToSegment3D(Vector3 pt, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a;
        float lenSq = ab.sqrMagnitude;
        if (lenSq < 1e-10f) return Vector3.Distance(pt, a);
        float t = Mathf.Clamp01(Vector3.Dot(pt - a, ab) / lenSq);
        Vector3 proj = a + (ab * t);
        return Vector3.Distance(pt, proj);
    }

    private static List<Vector3> DensifyClosedLoop(List<Vector3> loopPts, float maxStepDist)
    {
        if (maxStepDist <= 1e-5f || loopPts.Count < 2) return new List<Vector3>(loopPts);

        List<Vector3> dense = new(loopPts.Count * 2);
        for (int i = 0; i < loopPts.Count; i++)
        {
            Vector3 a = loopPts[i];
            Vector3 b = loopPts[(i + 1) % loopPts.Count];
            dense.Add(a);

            float dist = Vector3.Distance(a, b);
            int steps = Mathf.CeilToInt(dist / maxStepDist);
            for (int s = 1; s < steps; s++)
            {
                dense.Add(Vector3.Lerp(a, b, s / (float)steps));
            }
        }
        return dense;
    }

    private static bool IsPointInsideProjectedLoop(Vector3 ptLocal, Vector3 originLocal, Vector3 xAxis, Vector3 zAxis, Vector2[] poly2D)
    {
        Vector3 rel = ptLocal - originLocal;
        Vector2 pt2D = new(Vector3.Dot(rel, xAxis), Vector3.Dot(rel, zAxis));
        return MeshTopologyUtil.IsPointInPolygon2D(pt2D, poly2D);
    }

    private static float GetWidthNormalizedDistSq(Vector3 pointLocal, in DisjointToothJobInput job)
    {
        Vector3 rel = pointLocal - job.pairMidpointLocal;
        Vector3 radial = Vector3.ProjectOnPlane(rel, job.yAxisLocal);
        float invHalfWidth = 1f / job.halfWidthLocal;
        return radial.sqrMagnitude * (invHalfWidth * invHalfWidth);
    }

    private static float FindNearestSplineDistanceSq(Vector3 pointLocal, Vector3[] denseSpline, out Vector3 nearestPt)
    {
        float bestDistSq = float.MaxValue;
        nearestPt = Vector3.zero;
        for (int s = 0; s < denseSpline.Length; s++)
        {
            float dSq = (pointLocal - denseSpline[s]).sqrMagnitude;
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                nearestPt = denseSpline[s];
            }
        }
        return bestDistSq;
    }

    private static int FindNearestVertexInComponent(
        Vector3 targetPos, int requiredComp, Vector3[] verts, int[] vertComp,
        in FlatSpatialGrid vertGrid)
    {
        int cx = Mathf.FloorToInt(targetPos.x * vertGrid.invCellSize);
        int cy = Mathf.FloorToInt(targetPos.y * vertGrid.invCellSize);
        int cz = Mathf.FloorToInt(targetPos.z * vertGrid.invCellSize);

        int bestV = -1;
        float bestDistSq = float.MaxValue;

        for (int radius = 0; radius <= 3; radius++)
        {
            for (int dx = -radius; dx <= radius; dx++)
            {
                for (int dy = -radius; dy <= radius; dy++)
                {
                    for (int dz = -radius; dz <= radius; dz++)
                    {
                        if (radius > 0 && Mathf.Abs(dx) < radius && Mathf.Abs(dy) < radius && Mathf.Abs(dz) < radius)
                            continue;

                        if (!vertGrid.cells.TryGetValue(PackCellKey(cx + dx, cy + dy, cz + dz), out GridCellSpan span))
                            continue;

                        int end = span.start + span.count;
                        for (int k = span.start; k < end; k++)
                        {
                            int v = vertGrid.items[k];
                            if (requiredComp >= 0 && vertComp[v] != requiredComp) continue;
                            float dSq = (verts[v] - targetPos).sqrMagnitude;
                            if (dSq < bestDistSq || (dSq == bestDistSq && v < bestV))
                            {
                                bestDistSq = dSq;
                                bestV = v;
                            }
                        }
                    }
                }
            }

            if (radius >= 1 && bestV >= 0)
            {
                float safeRad = radius * vertGrid.cellSize;
                if (bestDistSq < safeRad * safeRad)
                    return bestV;
            }
        }

        // Exact fallback scan if the query sits far off the mesh
        bestV = -1;
        bestDistSq = float.MaxValue;
        for (int i = 0; i < verts.Length; i++)
        {
            if (requiredComp >= 0 && vertComp[i] != requiredComp) continue;
            float dSq = (verts[i] - targetPos).sqrMagnitude;
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                bestV = i;
            }
        }

        return bestV;
    }

    private static int FindNearestTriangleInComponent(
        Vector3 targetPos, int requiredComp, HashSet<int> excludeBarrierVerts,
        Vector3[] triCenters, int[] triComp, int[] tris,
        in FlatSpatialGrid triGrid)
    {
        int cx = Mathf.FloorToInt(targetPos.x * triGrid.invCellSize);
        int cy = Mathf.FloorToInt(targetPos.y * triGrid.invCellSize);
        int cz = Mathf.FloorToInt(targetPos.z * triGrid.invCellSize);

        int bestTri = -1;
        float bestDistSq = float.MaxValue;

        for (int radius = 0; radius <= 3; radius++)
        {
            for (int dx = -radius; dx <= radius; dx++)
            {
                for (int dy = -radius; dy <= radius; dy++)
                {
                    for (int dz = -radius; dz <= radius; dz++)
                    {
                        if (radius > 0 && Mathf.Abs(dx) < radius && Mathf.Abs(dy) < radius && Mathf.Abs(dz) < radius)
                            continue;

                        if (!triGrid.cells.TryGetValue(PackCellKey(cx + dx, cy + dy, cz + dz), out GridCellSpan span))
                            continue;

                        int end = span.start + span.count;
                        for (int k = span.start; k < end; k++)
                        {
                            int tIdx = triGrid.items[k];
                            if (requiredComp >= 0 && triComp[tIdx] != requiredComp) continue;

                            if (excludeBarrierVerts != null)
                            {
                                int v0 = tris[tIdx * 3], v1 = tris[tIdx * 3 + 1], v2 = tris[tIdx * 3 + 2];
                                if (excludeBarrierVerts.Contains(v0) && excludeBarrierVerts.Contains(v1) && excludeBarrierVerts.Contains(v2))
                                    continue;
                            }

                            float dSq = (triCenters[tIdx] - targetPos).sqrMagnitude;
                            if (dSq < bestDistSq || (dSq == bestDistSq && tIdx < bestTri))
                            {
                                bestDistSq = dSq;
                                bestTri = tIdx;
                            }
                        }
                    }
                }
            }

            if (radius >= 1 && bestTri >= 0)
            {
                float safeRad = radius * triGrid.cellSize;
                if (bestDistSq < safeRad * safeRad)
                    return bestTri;
            }
        }

        // Exact fallback scan if target lies outside the 3-cell neighborhood
        bestTri = -1;
        bestDistSq = float.MaxValue;
        for (int i = 0; i < triCenters.Length; i++)
        {
            if (requiredComp >= 0 && triComp[i] != requiredComp) continue;

            if (excludeBarrierVerts != null)
            {
                int v0 = tris[i * 3], v1 = tris[i * 3 + 1], v2 = tris[i * 3 + 2];
                if (excludeBarrierVerts.Contains(v0) && excludeBarrierVerts.Contains(v1) && excludeBarrierVerts.Contains(v2))
                    continue;
            }

            float dSq = (triCenters[i] - targetPos).sqrMagnitude;
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                bestTri = i;
            }
        }

        return bestTri;
    }

    private static int FindOcclusal2DSeedTriangle(
        in DisjointToothJobInput job, int targetComp, HashSet<int> barrierVerts,
        Vector3[] triCenters, int[] triComp, int[] tris)
    {
        int seedOcclusal2D = -1;
        float bestOcclusalScore = float.MinValue;
        int numTris = triCenters.Length;

        for (int i = 0; i < numTris; i++)
        {
            if (triComp[i] != targetComp) continue;

            Vector3 c = triCenters[i];
            Vector3 rel = c - job.crownCenterLocal;
            float y = Vector3.Dot(rel, job.yAxisLocal);
            if (y < job.minMarginY) continue;

            // 2D AABB guard skips ~95% of the arch in 4 float checks before touching IsPointInPolygon2D
            float px = Vector3.Dot(rel, job.xMdLocal);
            if (px < job.polyMinX || px > job.polyMaxX) continue;
            float pz = Vector3.Dot(rel, job.zBlLocal);
            if (pz < job.polyMinZ || pz > job.polyMaxZ) continue;

            int v0 = tris[i * 3], v1 = tris[i * 3 + 1], v2 = tris[i * 3 + 2];
            if (barrierVerts.Contains(v0) && barrierVerts.Contains(v1) && barrierVerts.Contains(v2))
                continue;

            if (!MeshTopologyUtil.IsPointInPolygon2D(new Vector2(px, pz), job.loopPoly2D))
                continue;

            float radialDistSq = Vector3.ProjectOnPlane(c - job.pairMidpointLocal, job.yAxisLocal).sqrMagnitude;
            float score = y - (radialDistSq * 2f);
            if (score > bestOcclusalScore)
            {
                bestOcclusalScore = score;
                seedOcclusal2D = i;
            }
        }

        return seedOcclusal2D;
    }

    private static bool FindShortestMeshEdgePath(
        int startV, int goalV, Vector3 segA, Vector3 segB, float avgEdgeLen,
        Vector3[] verts, int[] adjStart, VertEdge[] adjFlat,
        ToothWorkerScratch scratch)
    {
        if (startV < 0 || goalV < 0) return false;
        if (startV == goalV)
        {
            scratch.barrierVerts.Add(startV);
            return true;
        }

        // Fast path: already directly connected by a single mesh edge
        int startAdjBegin = adjStart[startV];
        int startAdjEnd = adjStart[startV + 1];
        for (int i = startAdjBegin; i < startAdjEnd; i++)
        {
            if (adjFlat[i].target == goalV)
            {
                scratch.barrierEdges.Add(MakeEdgeKey(startV, goalV));
                scratch.barrierVerts.Add(startV);
                scratch.barrierVerts.Add(goalV);
                return true;
            }
        }

        int stamp = ++scratch.stampCounter;
        AStarMinHeap openHeap = scratch.openHeap;
        float[] gScore = scratch.gScore;
        int[] parentV = scratch.parent;
        int[] visitStamp = scratch.stamp;

        openHeap.Clear();
        visitStamp[startV] = stamp;
        gScore[startV] = 0f;
        parentV[startV] = -1;

        Vector3 goalPos = verts[goalV];
        float segRefLen = Mathf.Max(Vector3.Distance(segA, segB), avgEdgeLen, 1e-4f);
        openHeap.Push(Vector3.Distance(verts[startV], goalPos), startV);

        const int maxExpansions = 6000;
        int expansions = 0;
        bool found = false;

        while (openHeap.Count > 0 && expansions < maxExpansions)
        {
            var (_, u) = openHeap.Pop();
            if (u == goalV)
            {
                found = true;
                break;
            }

            expansions++;
            int adjBegin = adjStart[u];
            int adjEnd = adjStart[u + 1];
            float gU = gScore[u];
            Vector3 posU = verts[u];

            for (int i = adjBegin; i < adjEnd; i++)
            {
                VertEdge edge = adjFlat[i];
                int w = edge.target;

                Vector3 mid = (posU + verts[w]) * 0.5f;
                float distToSeg = DistancePointToSegment3D(mid, segA, segB);
                float edgeCost = edge.length * (1f + 4f * (distToSeg / segRefLen));
                float tentativeG = gU + edgeCost;

                if (visitStamp[w] != stamp || tentativeG < gScore[w])
                {
                    visitStamp[w] = stamp;
                    gScore[w] = tentativeG;
                    parentV[w] = u;
                    float f = tentativeG + Vector3.Distance(verts[w], goalPos);
                    openHeap.Push(f, w);
                }
            }
        }

        if (!found) return false;

        int curr = goalV;
        scratch.barrierVerts.Add(curr);
        while (curr != startV)
        {
            int prev = parentV[curr];
            if (prev < 0) return false;
            scratch.barrierEdges.Add(MakeEdgeKey(curr, prev));
            scratch.barrierVerts.Add(prev);
            curr = prev;
        }

        return true;
    }

    private static bool BuildGeodesicEdgeLoop(
        Vector3[] denseSpline, int targetComp, float avgEdgeLen,
        Vector3[] verts, int[] vertComp, int[] adjStart, VertEdge[] adjFlat,
        in FlatSpatialGrid vertGrid, ToothWorkerScratch scratch)
    {
        scratch.barrierEdges.Clear();
        scratch.barrierVerts.Clear();

        List<(int v, Vector3 pt)> snapped = new(denseSpline.Length);
        for (int i = 0; i < denseSpline.Length; i++)
        {
            int v = FindNearestVertexInComponent(denseSpline[i], targetComp, verts, vertComp, vertGrid);
            if (v < 0) continue;
            if (snapped.Count > 0 && snapped[^1].v == v) continue;

            // Collapse trivial 1-step backtracks (A -> B -> A) to prevent micro-spurs along the cut
            if (snapped.Count >= 2 && snapped[^2].v == v)
            {
                snapped.RemoveAt(snapped.Count - 1);
                continue;
            }

            snapped.Add((v, denseSpline[i]));
        }

        while (snapped.Count > 1 && snapped[^1].v == snapped[0].v)
            snapped.RemoveAt(snapped.Count - 1);

        if (snapped.Count < 3) return false;

        bool allConnected = true;
        for (int i = 0; i < snapped.Count; i++)
        {
            var a = snapped[i];
            var b = snapped[(i + 1) % snapped.Count];
            if (!FindShortestMeshEdgePath(
                    a.v, b.v, a.pt, b.pt, avgEdgeLen,
                    verts, adjStart, adjFlat, scratch))
            {
                allConnected = false;
            }
        }

        return allConnected && scratch.barrierEdges.Count >= 3;
    }

    private static void EnqueueEdgeAdjacentUnblockedNeighbors(
        int currTri, int[] tris,
        Dictionary<ulong, EdgeTriPair> edgeToTris,
        Dictionary<ulong, List<int>> extraEdgeTris,
        HashSet<ulong> barrierEdges,
        HashSet<int> visited, Queue<int> queue)
    {
        int v0 = tris[currTri * 3];
        int v1 = tris[currTri * 3 + 1];
        int v2 = tris[currTri * 3 + 2];

        for (int eIdx = 0; eIdx < 3; eIdx++)
        {
            int a = eIdx == 0 ? v0 : (eIdx == 1 ? v1 : v2);
            int b = eIdx == 0 ? v1 : (eIdx == 1 ? v2 : v0);
            ulong edgeKey = MakeEdgeKey(a, b);

            if (barrierEdges != null && barrierEdges.Contains(edgeKey))
                continue;

            if (edgeToTris.TryGetValue(edgeKey, out EdgeTriPair pair))
            {
                if (pair.t0 != currTri && visited.Add(pair.t0))
                    queue.Enqueue(pair.t0);
                if (pair.t1 >= 0 && pair.t1 != currTri && visited.Add(pair.t1))
                    queue.Enqueue(pair.t1);
            }

            if (extraEdgeTris != null && extraEdgeTris.TryGetValue(edgeKey, out List<int> extras))
            {
                for (int k = 0; k < extras.Count; k++)
                {
                    int nt = extras[k];
                    if (nt != currTri && visited.Add(nt))
                        queue.Enqueue(nt);
                }
            }
        }
    }

    private static bool TryEdgeBarrierFloodFill(
        int seedTri, Vector3 loopCentroid3D, float maxAllowedRadSq,
        Vector3[] triCenters, int[] tris,
        Dictionary<ulong, EdgeTriPair> edgeToTris,
        Dictionary<ulong, List<int>> extraEdgeTris,
        HashSet<ulong> barrierEdges,
        out HashSet<int> claimedTris)
    {
        claimedTris = new HashSet<int>();
        if (seedTri < 0) return false;

        Queue<int> queue = new();
        claimedTris.Add(seedTri);
        queue.Enqueue(seedTri);

        while (queue.Count > 0)
        {
            int curr = queue.Dequeue();

            if ((triCenters[curr] - loopCentroid3D).sqrMagnitude > maxAllowedRadSq)
            {
                claimedTris.Clear();
                return false; // Escaped past the tooth's 3D safety envelope -> seed outside or unclosed barrier
            }

            EnqueueEdgeAdjacentUnblockedNeighbors(
                curr, tris, edgeToTris, extraEdgeTris, barrierEdges, claimedTris, queue);
        }

        return claimedTris.Count >= 3;
    }

    private static void AbsorbSingleTrianglePinholes(
        HashSet<int> claimedTris, int[] tris,
        Dictionary<ulong, EdgeTriPair> edgeToTris,
        Dictionary<ulong, List<int>> extraEdgeTris)
    {
        HashSet<int> boundaryNeighbors = new();
        foreach (int t in claimedTris)
        {
            int v0 = tris[t * 3], v1 = tris[t * 3 + 1], v2 = tris[t * 3 + 2];
            for (int eIdx = 0; eIdx < 3; eIdx++)
            {
                int a = eIdx == 0 ? v0 : (eIdx == 1 ? v1 : v2);
                int b = eIdx == 0 ? v1 : (eIdx == 1 ? v2 : v0);
                ulong edgeKey = MakeEdgeKey(a, b);
                if (edgeToTris.TryGetValue(edgeKey, out EdgeTriPair pair))
                {
                    if (!claimedTris.Contains(pair.t0)) boundaryNeighbors.Add(pair.t0);
                    if (pair.t1 >= 0 && !claimedTris.Contains(pair.t1)) boundaryNeighbors.Add(pair.t1);
                }
            }
        }

        foreach (int cand in boundaryNeighbors)
        {
            int v0 = tris[cand * 3], v1 = tris[cand * 3 + 1], v2 = tris[cand * 3 + 2];
            int claimedEdges = 0;
            int existingEdges = 0;

            for (int eIdx = 0; eIdx < 3; eIdx++)
            {
                int a = eIdx == 0 ? v0 : (eIdx == 1 ? v1 : v2);
                int b = eIdx == 0 ? v1 : (eIdx == 1 ? v2 : v0);
                ulong edgeKey = MakeEdgeKey(a, b);
                if (!edgeToTris.TryGetValue(edgeKey, out EdgeTriPair pair)) continue;

                int other = pair.t0 == cand ? pair.t1 : pair.t0;
                if (other >= 0)
                {
                    existingEdges++;
                    if (claimedTris.Contains(other)) claimedEdges++;
                }
            }

            if (existingEdges > 0 && claimedEdges == existingEdges)
            {
                claimedTris.Add(cand);
            }
        }
    }

    private static HashSet<int> RunSplineRibbonFallbackFloodFill(
        int seedTri, in DisjointToothJobInput job, float barrierRadiusLocal, float maxAllowedRadSq,
        Vector3[] triCenters, Vector3[] triNormals, int[] tris,
        Dictionary<ulong, EdgeTriPair> edgeToTris,
        Dictionary<ulong, List<int>> extraEdgeTris)
    {
        HashSet<int> candidateTris = new();
        if (seedTri < 0) return candidateTris;

        float barrierRadSq = barrierRadiusLocal * barrierRadiusLocal;
        float marginRibbonRadSq = (barrierRadiusLocal * 1.35f) * (barrierRadiusLocal * 1.35f);
        float localSplineDownTolerance = barrierRadiusLocal * 0.45f;

        Queue<int> coreQueue = new();
        Queue<int> marginQueue = new();
        List<int> edgeNeighbors = new(6);

        candidateTris.Add(seedTri);
        if (barrierRadSq > 0f && FindNearestSplineDistanceSq(triCenters[seedTri], job.denseSpline3DLocal, out _) <= barrierRadSq)
            marginQueue.Enqueue(seedTri);
        else
            coreQueue.Enqueue(seedTri);

        while (coreQueue.Count > 0)
        {
            int curr = coreQueue.Dequeue();
            CollectEdgeAdjacentTriangles(curr, tris, edgeToTris, extraEdgeTris, edgeNeighbors);

            for (int i = 0; i < edgeNeighbors.Count; i++)
            {
                int neighbor = edgeNeighbors[i];
                if (candidateTris.Contains(neighbor)) continue;

                Vector3 nCenter = triCenters[neighbor];
                if ((nCenter - job.loopCentroid3DLocal).sqrMagnitude > maxAllowedRadSq) continue;

                if (barrierRadSq > 0f)
                {
                    float splineDistSq = FindNearestSplineDistanceSq(nCenter, job.denseSpline3DLocal, out Vector3 nearestSplinePt);
                    if (splineDistSq <= barrierRadSq)
                    {
                        float localDeltaY = Vector3.Dot(nCenter - nearestSplinePt, job.yAxisLocal);
                        if (localDeltaY >= -localSplineDownTolerance && Vector3.Dot(triNormals[neighbor], triNormals[curr]) > -0.1f)
                        {
                            candidateTris.Add(neighbor);
                            marginQueue.Enqueue(neighbor);
                        }
                        continue;
                    }
                }

                candidateTris.Add(neighbor);
                coreQueue.Enqueue(neighbor);
            }
        }

        while (marginQueue.Count > 0)
        {
            int curr = marginQueue.Dequeue();
            CollectEdgeAdjacentTriangles(curr, tris, edgeToTris, extraEdgeTris, edgeNeighbors);

            for (int i = 0; i < edgeNeighbors.Count; i++)
            {
                int neighbor = edgeNeighbors[i];
                if (candidateTris.Contains(neighbor)) continue;

                Vector3 nCenter = triCenters[neighbor];
                if ((nCenter - job.loopCentroid3DLocal).sqrMagnitude > maxAllowedRadSq) continue;
                if (Vector3.Dot(triNormals[neighbor], triNormals[curr]) <= -0.1f) continue;

                float splineDistSq = FindNearestSplineDistanceSq(nCenter, job.denseSpline3DLocal, out Vector3 nearestSplinePt);
                if (splineDistSq > marginRibbonRadSq) continue;

                float localDeltaY = Vector3.Dot(nCenter - nearestSplinePt, job.yAxisLocal);
                if (localDeltaY < -localSplineDownTolerance) continue;

                candidateTris.Add(neighbor);
                marginQueue.Enqueue(neighbor);
            }
        }

        return candidateTris;
    }

    private static void CollectEdgeAdjacentTriangles(
        int currTri, int[] tris,
        Dictionary<ulong, EdgeTriPair> edgeToTris,
        Dictionary<ulong, List<int>> extraEdgeTris,
        List<int> outNeighbors)
    {
        outNeighbors.Clear();
        int v0 = tris[currTri * 3], v1 = tris[currTri * 3 + 1], v2 = tris[currTri * 3 + 2];

        for (int eIdx = 0; eIdx < 3; eIdx++)
        {
            int a = eIdx == 0 ? v0 : (eIdx == 1 ? v1 : v2);
            int b = eIdx == 0 ? v1 : (eIdx == 1 ? v2 : v0);
            ulong edgeKey = MakeEdgeKey(a, b);

            if (edgeToTris.TryGetValue(edgeKey, out EdgeTriPair pair))
            {
                if (pair.t0 != currTri) outNeighbors.Add(pair.t0);
                if (pair.t1 >= 0 && pair.t1 != currTri) outNeighbors.Add(pair.t1);
            }

            if (extraEdgeTris != null && extraEdgeTris.TryGetValue(edgeKey, out List<int> extras))
            {
                for (int k = 0; k < extras.Count; k++)
                {
                    int nt = extras[k];
                    if (nt != currTri) outNeighbors.Add(nt);
                }
            }
        }
    }

    private static ToothPhase1Result ComputeToothPhase1(
        in DisjointToothJobInput job, float avgEdgeLen, float barrierRadiusLocal,
        Vector3[] verts, Vector3[] triCenters, Vector3[] triNormals, int[] tris,
        int[] triComp, int[] vertComp, int[] adjStart, VertEdge[] adjFlat,
        Dictionary<ulong, EdgeTriPair> edgeToTris,
        Dictionary<ulong, List<int>> extraEdgeTris,
        in FlatSpatialGrid vertGrid, in FlatSpatialGrid triGrid,
        ToothWorkerScratch scratch)
    {
        // O(1) spatial-grid lookup to identify the connected component containing this tooth's crown
        Vector3 anchorTarget = job.hasCrownSurfacePoint
            ? job.crownCenterLocal
            : (job.loopCentroid3DLocal + job.yAxisLocal * (job.halfWidthLocal * 0.5f));

        int anchorTri = FindNearestTriangleInComponent(
            anchorTarget, -1, null, triCenters, triComp, tris, triGrid);

        int targetComp = anchorTri >= 0 ? triComp[anchorTri] : -1;
        if (targetComp < 0)
        {
            return new ToothPhase1Result { hadNoSeed = true };
        }

        // Phase 1a: Build a watertight closed 3D geodesic mesh-edge loop directly beneath the Stage 3 margin spline
        bool loopClosedOnMesh = BuildGeodesicEdgeLoop(
            job.denseSpline3DLocal, targetComp, avgEdgeLen,
            verts, vertComp, adjStart, adjFlat, vertGrid, scratch);

        float maxAllowedRadius = Mathf.Max(job.loopMaxRadius3DLocal * 1.85f, job.halfWidthLocal * 3.0f);
        float maxAllowedRadSq = maxAllowedRadius * maxAllowedRadius;

        // Phase 1b: Lazy exact-priority seed selection (seedCrown -> seedOcclusal2D -> seedLiftedLoop).
        // Avoids scanning the entire arch for backup seeds whenever seedCrown succeeds directly.
        int seedCrown = job.hasCrownSurfacePoint
            ? FindNearestTriangleInComponent(job.crownCenterLocal, targetComp, scratch.barrierVerts, triCenters, triComp, tris, triGrid)
            : -1;

        if (loopClosedOnMesh && seedCrown >= 0 &&
            TryEdgeBarrierFloodFill(
                seedCrown, job.loopCentroid3DLocal, maxAllowedRadSq,
                triCenters, tris, edgeToTris, extraEdgeTris, scratch.barrierEdges,
                out HashSet<int> filledFromCrown))
        {
            AbsorbSingleTrianglePinholes(filledFromCrown, tris, edgeToTris, extraEdgeTris);
            return new ToothPhase1Result { candidateTris = filledFromCrown, hadCandidates = true };
        }

        int seedOcclusal2D = -1;
        bool computedOcclusal2D = false;

        if (loopClosedOnMesh)
        {
            seedOcclusal2D = FindOcclusal2DSeedTriangle(job, targetComp, scratch.barrierVerts, triCenters, triComp, tris);
            computedOcclusal2D = true;

            if (seedOcclusal2D >= 0 &&
                TryEdgeBarrierFloodFill(
                    seedOcclusal2D, job.loopCentroid3DLocal, maxAllowedRadSq,
                    triCenters, tris, edgeToTris, extraEdgeTris, scratch.barrierEdges,
                    out HashSet<int> filledFromOcclusal))
            {
                AbsorbSingleTrianglePinholes(filledFromOcclusal, tris, edgeToTris, extraEdgeTris);
                return new ToothPhase1Result { candidateTris = filledFromOcclusal, hadCandidates = true };
            }
        }

        int seedLiftedLoop = -1;
        bool computedLiftedLoop = false;

        if (loopClosedOnMesh)
        {
            Vector3 liftedLoopTarget = job.loopCentroid3DLocal + (job.yAxisLocal * (job.halfWidthLocal * 0.55f));
            seedLiftedLoop = FindNearestTriangleInComponent(liftedLoopTarget, targetComp, scratch.barrierVerts, triCenters, triComp, tris, triGrid);
            computedLiftedLoop = true;

            if (seedLiftedLoop >= 0 &&
                TryEdgeBarrierFloodFill(
                    seedLiftedLoop, job.loopCentroid3DLocal, maxAllowedRadSq,
                    triCenters, tris, edgeToTris, extraEdgeTris, scratch.barrierEdges,
                    out HashSet<int> filledFromLifted))
            {
                AbsorbSingleTrianglePinholes(filledFromLifted, tris, edgeToTris, extraEdgeTris);
                return new ToothPhase1Result { candidateTris = filledFromLifted, hadCandidates = true };
            }
        }

        // Resolve firstValidSeed in exact priority order (seedCrown -> seedOcclusal2D -> seedLiftedLoop) for fallback
        int firstValidSeed = seedCrown;
        if (firstValidSeed < 0)
        {
            if (!computedOcclusal2D)
                seedOcclusal2D = FindOcclusal2DSeedTriangle(job, targetComp, scratch.barrierVerts, triCenters, triComp, tris);
            firstValidSeed = seedOcclusal2D;
        }
        if (firstValidSeed < 0)
        {
            if (!computedLiftedLoop)
            {
                Vector3 liftedLoopTarget = job.loopCentroid3DLocal + (job.yAxisLocal * (job.halfWidthLocal * 0.55f));
                seedLiftedLoop = FindNearestTriangleInComponent(liftedLoopTarget, targetComp, scratch.barrierVerts, triCenters, triComp, tris, triGrid);
            }
            firstValidSeed = seedLiftedLoop;
        }

        if (firstValidSeed < 0)
        {
            return new ToothPhase1Result { hadNoSeed = true };
        }

        // Fallback if the scan mesh has an unwelded slit/crack under the spline: 3D distance-ribbon barrier (still zero 2D clipping)
        HashSet<int> fallbackTris = RunSplineRibbonFallbackFloodFill(
            firstValidSeed, job, barrierRadiusLocal, maxAllowedRadSq,
            triCenters, triNormals, tris, edgeToTris, extraEdgeTris);

        if (fallbackTris == null || fallbackTris.Count == 0)
        {
            return new ToothPhase1Result { hadNoSeed = true };
        }

        return new ToothPhase1Result { candidateTris = fallbackTris, hadCandidates = true };
    }

    private SegmentationBatchResult ExtractDisjointTeethThreaded(
        Vector3[] verts, Vector3[] normals, bool hasNormals, Vector2[] uvs, bool hasUvs,
        int[] tris, Color[] colors, bool hasColors,
        List<DisjointToothJobInput> jobs, float barrierRadiusLocal, bool capBottoms)
    {
        int numVerts = verts.Length;
        int numTris = tris.Length / 3;

        Vector3[] triCenters = new Vector3[numTris];
        Vector3[] triNormals = new Vector3[numTris];
        Dictionary<ulong, EdgeTriPair> edgeToTris = new(numTris * 3 / 2);
        Dictionary<ulong, List<int>> extraEdgeTris = null;

        int[] vertDegree = new int[numVerts];
        List<UniqueEdgeRecord> uniqueEdges = new(numTris * 3 / 2);
        double edgeLenSum = 0.0;

        for (int i = 0; i < numTris; i++)
        {
            int v0 = tris[i * 3], v1 = tris[i * 3 + 1], v2 = tris[i * 3 + 2];
            Vector3 p0 = verts[v0], p1 = verts[v1], p2 = verts[v2];
            triCenters[i] = (p0 + p1 + p2) / 3f;
            Vector3 faceN = Vector3.Cross(p1 - p0, p2 - p0);
            triNormals[i] = faceN.sqrMagnitude > 1e-12f ? faceN.normalized : Vector3.up;

            for (int eIdx = 0; eIdx < 3; eIdx++)
            {
                int a = eIdx == 0 ? v0 : (eIdx == 1 ? v1 : v2);
                int b = eIdx == 0 ? v1 : (eIdx == 1 ? v2 : v0);
                ulong key = MakeEdgeKey(a, b);

                if (!edgeToTris.TryGetValue(key, out EdgeTriPair pair))
                {
                    edgeToTris[key] = new EdgeTriPair { t0 = i, t1 = -1 };
                    float edgeLen = Vector3.Distance(verts[a], verts[b]);
                    edgeLenSum += edgeLen;

                    uniqueEdges.Add(new UniqueEdgeRecord { a = a, b = b, length = edgeLen });
                    vertDegree[a]++;
                    vertDegree[b]++;
                }
                else if (pair.t1 < 0)
                {
                    pair.t1 = i;
                    edgeToTris[key] = pair;
                }
                else
                {
                    extraEdgeTris ??= new Dictionary<ulong, List<int>>();
                    if (!extraEdgeTris.TryGetValue(key, out List<int> list))
                    {
                        list = new List<int>(2);
                        extraEdgeTris[key] = list;
                    }
                    list.Add(i);
                }
            }
        }

        // Build flat CSR vertex adjacency arrays (zero per-vertex List<> heap allocations, L1-cache friendly)
        int uniqueEdgeCount = uniqueEdges.Count;
        float avgEdgeLen = uniqueEdgeCount > 0 ? (float)(edgeLenSum / uniqueEdgeCount) : 0.01f;

        int[] adjStart = new int[numVerts + 1];
        for (int i = 0; i < numVerts; i++)
            adjStart[i + 1] = adjStart[i] + vertDegree[i];

        VertEdge[] adjFlat = new VertEdge[adjStart[numVerts]];
        int[] adjCursor = new int[numVerts];
        Array.Copy(adjStart, adjCursor, numVerts);

        for (int i = 0; i < uniqueEdgeCount; i++)
        {
            UniqueEdgeRecord ue = uniqueEdges[i];
            adjFlat[adjCursor[ue.a]++] = new VertEdge { target = ue.b, length = ue.length };
            adjFlat[adjCursor[ue.b]++] = new VertEdge { target = ue.a, length = ue.length };
        }

        // Label connected mesh components so snapping & geodesic paths stay on the tooth's actual surface shell
        int[] triComp = new int[numTris];
        int[] vertComp = new int[numVerts];
        Array.Fill(triComp, -1);
        Array.Fill(vertComp, -1);

        Queue<int> compQueue = new();
        List<int> compNeighbors = new(6);
        int nextCompId = 0;

        for (int i = 0; i < numTris; i++)
        {
            if (triComp[i] != -1) continue;
            int cid = nextCompId++;
            triComp[i] = cid;
            compQueue.Enqueue(i);

            while (compQueue.Count > 0)
            {
                int curr = compQueue.Dequeue();
                vertComp[tris[curr * 3]] = cid;
                vertComp[tris[curr * 3 + 1]] = cid;
                vertComp[tris[curr * 3 + 2]] = cid;

                CollectEdgeAdjacentTriangles(curr, tris, edgeToTris, extraEdgeTris, compNeighbors);
                for (int k = 0; k < compNeighbors.Count; k++)
                {
                    int nt = compNeighbors[k];
                    if (triComp[nt] == -1)
                    {
                        triComp[nt] = cid;
                        compQueue.Enqueue(nt);
                    }
                }
            }
        }

        // Flat CSR spatial grids for O(1) nearest-vertex and nearest-triangle queries
        float cellSize = Mathf.Max(avgEdgeLen * 4f, barrierRadiusLocal, 1e-4f);
        FlatSpatialGrid vertGrid = BuildFlatSpatialGrid(verts, vertComp, cellSize);
        FlatSpatialGrid triGrid = BuildFlatSpatialGrid(triCenters, triComp, cellSize);

        // Phase 1: Parallel geodesic edge-loop construction & 3D flood-fill across all teeth
        ToothPhase1Result[] phase1Results = new ToothPhase1Result[jobs.Count];

        if (jobs.Count == 1)
        {
            ToothWorkerScratch scratch = new(numVerts);
            phase1Results[0] = ComputeToothPhase1(
                jobs[0], avgEdgeLen, barrierRadiusLocal,
                verts, triCenters, triNormals, tris, triComp, vertComp,
                adjStart, adjFlat, edgeToTris, extraEdgeTris, vertGrid, triGrid, scratch);
        }
        else
        {
            ParallelOptions parallelOpts = new()
            {
                MaxDegreeOfParallelism = Math.Min(jobs.Count, Math.Max(1, Math.Min(Environment.ProcessorCount, 8)))
            };

            Parallel.For(
                0, jobs.Count, parallelOpts,
                () => new ToothWorkerScratch(numVerts),
                (j, _, scratch) =>
                {
                    phase1Results[j] = ComputeToothPhase1(
                        jobs[j], avgEdgeLen, barrierRadiusLocal,
                        verts, triCenters, triNormals, tris, triComp, vertComp,
                        adjStart, adjFlat, edgeToTris, extraEdgeTris, vertGrid, triGrid, scratch);
                    return scratch;
                },
                _ => { });
        }

        // Phase 2: Deterministic sequential merge into global ownership table in exact j = 0..jobs.Count-1 order
        List<SkippedToothInfo> skippedTeeth = new();
        bool[] jobHadNoSeed = new bool[jobs.Count];
        bool[] jobHadCandidates = new bool[jobs.Count];

        int[] triOwnerJobIndex = new int[numTris];
        float[] triOwnerScore = new float[numTris];
        Array.Fill(triOwnerJobIndex, -1);
        Array.Fill(triOwnerScore, float.MaxValue);

        for (int j = 0; j < jobs.Count; j++)
        {
            ToothPhase1Result p1 = phase1Results[j];
            if (p1.hadNoSeed || p1.candidateTris == null || p1.candidateTris.Count == 0)
            {
                jobHadNoSeed[j] = true;
                skippedTeeth.Add(new SkippedToothInfo { fdiNumber = jobs[j].fdiNumber, reason = ToothSkipReason.NoMeshInsideLoop });
                continue;
            }

            jobHadCandidates[j] = p1.hadCandidates;
            DisjointToothJobInput job = jobs[j];

            foreach (int tIdx in p1.candidateTris)
            {
                float score = GetWidthNormalizedDistSq(triCenters[tIdx], job);
                if (triOwnerJobIndex[tIdx] == -1 || score < triOwnerScore[tIdx])
                {
                    triOwnerJobIndex[tIdx] = j;
                    triOwnerScore[tIdx] = score;
                }
            }
        }

        // Phase 3: Gather final triangle lists per tooth (exact edge-to-edge contact, zero safety-strip gap)
        List<int>[] claimedTrisPerJob = new List<int>[jobs.Count];
        for (int j = 0; j < jobs.Count; j++)
            claimedTrisPerJob[j] = new List<int>();

        for (int i = 0; i < numTris; i++)
        {
            int owner = triOwnerJobIndex[i];
            if (owner >= 0)
                claimedTrisPerJob[owner].Add(i);
        }

        List<ExtractedToothMeshData> extractedTeeth = new(jobs.Count);
        int[] vertexFdiLabels = new int[numVerts];

        for (int j = 0; j < jobs.Count; j++)
        {
            DisjointToothJobInput job = jobs[j];
            List<int> toothTris = claimedTrisPerJob[j];

            if (toothTris.Count < 3)
            {
                foreach (int tIdx in toothTris) triOwnerJobIndex[tIdx] = -1;
                if (!jobHadNoSeed[j])
                {
                    ToothSkipReason reason = (jobHadCandidates[j] && toothTris.Count == 0)
                        ? ToothSkipReason.OverlappedByNeighbor
                        : ToothSkipReason.TooFewTriangles;
                    skippedTeeth.Add(new SkippedToothInfo { fdiNumber = job.fdiNumber, reason = reason });
                }
                continue;
            }

            Dictionary<int, int> oldToNew = new();
            List<Vector3> subVerts = new();
            List<Vector3> subNormals = new();
            List<Vector2> subUvs = new();
            List<int> subTris = new();
            List<Color> subColors = new();
            Vector3 centroidSum = Vector3.zero;

            foreach (int tIdx in toothTris)
            {
                for (int c = 0; c < 3; c++)
                {
                    int oldV = tris[tIdx * 3 + c];
                    vertexFdiLabels[oldV] = job.fdiNumber;

                    if (!oldToNew.TryGetValue(oldV, out int newV))
                    {
                        newV = subVerts.Count;
                        oldToNew[oldV] = newV;
                        subVerts.Add(verts[oldV]);
                        centroidSum += verts[oldV];
                        if (hasNormals) subNormals.Add(normals[oldV]);
                        if (hasUvs) subUvs.Add(uvs[oldV]);
                        if (hasColors) subColors.Add(colors[oldV]);
                    }
                    subTris.Add(newV);
                }
            }

            if (capBottoms)
            {
                MeshTopologyUtil.CapToothBottomOpening(subVerts, subTris, subColors, hasColors);
                while (hasNormals && subNormals.Count < subVerts.Count) subNormals.Add(-job.yAxisLocal);
                while (hasUvs && subUvs.Count < subVerts.Count) subUvs.Add(Vector2.zero);
            }

            Vector3 localCentroid = centroidSum / oldToNew.Count;
            for (int i = 0; i < subVerts.Count; i++)
                subVerts[i] -= localCentroid;

            extractedTeeth.Add(new ExtractedToothMeshData
            {
                fdiNumber = job.fdiNumber,
                vertices = subVerts.ToArray(),
                normals = hasNormals ? subNormals.ToArray() : null,
                uvs = hasUvs ? subUvs.ToArray() : null,
                triangles = subTris.ToArray(),
                colors = hasColors ? subColors.ToArray() : null,
                localCentroid = localCentroid
            });
        }

        Dictionary<int, int> gingivaOldToNew = new();
        List<Vector3> gingivaVerts = new();
        List<Vector3> gingivaNormals = new();
        List<Vector2> gingivaUvs = new();
        List<int> gingivaTris = new();
        List<Color> gingivaColors = new();

        for (int i = 0; i < numTris; i++)
        {
            if (triOwnerJobIndex[i] != -1) continue;
            for (int c = 0; c < 3; c++)
            {
                int oldV = tris[i * 3 + c];
                if (!gingivaOldToNew.TryGetValue(oldV, out int newV))
                {
                    newV = gingivaVerts.Count;
                    gingivaOldToNew[oldV] = newV;
                    gingivaVerts.Add(verts[oldV]);
                    if (hasNormals) gingivaNormals.Add(normals[oldV]);
                    if (hasUvs) gingivaUvs.Add(uvs[oldV]);
                    if (hasColors) gingivaColors.Add(colors[oldV]);
                }
                gingivaTris.Add(newV);
            }
        }

        return new SegmentationBatchResult
        {
            extractedTeeth = extractedTeeth,
            skippedTeeth = skippedTeeth,
            remainingGingivaVertices = gingivaVerts.ToArray(),
            remainingGingivaNormals = hasNormals ? gingivaNormals.ToArray() : null,
            remainingGingivaUvs = hasUvs ? gingivaUvs.ToArray() : null,
            remainingGingivaTriangles = gingivaTris.ToArray(),
            remainingGingivaColors = hasColors ? gingivaColors.ToArray() : null,
            vertexFdiLabels = vertexFdiLabels
        };
    }

    private async Task ApplySegmentationBatchToSceneAsync(ScanController scan, SegmentationBatchResult batch)
    {
        EnsureFallbackMaterialsAndMeshes();

        OriginalScanBackup backup = _scanBackups.TryGetValue(scan, out var b) ? b : null;
        bool preserveAppearance = Config.Instance.preserveOriginalJawAppearance;

        MeshFilter scanFilter = scan.GetComponent<MeshFilter>();
        MeshRenderer scanRenderer = scan.GetComponent<MeshRenderer>();
        Mesh scanMesh = scanFilter.mesh;

        bool hasColors = batch.remainingGingivaColors != null && batch.remainingGingivaColors.Length == batch.remainingGingivaVertices.Length;
        bool hasNormals = batch.remainingGingivaNormals != null && batch.remainingGingivaNormals.Length == batch.remainingGingivaVertices.Length;
        bool hasUvs = batch.remainingGingivaUvs != null && batch.remainingGingivaUvs.Length == batch.remainingGingivaVertices.Length;

        scanMesh.Clear();
        scanMesh.indexFormat = batch.remainingGingivaVertices.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        scanMesh.SetVertices(batch.remainingGingivaVertices);
        if (hasColors) scanMesh.SetColors(batch.remainingGingivaColors);
        if (hasUvs) scanMesh.SetUVs(0, batch.remainingGingivaUvs);
        scanMesh.SetTriangles(batch.remainingGingivaTriangles, 0);
        if (hasNormals) scanMesh.SetNormals(batch.remainingGingivaNormals);
        else scanMesh.RecalculateNormals();
        scanMesh.RecalculateBounds();

        Material seamlessDoubleSidedJawMat = (backup != null && backup.doubleSidedOriginalMaterial != null)
            ? backup.doubleSidedOriginalMaterial
            : CreateDoubleSidedMaterialClone(scanRenderer != null ? scanRenderer.sharedMaterial : null);

        if (scanRenderer != null)
        {
            if (preserveAppearance && seamlessDoubleSidedJawMat != null)
            {
                scanRenderer.sharedMaterial = seamlessDoubleSidedJawMat;
            }
            else
            {
                if (_doubleSidedGingivaMatSource != Config.Instance.segmentedGingivaMaterial)
                {
                    _doubleSidedGingivaMatSource = Config.Instance.segmentedGingivaMaterial;
                    _doubleSidedGingivaMatCache = CreateDoubleSidedMaterialClone(_doubleSidedGingivaMatSource);
                }

                scanRenderer.sharedMaterial = _doubleSidedGingivaMatCache != null
                    ? _doubleSidedGingivaMatCache
                    : _fallbackGingivaPinkMat;
            }
        }

        // Build all extracted tooth meshes on the main thread first so we can bake all MeshColliders in parallel
        int toothCount = batch.extractedTeeth.Count;
        Mesh[] toothMeshes = new Mesh[toothCount];
        EntityId[] meshIdsToBake = new EntityId[1 + toothCount];
        meshIdsToBake[0] = scanMesh.GetEntityId();

        for (int i = 0; i < toothCount; i++)
        {
            ExtractedToothMeshData data = batch.extractedTeeth[i];
            Mesh toothMesh = new()
            {
                name = $"Tooth_{data.fdiNumber}_Mesh",
                indexFormat = data.vertices.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };

            toothMesh.SetVertices(data.vertices);
            if (data.colors != null && data.colors.Length == data.vertices.Length)
                toothMesh.SetColors(data.colors);
            if (data.uvs != null && data.uvs.Length == data.vertices.Length)
                toothMesh.SetUVs(0, data.uvs);
            toothMesh.SetTriangles(data.triangles, 0);

            if (!Config.Instance.capExtractedToothBottoms && data.normals != null && data.normals.Length == data.vertices.Length)
                toothMesh.SetNormals(data.normals);
            else
                toothMesh.RecalculateNormals();

            toothMesh.RecalculateBounds();
            toothMeshes[i] = toothMesh;
            meshIdsToBake[1 + i] = toothMesh.GetEntityId();
        }

        await Task.Run(() =>
        {
            Parallel.For(0, meshIdsToBake.Length, i =>
            {
                Physics.BakeMesh(meshIdsToBake[i], false);
            });
        });

        MeshCollider raycastCol = GetScanRaycastCollider(scan);
        if (raycastCol != null) raycastCol.sharedMesh = scanMesh;

        SetScanTightMeshGrabCollider(scan, true);

        Material defaultToothMat = GetDoubleSidedToothNormalMaterial(backup);
        XRGrabInteractable scanGrab = scan.GetComponent<XRGrabInteractable>();
        int grabLayer = LayerMask.NameToLayer("ScanGrab");
        if (grabLayer < 0) grabLayer = scan.gameObject.layer;

        for (int i = 0; i < toothCount; i++)
        {
            ExtractedToothMeshData data = batch.extractedTeeth[i];
            Mesh toothMesh = toothMeshes[i];

            ToothData record = scan.TeethData[data.fdiNumber];
            record.ClearSegmentedMesh();

            GameObject toothObj = new($"Tooth_{data.fdiNumber}");
            toothObj.transform.SetParent(scan.transform, false);
            toothObj.transform.SetLocalPositionAndRotation(data.localCentroid, Quaternion.identity);
            toothObj.transform.localScale = Vector3.one;
            toothObj.layer = grabLayer;

            MeshFilter mf = toothObj.AddComponent<MeshFilter>();
            mf.sharedMesh = toothMesh;

            MeshRenderer mr = toothObj.AddComponent<MeshRenderer>();
            mr.sharedMaterial = defaultToothMat;

            MeshCollider mc = toothObj.AddComponent<MeshCollider>();
            mc.convex = false;
            mc.sharedMesh = toothMesh;

            Rigidbody rb = toothObj.AddComponent<Rigidbody>();
            rb.isKinematic = true;
            rb.useGravity = false;

            XRGrabInteractable grab = toothObj.AddComponent<XRGrabInteractable>();
            if (scanGrab != null)
            {
                grab.interactionLayers = scanGrab.interactionLayers;
            }
            grab.movementType = XRBaseInteractable.MovementType.Instantaneous;
            grab.useDynamicAttach = true;
            grab.throwOnDetach = false;
            grab.retainTransformParent = true;
            grab.colliders.Clear();
            grab.colliders.Add(mc);

            grab.enabled = false;
            grab.enabled = true;

            SegmentedToothController toothCtrl = toothObj.AddComponent<SegmentedToothController>();
            toothCtrl.Initialize(data.fdiNumber, data.localCentroid);

            record.segmentedToothObject = toothObj;
            record.status = ToothStatus.Segmented;
        }

        if (Config.Instance.exportMLTrainingLabels && batch.vertexFdiLabels != null)
        {
            await ExportGroundTruthLabelsAsync(scan.gameObject.name, batch.vertexFdiLabels);
        }
    }

    private Material GetDoubleSidedToothNormalMaterial(OriginalScanBackup backup)
	{
		if (Config.Instance.preserveOriginalJawAppearance && backup != null && backup.doubleSidedOriginalMaterial != null)
			return backup.doubleSidedOriginalMaterial;

		if (Config.Instance.segmentedToothMaterial != null)
		{
			if (_doubleSidedToothMatSource != Config.Instance.segmentedToothMaterial)
			{
				_doubleSidedToothMatSource = Config.Instance.segmentedToothMaterial;
				_doubleSidedToothMatCache = CreateDoubleSidedMaterialClone(_doubleSidedToothMatSource);
			}
			return _doubleSidedToothMatCache;
		}

		return _fallbackTeethWhiteMat;
	}

	private void HighlightSelectedSegmentedTooth(int selectedFdi)
	{
		EnsureFallbackMaterialsAndMeshes();

		if (_doubleSidedHighlightMatSource != Config.Instance.selectedToothHighlightMaterial)
		{
			_doubleSidedHighlightMatSource = Config.Instance.selectedToothHighlightMaterial;
			_doubleSidedHighlightMatCache = CreateDoubleSidedMaterialClone(_doubleSidedHighlightMatSource);
		}

		Material highlightMat = _doubleSidedHighlightMatCache != null
			? _doubleSidedHighlightMatCache
			: _fallbackSelectedCyanMat;

		foreach (var scan in GetActiveScans())
		{
			OriginalScanBackup backup = _scanBackups.TryGetValue(scan, out var b) ? b : null;
			Material normalMat = GetDoubleSidedToothNormalMaterial(backup);

			foreach (var kvp in scan.TeethData)
			{
				GameObject obj = kvp.Value.segmentedToothObject;
				if (obj != null && obj.TryGetComponent<MeshRenderer>(out var mr))
				{
					mr.sharedMaterial = (kvp.Key == selectedFdi) ? highlightMat : normalMat;
				}
			}
		}
	}

	// ODONTOGRAM UI SYNC (VISIBILITY + COLORS) & ARCH SELECTION HELPERS
	private ToothStatus ComputeToothDisplayStatus(ToothData t, int fdi)
	{
		if (t == null) return ToothStatus.Unmarked;
		if (t.status == ToothStatus.Missing) return ToothStatus.Missing;

		return CurrentStage switch
		{
			SegmentationStage.MarkPairs => t.HasWidthPair
				? ToothStatus.Marked
				: (t.mesialPointLocal.HasValue ? ToothStatus.InProgress : ToothStatus.Unmarked),

			SegmentationStage.EditAxes => !t.HasWidthPair
				? ToothStatus.Unmarked
				: (fdi == CurrentToothFDI ? ToothStatus.InProgress : ToothStatus.Marked),

			SegmentationStage.DefineBounds => t.HasClosedLoop
				? ToothStatus.Marked
				: (t.marginSpline != null && t.marginSpline.PointCount > 0 ? ToothStatus.InProgress : ToothStatus.Unmarked),

			SegmentationStage.ExtractedMeshes => t.IsSegmented
				? ToothStatus.Segmented
				: ToothStatus.Unmarked,

			// When Inactive (e.g. Repaint clicked before Start Segmentation), show best progress summary
			_ => t.IsSegmented
				? ToothStatus.Segmented
				: (t.HasClosedLoop || t.HasWidthPair
					? ToothStatus.Marked
					: (t.mesialPointLocal.HasValue || (t.marginSpline != null && t.marginSpline.PointCount > 0)
						? ToothStatus.InProgress
						: ToothStatus.Unmarked))
		};
	}

	private void GetButtonDisplayState(int fdi, out bool visible, out ToothStatus status)
	{
		if (_activeScan == null)
		{
			visible = true;
			status = ToothStatus.Unmarked;
			return;
		}

		ScanController owner = GetScanForFdi(fdi);
		if (owner == null)
		{
			visible = false;
			status = ToothStatus.Unmarked;
			return;
		}

		visible = true;
		status = owner.TeethData.TryGetValue(fdi, out ToothData t)
			? ComputeToothDisplayStatus(t, fdi)
			: ToothStatus.Unmarked;
	}

	public void SyncToothButtonUI(ToothButtonUI button)
	{
		if (button == null || _activeScan == null) return;
		GetButtonDisplayState(button.fdiNumber, out bool visible, out ToothStatus status);
		button.SetVisible(visible);
		if (visible) button.ApplyStatus(status);
	}

	private void RefreshOdontogramColorsForCurrentStage()
	{
		ToothButtonUI[] allButtons = FindObjectsByType<ToothButtonUI>(FindObjectsInactive.Include, FindObjectsSortMode.None);
		foreach (var btn in allButtons)
		{
			GetButtonDisplayState(btn.fdiNumber, out bool visible, out ToothStatus status);
			btn.SetVisible(visible);
			if (visible)
			{
				btn.ApplyStatus(status);
			}
		}

		// Also broadcast events for any other listeners subscribed to UIEvents.OnToothStatusUpdated
		if (_activeScan != null)
		{
			foreach (int fdi in DentalAnatomyDatabase.UpperArchOrder)
			{
				GetButtonDisplayState(fdi, out bool visible, out ToothStatus status);
				if (visible) UIEvents.NotifyToothStatusUpdated(fdi, status);
			}
			foreach (int fdi in DentalAnatomyDatabase.LowerArchOrder)
			{
				GetButtonDisplayState(fdi, out bool visible, out ToothStatus status);
				if (visible) UIEvents.NotifyToothStatusUpdated(fdi, status);
			}
		}
	}

	private List<int> GetAllowedArchOrderForScan(ScanController scan)
	{
		List<int> order = new(32);
		if (scan == null) return order;

		if (scan.jawType == ScanController.JawType.Upper)
		{
			order.AddRange(DentalAnatomyDatabase.UpperArchOrder);
		}
		else if (scan.jawType == ScanController.JawType.Lower)
		{
			order.AddRange(DentalAnatomyDatabase.LowerArchOrder);
		}
		else
		{
			// Unassigned scan: start on the current tooth's arch if Lower, otherwise Upper first
			if (CurrentToothFDI >= 30)
			{
				order.AddRange(DentalAnatomyDatabase.LowerArchOrder);
				order.AddRange(DentalAnatomyDatabase.UpperArchOrder);
			}
			else
			{
				order.AddRange(DentalAnatomyDatabase.UpperArchOrder);
				order.AddRange(DentalAnatomyDatabase.LowerArchOrder);
			}
		}
		return order;
	}

	private bool TrySelectNextIncompleteToothOnScan(ScanController scan, bool showMessage)
	{
		if (scan == null) return false;

		foreach (int fdi in GetAllowedArchOrderForScan(scan))
		{
			if (!scan.TeethData.TryGetValue(fdi, out ToothData t) || t.status == ToothStatus.Missing)
				continue;

			if (CurrentStage == SegmentationStage.MarkPairs && !t.HasWidthPair)
			{
				CurrentToothFDI = fdi;
				if (showMessage)
					UIEvents.RequestUIMessage($"[Stage 1: Pairs] Now editing Tooth {fdi} (0/2 points).");
				return true;
			}
			if (CurrentStage == SegmentationStage.DefineBounds && t.HasWidthPair && !t.HasClosedLoop)
			{
				CurrentToothFDI = fdi;
				if (showMessage)
					UIEvents.RequestUIMessage($"[Stage 3: Bounds] Now tracing Tooth {fdi}. Circle gumline & close loop.");
				return true;
			}
		}

		return false;
	}

	private void AutoSelectNextIncompleteToothInCurrentStage()
	{
		TrySelectNextIncompleteToothInCurrentStage(showMessage: true);
	}

	private bool TrySelectNextIncompleteToothInCurrentStage(bool showMessage)
	{
		List<ScanController> scans = GetActiveScans();
		if (scans.Count == 0) return false;

		// Prefer staying on the current tooth's jaw before moving to the paired jaw
		ScanController preferred = GetScanForFdi(CurrentToothFDI);
		if (preferred != null && TrySelectNextIncompleteToothOnScan(preferred, showMessage))
			return true;

		foreach (var scan in scans)
		{
			if (scan == preferred) continue;
			if (TrySelectNextIncompleteToothOnScan(scan, showMessage))
				return true;
		}

		if (showMessage)
		{
			if (CurrentStage == SegmentationStage.MarkPairs)
				UIEvents.RequestUIMessage("[Stage 1 Complete] All width pairs placed! Click Advance Stage to adjust Tooth Axes.");
			else if (CurrentStage == SegmentationStage.DefineBounds)
				UIEvents.RequestUIMessage("[Stage 3 Complete] All bounds closed! Click Advance/Execute to separate meshes.");
		}
		return false;
	}

	private bool TrySelectFirstAvailableToothOnScan(ScanController scan)
	{
		if (scan == null) return false;
		foreach (int fdi in GetAllowedArchOrderForScan(scan))
		{
			if (scan.TeethData.TryGetValue(fdi, out ToothData t) && t.HasWidthPair && t.status != ToothStatus.Missing)
			{
				CurrentToothFDI = fdi;
				HighlightActiveToothAxis(fdi);
				RefreshOdontogramColorsForCurrentStage();
				return true;
			}
		}
		return false;
	}

	private void AutoSelectFirstAvailableTooth()
	{
		foreach (var scan in GetActiveScans())
		{
			if (TrySelectFirstAvailableToothOnScan(scan))
				return;
		}
	}

	private int CountTeethWithPairs(ScanController scan)
	{
		if (scan == null) return 0;
		int count = 0;
		foreach (var kvp in scan.TeethData)
			if (kvp.Value.HasWidthPair && kvp.Value.status != ToothStatus.Missing) count++;
		return count;
	}

	private int CountTeethWithClosedLoops(ScanController scan)
	{
		if (scan == null) return 0;
		int count = 0;
		foreach (var kvp in scan.TeethData)
			if (kvp.Value.HasWidthPair && kvp.Value.HasClosedLoop && kvp.Value.status != ToothStatus.Missing) count++;
		return count;
	}

	private static void CollectUnclosedLoopFdis(ScanController scan, List<int> destination)
	{
		if (scan == null || destination == null) return;
		foreach (var kvp in scan.TeethData)
		{
			ToothData t = kvp.Value;
			if (t.status == ToothStatus.Missing || !t.HasWidthPair) continue;
			if (t.marginSpline != null && t.marginSpline.PointCount > 0 && !t.HasClosedLoop)
			{
				if (!destination.Contains(kvp.Key))
					destination.Add(kvp.Key);
			}
		}
		destination.Sort();
	}

	private static string DescribeSkipReason(ToothSkipReason reason) => reason switch
	{
		ToothSkipReason.OutsideWidthPair     => "loop outside Stage 1 width pair",
		ToothSkipReason.NoMeshInsideLoop     => "no tooth surface inside loop",
		ToothSkipReason.OverlappedByNeighbor => "overlapped by neighbor tooth",
		ToothSkipReason.TooFewTriangles      => "too small (< 3 triangles)",
		ToothSkipReason.LoopTooSmall         => "too few loop points",
		_                                    => "invalid loop"
	};

	private static string FormatSkippedTeethSummary(List<SkippedToothInfo> skipped)
	{
		if (skipped == null || skipped.Count == 0) return string.Empty;

		Dictionary<ToothSkipReason, List<int>> grouped = new();
		foreach (var item in skipped)
		{
			if (!grouped.TryGetValue(item.reason, out List<int> fdis))
			{
				fdis = new List<int>();
				grouped[item.reason] = fdis;
			}
			if (!fdis.Contains(item.fdiNumber))
				fdis.Add(item.fdiNumber);
		}

		List<string> parts = new(grouped.Count);
		foreach (var kvp in grouped)
		{
			kvp.Value.Sort();
			parts.Add($"{string.Join(", ", kvp.Value)} ({DescribeSkipReason(kvp.Key)})");
		}
		return string.Join("; ", parts);
	}

	// PROCEDURAL MESHES, MATERIALS & ORIENTATION HELPERS
	private void EnsureFallbackMaterialsAndMeshes()
	{
		Shader baseShader = Shader.Find("Universal Render Pipeline/Lit")
			?? Shader.Find("Universal Render Pipeline/Simple Lit")
			?? (Config.Instance.baseMaterial != null ? Config.Instance.baseMaterial.shader : null)
			?? Shader.Find("Standard");

		if (_fallbackAxisMat == null)
			_fallbackAxisMat = CreateSolidFallbackMaterial(baseShader, new Color(0.95f, 0.15f, 0.15f, 1f));
		if (_fallbackCrownDotMat == null)
			_fallbackCrownDotMat = CreateSolidFallbackMaterial(baseShader, new Color(0.15f, 0.90f, 0.30f, 1f));
		if (_fallbackCaliperMat == null)
			_fallbackCaliperMat = CreateSolidFallbackMaterial(baseShader, new Color(0.12f, 0.12f, 0.15f, 1f));
		if (_fallbackCaliperSelectedMat == null)
			_fallbackCaliperSelectedMat = CreateSolidFallbackMaterial(baseShader, new Color(0.35f, 0.45f, 0.98f, 1f));

		if (_fallbackTeethWhiteMat == null)
		{
			_fallbackTeethWhiteMat = CreateSolidFallbackMaterial(baseShader, new Color(0.96f, 0.95f, 0.90f, 1f));
			ForceMaterialDoubleSided(_fallbackTeethWhiteMat);
		}
		if (_fallbackGingivaPinkMat == null)
		{
			_fallbackGingivaPinkMat = CreateSolidFallbackMaterial(baseShader, new Color(0.85f, 0.52f, 0.55f, 1f));
			ForceMaterialDoubleSided(_fallbackGingivaPinkMat);
		}
		if (_fallbackSelectedCyanMat == null)
		{
			_fallbackSelectedCyanMat = CreateSolidFallbackMaterial(baseShader, new Color(0.30f, 0.82f, 0.92f, 1f));
			ForceMaterialDoubleSided(_fallbackSelectedCyanMat);
		}
		if (_fallbackDiskMat == null)
			_fallbackDiskMat = CreateTranslucentFallbackMaterial(baseShader, new Color(0.82f, 0.84f, 0.88f, 0.48f));
		if (_fallbackDiskSelectedMat == null)
			_fallbackDiskSelectedMat = CreateTranslucentFallbackMaterial(baseShader, new Color(0.25f, 0.85f, 0.95f, 0.62f));

		if (_sharedDiskMesh == null)
			_sharedDiskMesh = CreateDoubleSidedDiskMesh(24);
		if (_sharedArrowheadMesh == null)
			_sharedArrowheadMesh = CreateConeArrowheadMesh(20);
	}

	private static Material CreateSolidFallbackMaterial(Shader shader, Color color)
	{
		Material mat = new(shader);
		mat.color = color;
		if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
		if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
		return mat;
	}

	private static Material CreateDoubleSidedMaterialClone(Material source)
	{
		if (source == null) return null;
		Material mat = new(source)
		{
			name = source.name + "_DoubleSided"
		};
		ForceMaterialDoubleSided(mat);
		return mat;
	}

	private static void ForceMaterialDoubleSided(Material mat)
	{
		if (mat == null) return;
		if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", (float)CullMode.Off);
		if (mat.HasProperty("_CullMode")) mat.SetFloat("_CullMode", (float)CullMode.Off);
		if (mat.HasProperty("_RenderFace")) mat.SetFloat("_RenderFace", 0f);
		if (mat.HasProperty("_DoubleSidedEnable")) mat.SetFloat("_DoubleSidedEnable", 1f);
		mat.doubleSidedGI = true;
	}

	private static Material CreateTranslucentFallbackMaterial(Shader shader, Color color)
	{
		Material mat = Config.Instance.occlusalPlaneMaterial != null
			? new Material(Config.Instance.occlusalPlaneMaterial)
			: new Material(shader);

		mat.color = color;
		if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
		if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
		if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
		if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
		if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
		ForceMaterialDoubleSided(mat);
		mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
		mat.renderQueue = (int)RenderQueue.Transparent;
		return mat;
	}

	private static Mesh CreateDoubleSidedDiskMesh(int segments)
	{
		Vector3[] verts = new Vector3[segments + 1];
		int[] tris = new int[segments * 6];
		verts[0] = Vector3.zero;

		for (int i = 0; i < segments; i++)
		{
			float angle = (i / (float)segments) * Mathf.PI * 2f;
			verts[i + 1] = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f);
		}

		int t = 0;
		for (int i = 0; i < segments; i++)
		{
			int curr = i + 1;
			int next = ((i + 1) % segments) + 1;

			tris[t++] = 0; tris[t++] = curr; tris[t++] = next;
			tris[t++] = 0; tris[t++] = next; tris[t++] = curr;
		}

		Mesh m = new() { name = "InterproximalDiskMesh", vertices = verts, triangles = tris };
		m.RecalculateNormals();
		m.RecalculateBounds();
		return m;
	}

	private static Mesh CreateConeArrowheadMesh(int segments)
	{
		List<Vector3> verts = new(segments * 4 + 1);
		List<Vector3> norms = new(segments * 4 + 1);
		List<int> tris = new(segments * 6);

		for (int i = 0; i < segments; i++)
		{
			float a0 = (i / (float)segments) * Mathf.PI * 2f;
			float a1 = ((i + 1) / (float)segments) * Mathf.PI * 2f;
			float aMid = 0.5f * (a0 + a1);

			Vector3 p0 = new(Mathf.Cos(a0), 0f, Mathf.Sin(a0));
			Vector3 p1 = new(Mathf.Cos(a1), 0f, Mathf.Sin(a1));
			Vector3 n0 = new Vector3(Mathf.Cos(a0), 0.5f, Mathf.Sin(a0)).normalized;
			Vector3 n1 = new Vector3(Mathf.Cos(a1), 0.5f, Mathf.Sin(a1)).normalized;
			Vector3 nTip = new Vector3(Mathf.Cos(aMid), 0.5f, Mathf.Sin(aMid)).normalized;

			int baseIdx = verts.Count;
			verts.Add(Vector3.up); norms.Add(nTip);
			verts.Add(p1);         norms.Add(n1);
			verts.Add(p0);         norms.Add(n0);

			tris.Add(baseIdx);
			tris.Add(baseIdx + 1);
			tris.Add(baseIdx + 2);
		}

		int capCenter = verts.Count;
		verts.Add(Vector3.zero);
		norms.Add(Vector3.down);

		int capRingStart = verts.Count;
		for (int i = 0; i < segments; i++)
		{
			float angle = (i / (float)segments) * Mathf.PI * 2f;
			verts.Add(new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)));
			norms.Add(Vector3.down);
		}

		for (int i = 0; i < segments; i++)
		{
			int curr = capRingStart + i;
			int next = capRingStart + ((i + 1) % segments);
			tris.Add(capCenter);
			tris.Add(curr);
			tris.Add(next);
		}

		Mesh m = new()
		{
			name = "AxisArrowheadConeMesh",
			vertices = verts.ToArray(),
			normals = norms.ToArray(),
			triangles = tris.ToArray()
		};
		m.RecalculateBounds();
		return m;
	}

	private static void SetRendererMaterial(GameObject obj, Material mat)
	{
		if (obj == null || mat == null) return;
		if (obj.TryGetComponent<MeshRenderer>(out var r) || (r = obj.GetComponentInChildren<MeshRenderer>()) != null)
			r.sharedMaterial = mat;
	}

	private Vector3 ComputeTrueArchOcclusalUpLocal(ScanController scan, Mesh mesh, Vector3[] verts, Vector3[] normals)
	{
		Vector3 normalSum = Vector3.zero;
		int step = Mathf.Max(1, normals.Length / 4000);
		for (int i = 0; i < normals.Length; i += step)
			normalSum += normals[i];

		Vector3 avgNormal = normalSum.normalized;
		if (avgNormal.sqrMagnitude < 1e-4f) avgNormal = Vector3.up;

		Transform baseChild = scan.transform.Find("Ortho_Upper_Final") ?? scan.transform.Find("Ortho_Lower_Final");
		if (baseChild != null && baseChild.TryGetComponent<MeshFilter>(out var baseMf) && baseMf.sharedMesh != null)
		{
			Vector3 baseToTeeth = mesh.bounds.center - baseMf.sharedMesh.bounds.center;
			if (baseToTeeth.sqrMagnitude > 1e-4f && Vector3.Dot(avgNormal, baseToTeeth) < 0f)
				avgNormal = -avgNormal;
			return avgNormal;
		}

		List<int> rimLoop = MeshTopologyUtil.GetLongestBoundaryLoop(mesh.triangles);
		if (rimLoop.Count > 10)
		{
			Vector3 rimCentroid = Vector3.zero;
			foreach (int idx in rimLoop) rimCentroid += verts[idx];
			rimCentroid /= rimLoop.Count;

			Vector3 rimToCrowns = mesh.bounds.center - rimCentroid;
			if (rimToCrowns.sqrMagnitude > 1e-4f && Vector3.Dot(avgNormal, rimToCrowns) < 0f)
				avgNormal = -avgNormal;
		}

		return avgNormal;
	}

	// DEBUG PRESET INJECTION & SNAPSHOT CONTEXT HELPERS
	public bool TryGetDebugContextScans(out List<ScanController> scans, out string errorMessage)
	{
		scans = new List<ScanController>(2);
		errorMessage = null;

		if (_activeScan != null)
		{
			scans = GetActiveScans();
			foreach (var s in scans) EnsureScanInitialized(s);
			return true;
		}

		if (!TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out errorMessage))
			return false;

		if (primary != null)
		{
			EnsureScanInitialized(primary);
			scans.Add(primary);
		}
		if (secondary != null && secondary != primary)
		{
			EnsureScanInitialized(secondary);
			scans.Add(secondary);
		}
		return scans.Count > 0;
	}

	public bool EnsureActiveContextForDebugInjection(out List<ScanController> scans, out string errorMessage)
	{
		scans = new List<ScanController>(2);
		errorMessage = null;

		if (_isProcessing)
		{
			errorMessage = "Warning: Segmentation is currently processing. Wait for it to finish.";
			return false;
		}

		if (CurrentStage == SegmentationStage.Inactive)
		{
			if (!TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out errorMessage))
				return false;

			if (primary.jawType == ScanController.JawType.Unassigned)
			{
				errorMessage = $"Warning: Cannot inject debug segmentation on Unassigned scan '{primary.name}'!\nSelect the scan and mark it as Upper or Lower first.";
				return false;
			}
			if (secondary != null && secondary.jawType == ScanController.JawType.Unassigned)
			{
				errorMessage = $"Warning: Cannot inject debug segmentation on Unassigned scan '{secondary.name}'!\nSelect the scan and mark it as Upper or Lower first.";
				return false;
			}

			SetActiveContext(primary, secondary);
			EnterStage(SegmentationStage.MarkPairs);
		}

		List<ScanController> activeScans = GetActiveScans();
		if (activeScans.Count == 0)
		{
			errorMessage = "Warning: No active scan found! Import a scan and set it to Upper or Lower first.";
			return false;
		}

		foreach (var s in activeScans)
		{
			if (s.jawType == ScanController.JawType.Unassigned)
			{
				errorMessage = $"Warning: Cannot inject debug segmentation on Unassigned scan '{s.name}'!\nSelect the scan and mark it as Upper or Lower first.";
				return false;
			}
		}

		scans = activeScans;
		return true;
	}

	private static bool IsFdiMatchingScanJaw(ScanController scan, int fdiNumber)
	{
		if (scan == null || fdiNumber <= 0) return false;
		bool isLowerFdi = fdiNumber >= 30;
		if (scan.jawType == ScanController.JawType.Upper) return !isLowerFdi;
		if (scan.jawType == ScanController.JawType.Lower) return isLowerFdi;
		return true;
	}

	public int InjectStage1FromPreset(ScanController scan, SegmentationDebugPreset preset)
	{
		if (scan == null || preset == null || preset.teeth == null) return 0;

		EnsureScanInitialized(scan);
		EnsureFallbackMaterialsAndMeshes();

		// Clear existing Stage 1/2/3 data on this scan's arch so re-injecting is cleanly idempotent
		foreach (int fdi in GetAllowedArchOrderForScan(scan))
		{
			if (scan.TeethData.TryGetValue(fdi, out ToothData existing))
			{
				existing.ClearAll(keepMissingStatus: false);
				existing.status = ToothStatus.Unmarked;
			}
		}

		int injectedPairs = 0;
		Material mesialMat = Config.Instance.toothMesialMat != null ? Config.Instance.toothMesialMat : Config.Instance.markProgressMat;
		Material distalMat = Config.Instance.toothDistalMat != null ? Config.Instance.toothDistalMat : Config.Instance.markCompleteMat;

		foreach (ToothDebugSnapshot snap in preset.teeth)
		{
			if (snap == null || !IsFdiMatchingScanJaw(scan, snap.fdiNumber)) continue;
			if (!scan.TeethData.TryGetValue(snap.fdiNumber, out ToothData tooth)) continue;

			if (snap.isMissing)
			{
				tooth.status = ToothStatus.Missing;
				continue;
			}

			tooth.status = ToothStatus.Unmarked;

			if (snap.hasMesial)
			{
				Vector3 localNorm = snap.mesialNormalLocal.sqrMagnitude > 1e-6f ? snap.mesialNormalLocal.normalized : Vector3.up;
				Vector3 worldPos = scan.transform.TransformPoint(snap.mesialPointLocal);
				Vector3 worldNorm = scan.transform.TransformDirection(localNorm).normalized;
				if (worldNorm.sqrMagnitude < 1e-6f) worldNorm = Vector3.up;

				tooth.mesialPointLocal = snap.mesialPointLocal;
				tooth.mesialNormalLocal = localNorm;
				tooth.status = ToothStatus.InProgress;

				if (Config.Instance.markPrefab != null)
				{
					GameObject mark = Instantiate(Config.Instance.markPrefab, worldPos, Quaternion.LookRotation(worldNorm));
					mark.transform.SetParent(scan.transform, true);
					mark.transform.localScale = Config.Instance.markPrefab.transform.localScale * Config.Instance.toothPairMarkScaleMult;
					SetRendererMaterial(mark, mesialMat);
					tooth.mesialMarkObj = mark;
				}
			}

			if (snap.hasDistal)
			{
				Vector3 localNorm = snap.distalNormalLocal.sqrMagnitude > 1e-6f ? snap.distalNormalLocal.normalized : Vector3.up;
				Vector3 worldPos = scan.transform.TransformPoint(snap.distalPointLocal);
				Vector3 worldNorm = scan.transform.TransformDirection(localNorm).normalized;
				if (worldNorm.sqrMagnitude < 1e-6f) worldNorm = Vector3.up;

				tooth.distalPointLocal = snap.distalPointLocal;
				tooth.distalNormalLocal = localNorm;

				if (Config.Instance.markPrefab != null)
				{
					GameObject mark = Instantiate(Config.Instance.markPrefab, worldPos, Quaternion.LookRotation(worldNorm));
					mark.transform.SetParent(scan.transform, true);
					mark.transform.localScale = Config.Instance.markPrefab.transform.localScale * Config.Instance.toothPairMarkScaleMult;
					SetRendererMaterial(mark, distalMat);
					tooth.distalMarkObj = mark;
				}
			}

			if (tooth.HasWidthPair)
			{
				tooth.status = ToothStatus.Marked;
				BuildOrUpdatePairVisuals(scan, tooth);
				injectedPairs++;
			}
		}

		ApplyStageVisualVisibility(scan);
		RefreshOdontogramColorsForCurrentStage();
		TrySelectNextIncompleteToothInCurrentStage(showMessage: false);

		return injectedPairs;
	}

	public int InjectStage2FromPreset(ScanController scan, SegmentationDebugPreset preset)
	{
		if (scan == null || preset == null || preset.teeth == null) return 0;

		EnsureScanInitialized(scan);
		GenerateOrRefreshAllToothAxes(scan);

		int injectedAxes = 0;

		foreach (ToothDebugSnapshot snap in preset.teeth)
		{
			if (snap == null || !snap.hasAxis || snap.axisDirectionLocal.sqrMagnitude < 1e-6f) continue;
			if (!IsFdiMatchingScanJaw(scan, snap.fdiNumber)) continue;
			if (!scan.TeethData.TryGetValue(snap.fdiNumber, out ToothData tooth)) continue;
			if (tooth.status == ToothStatus.Missing || !tooth.HasWidthPair) continue;

			if (!tooth.crownSurfacePointLocal.HasValue)
			{
				tooth.crownSurfacePointLocal = snap.crownSurfacePointLocal;
			}
			if (!tooth.defaultAxisDirectionLocal.HasValue)
			{
				tooth.defaultAxisDirectionLocal = (snap.defaultAxisDirectionLocal.sqrMagnitude > 1e-6f
					? snap.defaultAxisDirectionLocal
					: snap.axisDirectionLocal).normalized;
			}

			tooth.axisDirectionLocal = snap.axisDirectionLocal.normalized;

			if (tooth.axisVisualsRoot == null)
			{
				BuildOrUpdateAxisVisuals(scan, tooth);
			}
			else
			{
				UpdateAxisAndDiskTransformsInPlace(scan, tooth);
				RefreshAxisHandleAppearance(tooth);
			}

			injectedAxes++;
		}

		ApplyStageVisualVisibility(scan);
		RefreshOdontogramColorsForCurrentStage();
		return injectedAxes;
	}

	public int InjectStage3FromPreset(ScanController scan, SegmentationDebugPreset preset, out int skippedMissingPairCount)
	{
		skippedMissingPairCount = 0;
		if (scan == null || preset == null || preset.teeth == null) return 0;

		EnsureScanInitialized(scan);
		int injectedLoops = 0;

		foreach (ToothDebugSnapshot snap in preset.teeth)
		{
			if (snap == null || !snap.hasBoundsLoop || snap.marginControlPointsLocal == null || snap.marginControlPointsLocal.Count < 3)
				continue;
			if (!IsFdiMatchingScanJaw(scan, snap.fdiNumber)) continue;
			if (!scan.TeethData.TryGetValue(snap.fdiNumber, out ToothData tooth) || tooth.status == ToothStatus.Missing)
				continue;

			if (!tooth.HasWidthPair)
			{
				skippedMissingPairCount++;
				continue;
			}

			AnnotationManager spline = GetOrCreateToothSpline(scan, tooth);
			if (spline == null) continue;

			spline.LoadRawControlPointsLocal(
				snap.marginControlPointsLocal,
				snap.marginControlNormalsLocal,
				snap.isBoundsClosed,
				spawnVisualMarks: true);

			injectedLoops++;
		}

		ApplyStageVisualVisibility(scan);
		RefreshOdontogramColorsForCurrentStage();
		TrySelectNextIncompleteToothInCurrentStage(showMessage: false);

		return injectedLoops;
	}

	[Serializable]
	private class MLGroundTruthExport
	{
		public string scanName;
		public int[] vertexFdiLabels;
	}

	private async Task ExportGroundTruthLabelsAsync(string scanName, int[] labels)
	{
		string exportDir = Application.persistentDataPath;
		string filePath = Path.Combine(exportDir, $"{scanName}_fdi_labels.json");
		await Task.Run(() =>
		{
			string json = JsonUtility.ToJson(new MLGroundTruthExport
			{
				scanName = scanName,
				vertexFdiLabels = labels
			});
			File.WriteAllText(filePath, json);
		});
		Debug.Log($"[ML Dataset Exporter] Saved {labels.Length} vertex FDI labels to: {filePath}");
	}
}
