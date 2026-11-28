using System;
using System.Collections.Generic;
using UnityEngine;

namespace ScanModule.Segmentation
{
	/// <summary>
	/// Synchronizes the 32 ToothButtonUI odontogram buttons (visibility + stage-aware status colors),
	/// drives auto-advance to the next incomplete tooth, and formats Stage 4 skip/unclosed diagnostics.
	/// </summary>
	public sealed class OdontogramCoordinator
	{
		private readonly SegmentationContext _context;
		private readonly ToothVisualPresenter _visualPresenter;

		public OdontogramCoordinator(SegmentationContext context, ToothVisualPresenter visualPresenter)
		{
			_context = context ?? throw new ArgumentNullException(nameof(context));
			_visualPresenter = visualPresenter ?? throw new ArgumentNullException(nameof(visualPresenter));
		}

		public ToothStatus ComputeToothDisplayStatus(ToothData t, int fdi)
		{
			if (t == null) return ToothStatus.Unmarked;
			if (t.status == ToothStatus.Missing) return ToothStatus.Missing;

			return _context.CurrentStage switch
			{
				SegmentationStage.MarkPairs => t.HasWidthPair
					? ToothStatus.Marked
					: (t.mesialPointLocal.HasValue ? ToothStatus.InProgress : ToothStatus.Unmarked),

				SegmentationStage.EditAxes => !t.HasWidthPair
					? ToothStatus.Unmarked
					: (fdi == _context.CurrentToothFDI ? ToothStatus.InProgress : ToothStatus.Marked),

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

		public void GetButtonDisplayState(int fdi, out bool visible, out ToothStatus status)
		{
			if (!_context.HasActiveScan)
			{
				visible = true;
				status = ToothStatus.Unmarked;
				return;
			}

			ScanController owner = _context.GetScanForFdi(fdi);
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
			if (button == null || !_context.HasActiveScan) return;
			GetButtonDisplayState(button.fdiNumber, out bool visible, out ToothStatus status);
			button.SetVisible(visible);
			if (visible) button.ApplyStatus(status);
		}

		public void RefreshOdontogramColorsForCurrentStage()
		{
			ToothButtonUI[] allButtons = UnityEngine.Object.FindObjectsByType<ToothButtonUI>(
				FindObjectsInactive.Include,
				FindObjectsSortMode.None);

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
			if (_context.HasActiveScan)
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

		public bool TrySelectNextIncompleteToothOnScan(ScanController scan, bool showMessage)
		{
			if (scan == null) return false;

			foreach (int fdi in _context.GetAllowedArchOrderForScan(scan))
			{
				if (!scan.TeethData.TryGetValue(fdi, out ToothData t) || t.status == ToothStatus.Missing)
					continue;

				if (_context.CurrentStage == SegmentationStage.MarkPairs && !t.HasWidthPair)
				{
					_context.CurrentToothFDI = fdi;
					if (showMessage)
						UIEvents.RequestUIMessage($"[Stage 1: Pairs] Now editing Tooth {fdi} (0/2 points).");
					return true;
				}
				if (_context.CurrentStage == SegmentationStage.DefineBounds && t.HasWidthPair && !t.HasClosedLoop)
				{
					_context.CurrentToothFDI = fdi;
					if (showMessage)
						UIEvents.RequestUIMessage($"[Stage 3: Bounds] Now tracing Tooth {fdi}. Circle gumline & close loop.");
					return true;
				}
			}

			return false;
		}

		public void AutoSelectNextIncompleteToothInCurrentStage()
		{
			TrySelectNextIncompleteToothInCurrentStage(showMessage: true);
		}

		public bool TrySelectNextIncompleteToothInCurrentStage(bool showMessage)
		{
			List<ScanController> scans = _context.GetActiveScans();
			if (scans.Count == 0) return false;

			// Prefer staying on the current tooth's jaw before moving to the paired jaw
			ScanController preferred = _context.GetScanForFdi(_context.CurrentToothFDI);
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
				if (_context.CurrentStage == SegmentationStage.MarkPairs)
					UIEvents.RequestUIMessage("[Stage 1 Complete] All width pairs placed! Click Advance Stage to adjust Tooth Axes.");
				else if (_context.CurrentStage == SegmentationStage.DefineBounds)
					UIEvents.RequestUIMessage("[Stage 3 Complete] All bounds closed! Click Advance/Execute to separate meshes.");
			}
			return false;
		}

		public bool TrySelectFirstAvailableToothOnScan(ScanController scan)
		{
			if (scan == null) return false;
			foreach (int fdi in _context.GetAllowedArchOrderForScan(scan))
			{
				if (scan.TeethData.TryGetValue(fdi, out ToothData t) && t.HasWidthPair && t.status != ToothStatus.Missing)
				{
					_context.CurrentToothFDI = fdi;
					_visualPresenter.HighlightActiveToothAxis(
						_context.GetActiveScans(),
						_context.CurrentStage,
						_context.CurrentToothFDI,
						_context.HoveredAxisFdi);
					RefreshOdontogramColorsForCurrentStage();
					return true;
				}
			}
			return false;
		}

		public void AutoSelectFirstAvailableTooth()
		{
			foreach (var scan in _context.GetActiveScans())
			{
				if (TrySelectFirstAvailableToothOnScan(scan))
					return;
			}
		}

		public static int CountTeethWithPairs(ScanController scan)
		{
			if (scan == null) return 0;
			int count = 0;
			foreach (var kvp in scan.TeethData)
				if (kvp.Value.HasWidthPair && kvp.Value.status != ToothStatus.Missing) count++;
			return count;
		}

		public static int CountTeethWithClosedLoops(ScanController scan)
		{
			if (scan == null) return 0;
			int count = 0;
			foreach (var kvp in scan.TeethData)
				if (kvp.Value.HasWidthPair && kvp.Value.HasClosedLoop && kvp.Value.status != ToothStatus.Missing) count++;
			return count;
		}

		public static void CollectUnclosedLoopFdis(ScanController scan, List<int> destination)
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

		public static string DescribeSkipReason(ToothSkipReason reason) => reason switch
		{
			ToothSkipReason.OutsideWidthPair     => "loop outside Stage 1 width pair",
			ToothSkipReason.NoMeshInsideLoop     => "no tooth surface inside loop",
			ToothSkipReason.OverlappedByNeighbor => "overlapped by neighbor tooth",
			ToothSkipReason.TooFewTriangles      => "too small (< 3 triangles)",
			ToothSkipReason.LoopTooSmall         => "too few loop points",
			_                                    => "invalid loop"
		};

		public static string FormatSkippedTeethSummary(List<SkippedToothInfo> skipped)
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
	}
}
