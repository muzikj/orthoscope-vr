using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

public enum DebugWorkflowTargetStage
{
	BasesAndPairedOnly           = 0, // Upper + Lower ABO bases built & paired
	SegmentationStage1_Pairs     = 1, // + Stage 1 Mesial/Distal width pairs injected
	SegmentationStage2_Axes      = 2, // + Stage 2 tooth axes injected
	SegmentationStage3_Bounds    = 3, // + Stage 3 cut loops injected (default)
	SegmentationStage4_Extracted = 4  // + Stage 4 disjoint tooth meshes extracted
}

[Serializable]
public class DebugWorkflowPreset
{
	[Tooltip("Short label shown on Inspector buttons and status logs (e.g., P01).")]
	public string presetName = "P01";
	[Tooltip("Upper jaw scan filename inside LocalFileProvider's folder (e.g., P01_1_UpperJawScan.ply).")]
	public string upperFileName = "P01_1_UpperJawScan.ply";
	[Tooltip("Lower jaw scan filename inside LocalFileProvider's folder (e.g., P01_2_LowerJawScan.ply).")]
	public string lowerFileName = "P01_2_LowerJawScan.ply";
	[Tooltip("Set index inside DebugAnnotationInjector.debugSets for this patient.")]
	public int baseAnnotationSetIndex = 0;
	[Tooltip("Set index inside DebugSegmentationInjector.debugSets for this patient.")]
	public int segmentationSetIndex = 0;
}

/// <summary>
/// One-click end-to-end debug workflow automator:
///   Import Upper -> Base Inject 1 (Occlusal) -> Advance -> Base Inject 2 (Sagittal) -> Advance ->
///   Base Inject 3 (Upper Gum) -> Advance -> Select -> Mark Upper -> Unselect ->
///   Import Lower -> Base Inject 4 (Lower Gum) -> Advance -> Select -> Mark Lower ->
///   Select Upper -> Pair -> Seg Inject 1 (Pairs) -> Advance -> Seg Inject 2 (Axes) ->
///   Advance -> Seg Inject 3 (Bounds) [-> optional Stage 4 / Orthodontic Analysis].
/// Trigger via UIManager.ClickRunDebugWorkflow(index) or the Inspector Play-Mode buttons.
/// </summary>
public class DebugWorkflowAutomator : MonoBehaviour
{
	public static DebugWorkflowAutomator Instance { get; private set; }

	[Header("Scene References (Auto-Detected If Empty)")]
	public LocalFileProvider fileProvider;
	public ScanSpawner scanSpawner;

	[Header("Workflow Options")]
	[Tooltip("Which stage to stop at after building both ABO bases and pairing the casts.")]
	public DebugWorkflowTargetStage targetStage = DebugWorkflowTargetStage.SegmentationStage3_Bounds;
	[Tooltip("Automatically enter Orthodontic Analysis mode once the target stage finishes.")]
	public bool autoEnterAnalysisMode = false;
	[Tooltip("Clear any existing ScanController objects in the scene and reset BaseBuilder before running.")]
	public bool clearExistingScansBeforeRun = true;
	[Tooltip("Deselect both scans at the end so they render with standard (non-highlighted) materials.")]
	public bool unselectScansAtEnd = true;
	[Tooltip("Brief pause (seconds) between synchronous steps so Unity UI & physics settle cleanly.")]
	[Range(0f, 0.5f)]
	public float stepDelaySeconds = 0.04f;
	[Tooltip("Safety timeout (seconds) when waiting for async BaseBuilder or Stage 4 meshing.")]
	[Min(5f)]
	public float asyncStageTimeoutSeconds = 90f;

