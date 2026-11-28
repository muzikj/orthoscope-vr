using System;
using System.Collections.Generic;
using UnityEngine;

namespace ScanModule.Segmentation
{
	/// <summary>
	/// Owns the active segmentation session state (single scan or paired Upper + Lower scans),
	/// current stage/FDI/hover tracking, selection resolution, JawType assignment, and pairing rules.
	/// </summary>
	public sealed class SegmentationContext
	{
		public ScanController ActiveScan { get; private set; }
		public ScanController PairedSecondaryScan { get; private set; }

		public bool IsPairedContext => ActiveScan != null && PairedSecondaryScan != null;
		public bool HasActiveScan => ActiveScan != null;

		public SegmentationStage CurrentStage { get; set; } = SegmentationStage.Inactive;
		public bool IsActive => CurrentStage != SegmentationStage.Inactive;
		public int CurrentToothFDI { get; set; } = -1;
		public int HoveredAxisFdi { get; set; } = -1;

		public List<ScanController> GetActiveScans()
		{
			List<ScanController> list = new(2);
			if (ActiveScan != null) list.Add(ActiveScan);
			if (PairedSecondaryScan != null && PairedSecondaryScan != ActiveScan) list.Add(PairedSecondaryScan);
			return list;
		}

		public bool IsScanInActiveContext(ScanController scan)
		{
			return scan != null && (scan == ActiveScan || scan == PairedSecondaryScan);
		}

		public ScanController GetScanForFdi(int fdiNumber)
		{
			if (ActiveScan == null || fdiNumber <= 0) return null;

			bool isLowerFdi = fdiNumber >= 30;

			if (PairedSecondaryScan != null)
			{
				if (ActiveScan.jawType == ScanController.JawType.Upper && PairedSecondaryScan.jawType == ScanController.JawType.Lower)
					return isLowerFdi ? PairedSecondaryScan : ActiveScan;
				if (ActiveScan.jawType == ScanController.JawType.Lower && PairedSecondaryScan.jawType == ScanController.JawType.Upper)
					return isLowerFdi ? ActiveScan : PairedSecondaryScan;
				return ActiveScan;
			}

			if (ActiveScan.jawType == ScanController.JawType.Upper)
				return isLowerFdi ? null : ActiveScan;
			if (ActiveScan.jawType == ScanController.JawType.Lower)
				return isLowerFdi ? ActiveScan : null;

			// Unassigned scan allows all 32 FDIs
			return ActiveScan;
		}

		public bool IsFdiAllowedInActiveContext(int fdiNumber) => GetScanForFdi(fdiNumber) != null;

		public static bool IsFdiMatchingScanJaw(ScanController scan, int fdiNumber)
		{
			if (scan == null || fdiNumber <= 0) return false;
			bool isLowerFdi = fdiNumber >= 30;
			if (scan.jawType == ScanController.JawType.Upper) return !isLowerFdi;
			if (scan.jawType == ScanController.JawType.Lower) return isLowerFdi;
			return true;
		}

		public List<int> GetAllowedArchOrderForScan(ScanController scan)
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

		public static List<ScanController> GetAllScansOrderedByImport()
		{
			ScanController[] raw = UnityEngine.Object.FindObjectsByType<ScanController>(
				FindObjectsInactive.Exclude,
				FindObjectsSortMode.None);
			List<ScanController> list = new(raw);
			list.Sort((a, b) => a.ImportOrder.CompareTo(b.ImportOrder));
			return list;
		}

		public static List<ScanController> GetSelectedScansOrderedByImport()
		{
			List<ScanController> all = GetAllScansOrderedByImport();
			List<ScanController> selected = new();
			foreach (var s in all)
				if (s.Selected) selected.Add(s);
			return selected;
		}

		public static void NormalizePairOrder(ScanController a, ScanController b, out ScanController primary, out ScanController secondary)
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
		public bool TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out string errorMessage)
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

		public List<ScanController> ReplaceActiveScans(ScanController primary, ScanController secondary)
		{
			if (secondary == primary) secondary = null;

			List<ScanController> previousScans = GetActiveScans();
			ActiveScan = primary;
			PairedSecondaryScan = secondary;
			HoveredAxisFdi = -1;
			return previousScans;
		}

		public bool HandleScanRemoved(ScanController scan)
		{
			if (scan == null) return false;
			if (scan != ActiveScan && scan != PairedSecondaryScan) return false;

			ScanController remaining = (scan == ActiveScan) ? PairedSecondaryScan : ActiveScan;
			ActiveScan = remaining;
			PairedSecondaryScan = null;
			if (ActiveScan == null)
			{
				CurrentStage = SegmentationStage.Inactive;
				CurrentToothFDI = -1;
				HoveredAxisFdi = -1;
			}
			return true;
		}

		public void SetSelectedScansJawType(
			ScanController.JawType targetType,
			ScanMeshBackupStore backupStore,
			Action<ScanController, ScanController> applyContext)
		{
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
				backupStore.EnsureScanInitialized(scan);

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
				applyContext(selected[0], selected[0].PairedScan);
			}
			else if (activeContextChanged)
			{
				ScanController newPrimary = ActiveScan;
				ScanController newSecondary = (newPrimary != null) ? newPrimary.PairedScan : null;
				applyContext(newPrimary, newSecondary);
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

		public void PairSelectedScans(Action<ScanController, ScanController> applyContext)
		{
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
					ScanController keepScan = (ActiveScan == b) ? b : a;
					applyContext(keepScan, null);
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

			applyContext(upper, lower);

			if (repairWarnings.Count > 0)
			{
				UIEvents.RequestUIMessage($"Warning: Re-paired! {string.Join("; ", repairWarnings)}.\nPaired Upper '{upper.name}' + Lower '{lower.name}'.");
			}
			else
			{
				UIEvents.RequestUIMessage($"Paired Upper '{upper.name}' + Lower '{lower.name}'! UI showing all 32 teeth.");
			}
		}

		public void UnpairSelectedScans(Action<ScanController, ScanController> applyContext)
		{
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
				applyContext(ActiveScan, ActiveScan != null ? ActiveScan.PairedScan : null);
			}

			UIEvents.RequestUIMessage($"Warning: Unpaired {string.Join(", ", notices)}.");
		}

		public void RepaintFromSelection(Action<ScanController, ScanController> applyContext)
		{
			if (!TryResolveContextFromSelection(out ScanController primary, out ScanController secondary, out string error))
			{
				UIEvents.RequestUIMessage(error);
				return;
			}

			applyContext(primary, secondary);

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
	}
}
