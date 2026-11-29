#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Editor utility that converts Unity Memory Profiler .snap files (com.unity.memoryprofiler 1.2.1)
/// into compact, structured JSON reports (Single, Compare A vs B, or Batch All) without loading
/// heavy UIElements tables into the Editor.
/// Place inside an "Editor" folder (e.g. Assets/Editor/MemorySnapshotJsonExporter.cs).
/// Open via: Tools -> Dental Scan -> Memory Snapshot JSON Exporter
/// </summary>
public sealed class MemorySnapshotJsonExporter : EditorWindow
{
	private enum ExportMode
	{
		SingleSnapshot = 0,
		CompareTwoSnapshots = 1,
		BatchAllSnapshots = 2
	}

	private sealed class SnapshotEntry
	{
		public string displayName;
		public string filePath;
		public long fileSizeBytes;
		public DateTime lastWriteUtc;
		public bool isOpenInProfiler;
		public object openCachedSnapshot; // Borrowed from MemoryProfilerWindow; never disposed by this tool
	}

	private sealed class ExtractedNode
	{
		public string name;
		public ulong committedBytes;
		public ulong residentBytes;
		public string sourceKind;
		public long sourceIndex;
		public string status;
		public bool isLeaked;
		public bool unreliable;
		public int originalChildCount;
		public int leakedDescendantCount;
		public ulong leakedDescendantBytes;
		public List<string> samplePathToRoot;
		public List<ExtractedNode> children = new();
	}

	private sealed class SnapshotReport
	{
		public string snapshotName;
		public string filePath;
		public long fileSizeBytes;
		public string capturedAtUtc;
		public string exportedAtUtc;
		public string memoryProfilerPackageVersion;
		public string unityVersion;
		public string platform;
		public ulong totalAllocatedBytes;
		public ulong totalResidentBytes;
		public ulong totalLeakedAllocatedBytes;
		public ulong totalLeakedResidentBytes;
		public int totalLeakedItemCount;
		public Dictionary<string, (ulong committed, ulong resident)> topCategories = new();
		public Dictionary<string, (int count, ulong committed, ulong resident)> leakedByStatus = new();
		public List<ExtractedNode> tree = new();
	}

	private sealed class ExportOptions
	{
		public bool onlyLeaked = false;
		public bool includeFullBreakdown = true;
		public bool includeIndividualInstances = true;
		public bool disambiguateUnityObjects = false;
		public bool breakdownNativeReserved = false;
		public bool breakdownGfxResources = true;
		public bool includeShortestPathToRoot = true;
		public bool hideZeroByteItems = true;
		public bool prettyPrint = true;
		public float minItemSizeKB = 0f;
		public int maxItemsPerGroup = 40;
		public int maxTreeDepth = 4;
		public int maxPathsPerSnapshot = 25;
	}

	// --- UI State ---
	private string _capturesFolder;
	private string _outputFolder;
	private ExportMode _exportMode = ExportMode.SingleSnapshot;
	private readonly List<SnapshotEntry> _entries = new();
	private string[] _entryLabels = Array.Empty<string>();
	private int _selectedIndexA = 0;
	private int _selectedIndexB = 0;

	private readonly ExportOptions _opts = new();
	private Vector2 _scrollPos;
	private bool _showDiagnosticsFoldout = false;
	private string _lastStatusMessage = "";
	private string _lastExportedPath = "";
	private string _lastExportedJson = "";
	private GUIStyle _paddedContainerStyle;

	// --- Cached Reflection Handles ---
	private static Assembly _mpAssembly;
	private static bool _mpAssemblySearched;

	[MenuItem("Tools/Dental Scan/Memory Snapshot JSON Exporter")]
	public static void ShowWindow()
	{
		var window = GetWindow<MemorySnapshotJsonExporter>("Snapshot JSON Exporter");
		window.minSize = new Vector2(520, 560);
		window.Show();
	}

	private void OnEnable()
	{
		if (string.IsNullOrEmpty(_capturesFolder))
			_capturesFolder = DetectDefaultCapturesFolder();
		if (string.IsNullOrEmpty(_outputFolder))
			_outputFolder = Path.Combine(_capturesFolder, "JsonExports");

		RefreshSnapshotList();
	}

