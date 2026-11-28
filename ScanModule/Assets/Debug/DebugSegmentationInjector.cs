using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

[Serializable]
public struct DebugSegmentationSet
{
	[Tooltip("Optional label for identifying this patient/scan pair in the Inspector.")]
	public string setName;
	[Tooltip("Saved SegmentationDebugPreset .asset for the Upper jaw of this scan pair.")]
	public SegmentationDebugPreset upperPreset;
	[Tooltip("Saved SegmentationDebugPreset .asset for the Lower jaw of this scan pair.")]
	public SegmentationDebugPreset lowerPreset;
}

public class DebugSegmentationInjector : MonoBehaviour
{
	[Header("Debug Preset Sets (1 per scan pair)")]
	public List<DebugSegmentationSet> debugSets = new();

	[Header("Snapshot Saving (Unity Editor Play Mode)")]
	[Tooltip("Folder inside your Unity project where ContextMenu snapshots are saved as .asset files.")]
	public string debugAssetFolder = "Assets/Debug";

	private void OnEnable()
	{
		UIEvents.OnInjectSegmentationDebugDataRequested += HandleInjectSegmentationDebugDataRequested;
	}

	private void OnDisable()
	{
		UIEvents.OnInjectSegmentationDebugDataRequested -= HandleInjectSegmentationDebugDataRequested;
	}

	private void HandleInjectSegmentationDebugDataRequested(int setIndex)
	{
		ToothSegmentationManager mgr = ToothSegmentationManager.Instance;
		if (mgr == null)
		{
			Debug.LogError("[DebugSegmentationInjector] ToothSegmentationManager.Instance is missing from the scene.");
			UIEvents.RequestUIMessage("Warning: ToothSegmentationManager is missing from the scene!");
			return;
		}

		if (setIndex < 0 || setIndex >= debugSets.Count)
		{
			Debug.LogError($"[DebugSegmentationInjector] Requested Set Index {setIndex} is out of bounds (count = {debugSets.Count}).");
			UIEvents.RequestUIMessage($"Warning: Debug Segmentation Set {setIndex} is not configured!");
			return;
		}

		if (mgr.CurrentStage == SegmentationStage.ExtractedMeshes)
		{
			UIEvents.RequestUIMessage("Warning: Already in Stage 4 (Segmented). Unlock a previous stage to inject debug data.");
			return;
		}

		// Validates selection, rejects Unassigned scans with a clear warning, and auto-starts Stage 1 if Inactive
		if (!mgr.EnsureActiveContextForDebugInjection(out List<ScanController> targetScans, out string errorMessage))
		{
			Debug.LogWarning($"[DebugSegmentationInjector] {errorMessage}");
			UIEvents.RequestUIMessage(errorMessage);
			return;
		}

		DebugSegmentationSet currentSet = debugSets[setIndex];
		SegmentationStage stage = mgr.CurrentStage;

		List<(ScanController scan, SegmentationDebugPreset preset)> validTargets = new();
		List<string> warnings = new();

		foreach (var scan in targetScans)
		{
			SegmentationDebugPreset preset = scan.jawType == ScanController.JawType.Upper
				? currentSet.upperPreset
				: currentSet.lowerPreset;

			if (preset == null)
			{
				warnings.Add($"Set {setIndex} has no {scan.jawType} preset assigned for '{scan.name}'");
				continue;
			}

			if (preset.jawType != ScanController.JawType.Unassigned && preset.jawType != scan.jawType)
			{
				warnings.Add($"Preset '{preset.name}' is {preset.jawType} but scan '{scan.name}' is {scan.jawType}");
				continue;
			}

			validTargets.Add((scan, preset));
		}

		if (validTargets.Count == 0)
		{
			string msg = warnings.Count > 0
				? $"Warning: Cannot inject Set {setIndex}!\n{string.Join("\n", warnings)}."
				: $"Warning: No matching presets found in Debug Segmentation Set {setIndex}.";
			Debug.LogWarning($"[DebugSegmentationInjector] {msg}");
			UIEvents.RequestUIMessage(msg);
			return;
		}

		int totalApplied = 0;
		int totalSkippedMissingPair = 0;
		List<string> perScanSummary = new();

		foreach (var (scan, preset) in validTargets)
		{
			switch (stage)
			{
				case SegmentationStage.MarkPairs:
				{
					int pairs = mgr.InjectStage1FromPreset(scan, preset);
					totalApplied += pairs;
					perScanSummary.Add($"{scan.jawType} '{scan.name}': {pairs} pairs");
					break;
				}

				case SegmentationStage.EditAxes:
				{
					int axes = mgr.InjectStage2FromPreset(scan, preset);
					totalApplied += axes;
					perScanSummary.Add($"{scan.jawType} '{scan.name}': {axes} axes");
					break;
				}

				case SegmentationStage.DefineBounds:
				{
					int loops = mgr.InjectStage3FromPreset(scan, preset, out int skippedNoPair);
					totalApplied += loops;
					totalSkippedMissingPair += skippedNoPair;
					perScanSummary.Add($"{scan.jawType} '{scan.name}': {loops} loops");
					break;
				}
			}
		}

		string stageLabel = stage switch
		{
			SegmentationStage.MarkPairs => "Stage 1 (Pairs)",
			SegmentationStage.EditAxes => "Stage 2 (Axes)",
			SegmentationStage.DefineBounds => "Stage 3 (Bounds)",
			_ => stage.ToString()
		};

		List<string> messageLines = new();
		if (totalApplied == 0)
		{
			messageLines.Add($"Warning: Injected 0 items for {stageLabel} from Set {setIndex}.");
			if (stage == SegmentationStage.EditAxes)
				messageLines.Add("Preset had no saved custom Stage 2 axes (or no matching Stage 1 pairs).");
			else if (stage == SegmentationStage.DefineBounds)
				messageLines.Add("Preset had no saved Stage 3 cut loops matching existing Stage 1 pairs.");
		}
		else
		{
			messageLines.Add($"[Debug {stageLabel}] Injected Set {setIndex}: {string.Join(" | ", perScanSummary)}.");
		}

		if (totalSkippedMissingPair > 0)
			messageLines.Add($"Warning: Skipped {totalSkippedMissingPair} preset loop(s) without a matching Stage 1 width pair.");
		if (warnings.Count > 0)
			messageLines.Add($"Warning: {string.Join("; ", warnings)}.");

		string finalMessage = string.Join("\n", messageLines);
		Debug.Log($"[DebugSegmentationInjector] {finalMessage}");
		UIEvents.RequestUIMessage(finalMessage);
	}

