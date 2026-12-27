using System.Collections.Generic;
using System.Threading.Tasks;
using ScanModule.Segmentation;
using UnityEngine;
using static Config;

/// <summary>
/// Thin scene MonoBehaviour facade and Stage 1-4 state-machine orchestrator for tooth segmentation.
/// Owns lifecycle & UI/Config event subscriptions while delegating all domain work to plain C#
/// services under ScanModule.Segmentation.
/// </summary>
public class ToothSegmentationManager : MonoBehaviour
{
	public static ToothSegmentationManager Instance { get; private set; }

	public bool IsActive => _context.IsActive;
	public SegmentationStage CurrentStage => _context.CurrentStage;
	public int CurrentToothFDI => _context.CurrentToothFDI;
	public GameObject LastPlacedPairMarkObj => _pairEditor?.LastPlacedPairMarkObj;
	public bool IsPairedContext => _context.IsPairedContext;
	public bool IsProcessing => _isProcessing;

	private bool _isProcessing = false;

	// Plain C# segmentation services (native resources disposed in OnDestroy)
	private readonly SegmentationContext _context = new();
	private readonly SegmentationVisualResources _visualResources = new();
	private readonly ScanMeshBackupStore _backupStore = new();
	private readonly IToothSegmenter _geodesicSegmenter = new GeodesicToothSegmenter();
	private readonly IToothSegmenter _sentisSegmenter = new SentisToothSegmenter();
	private readonly SegmentedMeshSceneApplier _sceneApplier = new();

	private ToothVisualPresenter _visualPresenter;
	private OdontogramCoordinator _odontogram;
	private ToothPairEditor _pairEditor;
	private ToothAxisEditor _axisEditor;
	private ToothBoundsEditor _boundsEditor;
	private SegmentationDebugPresetApplier _debugPresetApplier;

	private void Awake()
	{
		if (Instance != null && Instance != this)
		{
			Destroy(gameObject);
			return;
		}

		_visualPresenter = new ToothVisualPresenter(_visualResources, _backupStore);
		_odontogram = new OdontogramCoordinator(_context, _visualPresenter);
		_pairEditor = new ToothPairEditor(_context, _backupStore, _visualResources, _visualPresenter, _odontogram);
		_axisEditor = new ToothAxisEditor(_context, _backupStore, _visualPresenter, _odontogram);
		_boundsEditor = new ToothBoundsEditor(_context, _backupStore, _visualPresenter, _odontogram);
		_debugPresetApplier = new SegmentationDebugPresetApplier(
			_context,
			_backupStore,
			_visualResources,
			_visualPresenter,
			_odontogram,
			_axisEditor,
			_boundsEditor);

		Instance = this;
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
		if (Instance == this)
		{
			Instance = null;
		}

		_backupStore.Dispose();
		_visualResources.Dispose();
	}

	// CONTEXT & JAW PAIRING FACADE
	public bool IsScanInActiveContext(ScanController scan) => _context.IsScanInActiveContext(scan);
	public ScanController GetScanForFdi(int fdiNumber) => _context.GetScanForFdi(fdiNumber);
	public bool IsFdiAllowedInActiveContext(int fdiNumber) => _context.IsFdiAllowedInActiveContext(fdiNumber);
	public SegmentationVisualComponents GetActiveStageVisualMask() => _visualPresenter.GetStageVisualMask(_context.CurrentStage);
	public void SyncToothButtonUI(ToothButtonUI button) => _odontogram.SyncToothButtonUI(button);

	public bool TryGetActivePairedScans(out ScanController upper, out ScanController lower)
	{
		upper = null;
		lower = null;
		if (!_context.IsPairedContext) return false;

		ScanController a = _context.ActiveScan;
		ScanController b = _context.PairedSecondaryScan;
		if (a == null || b == null) return false;

		if (a.jawType == ScanController.JawType.Upper && b.jawType == ScanController.JawType.Lower)
		{
			upper = a;
			lower = b;
			return true;
		}
		if (a.jawType == ScanController.JawType.Lower && b.jawType == ScanController.JawType.Upper)
		{
			upper = b;
			lower = a;
			return true;
		}
		return false;
	}