	[Header("Patient Workflow Presets")]
	public List<DebugWorkflowPreset> workflowPresets = new()
	{
		new DebugWorkflowPreset
		{
			presetName = "P01",
			upperFileName = "P01_1_UpperJawScan.ply",
			lowerFileName = "P01_2_LowerJawScan.ply",
			baseAnnotationSetIndex = 0,
			segmentationSetIndex = 0
		},
		new DebugWorkflowPreset
		{
			presetName = "P02",
			upperFileName = "P02_1_UpperJawScan.ply",
			lowerFileName = "P02_2_LowerJawScan.ply",
			baseAnnotationSetIndex = 1,
			segmentationSetIndex = 1
		},
		new DebugWorkflowPreset
		{
			presetName = "P03",
			upperFileName = "P03_1_UpperJawScan.stl",
			lowerFileName = "P03_2_LowerJawScan.stl",
			baseAnnotationSetIndex = 2,
			segmentationSetIndex = 2
		},
		new DebugWorkflowPreset
		{
			presetName = "P04",
			upperFileName = "P04_1_UpperJawScan.stl",
			lowerFileName = "P04_2_LowerJawScan.stl",
			baseAnnotationSetIndex = 3,
			segmentationSetIndex = 3
		}
	};

	public bool IsRunning { get; private set; }
	public string CurrentStatus { get; private set; } = "Idle";

	private void Awake()
	{
		if (Instance != null && Instance != this)
		{
			Destroy(gameObject);
			return;
		}
		Instance = this;
	}

	private void OnEnable()
	{
		UIEvents.OnRunDebugWorkflowRequested += HandleRunDebugWorkflowRequested;
	}

	private void OnDisable()
	{
		UIEvents.OnRunDebugWorkflowRequested -= HandleRunDebugWorkflowRequested;
	}

	private void OnDestroy()
	{
		if (Instance == this)
			Instance = null;
	}

	private async void HandleRunDebugWorkflowRequested(int presetIndex)
	{
		await RunWorkflowAsync(presetIndex);
	}

