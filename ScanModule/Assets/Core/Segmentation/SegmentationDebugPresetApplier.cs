using System;
using System.Collections.Generic;
using UnityEngine;

namespace ScanModule.Segmentation
{
	/// <summary>
	/// Handles Stage 1/2/3 debug preset injection and snapshot context resolution
	/// requested by DebugSegmentationInjector.
	/// </summary>
	public sealed class SegmentationDebugPresetApplier
	{
		private readonly SegmentationContext _context;
		private readonly ScanMeshBackupStore _backupStore;
		private readonly SegmentationVisualResources _visualResources;
		private readonly ToothVisualPresenter _visualPresenter;
		private readonly OdontogramCoordinator _odontogram;
		private readonly ToothAxisEditor _axisEditor;
		private readonly ToothBoundsEditor _boundsEditor;

		public SegmentationDebugPresetApplier(
			SegmentationContext context,
			ScanMeshBackupStore backupStore,
			SegmentationVisualResources visualResources,
			ToothVisualPresenter visualPresenter,
			OdontogramCoordinator odontogram,
			ToothAxisEditor axisEditor,
			ToothBoundsEditor boundsEditor)
		{
			_context = context ?? throw new ArgumentNullException(nameof(context));
			_backupStore = backupStore ?? throw new ArgumentNullException(nameof(backupStore));
			_visualResources = visualResources ?? throw new ArgumentNullException(nameof(visualResources));
			_visualPresenter = visualPresenter ?? throw new ArgumentNullException(nameof(visualPresenter));
			_odontogram = odontogram ?? throw new ArgumentNullException(nameof(odontogram));
			_axisEditor = axisEditor ?? throw new ArgumentNullException(nameof(axisEditor));
			_boundsEditor = boundsEditor ?? throw new ArgumentNullException(nameof(boundsEditor));
		}

		public bool TryGetDebugContextScans(out List<ScanController> scans, out string errorMessage)
		{
			scans = new List<ScanController>(2);
			errorMessage = null;

			if (_context.HasActiveScan)
			{
				scans = _context.GetActiveScans();
				foreach (var s in scans) _backupStore.EnsureScanInitialized(s);
				return true;
			}

			if (!_context.TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out errorMessage))
				return false;

			if (primary != null)
			{
				_backupStore.EnsureScanInitialized(primary);
				scans.Add(primary);
			}
			if (secondary != null && secondary != primary)
			{
				_backupStore.EnsureScanInitialized(secondary);
				scans.Add(secondary);
			}
			return scans.Count > 0;
		}

		public bool EnsureActiveContextForDebugInjection(
			bool isProcessing,
			Action<ScanController, ScanController> applyContext,
			Action<SegmentationStage> enterStage,
			out List<ScanController> scans,
			out string errorMessage)
		{
			scans = new List<ScanController>(2);
			errorMessage = null;

			if (isProcessing)
			{
				errorMessage = "Warning: Segmentation is currently processing. Wait for it to finish.";
				return false;
			}

			if (_context.CurrentStage == SegmentationStage.Inactive)
			{
				if (!_context.TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out errorMessage))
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

				applyContext(primary, secondary);
				enterStage(SegmentationStage.MarkPairs);
			}

			List<ScanController> activeScans = _context.GetActiveScans();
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

		public int InjectStage1FromPreset(ScanController scan, SegmentationDebugPreset preset)
		{
			if (scan == null || preset == null || preset.teeth == null) return 0;

			_backupStore.EnsureScanInitialized(scan);
			_visualResources.EnsureInitialized();

			// Clear existing Stage 1/2/3 data on this scan's arch so re-injecting is cleanly idempotent
			foreach (int fdi in _context.GetAllowedArchOrderForScan(scan))
			{
				if (scan.TeethData.TryGetValue(fdi, out ToothData existing))
				{
					existing.ClearAll(keepMissingStatus: false);
					existing.status = ToothStatus.Unmarked;
				}
			}

			int injectedPairs = 0;
			Material mesialMat = _visualResources.MesialPointMaterial;
			Material distalMat = _visualResources.DistalPointMaterial;

			foreach (ToothDebugSnapshot snap in preset.teeth)
			{
				if (snap == null || !SegmentationContext.IsFdiMatchingScanJaw(scan, snap.fdiNumber)) continue;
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
						GameObject mark = UnityEngine.Object.Instantiate(Config.Instance.markPrefab, worldPos, Quaternion.LookRotation(worldNorm));
						mark.transform.SetParent(scan.transform, true);
						mark.transform.localScale = Config.Instance.markPrefab.transform.localScale * Config.Instance.toothPairMarkScaleMult;
						SegmentationVisualResources.SetRendererMaterial(mark, mesialMat);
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
						GameObject mark = UnityEngine.Object.Instantiate(Config.Instance.markPrefab, worldPos, Quaternion.LookRotation(worldNorm));
						mark.transform.SetParent(scan.transform, true);
						mark.transform.localScale = Config.Instance.markPrefab.transform.localScale * Config.Instance.toothPairMarkScaleMult;
						SegmentationVisualResources.SetRendererMaterial(mark, distalMat);
						tooth.distalMarkObj = mark;
					}
				}