	public void ApplyExternalVisualMask(ScanController scan, SegmentationVisualComponents mask)
	{
		if (scan == null || _visualPresenter == null) return;
		_visualPresenter.ApplyVisualMask(scan, mask, handlesInteractable: false);
	}

	public void SuspendForAnalysisMode(SegmentationVisualComponents overlayMask)
	{
		foreach (var scan in _context.GetActiveScans())
		{
			_visualPresenter.SetAxisHandlesInteractable(scan, false);
			if (_context.CurrentStage != SegmentationStage.ExtractedMeshes && !ScanMeshBackupStore.ScanHasAnySegmentedTeeth(scan))
			{
				_backupStore.SetScanTightMeshGrabCollider(scan, false);
			}
		}

		_context.HoveredAxisFdi = -1;
		_context.CurrentStage = SegmentationStage.Inactive;
		_context.CurrentToothFDI = -1;

		foreach (var scan in _context.GetActiveScans())
			_visualPresenter.ApplyVisualMask(scan, overlayMask, handlesInteractable: false);

		_odontogram.RefreshOdontogramColorsForCurrentStage();
	}

	public void HandleScanDestroyed(ScanController scan)
	{
		if (scan == null) return;
		_backupStore.RemoveScan(scan);
		if (_context.HandleScanRemoved(scan))
		{
			_odontogram.RefreshOdontogramColorsForCurrentStage();
		}
	}

	private void SetActiveContext(ScanController primary, ScanController secondary)
	{
		List<ScanController> previousScans = _context.ReplaceActiveScans(primary, secondary);

		// Release collider/handle overrides on scans leaving the active context
		foreach (var oldScan in previousScans)
		{
			if (oldScan == null || _context.IsScanInActiveContext(oldScan)) continue;
			_visualPresenter.SetAxisHandlesInteractable(oldScan, false);
			if (!ScanMeshBackupStore.ScanHasAnySegmentedTeeth(oldScan))
			{
				_backupStore.SetScanTightMeshGrabCollider(oldScan, false);
			}
		}

		List<ScanController> currentScans = _context.GetActiveScans();
		foreach (var scan in currentScans)
		{
			_backupStore.EnsureScanInitialized(scan);
		}

		if (_context.IsActive && currentScans.Count > 0)
		{
			bool needsTightGrab = (_context.CurrentStage == SegmentationStage.ExtractedMeshes);
			foreach (var scan in currentScans)
			{
				_backupStore.SetScanTightMeshGrabCollider(scan, needsTightGrab || ScanMeshBackupStore.ScanHasAnySegmentedTeeth(scan));
				if (_context.CurrentStage == SegmentationStage.EditAxes)
				{
					_axisEditor.GenerateOrRefreshAllToothAxes(scan);
				}
				_visualPresenter.ApplyStageVisualVisibility(scan, _context.CurrentStage);
			}

			if (_context.CurrentToothFDI == -1 || !_context.IsFdiAllowedInActiveContext(_context.CurrentToothFDI))
			{
				if (_context.CurrentStage == SegmentationStage.EditAxes)
				{
					_odontogram.AutoSelectFirstAvailableTooth();
				}
				else if (_context.CurrentStage == SegmentationStage.MarkPairs || _context.CurrentStage == SegmentationStage.DefineBounds)
				{
					if (!_odontogram.TrySelectNextIncompleteToothInCurrentStage(showMessage: false))
					{
						_context.CurrentToothFDI = -1;
					}
				}
				else
				{
					_context.CurrentToothFDI = -1;
				}
			}
		}

		_odontogram.RefreshOdontogramColorsForCurrentStage();
	}

	private void HandleSetSelectedScansJawType(ScanController.JawType targetType)
	{
		if (_isProcessing) return;
		_context.SetSelectedScansJawType(targetType, _backupStore, SetActiveContext);
	}

	private void HandlePairSelectedScans()
	{
		if (_isProcessing) return;
		_context.PairSelectedScans(SetActiveContext);
	}

	private void HandleUnpairSelectedScans()
	{
		if (_isProcessing) return;
		_context.UnpairSelectedScans(SetActiveContext);
	}

	private void HandleRepaintSegmentationUI()
	{
		if (_isProcessing) return;
		_context.RepaintFromSelection(SetActiveContext);
	}