	public async Task RunWorkflowAsync(int presetIndex)
	{
		if (!Application.isPlaying)
		{
			Debug.LogWarning("[DebugWorkflowAutomator] Enter Play Mode to run a debug workflow.");
			return;
		}

		if (IsRunning)
		{
			UIEvents.RequestUIMessage("Debug Workflow Automator is already running!");
			return;
		}

		if (presetIndex < 0 || presetIndex >= workflowPresets.Count)
		{
			string err = $"Warning: Debug workflow preset index {presetIndex} is out of range (count = {workflowPresets.Count}).";
			Debug.LogError($"[DebugWorkflowAutomator] {err}");
			UIEvents.RequestUIMessage(err);
			return;
		}

		DebugWorkflowPreset preset = workflowPresets[presetIndex];
		if (preset == null) return;

		ResolveSceneReferences();
		if (fileProvider == null || scanSpawner == null || BaseBuilder.Instance == null)
		{
			string missing =
				(fileProvider == null ? "LocalFileProvider " : "") +
				(scanSpawner == null ? "ScanSpawner " : "") +
				(BaseBuilder.Instance == null ? "BaseBuilder " : "");
			string err = $"Blocked: DebugWorkflowAutomator missing scene reference(s): {missing.Trim()}";
			Debug.LogError($"[DebugWorkflowAutomator] {err}");
			UIEvents.RequestUIMessage(err);
			return;
		}

		if (!TryResolveScanFilePath(preset.upperFileName, out string upperPath))
		{
			string err = $"Blocked: Could not find Upper scan '{preset.upperFileName}' via LocalFileProvider.";
			Debug.LogError($"[DebugWorkflowAutomator] {err}");
			UIEvents.RequestUIMessage(err);
			return;
		}

		if (!TryResolveScanFilePath(preset.lowerFileName, out string lowerPath))
		{
			string err = $"Blocked: Could not find Lower scan '{preset.lowerFileName}' via LocalFileProvider.";
			Debug.LogError($"[DebugWorkflowAutomator] {err}");
			UIEvents.RequestUIMessage(err);
			return;
		}

		IsRunning = true;
		try
		{
			SetStatus($"[{preset.presetName}] Preparing workspace...");

			// 0. Optional clean slate (exit Analysis/Segmentation, clear leftover scans, reset BaseBuilder)
			if (clearExistingScansBeforeRun)
			{
				if (OrthodonticAnalysisManager.Instance != null && OrthodonticAnalysisManager.Instance.IsActive)
					OrthodonticAnalysisManager.Instance.ExitAnalysisMode(silent: true);

				if (ToothSegmentationManager.Instance != null && ToothSegmentationManager.Instance.IsActive)
					UIEvents.RequestToggleSegmentationMode(false);

				ScanController[] existingScans = FindObjectsByType<ScanController>(FindObjectsInactive.Include, FindObjectsSortMode.None);
				for (int i = 0; i < existingScans.Length; i++)
				{
					if (existingScans[i] != null)
						Destroy(existingScans[i].gameObject);
				}

				await WaitFramesAsync(2);
			}

			// Wait for any previous BaseBuilder reset cooldown/processing to clear, then ensure MarkOcclusal
			if (!await WaitUntilAsync(() => !BaseBuilder.Instance.IsProcessing, 15f))
			{
				AbortWithError("Timed out waiting for BaseBuilder to become idle.");
				return;
			}
			if (BaseBuilder.Instance.currentState != BaseBuilder.BuilderState.MarkOcclusal)
			{
				UIEvents.RequestResetBuilder();
				await WaitStepAsync();
			}

			// 1. Load Upper Scan
			SetStatus($"[{preset.presetName}] Loading Upper scan: {Path.GetFileName(upperPath)}");
			ScanController upperScan = await SpawnAndLocateScanAsync(upperPath);
			if (upperScan == null)
			{
				AbortWithError($"Failed to spawn Upper scan '{preset.upperFileName}'.");
				return;
			}
			await WaitStepAsync();

			// 2. Base Annotation 1 (Occlusal) -> Advance
			SetStatus($"[{preset.presetName}] Base 1/4: Injecting Occlusal points & advancing...");
			UIEvents.RequestInjectDebugData(preset.baseAnnotationSetIndex);
			await WaitStepAsync();
			UIEvents.RequestAdvanceBuilder();
			if (!await WaitUntilAsync(() =>
				BaseBuilder.Instance.currentState == BaseBuilder.BuilderState.MarkSagittal && !BaseBuilder.Instance.IsProcessing, 10f))
			{
				AbortWithError("BaseBuilder failed to advance from MarkOcclusal to MarkSagittal. Check DebugAnnotationInjector set index.");
				return;
			}
			await WaitStepAsync();

			// 3. Base Annotation 2 (Sagittal) -> Advance
			SetStatus($"[{preset.presetName}] Base 2/4: Injecting Sagittal points & advancing...");
			UIEvents.RequestInjectDebugData(preset.baseAnnotationSetIndex);
			await WaitStepAsync();
			UIEvents.RequestAdvanceBuilder();
			if (!await WaitUntilAsync(() =>
				BaseBuilder.Instance.currentState == BaseBuilder.BuilderState.MarkUpperGums && !BaseBuilder.Instance.IsProcessing, 10f))
			{
				AbortWithError("BaseBuilder failed to advance from MarkSagittal to MarkUpperGums.");
				return;
			}
			await WaitStepAsync();

			// 4. Base Annotation 3 (Upper Gum Spline) -> Advance (async upper base meshing)
			SetStatus($"[{preset.presetName}] Base 3/4: Injecting Upper Gum spline & meshing Upper ABO Base...");
			UIEvents.RequestInjectDebugData(preset.baseAnnotationSetIndex);
			await WaitStepAsync();
			UIEvents.RequestAdvanceBuilder();
			if (!await WaitUntilAsync(() =>
				BaseBuilder.Instance.currentState == BaseBuilder.BuilderState.MarkLowerGums && !BaseBuilder.Instance.IsProcessing,
				asyncStageTimeoutSeconds))
			{
				AbortWithError("Timed out while meshing Upper ABO Base.");
				return;
			}
			await WaitStepAsync();

			// 5. Select Upper -> Mark Upper -> Unselect Upper
			SetStatus($"[{preset.presetName}] Marking Upper jaw...");
			DeselectAllScans();
			upperScan.SetSelected(true);
			await WaitStepAsync();
			UIEvents.RequestSetSelectedScansJawType(ScanController.JawType.Upper);
			await WaitStepAsync();
			upperScan.SetSelected(false);
			await WaitStepAsync();

			// 6. Load Lower Scan
			SetStatus($"[{preset.presetName}] Loading Lower scan: {Path.GetFileName(lowerPath)}");
			ScanController lowerScan = await SpawnAndLocateScanAsync(lowerPath);
			if (lowerScan == null)
			{
				AbortWithError($"Failed to spawn Lower scan '{preset.lowerFileName}'.");
				return;
			}
			await WaitStepAsync();

			// 7. Base Annotation 4 (Lower Gum Spline) -> Advance (async lower base meshing)
			SetStatus($"[{preset.presetName}] Base 4/4: Injecting Lower Gum spline & meshing Lower ABO Base...");
			UIEvents.RequestInjectDebugData(preset.baseAnnotationSetIndex);
			await WaitStepAsync();
			UIEvents.RequestAdvanceBuilder();
			if (!await WaitUntilAsync(() =>
				lowerScan != null &&
				lowerScan.ReferenceFrame.isValid &&
				lowerScan.transform.Find("Ortho_Lower_Final") != null,
				asyncStageTimeoutSeconds))
			{
				AbortWithError("Timed out while meshing Lower ABO Base.");
				return;
			}
			await WaitStepAsync();

			// 8. Select Lower -> Mark Lower
			SetStatus($"[{preset.presetName}] Marking Lower jaw...");
			DeselectAllScans();
			lowerScan.SetSelected(true);
			await WaitStepAsync();
			UIEvents.RequestSetSelectedScansJawType(ScanController.JawType.Lower);
			await WaitStepAsync();

			// 9. Select Upper as well -> Mark Pair
			SetStatus($"[{preset.presetName}] Pairing Upper & Lower casts...");
			upperScan.SetSelected(true);
			await WaitStepAsync();
			UIEvents.RequestPairSelectedScans();
			await WaitStepAsync();

			if (upperScan.PairedScan != lowerScan)
			{
				AbortWithError("Failed to pair Upper & Lower scans.");
				return;
			}

			// 10. Segmentation Stage 1 -> 2 -> 3 (-> optional 4)
			if (targetStage >= DebugWorkflowTargetStage.SegmentationStage1_Pairs)
			{
				SetStatus($"[{preset.presetName}] Segmentation 1/3: Injecting Stage 1 Width Pairs...");
				UIEvents.RequestInjectSegmentationDebugData(preset.segmentationSetIndex);
				await WaitStepAsync();

				if (ToothSegmentationManager.Instance == null || !ToothSegmentationManager.Instance.IsActive)
				{
					AbortWithError("ToothSegmentationManager did not activate during Stage 1 injection. Check DebugSegmentationInjector set index.");
					return;
				}
			}

			if (targetStage >= DebugWorkflowTargetStage.SegmentationStage2_Axes)
			{
				SetStatus($"[{preset.presetName}] Segmentation 2/3: Advancing to Stage 2 & injecting Tooth Axes...");
				UIEvents.RequestExecuteSegmentation();
				if (!await WaitUntilAsync(() =>
					ToothSegmentationManager.Instance.CurrentStage == SegmentationStage.EditAxes && !ToothSegmentationManager.Instance.IsProcessing, 10f))
				{
					AbortWithError("Failed to advance Segmentation from Stage 1 to Stage 2.");
					return;
				}
				await WaitStepAsync();
				UIEvents.RequestInjectSegmentationDebugData(preset.segmentationSetIndex);
				await WaitStepAsync();
			}

			if (targetStage >= DebugWorkflowTargetStage.SegmentationStage3_Bounds)
			{
				SetStatus($"[{preset.presetName}] Segmentation 3/3: Advancing to Stage 3 & injecting Cut Loops...");
				UIEvents.RequestExecuteSegmentation();
				if (!await WaitUntilAsync(() =>
					ToothSegmentationManager.Instance.CurrentStage == SegmentationStage.DefineBounds && !ToothSegmentationManager.Instance.IsProcessing, 10f))
				{
					AbortWithError("Failed to advance Segmentation from Stage 2 to Stage 3.");
					return;
				}
				await WaitStepAsync();
				UIEvents.RequestInjectSegmentationDebugData(preset.segmentationSetIndex);
				await WaitStepAsync();
			}

			if (targetStage >= DebugWorkflowTargetStage.SegmentationStage4_Extracted)
			{
				SetStatus($"[{preset.presetName}] Segmentation 4/4: Extracting segmented tooth meshes...");
				UIEvents.RequestExecuteSegmentation();
				if (!await WaitUntilAsync(() =>
					ToothSegmentationManager.Instance.CurrentStage == SegmentationStage.ExtractedMeshes && !ToothSegmentationManager.Instance.IsProcessing,
					asyncStageTimeoutSeconds))
				{
					AbortWithError("Timed out or failed while extracting Stage 4 segmented teeth.");
					return;
				}
				await WaitStepAsync();
			}

			if (unselectScansAtEnd)
			{
				DeselectAllScans();
			}

			if (autoEnterAnalysisMode && targetStage >= DebugWorkflowTargetStage.SegmentationStage1_Pairs)
			{
				SetStatus($"[{preset.presetName}] Entering Orthodontic Analysis mode...");
				await WaitStepAsync();
				UIEvents.RequestToggleAnalysisMode(true);
			}

			string doneLabel = autoEnterAnalysisMode
				? $"Workflow '{preset.presetName}' complete -> Orthodontic Analysis ready!"
				: $"Workflow '{preset.presetName}' complete ({targetStage})!";
			SetStatus(doneLabel);
			Debug.Log($"[DebugWorkflowAutomator] {doneLabel}");
			UIEvents.RequestUIMessage(doneLabel);
		}
		catch (Exception ex)
		{
			Debug.LogException(ex);
			SetStatus($"Error: {ex.Message}");
			UIEvents.RequestUIMessage($"Warning: Debug workflow failed — {ex.Message}");
		}
		finally
		{
			IsRunning = false;
		}
	}

