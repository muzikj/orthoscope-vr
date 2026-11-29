using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace ScanModule.Segmentation
{
	/// <summary>
	/// Owns per-scan intact mesh backups, initial wisdom-tooth setup, occlusal arch-up estimation,
	/// Stage 4 -> Stage 3 intact mesh restoration, and the XR tight-collider toggle.
	/// Disposes per-scan double-sided cloned materials cleanly on scan destruction and teardown.
	/// </summary>
	public sealed class ScanMeshBackupStore : IDisposable
	{
		private static readonly int[] WisdomTeethFDI = { 18, 28, 38, 48 };

		private sealed class OriginalScanBackup
		{
			public Vector3[] vertices;
			public int[] triangles;
			public Vector3[] normals;
			public Vector2[] uvs;
			public Color[] colors;
			public Material originalMaterial;
			public Material doubleSidedOriginalMaterial;
			public Vector3 archUpLocal;
			public MeshCollider tightGrabCollider;
			public Mesh doubleSidedGrabMesh;
			public XRBaseInteractable.MovementType originalMovementType;
			public bool hasSavedMovementType;
		}

		private readonly Dictionary<ScanController, OriginalScanBackup> _scanBackups = new();

		public void EnsureScanInitialized(ScanController scan)
		{
			if (scan == null) return;
			bool isFirstInit = scan.TeethData.Count == 0;
			if (isFirstInit)
				scan.InitializeTeethDictionary();

			foreach (int fdi in DentalAnatomyDatabase.UpperArchOrder)
				if (!scan.TeethData.ContainsKey(fdi)) scan.TeethData[fdi] = new ToothData { fdiNumber = fdi };
			foreach (int fdi in DentalAnatomyDatabase.LowerArchOrder)
				if (!scan.TeethData.ContainsKey(fdi)) scan.TeethData[fdi] = new ToothData { fdiNumber = fdi };

			// Default wisdom teeth (18, 28, 38, 48) to Missing so workflow starts on the 7th tooth (17 or 47)
			if (isFirstInit)
			{
				foreach (int wisdomFdi in WisdomTeethFDI)
				{
					if (scan.TeethData.TryGetValue(wisdomFdi, out ToothData wt) && wt.status == ToothStatus.Unmarked)
					{
						wt.status = ToothStatus.Missing;
					}
				}
			}

			if (!_scanBackups.ContainsKey(scan))
			{
				MeshFilter mf = scan.GetComponent<MeshFilter>();
				MeshRenderer mr = scan.GetComponent<MeshRenderer>();
				if (mf != null && mf.sharedMesh != null)
				{
					Mesh m = mf.sharedMesh;
					if (m.normals == null || m.normals.Length != m.vertexCount)
						m.RecalculateNormals();

					Vector3[] v = m.vertices;
					Vector3[] n = m.normals;
					Material trueOrigMat = (scan.modelTheme != null && scan.modelTheme.defaultMaterial != null)
						? scan.modelTheme.defaultMaterial
						: (mr != null ? mr.sharedMaterial : null);

					_scanBackups[scan] = new OriginalScanBackup
					{
						vertices = v,
						triangles = m.triangles,
						normals = n,
						uvs = m.uv,
						colors = m.colors,
						originalMaterial = trueOrigMat,
						doubleSidedOriginalMaterial = SegmentationVisualResources.CreateDoubleSidedMaterialClone(trueOrigMat),
						archUpLocal = ComputeTrueArchOcclusalUpLocal(scan, m, v, n)
					};
				}
			}
		}

		public bool TryGetIntactMeshSnapshot(ScanController scan, out ScanIntactMeshSnapshot snapshot)
		{
			if (scan != null && _scanBackups.TryGetValue(scan, out OriginalScanBackup backup))
			{
				snapshot = new ScanIntactMeshSnapshot(
					backup.vertices,
					backup.triangles,
					backup.normals,
					backup.uvs,
					backup.colors,
					backup.archUpLocal);
				return true;
			}

			snapshot = default;
			return false;
		}

		public bool TryGetBackupVertices(ScanController scan, out Vector3[] vertices)
		{
			if (scan != null && _scanBackups.TryGetValue(scan, out OriginalScanBackup backup) && backup.vertices != null)
			{
				vertices = backup.vertices;
				return true;
			}

			vertices = null;
			return false;
		}

		public Vector3 GetArchUpLocal(ScanController scan)
		{
			return (scan != null && _scanBackups.TryGetValue(scan, out OriginalScanBackup backup))
				? backup.archUpLocal
				: Vector3.up;
		}

		public Material GetDoubleSidedOriginalMaterial(ScanController scan)
		{
			return (scan != null && _scanBackups.TryGetValue(scan, out OriginalScanBackup backup))
				? backup.doubleSidedOriginalMaterial
				: null;
		}

		public static bool ScanHasAnySegmentedTeeth(ScanController scan)
		{
			if (scan == null) return false;
			foreach (var kvp in scan.TeethData)
				if (kvp.Value.IsSegmented) return true;
			return false;
		}

		public static MeshCollider GetScanRaycastCollider(ScanController scan)
		{
			if (scan == null) return null;
			Transform hitBox = scan.transform.Find("RaycastHitBox");
			if (hitBox != null && hitBox.TryGetComponent<MeshCollider>(out var col))
				return col;
			return scan.GetComponentInChildren<MeshCollider>();
		}

		/// <summary>
		/// Builds or updates a double-sided collision-only Mesh for the Stage 4 tight grab MeshCollider
		/// so VR Grab (G) works from both the front and the hollow underside of the remaining gingiva.
		/// Caller is responsible for baking the returned Mesh on a background thread before assigning it.
		/// </summary>
		public Mesh PrepareDoubleSidedGrabMesh(ScanController scan, Vector3[] vertices, int[] triangles)
		{
			if (scan == null || vertices == null || triangles == null || triangles.Length < 3)
				return null;
			if (!_scanBackups.TryGetValue(scan, out OriginalScanBackup backup))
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

			if (backup.doubleSidedGrabMesh == null)
			{
				backup.doubleSidedGrabMesh = new Mesh
				{
					name = $"{scan.name}_DoubleSidedGrabCollision"
				};
			}

			Mesh grabMesh = backup.doubleSidedGrabMesh;
			grabMesh.Clear();
			grabMesh.indexFormat = vertices.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
			grabMesh.SetVertices(vertices);
			grabMesh.SetTriangles(doubleTris, 0);
			grabMesh.RecalculateBounds();
			return grabMesh;
		}

		public void SetScanTightMeshGrabCollider(ScanController scan, bool useTightMeshCollider)
		{
			if (scan == null || !_scanBackups.TryGetValue(scan, out OriginalScanBackup backup)) return;

			BoxCollider boxCol = scan.GetComponent<BoxCollider>();
			XRGrabInteractable scanGrab = scan.GetComponent<XRGrabInteractable>();
			MeshFilter mf = scan.GetComponent<MeshFilter>();

			if (useTightMeshCollider)
			{
				if (boxCol != null) boxCol.enabled = false;

				if (backup.tightGrabCollider == null)
				{
					backup.tightGrabCollider = scan.gameObject.AddComponent<MeshCollider>();
					backup.tightGrabCollider.convex = false;
				}

				Mesh targetGrabMesh = backup.doubleSidedGrabMesh != null
					? backup.doubleSidedGrabMesh
					: (mf != null ? mf.sharedMesh : null);

				if (targetGrabMesh != null)
				{
					backup.tightGrabCollider.sharedMesh = null;
					backup.tightGrabCollider.sharedMesh = targetGrabMesh;
				}
				backup.tightGrabCollider.enabled = true;

				if (scanGrab != null)
				{
					if (!backup.hasSavedMovementType)
					{
						backup.originalMovementType = scanGrab.movementType;
						backup.hasSavedMovementType = true;
					}
					scanGrab.movementType = XRBaseInteractable.MovementType.Instantaneous;
					scanGrab.snapToColliderVolume = false;
					scanGrab.distanceCalculationMode = XRBaseInteractable.DistanceCalculationMode.ColliderPosition;

					// Disable BEFORE mutating colliders so XRInteractionManager unregisters old colliders cleanly
					bool wasEnabled = scanGrab.enabled;
					if (wasEnabled) scanGrab.enabled = false;

					scanGrab.colliders.Clear();
					scanGrab.colliders.Add(backup.tightGrabCollider);

					Transform baseChild = scan.transform.Find("Ortho_Upper_Final") ?? scan.transform.Find("Ortho_Lower_Final");
					if (baseChild != null && baseChild.TryGetComponent<Collider>(out var baseCol) && baseCol.enabled)
					{
						scanGrab.colliders.Add(baseCol);
					}

					if (wasEnabled) scanGrab.enabled = true;
				}
			}
			else
			{
				if (backup.tightGrabCollider != null)
				{
					backup.tightGrabCollider.enabled = false;
				}

				if (boxCol != null) boxCol.enabled = true;

				if (scanGrab != null)
				{
					if (backup.hasSavedMovementType)
					{
						scanGrab.movementType = backup.originalMovementType;
					}

					// Disable BEFORE mutating colliders so XRInteractionManager unregisters tightGrabCollider cleanly
					bool wasEnabled = scanGrab.enabled;
					if (wasEnabled) scanGrab.enabled = false;

					scanGrab.colliders.Clear();
					if (boxCol != null) scanGrab.colliders.Add(boxCol);

					if (wasEnabled) scanGrab.enabled = true;
				}
			}
		}

		public async Task RestoreIntactScanMeshAsync(ScanController scan)
		{
			if (scan == null || !_scanBackups.TryGetValue(scan, out OriginalScanBackup backup)) return;

			foreach (var kvp in scan.TeethData)
			{
				kvp.Value.ClearSegmentedMesh();
			}

			MeshFilter mf = scan.GetComponent<MeshFilter>();
			MeshRenderer mr = scan.GetComponent<MeshRenderer>();
			if (mf != null && mf.sharedMesh != null)
			{
				Mesh m = mf.sharedMesh;
				m.Clear();
				m.indexFormat = backup.vertices.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
				m.SetVertices(backup.vertices);
				if (backup.colors != null && backup.colors.Length == backup.vertices.Length)
					m.SetColors(backup.colors);
				if (backup.normals != null && backup.normals.Length == backup.vertices.Length)
					m.SetNormals(backup.normals);
				if (backup.uvs != null && backup.uvs.Length == backup.vertices.Length)
					m.SetUVs(0, backup.uvs);
				m.SetTriangles(backup.triangles, 0);
				m.RecalculateBounds();

				EntityId meshId = m.GetEntityId();
				await Task.Run(() => Physics.BakeMesh(meshId, false));
				MeshCollider col = GetScanRaycastCollider(scan);
				if (col != null)
				{
					// Force PhysX rebind when restoring the same sharedMesh instance in place
					col.sharedMesh = null;
					col.sharedMesh = m;
				}
			}

			ReleaseDoubleSidedGrabMesh(backup);

			scan.ClearBaseMaterialOverride();
			if (!scan.Selected && scan.modelTheme == null && mr != null && backup.originalMaterial != null)
			{
				mr.sharedMaterial = backup.originalMaterial;
			}
		}

		public void RemoveScan(ScanController scan)
		{
			if (scan == null) return;
			if (_scanBackups.TryGetValue(scan, out OriginalScanBackup backup))
			{
				ReleaseDoubleSidedGrabMesh(backup);
				if (backup.doubleSidedOriginalMaterial != null)
				{
					UnityEngine.Object.Destroy(backup.doubleSidedOriginalMaterial);
					backup.doubleSidedOriginalMaterial = null;
				}
				_scanBackups.Remove(scan);
			}
		}

		public void Dispose()
		{
			foreach (var kvp in _scanBackups)
			{
				ReleaseDoubleSidedGrabMesh(kvp.Value);
				if (kvp.Value.doubleSidedOriginalMaterial != null)
				{
					UnityEngine.Object.Destroy(kvp.Value.doubleSidedOriginalMaterial);
					kvp.Value.doubleSidedOriginalMaterial = null;
				}
			}
			_scanBackups.Clear();
		}

		private static void ReleaseDoubleSidedGrabMesh(OriginalScanBackup backup)
		{
			if (backup == null) return;
			if (backup.tightGrabCollider != null && backup.tightGrabCollider.sharedMesh == backup.doubleSidedGrabMesh)
			{
				backup.tightGrabCollider.sharedMesh = null;
			}
			if (backup.doubleSidedGrabMesh != null)
			{
				UnityEngine.Object.Destroy(backup.doubleSidedGrabMesh);
				backup.doubleSidedGrabMesh = null;
			}
		}

		private static Vector3 ComputeTrueArchOcclusalUpLocal(ScanController scan, Mesh mesh, Vector3[] verts, Vector3[] normals)
		{
			Vector3 normalSum = Vector3.zero;
			int step = Mathf.Max(1, normals.Length / 4000);
			for (int i = 0; i < normals.Length; i += step)
				normalSum += normals[i];

			Vector3 avgNormal = normalSum.normalized;
			if (avgNormal.sqrMagnitude < 1e-4f) avgNormal = Vector3.up;

			Transform baseChild = scan.transform.Find("Ortho_Upper_Final") ?? scan.transform.Find("Ortho_Lower_Final");
			if (baseChild != null && baseChild.TryGetComponent<MeshFilter>(out var baseMf) && baseMf.sharedMesh != null)
			{
				Vector3 baseToTeeth = mesh.bounds.center - baseMf.sharedMesh.bounds.center;
				if (baseToTeeth.sqrMagnitude > 1e-4f && Vector3.Dot(avgNormal, baseToTeeth) < 0f)
					avgNormal = -avgNormal;
				return avgNormal;
			}

			List<int> rimLoop = MeshTopologyUtil.GetLongestBoundaryLoop(mesh.triangles);
			if (rimLoop.Count > 10)
			{
				Vector3 rimCentroid = Vector3.zero;
				foreach (int idx in rimLoop) rimCentroid += verts[idx];
				rimCentroid /= rimLoop.Count;

				Vector3 rimToCrowns = mesh.bounds.center - rimCentroid;
				if (rimToCrowns.sqrMagnitude > 1e-4f && Vector3.Dot(avgNormal, rimToCrowns) < 0f)
					avgNormal = -avgNormal;
			}

			return avgNormal;
		}
	}
}
