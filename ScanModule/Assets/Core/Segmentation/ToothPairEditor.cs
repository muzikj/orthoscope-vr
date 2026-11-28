using System;
using UnityEngine;

namespace ScanModule.Segmentation
{
	/// <summary>
	/// Handles Stage 1 (Mark Width Pairs) interaction: placing Mesial/Distal point pairs,
	/// analytic hover raycasting, dragging existing points, undo, and clearing tooth pairs.
	/// </summary>
	public sealed class ToothPairEditor
	{
		private readonly SegmentationContext _context;
		private readonly ScanMeshBackupStore _backupStore;
		private readonly SegmentationVisualResources _visualResources;
		private readonly ToothVisualPresenter _visualPresenter;
		private readonly OdontogramCoordinator _odontogram;

		public GameObject LastPlacedPairMarkObj { get; private set; }

		public ToothPairEditor(
			SegmentationContext context,
			ScanMeshBackupStore backupStore,
			SegmentationVisualResources visualResources,
			ToothVisualPresenter visualPresenter,
			OdontogramCoordinator odontogram)
		{
			_context = context ?? throw new ArgumentNullException(nameof(context));
			_backupStore = backupStore ?? throw new ArgumentNullException(nameof(backupStore));
			_visualResources = visualResources ?? throw new ArgumentNullException(nameof(visualResources));
			_visualPresenter = visualPresenter ?? throw new ArgumentNullException(nameof(visualPresenter));
			_odontogram = odontogram ?? throw new ArgumentNullException(nameof(odontogram));
		}

		public void AddPairPoint(ScanController targetScan, Vector3 worldPos, Vector3 worldNormal)
		{
			LastPlacedPairMarkObj = null;

			ScanController currentOwner = _context.GetScanForFdi(_context.CurrentToothFDI);
			ToothData tooth = null;

			if (currentOwner != null && currentOwner != targetScan)
			{
				// User clicked on the partner jaw in a paired Upper+Lower setup
				if (currentOwner.TeethData.TryGetValue(_context.CurrentToothFDI, out ToothData otherTooth) &&
					otherTooth.mesialPointLocal.HasValue && !otherTooth.HasWidthPair)
				{
					UIEvents.RequestUIMessage($"Finish Tooth {_context.CurrentToothFDI} (1/2) on '{currentOwner.name}' first, or select a tooth on '{targetScan.name}'!");
					return;
				}

				if (!_odontogram.TrySelectNextIncompleteToothOnScan(targetScan, showMessage: false))
				{
					UIEvents.RequestUIMessage($"All teeth on '{targetScan.name}' already have pairs! Hold N+B on a point to move it.");
					return;
				}
			}

			if (!targetScan.TeethData.TryGetValue(_context.CurrentToothFDI, out tooth) || tooth.status == ToothStatus.Missing)
			{
				if (!_odontogram.TrySelectNextIncompleteToothOnScan(targetScan, showMessage: false) ||
					!targetScan.TeethData.TryGetValue(_context.CurrentToothFDI, out tooth) ||
					tooth.status == ToothStatus.Missing)
				{
					UIEvents.RequestUIMessage("Select a valid non-missing tooth in the UI first!");
					return;
				}
			}

			// Never destroy an already-completed pair on click: advance cleanly to the next incomplete tooth instead
			if (tooth.HasWidthPair)
			{
				if (!_odontogram.TrySelectNextIncompleteToothOnScan(targetScan, showMessage: false) ||
					!targetScan.TeethData.TryGetValue(_context.CurrentToothFDI, out tooth) ||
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
				mark = UnityEngine.Object.Instantiate(Config.Instance.markPrefab, worldPos, Quaternion.LookRotation(worldNormal));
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
				SegmentationVisualResources.SetRendererMaterial(mark, _visualResources.MesialPointMaterial);

				_visualPresenter.ApplyStageVisualVisibility(targetScan, _context.CurrentStage);
				_odontogram.RefreshOdontogramColorsForCurrentStage();
				UIEvents.RequestUIMessage($"[Stage 1] Tooth {_context.CurrentToothFDI}: 1/2 point placed. Place opposite width point.");
			}
			else
			{
				tooth.distalPointLocal = localPos;
				tooth.distalNormalLocal = localNormal;
				tooth.distalMarkObj = mark;
				tooth.status = ToothStatus.Marked;
				SegmentationVisualResources.SetRendererMaterial(mark, _visualResources.DistalPointMaterial);

				_visualPresenter.BuildOrUpdatePairVisuals(
					targetScan,
					tooth,
					_context.CurrentStage,
					_context.CurrentToothFDI,
					_context.HoveredAxisFdi);
				_visualPresenter.ApplyStageVisualVisibility(targetScan, _context.CurrentStage);

				_odontogram.RefreshOdontogramColorsForCurrentStage();
				UIEvents.RequestUIMessage($"[Stage 1] Tooth {_context.CurrentToothFDI}: 2/2 pair complete!");

				_odontogram.AutoSelectNextIncompleteToothInCurrentStage();
			}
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

			if (_context.CurrentStage == SegmentationStage.MarkPairs)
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

				foreach (var scan in _context.GetActiveScans())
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
			if (scan == null || _context.CurrentStage != SegmentationStage.MarkPairs) return;
			if (_context.CurrentToothFDI == -1) _context.CurrentToothFDI = fdiNumber;
		}

		public void MovePairPoint(ScanController scan, int fdiNumber, bool isDistal, Vector3 worldPos, Vector3 worldNormal)
		{
			if (scan == null || _context.CurrentStage != SegmentationStage.MarkPairs) return;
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
				_visualPresenter.UpdatePairVisualsInPlace(
					scan,
					tooth,
					_context.CurrentStage,
					_context.CurrentToothFDI,
					_context.HoveredAxisFdi);
			}
		}

