using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace ScanModule.Segmentation
{
	/// <summary>
	/// Applies a computed SegmentationBatchResult to the Unity scene:
	/// updates the remaining gingiva mesh, builds & bakes all MeshColliders in parallel,
	/// spawns grabbable Tooth_XX GameObjects, highlights selected teeth, and optionally exports ML labels.
	/// </summary>
	public sealed class SegmentedMeshSceneApplier
	{
		[Serializable]
		private class MLGroundTruthExport
		{
			public string scanName;
			public int[] vertexFdiLabels;
		}

		public async Task ApplyBatchAsync(
			ScanController scan,
			SegmentationBatchResult batch,
			ScanMeshBackupStore backupStore,
			SegmentationVisualResources resources)
		{
			if (scan == null || backupStore == null || resources == null) return;

			var swTotal = System.Diagnostics.Stopwatch.StartNew();
			var swStep = System.Diagnostics.Stopwatch.StartNew();

			resources.EnsureInitialized();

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

			Material backupDoubleSidedMat = backupStore.GetDoubleSidedOriginalMaterial(scan);
			Material gingivaMat = resources.ResolveSegmentedGingivaMaterial(
				backupDoubleSidedMat,
				scanRenderer != null ? scanRenderer.sharedMaterial : null);

			if (scanRenderer != null && gingivaMat != null)
			{
				scanRenderer.sharedMaterial = gingivaMat;
			}

			// Build all extracted tooth meshes on the main thread first so we can bake all MeshColliders in parallel
			int toothCount = batch.extractedTeeth.Count;
			Mesh[] toothMeshes = new Mesh[toothCount];
			EntityId[] meshIdsToBake = new EntityId[1 + toothCount];
			meshIdsToBake[0] = scanMesh.GetEntityId();

			bool capBottoms = Config.Instance.capExtractedToothBottoms;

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

				if (!capBottoms && data.normals != null && data.normals.Length == data.vertices.Length)
					toothMesh.SetNormals(data.normals);
				else
					toothMesh.RecalculateNormals();

				toothMesh.RecalculateBounds();
				toothMeshes[i] = toothMesh;
				meshIdsToBake[1 + i] = toothMesh.GetEntityId();
			}

			double meshBuildMs = swStep.Elapsed.TotalMilliseconds;
			swStep.Restart();

			double[] bakeItemMs = new double[meshIdsToBake.Length];
			await Task.Run(() =>
			{
				Parallel.For(0, meshIdsToBake.Length, i =>
				{
					var itemSw = System.Diagnostics.Stopwatch.StartNew();
					Physics.BakeMesh(meshIdsToBake[i], false);
					itemSw.Stop();
					bakeItemMs[i] = itemSw.Elapsed.TotalMilliseconds;
				});
			});

			double bakeWallMs = swStep.Elapsed.TotalMilliseconds;
			swStep.Restart();

			MeshCollider raycastCol = ScanMeshBackupStore.GetScanRaycastCollider(scan);
			if (raycastCol != null) raycastCol.sharedMesh = scanMesh;

			backupStore.SetScanTightMeshGrabCollider(scan, true);

			Material defaultToothMaterial = resources.ResolveSegmentedToothNormalMaterial(backupDoubleSidedMat);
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
				mr.sharedMaterial = defaultToothMaterial;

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

				// Load-bearing XRIT quirk: toggle enabled so XRInteractionManager registers the newly added MeshCollider
				grab.enabled = false;
				grab.enabled = true;

				SegmentedToothController toothCtrl = toothObj.AddComponent<SegmentedToothController>();
				toothCtrl.Initialize(data.fdiNumber, data.localCentroid);

				record.segmentedToothObject = toothObj;
				record.status = ToothStatus.Segmented;
			}

			double spawnMs = swStep.Elapsed.TotalMilliseconds;
			swTotal.Stop();

			double gingivaBakeMs = bakeItemMs.Length > 0 ? bakeItemMs[0] : 0.0;
			double maxToothBakeMs = 0.0;
			for (int i = 1; i < bakeItemMs.Length; i++)
			{
				if (bakeItemMs[i] > maxToothBakeMs) maxToothBakeMs = bakeItemMs[i];
			}

			Debug.Log(
				$"[SegPerf:Apply] '{scan.name}' ({toothCount} teeth) | MeshBuild={meshBuildMs:0.0}ms | " +
				$"BakeWall={bakeWallMs:0.0}ms (gingiva={gingivaBakeMs:0.0}ms, maxTooth={maxToothBakeMs:0.0}ms) | " +
				$"Spawn+Colliders={spawnMs:0.0}ms | ApplyTotal={swTotal.Elapsed.TotalMilliseconds:0.0}ms");

			if (Config.Instance.exportMLTrainingLabels && batch.vertexFdiLabels != null)
			{
				await ExportGroundTruthLabelsAsync(scan.gameObject.name, batch.vertexFdiLabels);
			}
		}

		public void HighlightSelectedTooth(
			IReadOnlyList<ScanController> activeScans,
			int selectedFdi,
			ScanMeshBackupStore backupStore,
			SegmentationVisualResources resources)
		{
			if (activeScans == null || backupStore == null || resources == null) return;

			Material highlightMaterial = resources.ResolveSegmentedToothHighlightMaterial();

			for (int i = 0; i < activeScans.Count; i++)
			{
				ScanController scan = activeScans[i];
				if (scan == null) continue;

				Material normalMat = resources.ResolveSegmentedToothNormalMaterial(
					backupStore.GetDoubleSidedOriginalMaterial(scan));

				foreach (var kvp in scan.TeethData)
				{
					GameObject obj = kvp.Value.segmentedToothObject;
					if (obj != null && obj.TryGetComponent<MeshRenderer>(out var mr))
					{
						mr.sharedMaterial = (kvp.Key == selectedFdi) ? highlightMaterial : normalMat;
					}
				}
			}
		}

		private static async Task ExportGroundTruthLabelsAsync(string scanName, int[] labels)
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
}