	private void HandleVisualConfigChanged() =>
		_visualPresenter.HandleVisualConfigChanged(
			_context.GetActiveScans(),
			_context.CurrentStage,
			_context.CurrentToothFDI,
			_context.HoveredAxisFdi);

	// STAGE STATE MACHINE (STAGES 1 -> 2 -> 3 -> 4)
	private void HandleToggleMode(bool active)
	{
		if (!active)
		{
			foreach (var scan in _context.GetActiveScans())
			{
				_visualPresenter.SetAxisHandlesInteractable(scan, false);
				if (_context.CurrentStage != SegmentationStage.ExtractedMeshes && !ScanMeshBackupStore.ScanHasAnySegmentedTeeth(scan))
				{
					_backupStore.SetScanTightMeshGrabCollider(scan, false);
				}
			}

			_context.HoveredAxisFdi = -1;
			_context.CurrentStage = SegmentationStage.Inactive;
			_context.CurrentToothFDI = -1;

			foreach (var scan in _context.GetActiveScans())
				_visualPresenter.ApplyStageVisualVisibility(scan, _context.CurrentStage);

			_odontogram.RefreshOdontogramColorsForCurrentStage();
			UIEvents.RequestUIMessage("Tooth segmentation mode OFF.");
			return;
		}

		if (OrthodonticAnalysisManager.Instance != null && OrthodonticAnalysisManager.Instance.IsActive)
		{
			OrthodonticAnalysisManager.Instance.ExitAnalysisMode(silent: true);
		}

		if (!_context.TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out string error))
		{
			_context.CurrentStage = SegmentationStage.Inactive;
			UIEvents.RequestUIMessage(error);
			return;
		}