	private void ResolveSceneReferences()
	{
		if (fileProvider == null)
			fileProvider = FindFirstObjectByType<LocalFileProvider>();
		if (scanSpawner == null)
			scanSpawner = FindFirstObjectByType<ScanSpawner>();
	}

	private bool TryResolveScanFilePath(string requestedFileName, out string fullPath)
	{
		fullPath = null;
		if (fileProvider == null || string.IsNullOrWhiteSpace(requestedFileName))
			return false;

		string trimmed = requestedFileName.Trim();
		if (Path.IsPathRooted(trimmed) && File.Exists(trimmed))
		{
			fullPath = trimmed;
			return true;
		}

		string wantedNoExt = Path.GetFileNameWithoutExtension(trimmed);
		List<FileMeta> candidates = new();
		candidates.AddRange(fileProvider.GetAvailableFiles(FileFormat.PLY));
		candidates.AddRange(fileProvider.GetAvailableFiles(FileFormat.STL));

		// 1. Exact case-insensitive filename match (including extension)
		for (int i = 0; i < candidates.Count; i++)
		{
			if (string.Equals(candidates[i].displayName, trimmed, StringComparison.OrdinalIgnoreCase))
			{
				fullPath = candidates[i].filePath;
				return true;
			}
		}

		// 2. Fallback: stem match (ignoring extension differences)
		for (int i = 0; i < candidates.Count; i++)
		{
			string stem = Path.GetFileNameWithoutExtension(candidates[i].displayName);
			if (string.Equals(stem, wantedNoExt, StringComparison.OrdinalIgnoreCase))
			{
				fullPath = candidates[i].filePath;
				return true;
			}
		}

		return false;
	}