		public void EndMovePairPoint(ScanController scan, int fdiNumber)
		{
			if (scan == null || !scan.TeethData.TryGetValue(fdiNumber, out ToothData tooth)) return;

			if (tooth.HasWidthPair)
			{
				Vector3 archUp = _backupStore.GetArchUpLocal(scan);
				Vector3 yAxis = (tooth.axisDirectionLocal ?? archUp).normalized;
				tooth.crownTopHeightLocal = _visualPresenter.ComputeToothCrownTopOffsetLocal(scan, tooth, yAxis);
				_visualPresenter.UpdatePairVisualsInPlace(
					scan,
					tooth,
					_context.CurrentStage,
					_context.CurrentToothFDI,
					_context.HoveredAxisFdi);
			}

			if (_context.CurrentToothFDI != -1 && _context.CurrentToothFDI != fdiNumber)
				UIEvents.RequestUIMessage($"[Stage 1] Moved width point on Tooth {fdiNumber}. Continuing Tooth {_context.CurrentToothFDI}.");
			else
				UIEvents.RequestUIMessage($"[Stage 1] Moved width point on Tooth {fdiNumber}.");
		}

		public void UndoLastPoint(ToothData tooth, int fdiNumber)
		{
			if (tooth == null) return;

			if (tooth.distalPointLocal.HasValue)
			{
				if (tooth.distalMarkObj != null) UnityEngine.Object.Destroy(tooth.distalMarkObj);
				if (tooth.pairVisualsRoot != null) UnityEngine.Object.Destroy(tooth.pairVisualsRoot);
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
				_odontogram.RefreshOdontogramColorsForCurrentStage();
				UIEvents.RequestUIMessage($"[Stage 1] Tooth {fdiNumber}: Removed 2nd point (1/2).");
			}
			else if (tooth.mesialPointLocal.HasValue)
			{
				if (tooth.mesialMarkObj != null) UnityEngine.Object.Destroy(tooth.mesialMarkObj);
				tooth.mesialPointLocal = null;
				tooth.mesialNormalLocal = null;
				tooth.status = ToothStatus.Unmarked;
				_odontogram.RefreshOdontogramColorsForCurrentStage();
				UIEvents.RequestUIMessage($"[Stage 1] Tooth {fdiNumber}: Removed 1st point (0/2).");
			}
		}

		public void ClearTooth(ToothData tooth, int fdiNumber)
		{
			if (tooth == null) return;
			tooth.ClearPairData();
			tooth.ClearAxisData();
			tooth.ClearBoundsData();
			tooth.status = ToothStatus.Unmarked;
			_odontogram.RefreshOdontogramColorsForCurrentStage();
			UIEvents.RequestUIMessage($"[Stage 1] Cleared width pair for Tooth {fdiNumber}.");
		}
	}
}