	[ContextMenu("Save Active Scan(s) Debug Snapshot")]
	private void SaveActiveScansDebugSnapshot()
	{
#if UNITY_EDITOR
		if (!Application.isPlaying)
		{
			Debug.LogWarning("[DebugSegmentationInjector] Enter Play Mode and annotate your scan(s) before saving a snapshot.");
			return;
		}

		ToothSegmentationManager mgr = ToothSegmentationManager.Instance;
		if (mgr == null)
		{
			Debug.LogError("[DebugSegmentationInjector] ToothSegmentationManager.Instance is missing from the scene.");
			return;
		}

		if (!mgr.TryGetDebugContextScans(out List<ScanController> scans, out string error))
		{
			Debug.LogWarning($"[DebugSegmentationInjector] Cannot save snapshot: {error}");
			UIEvents.RequestUIMessage($"Warning: Cannot save snapshot — {error}");
			return;
		}

		string normalizedFolder = EnsureAssetFolderExists(debugAssetFolder);
		List<string> savedPaths = new();
		List<string> warnings = new();

		foreach (var scan in scans)
		{
			if (scan == null) continue;

			SegmentationDebugPreset preset = CapturePresetFromScan(scan);
			if (scan.jawType == ScanController.JawType.Unassigned)
			{
				warnings.Add($"'{scan.name}' was Unassigned (set JawType on the .asset in Inspector before using it)");
			}

			string safeScanName = SanitizeFileName(scan.gameObject.name);
			string basePath = $"{normalizedFolder}/Seg_{safeScanName}_{scan.jawType}.asset";
			string uniquePath = AssetDatabase.GenerateUniqueAssetPath(basePath);

			AssetDatabase.CreateAsset(preset, uniquePath);
			EditorUtility.SetDirty(preset);
			EditorGUIUtility.PingObject(preset);
			savedPaths.Add(uniquePath);

			Debug.Log($"[DebugSegmentationInjector] Saved snapshot ({preset.teeth.Count} tooth entries) to: {uniquePath}");
		}

		AssetDatabase.SaveAssets();
		AssetDatabase.Refresh();

		if (savedPaths.Count > 0)
		{
			List<string> lines = new() { $"Saved {savedPaths.Count} segmentation debug snapshot(s):" };
			foreach (string p in savedPaths) lines.Add(Path.GetFileName(p));
			if (warnings.Count > 0) lines.Add($"Warning: {string.Join("; ", warnings)}.");
			UIEvents.RequestUIMessage(string.Join("\n", lines));
		}
#else
		Debug.LogWarning("[DebugSegmentationInjector] Saving .asset snapshots is only supported in the Unity Editor.");
#endif
	}