	private void OnGUI()
	{
		_paddedContainerStyle ??= new GUIStyle
		{
			padding = new RectOffset(10, 10, 8, 10)
		};

		float prevLabelWidth = EditorGUIUtility.labelWidth;
		EditorGUIUtility.labelWidth = Mathf.Clamp(position.width * 0.28f, 185f, 225f);

		try
		{
			_scrollPos = EditorGUILayout.BeginScrollView(_scrollPos);
			using (new EditorGUILayout.VerticalScope(_paddedContainerStyle))
			{
				EditorGUILayout.LabelField("Memory Profiler Snapshot -> JSON Exporter", EditorStyles.boldLabel);
				EditorGUILayout.HelpBox(
					"Converts Unity Memory Profiler (.snap) files into compact JSON reports using com.unity.memoryprofiler's " +
					"own FileReader, CachedSnapshot.PostProcess(), and AllTrackedMemoryModelBuilder without opening UI tables.",
					MessageType.Info);

				EditorGUILayout.Space(8);
				DrawFolderSection();

				EditorGUILayout.Space(10);
				DrawSelectionSection();

				EditorGUILayout.Space(10);
				DrawPresetsAndOptionsSection();

				EditorGUILayout.Space(12);
				DrawActionButtons();

				if (!string.IsNullOrEmpty(_lastStatusMessage))
				{
					EditorGUILayout.Space(8);
					EditorGUILayout.HelpBox(_lastStatusMessage, MessageType.None);
					if (!string.IsNullOrEmpty(_lastExportedPath))
					{
						using (new EditorGUILayout.HorizontalScope())
						{
							if (GUILayout.Button("Copy JSON to Clipboard", GUILayout.Height(24)))
							{
								EditorGUIUtility.systemCopyBuffer = _lastExportedJson;
								ShowNotification(new GUIContent("Copied JSON to clipboard!"));
							}
							if (GUILayout.Button("Reveal JSON File", GUILayout.Height(24)))
							{
								EditorUtility.RevealInFinder(_lastExportedPath);
							}
							using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(_outputFolder)))
							{
								if (GUILayout.Button("Open Output Folder", GUILayout.Height(24)))
								{
									if (Directory.Exists(_outputFolder))
										EditorUtility.RevealInFinder(_outputFolder);
								}
							}
						}
					}
				}

				EditorGUILayout.Space(10);
				DrawDiagnosticsSection();
			}
			EditorGUILayout.EndScrollView();
		}
		finally
		{
			EditorGUIUtility.labelWidth = prevLabelWidth;
		}
	}

	private void DrawFolderSection()
	{
		using (new EditorGUILayout.HorizontalScope())
		{
			EditorGUILayout.LabelField("Folders", EditorStyles.boldLabel);
			GUILayout.FlexibleSpace();
			if (GUILayout.Button(new GUIContent("Reset Defaults", "Restore Unity's default MemoryCaptures and JsonExports paths."), EditorStyles.miniButton, GUILayout.Width(100)))
			{
				_capturesFolder = DetectDefaultCapturesFolder();
				_outputFolder = Path.Combine(_capturesFolder, "JsonExports");
				GUI.FocusControl(null);
				RefreshSnapshotList();
			}
		}

		using (new EditorGUILayout.HorizontalScope())
		{
			EditorGUI.BeginChangeCheck();
			_capturesFolder = EditorGUILayout.TextField(
				new GUIContent("Captures Folder", "Folder scanned recursively for .snap files."),
				_capturesFolder);
			if (EditorGUI.EndChangeCheck())
			{
				RefreshSnapshotList();
			}

			if (GUILayout.Button("Browse", GUILayout.Width(65)))
			{
				string startDir = Directory.Exists(_capturesFolder) ? _capturesFolder : DetectDefaultCapturesFolder();
				string chosen = EditorUtility.OpenFolderPanel("Select MemoryCaptures Folder", startDir, "");
				if (!string.IsNullOrEmpty(chosen))
				{
					_capturesFolder = chosen;
					RefreshSnapshotList();
				}
			}
			if (GUILayout.Button("Refresh", GUILayout.Width(65)))
			{
				RefreshSnapshotList();
			}
		}

		if (string.IsNullOrWhiteSpace(_capturesFolder))
		{
			EditorGUILayout.HelpBox("Captures Folder is empty. Only snapshots currently open in the Memory Profiler window will be listed.", MessageType.Warning);
		}
		else if (!Directory.Exists(_capturesFolder))
		{
			EditorGUILayout.HelpBox($"Captures Folder does not exist on disk:\n{_capturesFolder}", MessageType.Warning);
		}

		using (new EditorGUILayout.HorizontalScope())
		{
			_outputFolder = EditorGUILayout.TextField(
				new GUIContent("JSON Output Folder", "Destination directory for exported .json files."),
				_outputFolder);
			if (GUILayout.Button("Browse", GUILayout.Width(65)))
			{
				string startDir = Directory.Exists(_outputFolder) ? _outputFolder : DetectDefaultCapturesFolder();
				string chosen = EditorUtility.OpenFolderPanel("Select JSON Output Folder", startDir, "");
				if (!string.IsNullOrEmpty(chosen))
					_outputFolder = chosen;
			}
			using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(_outputFolder)))
			{
				if (GUILayout.Button("Open", GUILayout.Width(65)))
				{
					if (!Directory.Exists(_outputFolder))
						Directory.CreateDirectory(_outputFolder);
					EditorUtility.RevealInFinder(_outputFolder);
				}
			}
		}

		if (string.IsNullOrWhiteSpace(_outputFolder))
		{
			EditorGUILayout.HelpBox("JSON Output Folder is empty. Set a valid folder path (or click 'Reset Defaults') before exporting.", MessageType.Warning);
		}
	}

	private void DrawSelectionSection()
	{
		EditorGUILayout.LabelField("Target Snapshots", EditorStyles.boldLabel);
		_exportMode = (ExportMode)EditorGUILayout.EnumPopup(
			new GUIContent("Export Mode", "Export one snapshot, a diff between two snapshots (A vs B), or batch-export all disk .snap files."),
			_exportMode);

		if (_entries.Count == 0)
		{
			string folderNote = string.IsNullOrWhiteSpace(_capturesFolder)
				? "(Captures Folder is empty)"
				: _capturesFolder;
			EditorGUILayout.HelpBox(
				$"No .snap files found in:\n{folderNote}\n(Nor any snapshot currently open in the Memory Profiler window.)",
				MessageType.Warning);
			return;
		}

		_selectedIndexA = Mathf.Clamp(_selectedIndexA, 0, _entries.Count - 1);
		_selectedIndexB = Mathf.Clamp(_selectedIndexB, 0, _entries.Count - 1);

		if (_exportMode == ExportMode.SingleSnapshot)
		{
			_selectedIndexA = EditorGUILayout.Popup("Snapshot", _selectedIndexA, _entryLabels);
		}
		else if (_exportMode == ExportMode.CompareTwoSnapshots)
		{
			_selectedIndexA = EditorGUILayout.Popup("Base Snapshot (A)", _selectedIndexA, _entryLabels);
			_selectedIndexB = EditorGUILayout.Popup("Compared Snapshot (B)", _selectedIndexB, _entryLabels);
			if (_selectedIndexA == _selectedIndexB)
			{
				EditorGUILayout.HelpBox(
					_entries.Count < 2
						? "Only one snapshot is available. Capture or select a second snapshot to produce a meaningful diff."
						: "Snapshot A and B point to the same capture.",
					MessageType.Warning);
			}
		}
		else
		{
			int diskCount = _entries.Count(e => !e.isOpenInProfiler);
			EditorGUILayout.LabelField($"Discovered {diskCount} .snap file(s) on disk ready for batch export.", EditorStyles.miniLabel);
		}
	}

	private void DrawPresetsAndOptionsSection()
	{
		EditorGUILayout.LabelField("Export Options", EditorStyles.boldLabel);

		using (new EditorGUILayout.HorizontalScope())
		{
			if (GUILayout.Button(new GUIContent("Preset: Leaks Only", "Compact report containing only leaked items and root paths."), GUILayout.Height(22)))
			{
				_opts.onlyLeaked = true;
				_opts.includeFullBreakdown = true;
				_opts.includeIndividualInstances = true;
				_opts.includeShortestPathToRoot = true;
				_opts.minItemSizeKB = 0f;
				_opts.maxItemsPerGroup = 35;
				_opts.maxTreeDepth = 4;
				_opts.prettyPrint = true;
			}
			if (GUILayout.Button(new GUIContent("Preset: Balanced", "Full category breakdown capped to top 30 items >= 16 KB per group."), GUILayout.Height(22)))
			{
				_opts.onlyLeaked = false;
				_opts.includeFullBreakdown = true;
				_opts.includeIndividualInstances = true;
				_opts.includeShortestPathToRoot = true;
				_opts.minItemSizeKB = 16f;
				_opts.maxItemsPerGroup = 30;
				_opts.maxTreeDepth = 4;
				_opts.prettyPrint = true;
			}
			if (GUILayout.Button(new GUIContent("Preset: Detailed Full", "Deep breakdown with up to 100 items per group and depth 5."), GUILayout.Height(22)))
			{
				_opts.onlyLeaked = false;
				_opts.includeFullBreakdown = true;
				_opts.includeIndividualInstances = true;
				_opts.includeShortestPathToRoot = true;
				_opts.minItemSizeKB = 0f;
				_opts.maxItemsPerGroup = 100;
				_opts.maxTreeDepth = 5;
				_opts.prettyPrint = true;
			}
		}

		EditorGUILayout.Space(6);

		bool twoColumn = position.width >= 600f;
		using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
		{
			if (twoColumn)
			{
				DrawToggleRow(
					() => _opts.onlyLeaked = EditorGUILayout.ToggleLeft(
						new GUIContent("Only Leaked Items (All Leaked)", "Keep only LeakedShell, DynamicAssetLeaked, LeakedAssetBundle, and BrokenScriptReference entries."),
						_opts.onlyLeaked),
					() => _opts.includeFullBreakdown = EditorGUILayout.ToggleLeft(
						new GUIContent("Include Category Tree Breakdown", "Include the hierarchical Native / Managed / Graphics tree in addition to top-level summary totals."),
						_opts.includeFullBreakdown));

				DrawToggleRow(
					() =>
					{
						using (new EditorGUI.DisabledScope(!_opts.includeFullBreakdown))
						{
							_opts.includeIndividualInstances = EditorGUILayout.ToggleLeft(
								new GUIContent("Include Individual Leaf Items", "Include per-object leaf rows under each type group."),
								_opts.includeIndividualInstances);
						}
					},
					() => _opts.includeShortestPathToRoot = EditorGUILayout.ToggleLeft(
						new GUIContent("Include Sample Path-to-Root (Leaked)", "Resolve one sample reference path to root per leaked group/status."),
						_opts.includeShortestPathToRoot));

				DrawToggleRow(
					() => _opts.disambiguateUnityObjects = EditorGUILayout.ToggleLeft(
						new GUIContent("Disambiguate Unity Objects (IDs)", "Group Unity Objects by name and append Instance IDs."),
						_opts.disambiguateUnityObjects),
					() => _opts.breakdownNativeReserved = EditorGUILayout.ToggleLeft(
						new GUIContent("Breakdown Native Reserved Regions", "Split Native Reserved memory into individual allocator regions."),
						_opts.breakdownNativeReserved));

				DrawToggleRow(
					() => _opts.breakdownGfxResources = EditorGUILayout.ToggleLeft(
						new GUIContent("Breakdown Graphics (Estimated)", "Include estimated GPU memory breakdown under Graphics (Estimated)."),
						_opts.breakdownGfxResources),
					() => _opts.hideZeroByteItems = EditorGUILayout.ToggleLeft(
						new GUIContent("Hide Zero-Byte Items", "Skip entries with 0 allocated and 0 resident bytes."),
						_opts.hideZeroByteItems));

				DrawToggleRow(
					() => _opts.prettyPrint = EditorGUILayout.ToggleLeft(
						new GUIContent("Pretty-Print JSON", "Indent JSON for readability. Uncheck for smaller single-line output."),
						_opts.prettyPrint),
					null);
			}
			else
			{
				_opts.onlyLeaked = EditorGUILayout.ToggleLeft(
					new GUIContent("Only Leaked Items (All Leaked)", "Keep only LeakedShell, DynamicAssetLeaked, LeakedAssetBundle, and BrokenScriptReference entries."),
					_opts.onlyLeaked);
				_opts.includeFullBreakdown = EditorGUILayout.ToggleLeft(
					new GUIContent("Include Category Tree Breakdown", "Include the hierarchical Native / Managed / Graphics tree in addition to top-level summary totals."),
					_opts.includeFullBreakdown);
				using (new EditorGUI.DisabledScope(!_opts.includeFullBreakdown))
				{
					_opts.includeIndividualInstances = EditorGUILayout.ToggleLeft(
						new GUIContent("Include Individual Leaf Items", "Include per-object leaf rows under each type group."),
						_opts.includeIndividualInstances);
				}
				_opts.includeShortestPathToRoot = EditorGUILayout.ToggleLeft(
					new GUIContent("Include Sample Path-to-Root (Leaked)", "Resolve one sample reference path to root per leaked group/status."),
					_opts.includeShortestPathToRoot);
				_opts.disambiguateUnityObjects = EditorGUILayout.ToggleLeft(
					new GUIContent("Disambiguate Unity Objects (IDs)", "Group Unity Objects by name and append Instance IDs."),
					_opts.disambiguateUnityObjects);
				_opts.breakdownNativeReserved = EditorGUILayout.ToggleLeft(
					new GUIContent("Breakdown Native Reserved Regions", "Split Native Reserved memory into individual allocator regions."),
					_opts.breakdownNativeReserved);
				_opts.breakdownGfxResources = EditorGUILayout.ToggleLeft(
					new GUIContent("Breakdown Graphics (Estimated)", "Include estimated GPU memory breakdown under Graphics (Estimated)."),
					_opts.breakdownGfxResources);
				_opts.hideZeroByteItems = EditorGUILayout.ToggleLeft(
					new GUIContent("Hide Zero-Byte Items", "Skip entries with 0 allocated and 0 resident bytes."),
					_opts.hideZeroByteItems);
				_opts.prettyPrint = EditorGUILayout.ToggleLeft(
					new GUIContent("Pretty-Print JSON", "Indent JSON for readability. Uncheck for smaller single-line output."),
					_opts.prettyPrint);
			}

			EditorGUILayout.Space(6);

			using (new EditorGUI.DisabledScope(!_opts.includeFullBreakdown))
			{
				_opts.minItemSizeKB = Mathf.Max(0f, EditorGUILayout.FloatField(
					new GUIContent("Min Leaf Size (KB)", "Minimum allocated size for non-leaked leaf entries (leaked entries are always kept)."),
					_opts.minItemSizeKB));
				_opts.maxItemsPerGroup = EditorGUILayout.IntSlider(
					new GUIContent("Max Items Per Group", "Maximum largest child rows kept per group before summarizing the remainder."),
					_opts.maxItemsPerGroup, 5, 250);
				_opts.maxTreeDepth = EditorGUILayout.IntSlider(
					new GUIContent("Max Tree Depth", "Maximum nesting depth exported in the breakdown tree."),
					_opts.maxTreeDepth, 2, 6);
			}

			using (new EditorGUI.DisabledScope(!_opts.includeShortestPathToRoot))
			{
				_opts.maxPathsPerSnapshot = EditorGUILayout.IntSlider(
					new GUIContent("Max Root Paths / Snapshot", "Upper cap on sample shortest-path-to-root queries per snapshot."),
					_opts.maxPathsPerSnapshot, 5, 100);
			}
		}
	}

	private static void DrawToggleRow(Action drawLeft, Action drawRight)
	{
		using (new EditorGUILayout.HorizontalScope())
		{
			using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true)))
			{
				drawLeft?.Invoke();
			}
			using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true)))
			{
				drawRight?.Invoke();
			}
		}
	}

	private void DrawActionButtons()
	{
		bool hasValidOutputFolder = !string.IsNullOrWhiteSpace(_outputFolder);
		bool hasTargets = _exportMode == ExportMode.BatchAllSnapshots
			? _entries.Any(e => !e.isOpenInProfiler)
			: _entries.Count > 0;

		string buttonLabel = _exportMode switch
		{
			ExportMode.SingleSnapshot => "Export Selected Snapshot to JSON",
			ExportMode.CompareTwoSnapshots => "Export Comparison Diff (A vs B) to JSON",
			_ => "Export / Re-Export ALL Disk Snapshots to JSON"
		};

		using (new EditorGUI.DisabledScope(!hasTargets || !hasValidOutputFolder))
		{
			if (GUILayout.Button(buttonLabel, GUILayout.Height(34)))
			{
				try
				{
					Directory.CreateDirectory(_outputFolder);
					if (_exportMode == ExportMode.SingleSnapshot)
						RunSingleExport(_entries[_selectedIndexA]);
					else if (_exportMode == ExportMode.CompareTwoSnapshots)
						RunComparisonExport(_entries[_selectedIndexA], _entries[_selectedIndexB]);
					else
						RunBatchExport();
				}
				catch (Exception ex)
				{
					_lastStatusMessage = $"Export failed: {ex.Message}\nSee Console for full details.";
					Debug.LogException(ex);
				}
				finally
				{
					EditorUtility.ClearProgressBar();
				}
			}
		}
	}

	private void DrawDiagnosticsSection()
	{
		_showDiagnosticsFoldout = EditorGUILayout.Foldout(_showDiagnosticsFoldout, "Advanced / Diagnostics", true);
		if (!_showDiagnosticsFoldout) return;

		using (new EditorGUILayout.HorizontalScope())
		{
			if (GUILayout.Button("Diagnose MemoryProfiler API"))
			{
				string report = BuildPackageApiDiagnosticReport();
				Debug.Log(report);
				EditorGUIUtility.systemCopyBuffer = report;
				_lastStatusMessage = "Logged com.unity.memoryprofiler reflection diagnostics to Console and copied to clipboard.";
			}
			if (GUILayout.Button("Force GC.Collect()"))
			{
				GC.Collect();
				GC.WaitForPendingFinalizers();
				GC.Collect();
				ShowNotification(new GUIContent("GC.Collect() completed"));
			}
		}
	}

	// SNAPSHOT DISCOVERY
	private static string DetectDefaultCapturesFolder()
	{
		try
		{
			Assembly asm = GetMemoryProfilerAssembly();
			Type settingsType = asm?.GetType("Unity.MemoryProfiler.Editor.MemoryProfilerSettings");
			if (settingsType != null)
			{
				const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
				PropertyInfo prop = settingsType.GetProperty("AbsoluteMemorySnapshotStoragePath", flags)
					?? settingsType.GetProperty("MemorySnapshotStoragePath", flags);
				if (prop != null && prop.PropertyType == typeof(string))
				{
					string val = prop.GetValue(null) as string;
					if (!string.IsNullOrEmpty(val))
						return Path.GetFullPath(val);
				}
			}
		}
		catch
		{
			// Fall back to standard project folder
		}

		return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "MemoryCaptures"));
	}

	private static string GetMemoryProfilerPackageVersion(Assembly asm)
	{
		try
		{
			var pkgInfo = UnityEditor.PackageManager.PackageInfo.FindForAssembly(asm);
			if (pkgInfo != null && !string.IsNullOrEmpty(pkgInfo.version))
				return pkgInfo.version;
		}
		catch { }

		string asmVer = asm?.GetName().Version?.ToString();
		return !string.IsNullOrEmpty(asmVer) && asmVer != "0.0.0.0" ? asmVer : "unknown";
	}

	private void RefreshSnapshotList()
	{
		_entries.Clear();

		// 1. Include Base / Compared snapshots already open inside MemoryProfilerWindow (zero reload cost)
		TryCollectOpenProfilerSnapshots(_entries);

		// 2. Scan disk captures folder recursively for *.snap files
		if (!string.IsNullOrWhiteSpace(_capturesFolder) && Directory.Exists(_capturesFolder))
		{
			string[] files = Directory.GetFiles(_capturesFolder, "*.snap", SearchOption.AllDirectories);
			var diskEntries = new List<SnapshotEntry>(files.Length);
			foreach (string file in files)
			{
				try
				{
					var info = new FileInfo(file);
					diskEntries.Add(new SnapshotEntry
					{
						displayName = Path.GetFileNameWithoutExtension(file),
						filePath = Path.GetFullPath(file),
						fileSizeBytes = info.Length,
						lastWriteUtc = info.LastWriteTimeUtc,
						isOpenInProfiler = false
					});
				}
				catch
				{
					// Skip inaccessible file
				}
			}

			diskEntries.Sort((a, b) => b.lastWriteUtc.CompareTo(a.lastWriteUtc));
			_entries.AddRange(diskEntries);
		}

		_entryLabels = new string[_entries.Count];
		for (int i = 0; i < _entries.Count; i++)
		{
			SnapshotEntry e = _entries[i];
			if (e.isOpenInProfiler)
			{
				_entryLabels[i] = $"[Open in Profiler] {e.displayName}  ({FormatBytes((ulong)Math.Max(0, e.fileSizeBytes))})";
			}
			else
			{
				string rel = GetShortDisplayPath(e.filePath, _capturesFolder);
				_entryLabels[i] = $"{rel}  ({FormatBytes((ulong)Math.Max(0, e.fileSizeBytes))}, {e.lastWriteUtc.ToLocalTime():yyyy-MM-dd HH:mm})";
			}
		}

		_selectedIndexA = Mathf.Clamp(_selectedIndexA, 0, Math.Max(0, _entries.Count - 1));
		_selectedIndexB = _entries.Count > 1 ? Mathf.Clamp(_selectedIndexB == _selectedIndexA ? 1 : _selectedIndexB, 0, _entries.Count - 1) : 0;
	}

	private static string GetShortDisplayPath(string fullPath, string baseFolder)
	{
		try
		{
			if (!string.IsNullOrEmpty(baseFolder) && fullPath.StartsWith(baseFolder, StringComparison.OrdinalIgnoreCase))
			{
				string rel = fullPath.Substring(baseFolder.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
				if (!string.IsNullOrEmpty(rel)) return rel.Replace('\\', '/');
			}
		}
		catch { }
		return Path.GetFileName(fullPath);
	}

	// EXPORT RUNNERS
	private void RunSingleExport(SnapshotEntry entry)
	{
		SnapshotReport report = AnalyzeSnapshotEntry(entry, "Exporting Snapshot");

		EditorUtility.DisplayProgressBar("Exporting Snapshot", "Serializing JSON...", 0.95f);
		string json = SerializeSingleReportToJson(report, _opts);

		string suffix = _opts.onlyLeaked ? "_leaked" : "_summary";
		string safeName = SanitizeFileName(entry.displayName);
		string outPath = Path.Combine(_outputFolder, $"{safeName}{suffix}.json");
		File.WriteAllText(outPath, json, new UTF8Encoding(false));

		_lastExportedPath = outPath;
		_lastExportedJson = json;
		long jsonBytes = new FileInfo(outPath).Length;
		_lastStatusMessage =
			$"Exported '{entry.displayName}' -> {Path.GetFileName(outPath)} ({FormatBytes((ulong)jsonBytes)})\n" +
			$"Total Allocated: {FormatBytes(report.totalAllocatedBytes)} | Resident: {FormatBytes(report.totalResidentBytes)} | " +
			$"Leaked: {FormatBytes(report.totalLeakedAllocatedBytes)} ({report.totalLeakedItemCount} items)";

		Debug.Log($"[SnapshotJsonExporter] {_lastStatusMessage}\nPath: {outPath}");
	}

	private void RunComparisonExport(SnapshotEntry entryA, SnapshotEntry entryB)
	{
		SnapshotReport reportA = AnalyzeSnapshotEntry(entryA, "Comparing Snapshots (Base A)");
		SnapshotReport reportB = AnalyzeSnapshotEntry(entryB, "Comparing Snapshots (Compared B)");

		EditorUtility.DisplayProgressBar("Comparing Snapshots", "Computing diff & serializing JSON...", 0.95f);
		string json = SerializeComparisonToJson(reportA, reportB, _opts);

		string suffix = _opts.onlyLeaked ? "_leaked_diff" : "_diff";
		string outName = $"{SanitizeFileName(entryA.displayName)}_vs_{SanitizeFileName(entryB.displayName)}{suffix}.json";
		string outPath = Path.Combine(_outputFolder, outName);
		File.WriteAllText(outPath, json, new UTF8Encoding(false));

		_lastExportedPath = outPath;
		_lastExportedJson = json;
		long jsonBytes = new FileInfo(outPath).Length;
		long allocDelta = (long)reportB.totalAllocatedBytes - (long)reportA.totalAllocatedBytes;
		long leakDelta = (long)reportB.totalLeakedAllocatedBytes - (long)reportA.totalLeakedAllocatedBytes;
		_lastStatusMessage =
			$"Exported Diff -> {Path.GetFileName(outPath)} ({FormatBytes((ulong)jsonBytes)})\n" +
			$"Allocated Delta: {FormatSignedBytes(allocDelta)} | Leaked Delta: {FormatSignedBytes(leakDelta)} " +
			$"({reportB.totalLeakedItemCount - reportA.totalLeakedItemCount:+#;-#;0} leaked items)";

		Debug.Log($"[SnapshotJsonExporter] {_lastStatusMessage}\nPath: {outPath}");
	}

	private void RunBatchExport()
	{
		var diskEntries = _entries.Where(e => !e.isOpenInProfiler).ToList();
		if (diskEntries.Count == 0)
		{
			_lastStatusMessage = "No disk .snap files found for batch export.";
			return;
		}

		int exported = 0;
		int failed = 0;
		string lastPath = "";
		string lastJson = "";

		for (int i = 0; i < diskEntries.Count; i++)
		{
			SnapshotEntry entry = diskEntries[i];
			string title = $"Batch Exporting ({i + 1}/{diskEntries.Count})";
			if (EditorUtility.DisplayCancelableProgressBar(title, $"Opening {entry.displayName}...", (float)i / diskEntries.Count))
				break;

			try
			{
				SnapshotReport report = AnalyzeSnapshotEntry(entry, title);
				string json = SerializeSingleReportToJson(report, _opts);
				string suffix = _opts.onlyLeaked ? "_leaked" : "_summary";
				string outPath = Path.Combine(_outputFolder, $"{SanitizeFileName(entry.displayName)}{suffix}.json");
				File.WriteAllText(outPath, json, new UTF8Encoding(false));
				exported++;
				lastPath = outPath;
				lastJson = json;
			}
			catch (Exception ex)
			{
				failed++;
				Debug.LogError($"[SnapshotJsonExporter] Failed on '{entry.filePath}': {ex}");
			}
			finally
			{
				// Keep Editor RAM flat across multi-GB batch loops
				GC.Collect();
				GC.WaitForPendingFinalizers();
			}
		}

		_lastExportedPath = lastPath;
		_lastExportedJson = lastJson;
		_lastStatusMessage = $"Batch complete: exported {exported}/{diskEntries.Count} snapshot(s) to '{_outputFolder}'" +
			(failed > 0 ? $" ({failed} failed; see Console)." : ".");
		Debug.Log($"[SnapshotJsonExporter] {_lastStatusMessage}");
	}

	// EXACT com.unity.memoryprofiler 1.2.1 LOADING BRIDGE -> MIRRORING SnapshotDataService.LoadWithoutLoadingToUI + LoadSnapshot
	private static Assembly GetMemoryProfilerAssembly()
	{
		if (!_mpAssemblySearched)
		{
			_mpAssemblySearched = true;
			foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
			{
				if (string.Equals(asm.GetName().Name, "Unity.MemoryProfiler.Editor", StringComparison.Ordinal))
				{
					_mpAssembly = asm;
					break;
				}
			}
		}
		return _mpAssembly;
	}

	private SnapshotReport AnalyzeSnapshotEntry(SnapshotEntry entry, string progressTitle)
	{
		Assembly asm = GetMemoryProfilerAssembly();
		if (asm == null)
			throw new InvalidOperationException("Assembly 'Unity.MemoryProfiler.Editor' is not loaded. Make sure com.unity.memoryprofiler is installed.");

		// 1. Reuse already-open snapshot directly if selected (or if disk entry matches an open snapshot)
		object borrowed = entry.isOpenInProfiler
			? entry.openCachedSnapshot
			: TryFindOpenSnapshotByPath(entry.filePath);

		if (borrowed != null && IsCachedSnapshotValid(borrowed))
		{
			EditorUtility.DisplayProgressBar(progressTitle, $"Building breakdown for open snapshot '{entry.displayName}'...", 0.75f);
			return ExtractReportFromCachedSnapshot(asm, borrowed, entry);
		}

		// 2. Otherwise open headlessly via FileReader -> CachedSnapshot -> PostProcess(true)
		object fileReader = null;
		object cachedSnapshot = null;
		try
		{
			cachedSnapshot = LoadCachedSnapshotHeadless(asm, entry.filePath, entry.displayName, progressTitle, out fileReader);
			EditorUtility.DisplayProgressBar(progressTitle, $"Building breakdown for '{entry.displayName}'...", 0.88f);
			return ExtractReportFromCachedSnapshot(asm, cachedSnapshot, entry);
		}
		finally
		{
			if (cachedSnapshot is IDisposable dispSnap)
			{
				// CachedSnapshot.Dispose() disposes all caches AND calls m_Reader.Close()
				try { dispSnap.Dispose(); } catch { }
			}
			else if (fileReader is IDisposable dispReader)
			{
				try { dispReader.Dispose(); } catch { }
			}
		}
	}

	private static object LoadCachedSnapshotHeadless(
		Assembly asm,
		string filePath,
		string displayName,
		string progressTitle,
		out object fileReader)
	{
		const BindingFlags allFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

		fileReader = null;

		Type fileReaderType = asm.GetType("Unity.MemoryProfiler.Editor.Format.QueriedSnapshot.FileReader");
		Type iFileReaderType = asm.GetType("Unity.MemoryProfiler.Editor.Format.QueriedSnapshot.IFileReader") ?? fileReaderType;
		Type cachedSnapshotType = asm.GetType("Unity.MemoryProfiler.Editor.CachedSnapshot");

		if (fileReaderType == null || cachedSnapshotType == null)
			throw new InvalidOperationException("Could not find FileReader or CachedSnapshot in Unity.MemoryProfiler.Editor.");

		EditorUtility.DisplayProgressBar(progressTitle, $"Opening '{displayName}'...", 0.05f);

		// var reader = new FileReader();
		fileReader = Activator.CreateInstance(fileReaderType, nonPublic: true);

		// ReadError err = reader.Open(filePath);
		MethodInfo openMethod = fileReaderType.GetMethod("Open", allFlags, null, new[] { typeof(string) }, null);
		if (openMethod == null)
			throw new InvalidOperationException("Could not find FileReader.Open(string).");

		object readError = openMethod.Invoke(fileReader, new object[] { filePath });
		if (readError == null || !string.Equals(readError.ToString(), "Success", StringComparison.Ordinal))
		{
			throw new IOException($"Failed to open snapshot '{filePath}': ReadError.{readError}");
		}

		// var cachedSnapshot = new CachedSnapshot(reader, loadFully: true);
		EditorUtility.DisplayProgressBar(progressTitle, $"Reading snapshot tables for '{displayName}'...", 0.15f);
		ConstructorInfo snapCtor = cachedSnapshotType.GetConstructor(allFlags, null, new[] { iFileReaderType, typeof(bool) }, null)
			?? cachedSnapshotType.GetConstructor(allFlags, null, new[] { fileReaderType, typeof(bool) }, null);

		if (snapCtor == null)
			throw new InvalidOperationException("Could not find CachedSnapshot(IFileReader, bool) constructor.");

		object cachedSnapshot = snapCtor.Invoke(new object[] { fileReader, true });

		// var processing = cachedSnapshot.PostProcess(crawlManaged: true);
		MethodInfo postProcessMethod = cachedSnapshotType.GetMethod("PostProcess", allFlags, null, new[] { typeof(bool) }, null);
		if (postProcessMethod == null)
			throw new InvalidOperationException("Could not find CachedSnapshot.PostProcess(bool).");

		if (postProcessMethod.Invoke(cachedSnapshot, new object[] { true }) is IEnumerator processing)
		{
			if (processing.MoveNext())
			{
				object status = processing.Current; // EnumerationStatus
				int stepCount = Math.Max(1, Convert.ToInt32(GetMemberValue(status, "StepCount") ?? 1));
				while (processing.MoveNext())
				{
					int curStep = Convert.ToInt32(GetMemberValue(status, "CurrentStep") ?? 0);
					string stepText = GetMemberValue(status, "StepStatus") as string ?? "Post-processing...";
					float pct = 0.15f + (0.70f * Mathf.Clamp01((float)curStep / stepCount));
					EditorUtility.DisplayProgressBar(progressTitle, $"{displayName}: {stepText}", pct);
				}
			}
		}

		return cachedSnapshot;
	}

	private static bool IsCachedSnapshotValid(object cachedSnapshot)
	{
		if (cachedSnapshot == null) return false;
		return GetMemberValue(cachedSnapshot, "Valid") is bool valid && valid;
	}

	private static object TryFindOpenSnapshotByPath(string filePath)
	{
		if (string.IsNullOrEmpty(filePath)) return null;
		string normTarget;
		try { normTarget = Path.GetFullPath(filePath); }
		catch { return null; }

		var openList = new List<SnapshotEntry>(2);
		TryCollectOpenProfilerSnapshots(openList);
		foreach (SnapshotEntry open in openList)
		{
			if (string.IsNullOrEmpty(open.filePath)) continue;
			try
			{
				if (string.Equals(Path.GetFullPath(open.filePath), normTarget, StringComparison.OrdinalIgnoreCase))
					return open.openCachedSnapshot;
			}
			catch { }
		}
		return null;
	}

	private static void TryCollectOpenProfilerSnapshots(List<SnapshotEntry> target)
	{
		try
		{
			Assembly asm = GetMemoryProfilerAssembly();
			Type winType = asm?.GetType("Unity.MemoryProfiler.Editor.MemoryProfilerWindow");
			if (winType == null) return;

			UnityEngine.Object[] windows = Resources.FindObjectsOfTypeAll(winType);
			var seen = new HashSet<object>();

			foreach (UnityEngine.Object win in windows)
			{
				object dataService = GetMemberValue(win, "SnapshotDataService") ?? GetMemberValue(win, "m_SnapshotDataService");
				if (dataService == null) continue;

				TryAddOpenSnapshot(GetMemberValue(dataService, "Base"), seen, target);
				TryAddOpenSnapshot(GetMemberValue(dataService, "Compared"), seen, target);
			}
		}
		catch
		{
			// Non-fatal: disk scan still works
		}
	}

	private static void TryAddOpenSnapshot(object snap, HashSet<object> seen, List<SnapshotEntry> target)
	{
		if (snap == null || !seen.Add(snap) || !IsCachedSnapshotValid(snap))
			return;

		string path = GetMemberValue(snap, "FullPath") as string ?? "";
		string name = !string.IsNullOrEmpty(path) ? Path.GetFileNameWithoutExtension(path) : $"OpenSnapshot_{target.Count + 1}";
		long fileSize = !string.IsNullOrEmpty(path) && File.Exists(path) ? new FileInfo(path).Length : 0;
		DateTime lastWrite = !string.IsNullOrEmpty(path) && File.Exists(path) ? new FileInfo(path).LastWriteTimeUtc : DateTime.UtcNow;

		target.Add(new SnapshotEntry
		{
			displayName = name,
			filePath = path,
			fileSizeBytes = fileSize,
			lastWriteUtc = lastWrite,
			isOpenInProfiler = true,
			openCachedSnapshot = snap
		});
	}

	// MODEL EXTRACTION VIA AllTrackedMemoryModelBuilder
	private SnapshotReport ExtractReportFromCachedSnapshot(Assembly asm, object cachedSnapshot, SnapshotEntry entry)
	{
		const BindingFlags allFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

		var report = new SnapshotReport
		{
			snapshotName = entry.displayName,
			filePath = entry.filePath,
			fileSizeBytes = entry.fileSizeBytes,
			exportedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
			memoryProfilerPackageVersion = GetMemoryProfilerPackageVersion(asm),
			unityVersion = Application.unityVersion
		};

		if (GetMemberValue(cachedSnapshot, "TimeStamp") is DateTime ts && ts.Year > 1970)
		{
			report.capturedAtUtc = ts.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
		}

		object metaData = GetMemberValue(cachedSnapshot, "MetaData");
		if (metaData != null)
		{
			object targetInfo = GetMemberValue(metaData, "TargetInfo");
			object plat = GetMemberValue(targetInfo, "RuntimePlatform") ?? GetMemberValue(metaData, "Platform");
			if (plat != null) report.platform = plat.ToString();
			object uv = GetMemberValue(targetInfo, "UnityVersion") ?? GetMemberValue(metaData, "UnityVersion");
			if (uv is string uvStr && !string.IsNullOrEmpty(uvStr)) report.unityVersion = uvStr;
		}

		Type builderType = asm.GetType("Unity.MemoryProfiler.Editor.UI.AllTrackedMemoryModelBuilder");
		Type buildArgsType = asm.GetType("Unity.MemoryProfiler.Editor.UI.AllTrackedMemoryModelBuilder+BuildArgs");
		Type cachedSnapshotType = cachedSnapshot.GetType();
		Type sourceIndexType = asm.GetType("Unity.MemoryProfiler.Editor.CachedSnapshot+SourceIndex");

		if (builderType == null || buildArgsType == null)
			throw new InvalidOperationException("Could not find AllTrackedMemoryModelBuilder or BuildArgs in Unity.MemoryProfiler.Editor.");

		object builder = Activator.CreateInstance(builderType, nonPublic: true);

		// Construct BuildArgs(searchFilter: null, pathFilter: null, breakdownNativeReserved, disambiguateUnityObjects, breakdownGfxResources, ...)
		ConstructorInfo argsCtor = buildArgsType.GetConstructors(allFlags).OrderByDescending(c => c.GetParameters().Length).First();
		ParameterInfo[] ctorParams = argsCtor.GetParameters();
		object[] ctorValues = new object[ctorParams.Length];
		for (int i = 0; i < ctorParams.Length; i++)
		{
			ParameterInfo p = ctorParams[i];
			string pName = p.Name ?? "";
			if (pName.Equals("breakdownNativeReserved", StringComparison.OrdinalIgnoreCase))
				ctorValues[i] = _opts.breakdownNativeReserved;
			else if (pName.Equals("disambiguateUnityObjects", StringComparison.OrdinalIgnoreCase))
				ctorValues[i] = _opts.disambiguateUnityObjects;
			else if (pName.Equals("breakdownGfxResources", StringComparison.OrdinalIgnoreCase))
				ctorValues[i] = _opts.breakdownGfxResources;
			else if (p.ParameterType == typeof(CancellationToken))
				ctorValues[i] = CancellationToken.None;
			else if (p.HasDefaultValue)
				ctorValues[i] = p.DefaultValue;
			else
				ctorValues[i] = p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null;
		}

		object buildArgs = argsCtor.Invoke(ctorValues);

		// Invoke AllTrackedMemoryModelBuilder.Build(CachedSnapshot snapshot, in BuildArgs args)
		MethodInfo buildMethod = builderType.GetMethods(allFlags)
			.FirstOrDefault(m =>
			{
				if (m.Name != "Build") return false;
				ParameterInfo[] ps = m.GetParameters();
				return ps.Length == 2 && ps[0].ParameterType.IsAssignableFrom(cachedSnapshotType);
			});

		if (buildMethod == null)
			throw new InvalidOperationException("Could not find AllTrackedMemoryModelBuilder.Build(CachedSnapshot, in BuildArgs).");

		object model = buildMethod.Invoke(builder, new[] { cachedSnapshot, buildArgs });
		if (model == null)
			throw new InvalidOperationException("AllTrackedMemoryModelBuilder.Build returned null.");

		object totalMemObj = GetMemberValue(model, "TotalMemory") ?? GetMemberValue(model, "TotalSnapshotMemory") ?? GetMemberValue(model, "TotalSize");
		if (totalMemObj != null)
		{
			(report.totalAllocatedBytes, report.totalResidentBytes) = ReadMemorySize(totalMemObj);
		}

		// ObjectStatusComputation.GetStatus(SourceIndex)
		object statusComp = GetMemberValue(cachedSnapshot, "ObjectStatusComputation");
		MethodInfo getStatusMethod = statusComp?.GetType().GetMethods(allFlags)
			.FirstOrDefault(m =>
			{
				if (m.Name != "GetStatus") return false;
				ParameterInfo[] ps = m.GetParameters();
				if (ps.Length != 1) return false;
				Type pType = ps[0].ParameterType.IsByRef ? ps[0].ParameterType.GetElementType() : ps[0].ParameterType;
				return sourceIndexType == null || pType == sourceIndexType;
			});

		// Optional Shortest Path to Root helper
		var pathResolver = _opts.includeShortestPathToRoot ? new PathToRootResolver(asm, cachedSnapshot, sourceIndexType) : null;
		var sampledPathKeys = new HashSet<string>();
		int pathsCollected = 0;

		object rootNodesObj = GetMemberValue(model, "RootNodes") ?? GetMemberValue(model, "Tree");
		if (rootNodesObj is IEnumerable rootEnum)
		{
			var fullRootNodes = new List<ExtractedNode>();
			foreach (object treeNode in rootEnum)
			{
				ExtractedNode extracted = ExtractTreeNodeRecursive(
					treeNode,
					depth: 0,
					parentGroupName: "",
					statusComp: statusComp,
					getStatusMethod: getStatusMethod,
					pathResolver: pathResolver,
					sampledPathKeys: sampledPathKeys,
					pathsCollected: ref pathsCollected,
					report: report);

				if (extracted != null)
				{
					report.topCategories[extracted.name] = (extracted.committedBytes, extracted.residentBytes);
					fullRootNodes.Add(extracted);
				}
			}

			if (report.totalAllocatedBytes == 0 && fullRootNodes.Count > 0)
			{
				foreach (var n in fullRootNodes)
				{
					report.totalAllocatedBytes += n.committedBytes;
					report.totalResidentBytes += n.residentBytes;
				}
			}

			if (_opts.includeFullBreakdown)
			{
				report.tree = FilterAndTrimTree(fullRootNodes, depth: 0);
			}
		}

		return report;
	}

	private ExtractedNode ExtractTreeNodeRecursive(
		object treeViewItemData,
		int depth,
		string parentGroupName,
		object statusComp,
		MethodInfo getStatusMethod,
		PathToRootResolver pathResolver,
		HashSet<string> sampledPathKeys,
		ref int pathsCollected,
		SnapshotReport report)
	{
		if (treeViewItemData == null) return null;

		object data = GetMemberValue(treeViewItemData, "data");
		if (data == null) return null;

		string name = GetMemberValue(data, "Name") as string ?? "<Unnamed>";
		object sizeObj = GetMemberValue(data, "TotalSize");
		var (committed, resident) = ReadMemorySize(sizeObj);

		object sourceObj = GetMemberValue(data, "Source");
		string sourceKind = "None";
		long sourceIndex = -1;
		if (sourceObj != null)
		{
			object idObj = GetMemberValue(sourceObj, "Id");
			object idxObj = GetMemberValue(sourceObj, "Index");
			if (idObj != null) sourceKind = idObj.ToString();
			if (idxObj != null) sourceIndex = Convert.ToInt64(idxObj);
		}

		bool unreliable = GetMemberValue(data, "Unreliable") is bool u && u;
		int origChildCount = GetMemberValue(data, "ChildCount") is int cc ? cc : 0;

		string statusName = "None";
		if (statusComp != null && getStatusMethod != null && sourceObj != null && sourceKind != "None")
		{
			try
			{
				object st = getStatusMethod.Invoke(statusComp, new[] { sourceObj });
				if (st != null) statusName = st.ToString();
			}
			catch { }
		}

		// Fallback for collapsed summary rows (Reserved / Untracked / VM) where Source is None
		if (statusName == "None")
		{
			object warnInfo = GetMemberValue(data, "WarningInfo");
			if (warnInfo != null)
			{
				string wiStatus = TryReadWarningInfoStatus(warnInfo);
				if (!string.IsNullOrEmpty(wiStatus)) statusName = wiStatus;
			}
		}

		bool hasChildren = GetMemberValue(treeViewItemData, "hasChildren") is bool hc && hc;
		bool isLeaf = !hasChildren;
		bool isLeaked = IsLeakedStatusName(statusName);

		var node = new ExtractedNode
		{
			name = name,
			committedBytes = committed,
			residentBytes = resident,
			sourceKind = sourceKind,
			sourceIndex = sourceIndex,
			status = statusName,
			isLeaked = isLeaked,
			unreliable = unreliable,
			originalChildCount = origChildCount
		};

		if (isLeaf && isLeaked)
		{
			node.leakedDescendantCount = 1;
			node.leakedDescendantBytes = committed;
			report.totalLeakedItemCount++;
			report.totalLeakedAllocatedBytes += committed;
			report.totalLeakedResidentBytes += resident;

			if (report.leakedByStatus.TryGetValue(statusName, out var prev))
				report.leakedByStatus[statusName] = (prev.count + 1, prev.committed + committed, prev.resident + resident);
			else
				report.leakedByStatus[statusName] = (1, committed, resident);

			if (pathResolver != null && pathsCollected < _opts.maxPathsPerSnapshot && sourceObj != null && sourceKind != "None")
			{
				string sampleKey = $"{parentGroupName}|{statusName}";
				if (sampledPathKeys.Add(sampleKey))
				{
					List<string> path = pathResolver.TryGetShortestPath(sourceObj);
					if (path != null && path.Count > 0)
					{
						node.samplePathToRoot = path;
						pathsCollected++;
					}
				}
			}
		}

		if (hasChildren)
		{
			object childrenObj = GetMemberValue(treeViewItemData, "children");
			if (childrenObj is IEnumerable childEnum)
			{
				foreach (object childObj in childEnum)
				{
					ExtractedNode childNode = ExtractTreeNodeRecursive(
						childObj,
						depth + 1,
						name,
						statusComp,
						getStatusMethod,
						pathResolver,
						sampledPathKeys,
						ref pathsCollected,
						report);

					if (childNode != null)
					{
						node.children.Add(childNode);
						node.leakedDescendantCount += childNode.leakedDescendantCount;
						node.leakedDescendantBytes += childNode.leakedDescendantBytes;
					}
				}
			}

			if (node.originalChildCount == 0)
				node.originalChildCount = node.children.Count;
		}

		return node;
	}

	private List<ExtractedNode> FilterAndTrimTree(List<ExtractedNode> nodes, int depth)
	{
		if (nodes == null || nodes.Count == 0) return new List<ExtractedNode>();

		ulong minBytes = (ulong)Math.Max(0d, Math.Round(_opts.minItemSizeKB * 1024d));
		var kept = new List<ExtractedNode>();

		foreach (ExtractedNode node in nodes)
		{
			bool isLeaf = node.children.Count == 0;

			if (_opts.onlyLeaked && !node.isLeaked && node.leakedDescendantCount == 0)
				continue;

			if (_opts.hideZeroByteItems && node.committedBytes == 0 && node.residentBytes == 0 && node.leakedDescendantBytes == 0)
				continue;

			if (isLeaf && !_opts.includeIndividualInstances && depth >= 2)
				continue;

			if (isLeaf && minBytes > 0 && node.committedBytes < minBytes && !node.isLeaked)
				continue;

			var copy = new ExtractedNode
			{
				name = node.name,
				committedBytes = _opts.onlyLeaked && !isLeaf ? node.leakedDescendantBytes : node.committedBytes,
				residentBytes = node.residentBytes,
				sourceKind = node.sourceKind,
				sourceIndex = node.sourceIndex,
				status = node.status,
				isLeaked = node.isLeaked,
				unreliable = node.unreliable,
				originalChildCount = _opts.onlyLeaked && !isLeaf ? node.leakedDescendantCount : node.originalChildCount,
				leakedDescendantCount = node.leakedDescendantCount,
				leakedDescendantBytes = node.leakedDescendantBytes,
				samplePathToRoot = node.samplePathToRoot
			};

			if (!isLeaf && depth + 1 < _opts.maxTreeDepth)
			{
				copy.children = FilterAndTrimTree(node.children, depth + 1);
			}

			// Bubble up one sample path-to-root onto the group if leaves were hidden or truncated
			if (!isLeaf && copy.samplePathToRoot == null)
			{
				bool anyKeptChildHasPath = copy.children.Any(c => c.samplePathToRoot != null && c.samplePathToRoot.Count > 0);
				if (!anyKeptChildHasPath)
				{
					var withPath = node.children.FirstOrDefault(c => c.samplePathToRoot != null && c.samplePathToRoot.Count > 0);
					if (withPath != null) copy.samplePathToRoot = withPath.samplePathToRoot;
				}
			}

			kept.Add(copy);
		}

		// Sort largest first, then cap to maxItemsPerGroup (always keep all depth-0 categories)
		kept.Sort((a, b) => b.committedBytes.CompareTo(a.committedBytes));
		if (depth > 0 && kept.Count > _opts.maxItemsPerGroup)
		{
			int omittedCount = kept.Count - _opts.maxItemsPerGroup;
			ulong omittedBytes = 0;
			for (int i = _opts.maxItemsPerGroup; i < kept.Count; i++)
				omittedBytes += kept[i].committedBytes;

			kept.RemoveRange(_opts.maxItemsPerGroup, omittedCount);
			kept.Add(new ExtractedNode
			{
				name = $"... ({omittedCount} smaller item(s) omitted)",
				committedBytes = omittedBytes,
				status = "Truncated"
			});
		}

		return kept;
	}

	private static bool IsLeakedStatusName(string statusName)
	{
		if (string.IsNullOrEmpty(statusName) || statusName == "None") return false;
		return statusName.IndexOf("Leaked", StringComparison.OrdinalIgnoreCase) >= 0
			|| statusName.IndexOf("BrokenScript", StringComparison.OrdinalIgnoreCase) >= 0;
	}

	private static string TryReadWarningInfoStatus(object warnInfo)
	{
		try
		{
			object single = GetMemberValue(warnInfo, "Status") ?? GetMemberValue(warnInfo, "SingleStatus");
			if (single != null)
			{
				string s = single.ToString();
				if (!string.IsNullOrEmpty(s) && s != "None") return s;
			}
		}
		catch { }
		return null;
	}

	private static bool IsPointerAddressLeafName(string name)
	{
		if (string.IsNullOrEmpty(name)) return false;
		return name.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
			|| name.StartsWith("[0x", StringComparison.OrdinalIgnoreCase);
	}

	// OPTIONAL SHORTEST PATH TO ROOT RESOLVER -> USING CachedSnapshot.RootAndImpactInfo + SourceIndex.GetName(CachedSnapshot)
	private sealed class PathToRootResolver
	{
		private readonly object _snapshot;
		private readonly Type _sourceIndexType;
		private readonly MethodInfo _sourceGetNameMethod;
		private readonly object _finderInstance;
		private readonly MethodInfo _findMethod;

		public PathToRootResolver(Assembly asm, object cachedSnapshot, Type sourceIndexType)
		{
			_snapshot = cachedSnapshot;
			_sourceIndexType = sourceIndexType;
			if (sourceIndexType == null) return;

			const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

			// Exact instance method on CachedSnapshot.SourceIndex: public string GetName(CachedSnapshot snapshot)
			_sourceGetNameMethod = sourceIndexType.GetMethod("GetName", flags, null, new[] { cachedSnapshot.GetType() }, null);

			// 1. Prefer CachedSnapshot.RootAndImpactInfo (populated by PostProcess)
			object rootAndImpact = GetMemberValue(cachedSnapshot, "RootAndImpactInfo");
			if (rootAndImpact != null && TryBindPathMethod(rootAndImpact.GetType(), rootAndImpact, sourceIndexType, out _findMethod))
			{
				_finderInstance = rootAndImpact;
				return;
			}

			// 2. Fallback: scan PathToRoot / PathsToRoot helper types in Unity.MemoryProfiler.Editor
			foreach (Type ct in asm.GetTypes())
			{
				if (ct.Name.IndexOf("PathToRoot", StringComparison.OrdinalIgnoreCase) < 0 &&
					ct.Name.IndexOf("PathsToRoot", StringComparison.OrdinalIgnoreCase) < 0)
					continue;

				if (TryBindPathMethod(ct, null, sourceIndexType, out MethodInfo staticMethod) && staticMethod.IsStatic)
				{
					_findMethod = staticMethod;
					return;
				}
			}
		}

		private static bool TryBindPathMethod(Type targetType, object instance, Type sourceIndexType, out MethodInfo found)
		{
			const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
			found = targetType.GetMethods(flags).FirstOrDefault(mi =>
			{
				if (instance == null && !mi.IsStatic) return false;
				if (mi.Name.IndexOf("ShortestPath", StringComparison.OrdinalIgnoreCase) < 0 &&
					mi.Name.IndexOf("PathToRoot", StringComparison.OrdinalIgnoreCase) < 0 &&
					mi.Name.IndexOf("GetPath", StringComparison.OrdinalIgnoreCase) < 0)
					return false;

				ParameterInfo[] ps = mi.GetParameters();
				return ps.Any(p =>
				{
					Type pt = p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType;
					return pt == sourceIndexType;
				});
			});
			return found != null;
		}

		public List<string> TryGetShortestPath(object sourceIndexObj)
		{
			if (_findMethod == null || sourceIndexObj == null) return null;
			try
			{
				ParameterInfo[] ps = _findMethod.GetParameters();
				object[] args = new object[ps.Length];
				int listParamIndex = -1;

				for (int i = 0; i < ps.Length; i++)
				{
					Type pt = ps[i].ParameterType.IsByRef ? ps[i].ParameterType.GetElementType() : ps[i].ParameterType;
					if (pt == _sourceIndexType)
					{
						args[i] = sourceIndexObj;
					}
					else if (pt != null && pt.IsInstanceOfType(_snapshot))
					{
						args[i] = _snapshot;
					}
					else if (pt != null && pt.IsGenericType && pt.GetGenericTypeDefinition() == typeof(List<>))
					{
						args[i] = Activator.CreateInstance(pt);
						listParamIndex = i;
					}
					else if (ps[i].HasDefaultValue)
					{
						args[i] = ps[i].DefaultValue;
					}
					else
					{
						args[i] = pt != null && pt.IsValueType ? Activator.CreateInstance(pt) : null;
					}
				}

				object result = _findMethod.Invoke(_finderInstance, args);
				IEnumerable seq = result as IEnumerable ?? (listParamIndex >= 0 ? args[listParamIndex] as IEnumerable : null);
				if (seq == null) return null;

				var chain = new List<string>();
				int limit = 0;
				foreach (object step in seq)
				{
					if (step == null || limit++ > 20) break;
					string label = FormatStep(step);
					if (!string.IsNullOrEmpty(label)) chain.Add(label);
				}
				return chain.Count > 0 ? chain : null;
			}
			catch
			{
				return null;
			}
		}

		private string FormatStep(object step)
		{
			if (step is string s) return s;

			if (_sourceGetNameMethod != null && _sourceIndexType.IsInstanceOfType(step))
			{
				try
				{
					string name = _sourceGetNameMethod.Invoke(step, new[] { _snapshot }) as string;
					object idObj = GetMemberValue(step, "Id");
					if (!string.IsNullOrEmpty(name))
						return idObj != null ? $"[{idObj}] {name}" : name;
				}
				catch { }
			}

			object stepSource = GetMemberValue(step, "Source") ?? GetMemberValue(step, "SourceIndex");
			if (stepSource != null && _sourceIndexType.IsInstanceOfType(stepSource) && _sourceGetNameMethod != null)
			{
				try
				{
					string name = _sourceGetNameMethod.Invoke(stepSource, new[] { _snapshot }) as string;
					object idObj = GetMemberValue(stepSource, "Id");
					if (!string.IsNullOrEmpty(name))
						return idObj != null ? $"[{idObj}] {name}" : name;
				}
				catch { }
			}

			object label = GetMemberValue(step, "Name") ?? GetMemberValue(step, "DisplayName");
			return label != null ? label.ToString() : step.ToString();
		}
	}

	// JSON SERIALIZATION (ZERO EXTERNAL DEPENDENCIES)
	private static string SerializeSingleReportToJson(SnapshotReport r, ExportOptions opts)
	{
		var jw = new SimpleJsonWriter(opts.prettyPrint);
		jw.BeginObject();

		jw.WriteKeyValue("schemaVersion", 1);
		jw.WriteKeyValue("mode", opts.onlyLeaked ? "single_leaked_only" : "single_full");
		jw.WriteKeyValue("snapshotName", r.snapshotName);
		jw.WriteKeyValue("filePath", r.filePath);
		jw.WriteKeyValue("snapFileSizeBytes", r.fileSizeBytes);
		jw.WriteKeyValue("snapFileSize", FormatBytes((ulong)Math.Max(0, r.fileSizeBytes)));
		if (!string.IsNullOrEmpty(r.capturedAtUtc))
			jw.WriteKeyValue("capturedAtUtc", r.capturedAtUtc);
		jw.WriteKeyValue("exportedAtUtc", r.exportedAtUtc);
		jw.WriteKeyValue("unityVersion", r.unityVersion);
		jw.WriteKeyValue("memoryProfilerVersion", r.memoryProfilerPackageVersion);
		if (!string.IsNullOrEmpty(r.platform))
			jw.WriteKeyValue("platform", r.platform);

		jw.WriteKey("summary");
		jw.BeginObject();
		jw.WriteKeyValue("totalAllocatedBytes", r.totalAllocatedBytes);
		jw.WriteKeyValue("totalAllocated", FormatBytes(r.totalAllocatedBytes));
		jw.WriteKeyValue("totalResidentBytes", r.totalResidentBytes);
		jw.WriteKeyValue("totalResident", FormatBytes(r.totalResidentBytes));
		jw.WriteKeyValue("totalLeakedAllocatedBytes", r.totalLeakedAllocatedBytes);
		jw.WriteKeyValue("totalLeakedAllocated", FormatBytes(r.totalLeakedAllocatedBytes));
		jw.WriteKeyValue("totalLeakedResidentBytes", r.totalLeakedResidentBytes);
		jw.WriteKeyValue("totalLeakedItemCount", r.totalLeakedItemCount);

		jw.WriteKey("topCategories");
		jw.BeginObject();
		foreach (var kvp in r.topCategories.OrderByDescending(k => k.Value.committed))
		{
			jw.WriteKey(kvp.Key);
			jw.BeginObject();
			jw.WriteKeyValue("allocatedBytes", kvp.Value.committed);
			jw.WriteKeyValue("allocated", FormatBytes(kvp.Value.committed));
			jw.WriteKeyValue("residentBytes", kvp.Value.resident);
			jw.WriteKeyValue("resident", FormatBytes(kvp.Value.resident));
			jw.EndObject();
		}
		jw.EndObject();

		jw.WriteKey("leakedByStatus");
		jw.BeginObject();
		foreach (var kvp in r.leakedByStatus.OrderByDescending(k => k.Value.committed))
		{
			jw.WriteKey(kvp.Key);
			jw.BeginObject();
			jw.WriteKeyValue("count", kvp.Value.count);
			jw.WriteKeyValue("allocatedBytes", kvp.Value.committed);
			jw.WriteKeyValue("allocated", FormatBytes(kvp.Value.committed));
			jw.WriteKeyValue("residentBytes", kvp.Value.resident);
			jw.EndObject();
		}
		jw.EndObject();
		jw.EndObject(); // summary

		if (r.tree != null && r.tree.Count > 0)
		{
			jw.WriteKey("breakdown");
			jw.BeginArray();
			foreach (ExtractedNode node in r.tree)
				WriteNodeJson(jw, node);
			jw.EndArray();
		}

		jw.EndObject();
		return jw.ToString();
	}

	private static string SerializeComparisonToJson(SnapshotReport a, SnapshotReport b, ExportOptions opts)
	{
		var jw = new SimpleJsonWriter(opts.prettyPrint);
		jw.BeginObject();

		jw.WriteKeyValue("schemaVersion", 1);
		jw.WriteKeyValue("mode", opts.onlyLeaked ? "compare_leaked_only" : "compare_full");
		jw.WriteKeyValue("baseSnapshotA", a.snapshotName);
		jw.WriteKeyValue("comparedSnapshotB", b.snapshotName);
		jw.WriteKeyValue("exportedAtUtc", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
		jw.WriteKeyValue("memoryProfilerVersion", b.memoryProfilerPackageVersion);

		long allocDelta = (long)b.totalAllocatedBytes - (long)a.totalAllocatedBytes;
		long resDelta = (long)b.totalResidentBytes - (long)a.totalResidentBytes;
		long leakDelta = (long)b.totalLeakedAllocatedBytes - (long)a.totalLeakedAllocatedBytes;
		int leakCountDelta = b.totalLeakedItemCount - a.totalLeakedItemCount;

		jw.WriteKey("deltaSummary");
		jw.BeginObject();
		jw.WriteKeyValue("allocatedA", FormatBytes(a.totalAllocatedBytes));
		jw.WriteKeyValue("allocatedB", FormatBytes(b.totalAllocatedBytes));
		jw.WriteKeyValue("allocatedDeltaBytes", allocDelta);
		jw.WriteKeyValue("allocatedDelta", FormatSignedBytes(allocDelta));
		jw.WriteKeyValue("residentA", FormatBytes(a.totalResidentBytes));
		jw.WriteKeyValue("residentB", FormatBytes(b.totalResidentBytes));
		jw.WriteKeyValue("residentDeltaBytes", resDelta);
		jw.WriteKeyValue("residentDelta", FormatSignedBytes(resDelta));
		jw.WriteKeyValue("leakedA", FormatBytes(a.totalLeakedAllocatedBytes));
		jw.WriteKeyValue("leakedB", FormatBytes(b.totalLeakedAllocatedBytes));
		jw.WriteKeyValue("leakedDeltaBytes", leakDelta);
		jw.WriteKeyValue("leakedDelta", FormatSignedBytes(leakDelta));
		jw.WriteKeyValue("leakedCountA", a.totalLeakedItemCount);
		jw.WriteKeyValue("leakedCountB", b.totalLeakedItemCount);
		jw.WriteKeyValue("leakedCountDelta", leakCountDelta);
		jw.EndObject();

		// Per-status leak deltas
		var allLeakStatuses = new HashSet<string>(a.leakedByStatus.Keys);
		allLeakStatuses.UnionWith(b.leakedByStatus.Keys);
		jw.WriteKey("leakedByStatusDeltas");
		jw.BeginObject();
		foreach (string st in allLeakStatuses.OrderBy(s => s, StringComparer.Ordinal))
		{
			var sa = a.leakedByStatus.TryGetValue(st, out var va) ? va : (0, 0UL, 0UL);
			var sb = b.leakedByStatus.TryGetValue(st, out var vb) ? vb : (0, 0UL, 0UL);
			long diffBytes = (long)sb.Item2 - (long)sa.Item2;
			jw.WriteKey(st);
			jw.BeginObject();
			jw.WriteKeyValue("countA", sa.Item1);
			jw.WriteKeyValue("countB", sb.Item1);
			jw.WriteKeyValue("countDelta", sb.Item1 - sa.Item1);
			jw.WriteKeyValue("sizeA", FormatBytes(sa.Item2));
			jw.WriteKeyValue("sizeB", FormatBytes(sb.Item2));
			jw.WriteKeyValue("deltaBytes", diffBytes);
			jw.WriteKeyValue("delta", FormatSignedBytes(diffBytes));
			jw.EndObject();
		}
		jw.EndObject();

		var allCats = new HashSet<string>(a.topCategories.Keys);
		allCats.UnionWith(b.topCategories.Keys);
		jw.WriteKey("topCategoryDeltas");
		jw.BeginArray();
		foreach (string cat in allCats.OrderByDescending(c =>
		{
			ulong ca = a.topCategories.TryGetValue(c, out var va) ? va.committed : 0;
			ulong cb = b.topCategories.TryGetValue(c, out var vb) ? vb.committed : 0;
			return Math.Abs((long)cb - (long)ca);
		}))
		{
			ulong ca = a.topCategories.TryGetValue(cat, out var va) ? va.committed : 0;
			ulong cb = b.topCategories.TryGetValue(cat, out var vb) ? vb.committed : 0;
			long diff = (long)cb - (long)ca;
			jw.BeginObject();
			jw.WriteKeyValue("category", cat);
			jw.WriteKeyValue("sizeA", FormatBytes(ca));
			jw.WriteKeyValue("sizeB", FormatBytes(cb));
			jw.WriteKeyValue("deltaBytes", diff);
			jw.WriteKeyValue("delta", FormatSignedBytes(diff));
			jw.EndObject();
		}
		jw.EndArray();

		var mapA = new Dictionary<string, (ulong bytes, int count, string status)>();
		var mapB = new Dictionary<string, (ulong bytes, int count, string status)>();
		CollectPathStats(a.tree, "", 0, mapA);
		CollectPathStats(b.tree, "", 0, mapB);

		var allKeys = new HashSet<string>(mapA.Keys);
		allKeys.UnionWith(mapB.Keys);

		var diffRows = new List<(string path, ulong bytesA, ulong bytesB, long delta, int countA, int countB, string status)>();
		foreach (string k in allKeys)
		{
			var va = mapA.TryGetValue(k, out var ta) ? ta : (0UL, 0, "");
			var vb = mapB.TryGetValue(k, out var tb) ? tb : (0UL, 0, "");
			long delta = (long)vb.Item1 - (long)va.Item1;
			int countDelta = vb.Item2 - va.Item2;
			if (delta == 0 && countDelta == 0) continue;
			diffRows.Add((k, va.Item1, vb.Item1, delta, va.Item2, vb.Item2, !string.IsNullOrEmpty(vb.Item3) ? vb.Item3 : va.Item3));
		}

		diffRows.Sort((x, y) => Math.Abs(y.delta).CompareTo(Math.Abs(x.delta)));
		int maxDiffRows = Math.Max(opts.maxItemsPerGroup * 2, 60);

		jw.WriteKey("biggestChanges");
		jw.BeginArray();
		for (int i = 0; i < Math.Min(diffRows.Count, maxDiffRows); i++)
		{
			var row = diffRows[i];
			jw.BeginObject();
			jw.WriteKeyValue("path", row.path);
			if (!string.IsNullOrEmpty(row.status) && row.status != "None")
				jw.WriteKeyValue("status", row.status);
			jw.WriteKeyValue("sizeA", FormatBytes(row.bytesA));
			jw.WriteKeyValue("sizeB", FormatBytes(row.bytesB));
			jw.WriteKeyValue("deltaBytes", row.delta);
			jw.WriteKeyValue("delta", FormatSignedBytes(row.delta));
			jw.WriteKeyValue("countA", row.countA);
			jw.WriteKeyValue("countB", row.countB);
			jw.WriteKeyValue("countDelta", row.countB - row.countA);
			jw.EndObject();
		}
		jw.EndArray();

		jw.EndObject();
		return jw.ToString();
	}

	private static void CollectPathStats(List<ExtractedNode> nodes, string prefix, int depth, Dictionary<string, (ulong bytes, int count, string status)> map)
	{
		if (nodes == null || depth > 3) return;
		foreach (ExtractedNode n in nodes)
		{
			if (n.status == "Truncated") continue;
			// Skip transient memory-address leaves (0x...) in diffs; their parent type node captures the real net delta.
			if (depth >= 3 && IsPointerAddressLeafName(n.name)) continue;

			string path = string.IsNullOrEmpty(prefix) ? n.name : $"{prefix} / {n.name}";
			int count = n.originalChildCount > 0 ? n.originalChildCount : 1;
			if (depth >= 1)
			{
				if (map.TryGetValue(path, out var prev))
					map[path] = (prev.bytes + n.committedBytes, prev.count + count, prev.status);
				else
					map[path] = (n.committedBytes, count, n.status);
			}
			if (n.children != null && n.children.Count > 0)
				CollectPathStats(n.children, path, depth + 1, map);
		}
	}

	private static void WriteNodeJson(SimpleJsonWriter jw, ExtractedNode n)
	{
		jw.BeginObject();
		jw.WriteKeyValue("name", n.name);
		jw.WriteKeyValue("allocatedBytes", n.committedBytes);
		jw.WriteKeyValue("allocated", FormatBytes(n.committedBytes));
		if (n.residentBytes > 0)
		{
			jw.WriteKeyValue("residentBytes", n.residentBytes);
			jw.WriteKeyValue("resident", FormatBytes(n.residentBytes));
		}
		if (!string.IsNullOrEmpty(n.status) && n.status != "None")
			jw.WriteKeyValue("status", n.status);
		if (n.originalChildCount > 0)
			jw.WriteKeyValue("count", n.originalChildCount);
		if (n.leakedDescendantCount > 0 && n.children.Count > 0)
		{
			jw.WriteKeyValue("leakedCount", n.leakedDescendantCount);
			jw.WriteKeyValue("leakedAllocated", FormatBytes(n.leakedDescendantBytes));
		}
		if (n.samplePathToRoot != null && n.samplePathToRoot.Count > 0)
		{
			jw.WriteKey("samplePathToRoot");
			jw.BeginArray();
			foreach (string step in n.samplePathToRoot)
				jw.WriteStringValue(step);
			jw.EndArray();
		}
		if (n.children != null && n.children.Count > 0)
		{
			jw.WriteKey("children");
			jw.BeginArray();
			foreach (ExtractedNode child in n.children)
				WriteNodeJson(jw, child);
			jw.EndArray();
		}
		jw.EndObject();
	}

	// DIAGNOSTICS & REFLECTION HELPERS
	private static string BuildPackageApiDiagnosticReport()
	{
		var sb = new StringBuilder();
		Assembly asm = GetMemoryProfilerAssembly();
		sb.AppendLine("=== Unity.MemoryProfiler.Editor API Diagnostics ===");
		if (asm == null)
		{
			sb.AppendLine("Assembly NOT FOUND.");
			return sb.ToString();
		}

		sb.AppendLine($"Assembly: {asm.FullName}");
		sb.AppendLine($"Package Version: {GetMemoryProfilerPackageVersion(asm)}");
		string[] targetNames =
		{
			"FileReader",
			"CachedSnapshot",
			"SnapshotDataService",
			"MemoryProfilerSettings",
			"AllTrackedMemoryModelBuilder",
			"AllTrackedMemoryModel",
			"RootAndImpactInfo",
			"ObjectStatusComputation",
			"ObjectStatus"
		};

		const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
		foreach (Type t in asm.GetTypes().Where(t => targetNames.Contains(t.Name)))
		{
			sb.AppendLine($"\n--- {t.FullName} ---");
			if (t.IsEnum)
			{
				sb.AppendLine("  Enum values: " + string.Join(", ", Enum.GetNames(t)));
				continue;
			}
			foreach (ConstructorInfo c in t.GetConstructors(flags))
				sb.AppendLine($"  ctor({string.Join(", ", c.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}"))})");
			foreach (MethodInfo m in t.GetMethods(flags).Where(m => !m.IsSpecialName).Take(25))
				sb.AppendLine($"  {(m.IsStatic ? "static " : "")}{m.ReturnType.Name} {m.Name}({string.Join(", ", m.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}"))})");
		}
		return sb.ToString();
	}

	private static (ulong committed, ulong resident) ReadMemorySize(object memorySizeObj)
	{
		if (memorySizeObj == null) return (0, 0);
		ulong committed = 0;
		ulong resident = 0;
		object cObj = GetMemberValue(memorySizeObj, "Committed");
		object rObj = GetMemberValue(memorySizeObj, "Resident");
		if (cObj != null) committed = Convert.ToUInt64(cObj);
		if (rObj != null) resident = Convert.ToUInt64(rObj);
		return (committed, resident);
	}

	private static object GetMemberValue(object instance, string memberName)
	{
		if (instance == null) return null;
		const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
		Type t = instance.GetType();
		while (t != null)
		{
			PropertyInfo prop = t.GetProperty(memberName, flags | BindingFlags.DeclaredOnly);
			if (prop != null && prop.GetIndexParameters().Length == 0)
				return prop.GetValue(instance);

			FieldInfo field = t.GetField(memberName, flags | BindingFlags.DeclaredOnly);
			if (field != null)
				return field.GetValue(instance);

			t = t.BaseType;
		}
		return null;
	}

	private static string SanitizeFileName(string name)
	{
		if (string.IsNullOrEmpty(name)) return "snapshot";
		char[] invalid = Path.GetInvalidFileNameChars();
		var sb = new StringBuilder(name.Length);
		foreach (char c in name)
			sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
		return sb.ToString();
	}

	private static string FormatBytes(ulong bytes)
	{
		if (bytes >= 1024UL * 1024UL * 1024UL)
			return $"{bytes / (1024d * 1024d * 1024d):0.00} GB";
		if (bytes >= 1024UL * 1024UL)
			return $"{bytes / (1024d * 1024d):0.0} MB";
		if (bytes >= 1024UL)
			return $"{bytes / 1024d:0.0} KB";
		return $"{bytes} B";
	}

	private static string FormatSignedBytes(long delta)
	{
		string sign = delta > 0 ? "+" : (delta < 0 ? "-" : "");
		ulong mag = delta == long.MinValue ? (ulong)long.MaxValue + 1UL : (ulong)Math.Abs(delta);
		return $"{sign}{FormatBytes(mag)}";
	}

	// MINIMAL ZERO-DEPENDENCY JSON WRITER
	private sealed class SimpleJsonWriter
	{
		private readonly StringBuilder _sb = new(8192);
		private readonly Stack<bool> _hasItems = new();
		private readonly bool _pretty;
		private int _indent;

		public SimpleJsonWriter(bool pretty) => _pretty = pretty;

		public void BeginObject()
		{
			BeforeValue();
			_sb.Append('{');
			_hasItems.Push(false);
			_indent++;
		}

		public void EndObject()
		{
			bool hadItems = _hasItems.Pop();
			_indent--;
			if (_pretty && hadItems) AppendNewLine();
			_sb.Append('}');
		}

		public void BeginArray()
		{
			BeforeValue();
			_sb.Append('[');
			_hasItems.Push(false);
			_indent++;
		}

		public void EndArray()
		{
			bool hadItems = _hasItems.Pop();
			_indent--;
			if (_pretty && hadItems) AppendNewLine();
			_sb.Append(']');
		}

		public void WriteKey(string key)
		{
			if (_hasItems.Count > 0)
			{
				if (_hasItems.Peek()) _sb.Append(',');
				else { _hasItems.Pop(); _hasItems.Push(true); }
			}
			if (_pretty) AppendNewLine();
			WriteEscapedString(key);
			_sb.Append(_pretty ? ": " : ":");
		}

		public void WriteKeyValue(string key, string value)
		{
			WriteKey(key);
			if (value == null) _sb.Append("null");
			else WriteEscapedString(value);
		}

		public void WriteKeyValue(string key, ulong value)
		{
			WriteKey(key);
			_sb.Append(value.ToString(CultureInfo.InvariantCulture));
		}

		public void WriteKeyValue(string key, long value)
		{
			WriteKey(key);
			_sb.Append(value.ToString(CultureInfo.InvariantCulture));
		}

		public void WriteKeyValue(string key, int value)
		{
			WriteKey(key);
			_sb.Append(value.ToString(CultureInfo.InvariantCulture));
		}

		public void WriteStringValue(string value)
		{
			BeforeValue();
			if (value == null) _sb.Append("null");
			else WriteEscapedString(value);
		}

		private void BeforeValue()
		{
			if (_hasItems.Count == 0) return;
			// Only emit comma/newline when writing array elements (keys already handled object commas)
			if ((_sb.Length > 0 && _sb[_sb.Length - 1] == ':') || (_sb.Length > 1 && _sb[_sb.Length - 2] == ':' && _sb[_sb.Length - 1] == ' '))
				return;

			if (_hasItems.Peek()) _sb.Append(',');
			else { _hasItems.Pop(); _hasItems.Push(true); }
			if (_pretty) AppendNewLine();
		}

		private void AppendNewLine()
		{
			_sb.Append('\n');
			for (int i = 0; i < _indent; i++) _sb.Append("  ");
		}

		private void WriteEscapedString(string s)
		{
			_sb.Append('"');
			for (int i = 0; i < s.Length; i++)
			{
				char c = s[i];
				switch (c)
				{
					case '"': _sb.Append("\\\""); break;
					case '\\': _sb.Append("\\\\"); break;
					case '\b': _sb.Append("\\b"); break;
					case '\f': _sb.Append("\\f"); break;
					case '\n': _sb.Append("\\n"); break;
					case '\r': _sb.Append("\\r"); break;
					case '\t': _sb.Append("\\t"); break;
					default:
						if (c < 0x20)
							_sb.AppendFormat(CultureInfo.InvariantCulture, "\\u{0:x4}", (int)c);
						else
							_sb.Append(c);
						break;
				}
			}
			_sb.Append('"');
		}

		public override string ToString() => _sb.ToString();
	}
}
#endif