	private async Task<ScanController> SpawnAndLocateScanAsync(string filePath)
	{
		HashSet<ScanController> before = new(FindObjectsByType<ScanController>(FindObjectsInactive.Include, FindObjectsSortMode.None));
		await scanSpawner.SpawnScanAsync(filePath);
		await WaitFramesAsync(1);

		ScanController[] after = FindObjectsByType<ScanController>(FindObjectsInactive.Include, FindObjectsSortMode.None);
		ScanController newest = null;
		for (int i = 0; i < after.Length; i++)
		{
			ScanController sc = after[i];
			if (sc == null || before.Contains(sc)) continue;
			if (newest == null || sc.ImportOrder > newest.ImportOrder)
				newest = sc;
		}
		return newest;
	}

	private static void DeselectAllScans()
	{
		ScanController[] scans = FindObjectsByType<ScanController>(FindObjectsInactive.Include, FindObjectsSortMode.None);
		for (int i = 0; i < scans.Length; i++)
		{
			if (scans[i] != null && scans[i].Selected)
				scans[i].SetSelected(false);
		}
	}

	private async Task WaitStepAsync()
	{
		await WaitFramesAsync(1);
		if (stepDelaySeconds > 0.001f)
		{
			float end = Time.realtimeSinceStartup + stepDelaySeconds;
			while (Application.isPlaying && this != null && Time.realtimeSinceStartup < end)
				await Task.Yield();
		}
	}