		SetActiveContext(primary, secondary);
		EnterStage(SegmentationStage.MarkPairs);
	}

	private void EnterStage(SegmentationStage newStage)
	{
		List<ScanController> activeScans = _context.GetActiveScans();
		if (activeScans.Count == 0) return;

		_context.CurrentStage = newStage;
		_context.HoveredAxisFdi = -1;

		bool needsTightGrab = (newStage == SegmentationStage.ExtractedMeshes);
		foreach (var scan in activeScans)
		{
			_backupStore.SetScanTightMeshGrabCollider(scan, needsTightGrab || ScanMeshBackupStore.ScanHasAnySegmentedTeeth(scan));
		}

		switch (newStage)
		{
			case SegmentationStage.MarkPairs:
				_axisEditor.HighlightActiveToothAxis();
				foreach (var scan in activeScans) _visualPresenter.ApplyStageVisualVisibility(scan, newStage);
				_odontogram.RefreshOdontogramColorsForCurrentStage();
				_odontogram.AutoSelectNextIncompleteToothInCurrentStage();
				UIEvents.RequestUIMessage($"[Stage 1/3: Width Pairs] Unlocked.\nPlace Distal & Mesial points on Tooth {_context.CurrentToothFDI}.");
				break;

			case SegmentationStage.EditAxes:
				foreach (var scan in activeScans)
				{
					_axisEditor.GenerateOrRefreshAllToothAxes(scan);
					_visualPresenter.ApplyStageVisualVisibility(scan, newStage);
				}
				_odontogram.RefreshOdontogramColorsForCurrentStage();
				_odontogram.AutoSelectFirstAvailableTooth();
				UIEvents.RequestUIMessage("[Stage 2/3: Tooth Axes] Pairs locked!\nHold Trigger (N) on any Axis Handle to tilt. Grab (G) moves the scan.");
				break;

			case SegmentationStage.DefineBounds:
				_axisEditor.HighlightActiveToothAxis();
				foreach (var scan in activeScans) _visualPresenter.ApplyStageVisualVisibility(scan, newStage);
				_odontogram.RefreshOdontogramColorsForCurrentStage();
				if (Config.Instance.segmentationMode == ToothSegmentationMode.AutoSentis)
				{
					UIEvents.RequestUIMessage("[Stage 3/3: Bounds (Sentis AI)] Axes locked!\nClick Advance/Execute to run AI segmentation.");
				}
				else
				{
					_odontogram.AutoSelectNextIncompleteToothInCurrentStage();
					UIEvents.RequestUIMessage($"[Stage 3/3: Cut Bounds] Axes locked!\nTrace closed spline loop around Tooth {_context.CurrentToothFDI}.");
				}
				break;

			case SegmentationStage.ExtractedMeshes:
				foreach (var scan in activeScans) _visualPresenter.ApplyStageVisualVisibility(scan, newStage);
				_odontogram.RefreshOdontogramColorsForCurrentStage();
				break;
		}
	}

	private async void HandleAdvanceStageRequested()
	{
		if (_isProcessing) return;

		if (!_context.HasActiveScan)
		{
			if (!_context.TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out string error))
			{
				UIEvents.RequestUIMessage(error);
				return;
			}
			SetActiveContext(primary, secondary);
		}

		List<ScanController> activeScans = _context.GetActiveScans();
		foreach (var s in activeScans) _backupStore.EnsureScanInitialized(s);

		if (_context.CurrentStage == SegmentationStage.Inactive)
		{
			EnterStage(SegmentationStage.MarkPairs);
			return;
		}

		if (_context.CurrentStage == SegmentationStage.MarkPairs)
		{
			int totalPairs = 0;
			foreach (var s in activeScans) totalPairs += OdontogramCoordinator.CountTeethWithPairs(s);
			if (totalPairs == 0)
			{
				UIEvents.RequestUIMessage("Place Mesial & Distal point pairs on at least one tooth before advancing!");
				return;
			}
			EnterStage(SegmentationStage.EditAxes);
		}
		else if (_context.CurrentStage == SegmentationStage.EditAxes)
		{
			EnterStage(SegmentationStage.DefineBounds);
		}
		else if (_context.CurrentStage == SegmentationStage.DefineBounds)
		{
			_isProcessing = true;
			int totalClosedLoops = 0;
			int totalExtracted = 0;
			int scansProcessed = 0;
			List<SkippedToothInfo> allSkipped = new();
			List<int> unclosedLoopFdis = new();

			foreach (var scan in activeScans)
			{
				OdontogramCoordinator.CollectUnclosedLoopFdis(scan, unclosedLoopFdis);

				int closedOnScan = OdontogramCoordinator.CountTeethWithClosedLoops(scan);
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
					await _sceneApplier.ApplyBatchAsync(scan, batch, _backupStore, _visualResources);
					totalExtracted += batch.extractedTeeth.Count;
					scansProcessed++;
				}
			}

			if (allSkipped.Count > 0)
			{
				Debug.LogWarning($"[ToothSegmentationManager] Skipped {allSkipped.Count} tooth/teeth during segmentation: {OdontogramCoordinator.FormatSkippedTeethSummary(allSkipped)}");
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
						lines.Add($"Skipped: {OdontogramCoordinator.FormatSkippedTeethSummary(allSkipped)}.");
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
						lines.Add($"Skipped: {OdontogramCoordinator.FormatSkippedTeethSummary(allSkipped)}.");
					if (unclosedLoopFdis.Count > 0)
						lines.Add($"Unclosed: {string.Join(", ", unclosedLoopFdis)}.");
					lines.Add("Ensure each cut loop surrounds its matching Stage 1 width pair.");
					UIEvents.RequestUIMessage(string.Join("\n", lines));
				}
			}

			_isProcessing = false;
		}
		else if (_context.CurrentStage == SegmentationStage.ExtractedMeshes)
		{
			UIEvents.RequestUIMessage("Meshes are already segmented! Click Unlock Previous Stage if you want to edit & recalculate.");
		}
	}

	private async void HandleUnlockPreviousStageRequested()
	{
		if (_isProcessing || !_context.HasActiveScan) return;

		if (_context.CurrentStage == SegmentationStage.ExtractedMeshes)
		{
			_isProcessing = true;
			foreach (var scan in _context.GetActiveScans())
			{
				await _backupStore.RestoreIntactScanMeshAsync(scan);
			}
			_isProcessing = false;
			EnterStage(SegmentationStage.DefineBounds);
		}
		else if (_context.CurrentStage == SegmentationStage.DefineBounds)
		{
			EnterStage(SegmentationStage.EditAxes);
		}
		else if (_context.CurrentStage == SegmentationStage.EditAxes)
		{
			EnterStage(SegmentationStage.MarkPairs);
		}
		else
		{
			UIEvents.RequestUIMessage("Already at Stage 1 (Mark Width Pairs).");
		}
	}

	private async void HandleSetStageRequested(SegmentationStage targetStage)
	{
		if (_isProcessing || !_context.HasActiveScan || targetStage == _context.CurrentStage) return;

		if (_context.CurrentStage == SegmentationStage.ExtractedMeshes && targetStage < SegmentationStage.ExtractedMeshes)
		{
			_isProcessing = true;
			foreach (var scan in _context.GetActiveScans())
			{
				await _backupStore.RestoreIntactScanMeshAsync(scan);
			}
			_isProcessing = false;
		}

		EnterStage(targetStage);
	}

	public async Task<SegmentationBatchResult> SegmentJawAsync(ScanController scan)
	{
		_backupStore.EnsureScanInitialized(scan);

		if (!_backupStore.TryGetIntactMeshSnapshot(scan, out ScanIntactMeshSnapshot intactMesh))
			return default;

		IToothSegmenter segmenter = Config.Instance.segmentationMode switch
		{
			ToothSegmentationMode.Manual => _geodesicSegmenter,
			ToothSegmentationMode.AutoSentis => _sentisSegmenter,
			_ => null
		};

		return segmenter != null
			? await segmenter.SegmentJawAsync(scan, intactMesh)
			: default;
	}

	// TOOTH SELECTION, MISSING TOGGLE, CLEAR & UNDO
	public void HandleSelectTooth(int fdiNumber)
	{
		if (!_context.HasActiveScan)
		{
			if (!_context.TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out string error))
			{
				UIEvents.RequestUIMessage(error);
				return;
			}
			SetActiveContext(primary, secondary);
		}

		ScanController owner = _context.GetScanForFdi(fdiNumber);
		if (owner == null)
		{
			UIEvents.RequestUIMessage($"Tooth {fdiNumber} does not belong to the active scan(s).");
			return;
		}

		_backupStore.EnsureScanInitialized(owner);

		if (_context.CurrentStage == SegmentationStage.Inactive)
		{
			_context.CurrentStage = SegmentationStage.MarkPairs;
			foreach (var s in _context.GetActiveScans())
				_visualPresenter.ApplyStageVisualVisibility(s, _context.CurrentStage);
		}

		if (!owner.TeethData.TryGetValue(fdiNumber, out ToothData tooth)) return;

		_context.CurrentToothFDI = fdiNumber;

		switch (_context.CurrentStage)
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
				_axisEditor.HighlightActiveToothAxis();
				_odontogram.RefreshOdontogramColorsForCurrentStage();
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
				_sceneApplier.HighlightSelectedTooth(_context.GetActiveScans(), fdiNumber, _backupStore, _visualResources);
				UIEvents.RequestUIMessage($"[Stage 4: Segmented] Selected Tooth {fdiNumber}. Grab tooth in VR to move.");
				break;
		}
	}

	private void HandleToggleCurrentToothMissing()
	{
		if (_context.CurrentStage != SegmentationStage.MarkPairs && _context.CurrentStage != SegmentationStage.Inactive)
		{
			UIEvents.RequestUIMessage("Teeth can only be marked Missing in Stage 1 (Width Pairs). Unlock Stage 1 first.");
			return;
		}

		if (!_context.HasActiveScan)
		{
			if (!_context.TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out string error))
			{
				UIEvents.RequestUIMessage(error);
				return;
			}
			SetActiveContext(primary, secondary);
		}

		if (_context.CurrentToothFDI == -1 || !_context.IsFdiAllowedInActiveContext(_context.CurrentToothFDI))
		{
			_odontogram.AutoSelectNextIncompleteToothInCurrentStage();
			if (_context.CurrentToothFDI == -1) return;
		}

		ScanController owner = _context.GetScanForFdi(_context.CurrentToothFDI);
		if (owner == null || !owner.TeethData.TryGetValue(_context.CurrentToothFDI, out ToothData tooth))
			return;

		bool nextMissing = tooth.status != ToothStatus.Missing;
		HandleMarkToothMissing(_context.CurrentToothFDI, nextMissing);
	}

	public void HandleMarkToothMissing(int fdiNumber, bool isMissing)
	{
		if (_context.CurrentStage != SegmentationStage.MarkPairs && _context.CurrentStage != SegmentationStage.Inactive)
		{
			UIEvents.RequestUIMessage("Teeth can only be marked Missing in Stage 1 (Width Pairs). Unlock Stage 1 first.");
			return;
		}

		if (!_context.HasActiveScan)
		{
			if (!_context.TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out _))
				return;
			SetActiveContext(primary, secondary);
		}

		ScanController owner = _context.GetScanForFdi(fdiNumber);
		if (owner == null) return;
		_backupStore.EnsureScanInitialized(owner);

		if (!owner.TeethData.TryGetValue(fdiNumber, out ToothData tooth)) return;

		tooth.ClearAll(keepMissingStatus: false);
		tooth.status = isMissing ? ToothStatus.Missing : ToothStatus.Unmarked;
		UIEvents.NotifyToothStatusUpdated(fdiNumber, tooth.status);

		if (isMissing)
		{
			UIEvents.RequestUIMessage($"Tooth {fdiNumber} marked as Missing.");
			if (_context.CurrentToothFDI == fdiNumber)
				_odontogram.AutoSelectNextIncompleteToothInCurrentStage();
		}
		else
		{
			_context.CurrentToothFDI = fdiNumber;
			UIEvents.RequestUIMessage($"Tooth {fdiNumber} restored! Place 2 width points.");
		}

		_odontogram.RefreshOdontogramColorsForCurrentStage();
	}

	private void HandleClearCurrentTooth()
	{
		ScanController owner = _context.GetScanForFdi(_context.CurrentToothFDI);
		if (owner == null || !owner.TeethData.TryGetValue(_context.CurrentToothFDI, out ToothData tooth)) return;

		switch (_context.CurrentStage)
		{
			case SegmentationStage.MarkPairs:
				_pairEditor.ClearTooth(tooth, _context.CurrentToothFDI);
				break;
			case SegmentationStage.EditAxes:
				_axisEditor.ResetToothAxis(owner, tooth);
				break;
			case SegmentationStage.DefineBounds:
				_boundsEditor.ClearTooth(tooth, _context.CurrentToothFDI);
				break;
			default:
				UIEvents.RequestUIMessage("Current stage is locked! Click Unlock Previous Stage to edit.");
				break;
		}
	}

	public void UndoLastPoint()
	{
		if (!_context.IsActive) return;
		ScanController owner = _context.GetScanForFdi(_context.CurrentToothFDI);
		if (owner == null || !owner.TeethData.TryGetValue(_context.CurrentToothFDI, out ToothData tooth))
			return;

		switch (_context.CurrentStage)
		{
			case SegmentationStage.MarkPairs:
				_pairEditor.UndoLastPoint(tooth, _context.CurrentToothFDI);
				break;
			case SegmentationStage.EditAxes:
				_axisEditor.ResetToothAxis(owner, tooth);
				break;
			case SegmentationStage.DefineBounds:
				_boundsEditor.UndoLastPoint(tooth, _context.CurrentToothFDI);
				break;
		}
	}

	// VR POINTER ROUTING & STAGE EDITOR FORWARDING (AnnotationXRMarker API)
	public void HandlePointerTrigger(Vector3 worldPos, Vector3 worldNormal, ScanController hitScan, bool forceCloseSplineLoop = false)
	{
		if (!_context.IsActive || _isProcessing || hitScan == null) return;

		if (!_context.IsScanInActiveContext(hitScan))
		{
			UIEvents.RequestUIMessage($"'{hitScan.name}' is not in the active segmentation view. Select it & click Repaint.");
			return;
		}

		_backupStore.EnsureScanInitialized(hitScan);

		switch (_context.CurrentStage)
		{
			case SegmentationStage.MarkPairs:
				_pairEditor.AddPairPoint(hitScan, worldPos, worldNormal);
				break;

			case SegmentationStage.EditAxes:
				_axisEditor.AdjustToothAxisFromPointer(hitScan, worldPos);
				break;

			case SegmentationStage.DefineBounds:
				_boundsEditor.AddManualSplinePoint(hitScan, worldPos, worldNormal, forceCloseSplineLoop);
				break;

			case SegmentationStage.ExtractedMeshes:
				UIEvents.RequestUIMessage("Stage 4 is locked. Unlock Previous Stage to edit bounds or axes.");
				break;
		}
	}

	// Stage 1 (Pair Editor)
	public bool TryRaycastPairPoint(
		Vector3 rayOrigin, Vector3 rayDir, float maxDist,
		out ScanController hitScan, out int bestFdi, out bool bestIsDistal,
		out float bestDist, out float bestPerpSq, out GameObject bestMarkObj) =>
		_pairEditor.TryRaycastPairPoint(
			rayOrigin, rayDir, maxDist,
			out hitScan, out bestFdi, out bestIsDistal, out bestDist, out bestPerpSq, out bestMarkObj);

	public void BeginMovePairPoint(ScanController scan, int fdiNumber, bool isDistal) =>
		_pairEditor.BeginMovePairPoint(scan, fdiNumber, isDistal);

	public void MovePairPoint(ScanController scan, int fdiNumber, bool isDistal, Vector3 worldPos, Vector3 worldNormal) =>
		_pairEditor.MovePairPoint(scan, fdiNumber, isDistal, worldPos, worldNormal);

	public void EndMovePairPoint(ScanController scan, int fdiNumber) =>
		_pairEditor.EndMovePairPoint(scan, fdiNumber);

	// Stage 2 (Axis Editor)
	public bool TryRaycastAxisHandle(Vector3 rayOrigin, Vector3 rayDir, float maxDist, out ToothAxisHandle bestHandle, out float bestDist) =>
		_axisEditor.TryRaycastAxisHandle(rayOrigin, rayDir, maxDist, out bestHandle, out bestDist);

	public void SetHoveredAxisHandle(int fdiNumber) => _axisEditor.SetHoveredAxisHandle(fdiNumber);
	public void BeginAxisHandleDrag(ScanController scan, int fdiNumber) => _axisEditor.BeginAxisHandleDrag(scan, fdiNumber);
	public void DragToothAxisTowardWorldPoint(ScanController scan, int fdiNumber, Vector3 targetWorldPos) =>
		_axisEditor.DragToothAxisTowardWorldPoint(scan, fdiNumber, targetWorldPos);
	public void EndAxisHandleDrag() => _axisEditor.EndAxisHandleDrag();

	// Stage 3 (Bounds Editor)
	public AnnotationManager GetOrCreateActiveToothSpline(ScanController scan) =>
		_boundsEditor.GetOrCreateActiveToothSpline(scan);

	public bool TryRaycastToothMarginPoint(
		Vector3 rayOrigin, Vector3 rayDir, float maxDist,
		out ScanController hitScan, out int bestFdi, out AnnotationManager bestSpline,
		out int bestIndex, out float bestDist, out float bestPerpSq, out GameObject bestMarkObj) =>
		_boundsEditor.TryRaycastToothMarginPoint(
			rayOrigin, rayDir, maxDist,
			out hitScan, out bestFdi, out bestSpline, out bestIndex, out bestDist, out bestPerpSq, out bestMarkObj);

	public void BeginMoveToothMarginPoint(ScanController scan, int fdiNumber) =>
		_boundsEditor.BeginMoveToothMarginPoint(scan, fdiNumber);

	public void EndMoveToothMarginPoint(int fdiNumber) =>
		_boundsEditor.EndMoveToothMarginPoint(fdiNumber);

	// DEBUG PRESET INJECTION FACADE (DebugSegmentationInjector API)
	public bool TryGetDebugContextScans(out List<ScanController> scans, out string errorMessage) =>
		_debugPresetApplier.TryGetDebugContextScans(out scans, out errorMessage);

	public bool EnsureActiveContextForDebugInjection(out List<ScanController> scans, out string errorMessage) =>
		_debugPresetApplier.EnsureActiveContextForDebugInjection(_isProcessing, SetActiveContext, EnterStage, out scans, out errorMessage);

	public int InjectStage1FromPreset(ScanController scan, SegmentationDebugPreset preset) =>
		_debugPresetApplier.InjectStage1FromPreset(scan, preset);

	public int InjectStage2FromPreset(ScanController scan, SegmentationDebugPreset preset) =>
		_debugPresetApplier.InjectStage2FromPreset(scan, preset);

	public int InjectStage3FromPreset(ScanController scan, SegmentationDebugPreset preset, out int skippedMissingPairCount) =>
		_debugPresetApplier.InjectStage3FromPreset(scan, preset, out skippedMissingPairCount);
}
