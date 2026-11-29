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
			Mesh scanMesh = scanFilter != null ? scanFilter.sharedMesh : null;
			if (scanMesh == null) return;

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

			if (gingivaMat != null)
			{
				scan.SetBaseMaterialOverride(gingivaMat);
			}

			// Build double-sided gingiva grab mesh + all extracted tooth meshes on the main thread
			// so every PhysX MeshCollider (including hollow-back grabbing) bakes in one parallel batch.
			Mesh doubleSidedGrabMesh = backupStore.PrepareDoubleSidedGrabMesh(
				scan,
				batch.remainingGingivaVertices,
				batch.remainingGingivaTriangles);
			bool hasDoubleSidedGrabMesh = doubleSidedGrabMesh != null;
			int toothBakeStartIdx = hasDoubleSidedGrabMesh ? 2 : 1;

			bool capBottoms = Config.Instance != null && Config.Instance.capExtractedToothBottoms;
			int toothCount = batch.extractedTeeth.Count;
			Mesh[] toothMeshes = new Mesh[toothCount];
			Mesh[] toothColliderMeshes = new Mesh[toothCount];
			EntityId[] meshIdsToBake = new EntityId[toothBakeStartIdx + toothCount];
			meshIdsToBake[0] = scanMesh.GetEntityId();
			if (hasDoubleSidedGrabMesh)
			{
				meshIdsToBake[1] = doubleSidedGrabMesh.GetEntityId();
			}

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

				if (data.normals != null && data.normals.Length == data.vertices.Length)
					toothMesh.SetNormals(data.normals);
				else
					toothMesh.RecalculateNormals();

				toothMesh.RecalculateBounds();
				toothMeshes[i] = toothMesh;

				// Un-capped teeth are hollow crowns whose interior triangles face outward;
				// build a collision-only double-sided mesh so they can be grabbed from the open bottom too.
				Mesh colliderMesh = !capBottoms
					? BuildDoubleSidedCollisionMesh($"Tooth_{data.fdiNumber}_DoubleSidedCollision", data.vertices, data.triangles) ?? toothMesh
					: toothMesh;
				toothColliderMeshes[i] = colliderMesh;
				meshIdsToBake[toothBakeStartIdx + i] = colliderMesh.GetEntityId();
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
			if (raycastCol != null)
			{
				// Force PhysX rebind when mutating the same sharedMesh instance in place
				raycastCol.sharedMesh = null;
				raycastCol.sharedMesh = scanMesh;
			}

			backupStore.SetScanTightMeshGrabCollider(scan, true);

			Material defaultToothMaterial = resources.ResolveSegmentedToothNormalMaterial(backupDoubleSidedMat);
			XRGrabInteractable scanGrab = scan.GetComponent<XRGrabInteractable>();
			int grabLayer = LayerMask.NameToLayer("ScanGrab");
			if (grabLayer < 0) grabLayer = scan.gameObject.layer;

			for (int i = 0; i < toothCount; i++)
			{
				ExtractedToothMeshData data = batch.extractedTeeth[i];
				Mesh toothMesh = toothMeshes[i];
				Mesh toothColliderMesh = toothColliderMeshes[i];

				ToothData record = scan.TeethData[data.fdiNumber];
				record.ClearSegmentedMesh();

				GameObject toothObj = new($"Tooth_{data.fdiNumber}");
				toothObj.transform.SetParent(scan.transform, false);
				toothObj.transform.SetLocalPositionAndRotation(data.localCentroid, Quaternion.identity);
				toothObj.transform.localScale = Vector3.one;
				toothObj.layer = grabLayer;

				// Add MeshCollider before assigning MeshFilter.sharedMesh so Unity doesn't auto-bind
				// and synchronously bake the unbaked visual toothMesh on the main thread.
				MeshCollider mc = toothObj.AddComponent<MeshCollider>();
				mc.convex = false;
				mc.sharedMesh = toothColliderMesh;

				MeshFilter mf = toothObj.AddComponent<MeshFilter>();
				mf.sharedMesh = toothMesh;

				MeshRenderer mr = toothObj.AddComponent<MeshRenderer>();
				mr.sharedMaterial = defaultToothMaterial;

				Rigidbody rb = toothObj.AddComponent<Rigidbody>();
				rb.isKinematic = true;
				rb.useGravity = false;

				// Disable around setup so XRInteractionManager registers the final collider/layer config cleanly once.
				// Disable snapToColliderVolume & ColliderVolume distance mode because extracted teeth use non-convex MeshColliders.
				XRGrabInteractable grab = toothObj.AddComponent<XRGrabInteractable>();
				grab.enabled = false;
				if (scanGrab != null)
				{
					grab.interactionLayers = scanGrab.interactionLayers;
				}
				grab.movementType = XRBaseInteractable.MovementType.Instantaneous;
				grab.useDynamicAttach = true;
				grab.snapToColliderVolume = false;
				grab.distanceCalculationMode = XRBaseInteractable.DistanceCalculationMode.ColliderPosition;
				grab.throwOnDetach = false;
				grab.retainTransformParent = true;
				grab.colliders.Clear();
				grab.colliders.Add(mc);
				grab.enabled = true;

				SegmentedToothController toothCtrl = toothObj.AddComponent<SegmentedToothController>();
				toothCtrl.Initialize(data.fdiNumber, data.localCentroid);

				record.segmentedToothObject = toothObj;
				record.status = ToothStatus.Segmented;
			}

			double spawnMs = swStep.Elapsed.TotalMilliseconds;
			swTotal.Stop();

			double gingivaBakeMs = bakeItemMs.Length > 0 ? bakeItemMs[0] : 0.0;
			double grabBakeMs = hasDoubleSidedGrabMesh && bakeItemMs.Length > 1 ? bakeItemMs[1] : 0.0;
			double maxToothBakeMs = 0.0;
			for (int i = toothBakeStartIdx; i < bakeItemMs.Length; i++)
			{
				if (bakeItemMs[i] > maxToothBakeMs) maxToothBakeMs = bakeItemMs[i];
			}

			Debug.Log(
				$"[SegPerf:Apply] '{scan.name}' ({toothCount} teeth) | MeshBuild={meshBuildMs:0.0}ms | " +
				$"BakeWall={bakeWallMs:0.0}ms (gingiva={gingivaBakeMs:0.0}ms, grab2S={grabBakeMs:0.0}ms, maxTooth={maxToothBakeMs:0.0}ms) | " +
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

		private static Mesh BuildDoubleSidedCollisionMesh(string meshName, Vector3[] vertices, int[] triangles)
		{
			if (vertices == null || triangles == null || triangles.Length < 3)
				return null;

			int srcLen = triangles.Length;
			int[] doubleTris = new int[srcLen * 2];
			Array.Copy(triangles, 0, doubleTris, 0, srcLen);
			for (int i = 0; i < srcLen; i += 3)
			{
				doubleTris[srcLen + i] = triangles[i];
				doubleTris[srcLen + i + 1] = triangles[i + 2];
				doubleTris[srcLen + i + 2] = triangles[i + 1];
			}

			Mesh colMesh = new()
			{
				name = meshName,
				indexFormat = vertices.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
			};
			colMesh.SetVertices(vertices);
			colMesh.SetTriangles(doubleTris, 0);
			colMesh.RecalculateBounds();
			return colMesh;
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