				if (tooth.HasWidthPair)
				{
					tooth.status = ToothStatus.Marked;
					_visualPresenter.BuildOrUpdatePairVisuals(
						scan,
						tooth,
						_context.CurrentStage,
						_context.CurrentToothFDI,
						_context.HoveredAxisFdi);
					injectedPairs++;
				}
			}

			_visualPresenter.ApplyStageVisualVisibility(scan, _context.CurrentStage);
			_odontogram.RefreshOdontogramColorsForCurrentStage();
			_odontogram.TrySelectNextIncompleteToothInCurrentStage(showMessage: false);

			return injectedPairs;
		}

		public int InjectStage2FromPreset(ScanController scan, SegmentationDebugPreset preset)
		{
			if (scan == null || preset == null || preset.teeth == null) return 0;

			_backupStore.EnsureScanInitialized(scan);
			_axisEditor.GenerateOrRefreshAllToothAxes(scan);

			int injectedAxes = 0;

			foreach (ToothDebugSnapshot snap in preset.teeth)
			{
				if (snap == null || !snap.hasAxis || snap.axisDirectionLocal.sqrMagnitude < 1e-6f) continue;
				if (!SegmentationContext.IsFdiMatchingScanJaw(scan, snap.fdiNumber)) continue;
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
					_visualPresenter.BuildOrUpdateAxisVisuals(
						scan,
						tooth,
						_context.CurrentStage,
						_context.CurrentToothFDI,
						_context.HoveredAxisFdi);
				}
				else
				{
					_visualPresenter.UpdateAxisAndDiskTransformsInPlace(scan, tooth);
					_visualPresenter.RefreshAxisHandleAppearance(
						tooth,
						_context.CurrentStage,
						_context.CurrentToothFDI,
						_context.HoveredAxisFdi);
				}

				injectedAxes++;
			}

			_visualPresenter.ApplyStageVisualVisibility(scan, _context.CurrentStage);
			_odontogram.RefreshOdontogramColorsForCurrentStage();
			return injectedAxes;
		}

		public int InjectStage3FromPreset(ScanController scan, SegmentationDebugPreset preset, out int skippedMissingPairCount)
		{
			skippedMissingPairCount = 0;
			if (scan == null || preset == null || preset.teeth == null) return 0;

			_backupStore.EnsureScanInitialized(scan);
			int injectedLoops = 0;

			foreach (ToothDebugSnapshot snap in preset.teeth)
			{
				if (snap == null || !snap.hasBoundsLoop || snap.marginControlPointsLocal == null || snap.marginControlPointsLocal.Count < 3)
					continue;
				if (!SegmentationContext.IsFdiMatchingScanJaw(scan, snap.fdiNumber)) continue;
				if (!scan.TeethData.TryGetValue(snap.fdiNumber, out ToothData tooth) || tooth.status == ToothStatus.Missing)
					continue;

				if (!tooth.HasWidthPair)
				{
					skippedMissingPairCount++;
					continue;
				}

				AnnotationManager spline = _boundsEditor.GetOrCreateToothSpline(scan, tooth);
				if (spline == null) continue;

				spline.LoadRawControlPointsLocal(
					snap.marginControlPointsLocal,
					snap.marginControlNormalsLocal,
					snap.isBoundsClosed,
					spawnVisualMarks: true);

				injectedLoops++;
			}

			_visualPresenter.ApplyStageVisualVisibility(scan, _context.CurrentStage);
			_odontogram.RefreshOdontogramColorsForCurrentStage();
			_odontogram.TrySelectNextIncompleteToothInCurrentStage(showMessage: false);

			return injectedLoops;
		}
	}
}
