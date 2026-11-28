using System;
using UnityEngine;
using static Config;

namespace ScanModule.Segmentation
{
	/// <summary>
	/// Handles Stage 3 (Define Tooth Margin Bounds): lazy ToothSpline creation, manual spline point placement,
	/// loop closing, analytic margin-point hover raycasting, point move feedback, undo, and clearing splines.
	/// </summary>
	public sealed class ToothBoundsEditor
	{
		private readonly SegmentationContext _context;
		private readonly ScanMeshBackupStore _backupStore;
		private readonly ToothVisualPresenter _visualPresenter;
		private readonly OdontogramCoordinator _odontogram;

		public ToothBoundsEditor(
			SegmentationContext context,
			ScanMeshBackupStore backupStore,
			ToothVisualPresenter visualPresenter,
			OdontogramCoordinator odontogram)
		{
			_context = context ?? throw new ArgumentNullException(nameof(context));
			_backupStore = backupStore ?? throw new ArgumentNullException(nameof(backupStore));
			_visualPresenter = visualPresenter ?? throw new ArgumentNullException(nameof(visualPresenter));
			_odontogram = odontogram ?? throw new ArgumentNullException(nameof(odontogram));
		}

		public AnnotationManager GetOrCreateToothSpline(ScanController scan, ToothData tooth)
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

				bool showSplines = (_visualPresenter.GetStageVisualMask(_context.CurrentStage) & SegmentationVisualComponents.MarginSplines) != 0;
				splineObj.SetActive(showSplines);
			}

			return tooth.marginSpline;
		}

		public AnnotationManager GetOrCreateActiveToothSpline(ScanController scan)
		{
			if (!_context.IsActive || _context.CurrentStage != SegmentationStage.DefineBounds || scan == null || _context.CurrentToothFDI == -1)
				return null;
			if (Config.Instance.segmentationMode != ToothSegmentationMode.Manual)
				return null;
			if (_context.GetScanForFdi(_context.CurrentToothFDI) != scan)
				return null;

			_backupStore.EnsureScanInitialized(scan);
			if (!scan.TeethData.TryGetValue(_context.CurrentToothFDI, out ToothData tooth)) return null;
			if (!tooth.HasWidthPair || tooth.status == ToothStatus.Missing) return null;

			return GetOrCreateToothSpline(scan, tooth);
		}

		public void AddManualSplinePoint(ScanController targetScan, Vector3 worldPos, Vector3 worldNormal, bool forceCloseLoop = false)
		{
			if (Config.Instance.segmentationMode == ToothSegmentationMode.AutoSentis)
			{
				UIEvents.RequestUIMessage("Auto (Sentis AI) mode active. Click Advance/Execute to run AI.");
				return;
			}

			ScanController currentOwner = _context.GetScanForFdi(_context.CurrentToothFDI);
			if (currentOwner != null && currentOwner != targetScan)
			{
				// If the active tooth on the other jaw has an open in-progress spline, warn instead of silently jumping
				if (currentOwner.TeethData.TryGetValue(_context.CurrentToothFDI, out ToothData otherTooth) &&
					otherTooth.marginSpline != null && otherTooth.marginSpline.PointCount > 0 && !otherTooth.HasClosedLoop)
				{
					UIEvents.RequestUIMessage($"Finish closing Tooth {_context.CurrentToothFDI}'s spline on '{currentOwner.name}' first, or select a tooth on '{targetScan.name}'!");
					return;
				}

				if (!_odontogram.TrySelectNextIncompleteToothOnScan(targetScan, showMessage: false))
				{
					UIEvents.RequestUIMessage($"All teeth on '{targetScan.name}' already have closed loops! Hold N+B on a point to move it.");
					return;
				}
			}

			if (!targetScan.TeethData.TryGetValue(_context.CurrentToothFDI, out ToothData tooth) || !tooth.HasWidthPair)
			{
				if (!_odontogram.TrySelectNextIncompleteToothOnScan(targetScan, showMessage: false) ||
					!targetScan.TeethData.TryGetValue(_context.CurrentToothFDI, out tooth) ||
					!tooth.HasWidthPair)
				{
					UIEvents.RequestUIMessage("Select a tooth with a width pair in the UI first!");
					return;
				}
			}

			AnnotationManager spline = GetOrCreateActiveToothSpline(targetScan);
			if (spline != null && spline.bClosed)
			{
				if (!_odontogram.TrySelectNextIncompleteToothOnScan(targetScan, showMessage: false))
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

			_odontogram.RefreshOdontogramColorsForCurrentStage();

			if (spline.bClosed)
			{
				UIEvents.RequestUIMessage($"[Stage 3: Bounds] Tooth {_context.CurrentToothFDI} loop closed! Advancing to next tooth.");
				_odontogram.AutoSelectNextIncompleteToothInCurrentStage();
			}
			else
			{
				UIEvents.RequestUIMessage($"[Stage 3: Bounds] Tooth {_context.CurrentToothFDI}: {spline.PointCount} pts. Snap to 1st point to close.");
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

			if (_context.CurrentStage != SegmentationStage.DefineBounds)
				return false;

			foreach (var scan in _context.GetActiveScans())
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
			if (scan == null || _context.CurrentStage != SegmentationStage.DefineBounds) return;
			if (_context.CurrentToothFDI == -1) _context.CurrentToothFDI = fdiNumber;
		}

		public void EndMoveToothMarginPoint(int fdiNumber)
		{
			if (_context.CurrentToothFDI != -1 && _context.CurrentToothFDI != fdiNumber)
				UIEvents.RequestUIMessage($"[Stage 3: Bounds] Moved bound point on Tooth {fdiNumber}. Continuing Tooth {_context.CurrentToothFDI}.");
			else
				UIEvents.RequestUIMessage($"[Stage 3: Bounds] Moved bound point on Tooth {fdiNumber}.");
		}

		public void UndoLastPoint(ToothData tooth, int fdiNumber)
		{
			if (tooth == null || tooth.marginSpline == null || tooth.marginSpline.PointCount == 0) return;
			tooth.marginSpline.RemoveLastSplinePoint();
			_odontogram.RefreshOdontogramColorsForCurrentStage();
			UIEvents.RequestUIMessage($"[Stage 3] Tooth {fdiNumber}: Undid spline point ({tooth.marginSpline.PointCount} pts).");
		}

		public void ClearTooth(ToothData tooth, int fdiNumber)
		{
			if (tooth == null) return;
			tooth.ClearBoundsData();
			_odontogram.RefreshOdontogramColorsForCurrentStage();
			UIEvents.RequestUIMessage($"[Stage 3] Cleared cut spline for Tooth {fdiNumber}.");
		}
	}
}