	private static SegmentationDebugPreset CapturePresetFromScan(ScanController scan)
	{
		SegmentationDebugPreset preset = ScriptableObject.CreateInstance<SegmentationDebugPreset>();
		preset.jawType = scan.jawType;
		preset.sourceScanName = scan.gameObject.name;
		preset.teeth = new List<ToothDebugSnapshot>();

		List<int> archFdis = new(32);
		if (scan.jawType == ScanController.JawType.Upper)
		{
			archFdis.AddRange(DentalAnatomyDatabase.UpperArchOrder);
		}
		else if (scan.jawType == ScanController.JawType.Lower)
		{
			archFdis.AddRange(DentalAnatomyDatabase.LowerArchOrder);
		}
		else
		{
			archFdis.AddRange(DentalAnatomyDatabase.UpperArchOrder);
			archFdis.AddRange(DentalAnatomyDatabase.LowerArchOrder);
		}

		foreach (int fdi in archFdis)
		{
			if (!scan.TeethData.TryGetValue(fdi, out ToothData t) || t == null)
				continue;

			ToothDebugSnapshot snap = new()
			{
				fdiNumber = fdi,
				isMissing = t.status == ToothStatus.Missing,
				hasMesial = t.mesialPointLocal.HasValue,
				mesialPointLocal = t.mesialPointLocal ?? Vector3.zero,
				mesialNormalLocal = t.mesialNormalLocal ?? Vector3.up,
				hasDistal = t.distalPointLocal.HasValue,
				distalPointLocal = t.distalPointLocal ?? Vector3.zero,
				distalNormalLocal = t.distalNormalLocal ?? Vector3.up,
				hasAxis = t.HasAxis,
				crownSurfacePointLocal = t.crownSurfacePointLocal ?? Vector3.zero,
				axisDirectionLocal = t.axisDirectionLocal ?? Vector3.up,
				defaultAxisDirectionLocal = t.defaultAxisDirectionLocal ?? Vector3.up
			};

			if (t.marginSpline != null && t.marginSpline.PointCount > 0)
			{
				t.marginSpline.GetRawControlPointsLocal(out List<Vector3> pts, out List<Vector3> nrms);
				snap.hasBoundsLoop = pts.Count > 0;
				snap.isBoundsClosed = t.marginSpline.bClosed;
				snap.marginControlPointsLocal = pts;
				snap.marginControlNormalsLocal = nrms;
			}

			preset.teeth.Add(snap);
		}

		return preset;
	}

	private static string SanitizeFileName(string raw)
	{
		if (string.IsNullOrWhiteSpace(raw)) return "Scan";
		char[] invalid = Path.GetInvalidFileNameChars();
		char[] chars = raw.Trim().ToCharArray();
		for (int i = 0; i < chars.Length; i++)
		{
			if (Array.IndexOf(invalid, chars[i]) >= 0 || chars[i] == ' ')
				chars[i] = '_';
		}
		return new string(chars);
	}

#if UNITY_EDITOR
	private static string EnsureAssetFolderExists(string folderPath)
	{
		string normalized = string.IsNullOrWhiteSpace(folderPath)
			? "Assets/Debug"
			: folderPath.Replace('\\', '/').Trim().Trim('/');

		if (!normalized.StartsWith("Assets", StringComparison.Ordinal))
		{
			normalized = "Assets/" + normalized;
		}

		string[] segments = normalized.Split('/');
		string current = segments[0]; // "Assets"

		for (int i = 1; i < segments.Length; i++)
		{
			if (string.IsNullOrEmpty(segments[i])) continue;
			string next = $"{current}/{segments[i]}";
			if (!AssetDatabase.IsValidFolder(next))
			{
				AssetDatabase.CreateFolder(current, segments[i]);
			}
			current = next;
		}

		return current;
	}
#endif
}