	private async Task WaitFramesAsync(int frames)
	{
		for (int i = 0; i < frames; i++)
		{
			if (!Application.isPlaying || this == null) return;
			await Task.Yield();
		}
	}

	private async Task<bool> WaitUntilAsync(Func<bool> predicate, float timeoutSeconds)
	{
		float deadline = Time.realtimeSinceStartup + Mathf.Max(1f, timeoutSeconds);
		while (Application.isPlaying && this != null)
		{
			if (predicate()) return true;
			if (Time.realtimeSinceStartup >= deadline) return false;
			await Task.Yield();
		}
		return false;
	}

	private void SetStatus(string status)
	{
		CurrentStatus = status;
		Debug.Log($"[DebugWorkflowAutomator] {status}");
	}

	private void AbortWithError(string message)
	{
		CurrentStatus = $"Aborted: {message}";
		Debug.LogError($"[DebugWorkflowAutomator] {message}");
		UIEvents.RequestUIMessage($"Warning: {message}");
	}

	[ContextMenu("Run Preset 0 (P01)")]
	private void ContextRunPreset0() => _ = RunWorkflowAsync(0);

	[ContextMenu("Run Preset 1 (P02)")]
	private void ContextRunPreset1() => _ = RunWorkflowAsync(1);

	[ContextMenu("Run Preset 2 (P03)")]
	private void ContextRunPreset2() => _ = RunWorkflowAsync(2);

	[ContextMenu("Run Preset 3 (P04)")]
	private void ContextRunPreset3() => _ = RunWorkflowAsync(3);
}

#if UNITY_EDITOR
[CustomEditor(typeof(DebugWorkflowAutomator))]
public class DebugWorkflowAutomatorEditor : Editor
{
	public override void OnInspectorGUI()
	{
		DrawDefaultInspector();

		DebugWorkflowAutomator automator = (DebugWorkflowAutomator)target;
		EditorGUILayout.Space(10f);
		EditorGUILayout.LabelField("One-Click Play Mode Runner", EditorStyles.boldLabel);

		EditorGUILayout.HelpBox(
			Application.isPlaying
				? $"Status: {automator.CurrentStatus}"
				: "Enter Play Mode to run a full patient workflow with one click.",
			automator.IsRunning ? MessageType.Warning : MessageType.Info);

		using (new EditorGUI.DisabledScope(!Application.isPlaying || automator.IsRunning))
		{
			if (automator.workflowPresets != null && automator.workflowPresets.Count > 0)
			{
				EditorGUILayout.BeginHorizontal();
				for (int i = 0; i < automator.workflowPresets.Count; i++)
				{
					DebugWorkflowPreset p = automator.workflowPresets[i];
					string label = (p != null && !string.IsNullOrWhiteSpace(p.presetName))
						? $"Run {p.presetName}"
						: $"Run Set {i}";

					if (GUILayout.Button(label, GUILayout.Height(28f)))
					{
						_ = automator.RunWorkflowAsync(i);
					}
				}
				EditorGUILayout.EndHorizontal();
			}
		}

		if (Application.isPlaying && automator.IsRunning)
		{
			Repaint();
		}
	}
}
#endif
