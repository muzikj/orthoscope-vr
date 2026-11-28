using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ScanModule.Segmentation
{
	/// <summary>
	/// Lazily creates, caches, and disposes all runtime fallback Materials, double-sided Material clones,
	/// TMP outline runtime materials, and procedural Meshes used across Stages 1-4.
	/// Plugs native Material/Mesh leaks both on runtime Config swaps and on scene teardown.
	/// </summary>
	public sealed class SegmentationVisualResources : IDisposable
	{
		private Material _fallbackDiskMat;
		private Material _fallbackDiskSelectedMat;
		private Material _fallbackCaliperMat;
		private Material _fallbackCaliperSelectedMat;
		private Material _fallbackAxisMat;
		private Material _fallbackCrownDotMat;
		private Material _fallbackTeethWhiteMat;
		private Material _fallbackGingivaPinkMat;
		private Material _fallbackSelectedCyanMat;

		private Material _doubleSidedToothMatCache;
		private Material _doubleSidedToothMatSource;
		private Material _doubleSidedHighlightMatCache;
		private Material _doubleSidedHighlightMatSource;
		private Material _doubleSidedGingivaMatCache;
		private Material _doubleSidedGingivaMatSource;
		private Material _doubleSidedFallbackJawMatCache;
		private Material _doubleSidedFallbackJawMatSource;

		private Material _fdiLabelRuntimeMat;
		private Material _fdiLabelRuntimeMatSource;

		private Mesh _sharedDiskMesh;
		private Mesh _sharedArrowheadMesh;

		public Mesh SharedDiskMesh
		{
			get
			{
				EnsureInitialized();
				return _sharedDiskMesh;
			}
		}

		public Mesh SharedArrowheadMesh
		{
			get
			{
				EnsureInitialized();
				return _sharedArrowheadMesh;
			}
		}

		public Material MesialPointMaterial =>
			Config.Instance.toothMesialMat != null ? Config.Instance.toothMesialMat : Config.Instance.markProgressMat;

		public Material DistalPointMaterial =>
			Config.Instance.toothDistalMat != null ? Config.Instance.toothDistalMat : Config.Instance.markCompleteMat;

		public Material AxisRodMaterial
		{
			get
			{
				EnsureInitialized();
				return Config.Instance.toothAxisMat != null ? Config.Instance.toothAxisMat : _fallbackAxisMat;
			}
		}

		public Material AxisHandleMaterial =>
			Config.Instance.toothAxisHandleMat != null ? Config.Instance.toothAxisHandleMat : AxisRodMaterial;

		public Material AxisArrowConeMaterial =>
			Config.Instance.toothAxisArrowConeMat != null ? Config.Instance.toothAxisArrowConeMat : AxisRodMaterial;

		public Material AxisHoverHighlightMaterial
		{
			get
			{
				EnsureInitialized();
				return Config.Instance.toothAxisHoverHighlightMat != null
					? Config.Instance.toothAxisHoverHighlightMat
					: (Config.Instance.selectedToothHighlightMaterial != null
						? Config.Instance.selectedToothHighlightMaterial
						: _fallbackSelectedCyanMat);
			}
		}

		public Material CrownAnchorMaterial
		{
			get
			{
				EnsureInitialized();
				return Config.Instance.toothCrownAnchorMat != null ? Config.Instance.toothCrownAnchorMat : _fallbackCrownDotMat;
			}
		}

		public Material DiskNormalMaterial
		{
			get
			{
				EnsureInitialized();
				return Config.Instance.toothDiskMat != null ? Config.Instance.toothDiskMat : _fallbackDiskMat;
			}
		}

		public Material DiskSelectedMaterial
		{
			get
			{
				EnsureInitialized();
				return Config.Instance.toothDiskSelectedMat != null ? Config.Instance.toothDiskSelectedMat : _fallbackDiskSelectedMat;
			}
		}

		public Material CaliperNormalMaterial
		{
			get
			{
				EnsureInitialized();
				return Config.Instance.toothCaliperBracketMat != null ? Config.Instance.toothCaliperBracketMat : _fallbackCaliperMat;
			}
		}

		public Material CaliperSelectedMaterial
		{
			get
			{
				EnsureInitialized();
				return Config.Instance.toothCaliperBracketSelectedMat != null ? Config.Instance.toothCaliperBracketSelectedMat : _fallbackCaliperSelectedMat;
			}
		}

		public void EnsureInitialized()
		{
			Shader baseShader = Shader.Find("Universal Render Pipeline/Lit")
				?? Shader.Find("Universal Render Pipeline/Simple Lit")
				?? (Config.Instance != null && Config.Instance.baseMaterial != null ? Config.Instance.baseMaterial.shader : null)
				?? Shader.Find("Standard");

			if (_fallbackAxisMat == null)
				_fallbackAxisMat = CreateSolidFallbackMaterial(baseShader, new Color(0.95f, 0.15f, 0.15f, 1f));
			if (_fallbackCrownDotMat == null)
				_fallbackCrownDotMat = CreateSolidFallbackMaterial(baseShader, new Color(0.15f, 0.90f, 0.30f, 1f));
			if (_fallbackCaliperMat == null)
				_fallbackCaliperMat = CreateSolidFallbackMaterial(baseShader, new Color(0.12f, 0.12f, 0.15f, 1f));
			if (_fallbackCaliperSelectedMat == null)
				_fallbackCaliperSelectedMat = CreateSolidFallbackMaterial(baseShader, new Color(0.35f, 0.45f, 0.98f, 1f));

			if (_fallbackTeethWhiteMat == null)
			{
				_fallbackTeethWhiteMat = CreateSolidFallbackMaterial(baseShader, new Color(0.96f, 0.95f, 0.90f, 1f));
				ForceMaterialDoubleSided(_fallbackTeethWhiteMat);
			}
			if (_fallbackGingivaPinkMat == null)
			{
				_fallbackGingivaPinkMat = CreateSolidFallbackMaterial(baseShader, new Color(0.85f, 0.52f, 0.55f, 1f));
				ForceMaterialDoubleSided(_fallbackGingivaPinkMat);
			}
			if (_fallbackSelectedCyanMat == null)
			{
				_fallbackSelectedCyanMat = CreateSolidFallbackMaterial(baseShader, new Color(0.30f, 0.82f, 0.92f, 1f));
				ForceMaterialDoubleSided(_fallbackSelectedCyanMat);
			}
			if (_fallbackDiskMat == null)
				_fallbackDiskMat = CreateTranslucentFallbackMaterial(baseShader, new Color(0.82f, 0.84f, 0.88f, 0.48f));
			if (_fallbackDiskSelectedMat == null)
				_fallbackDiskSelectedMat = CreateTranslucentFallbackMaterial(baseShader, new Color(0.25f, 0.85f, 0.95f, 0.62f));

			if (_sharedDiskMesh == null)
				_sharedDiskMesh = CreateDoubleSidedDiskMesh(24);
			if (_sharedArrowheadMesh == null)
				_sharedArrowheadMesh = CreateConeArrowheadMesh(20);
		}

		public Material GetOrCreateFdiLabelRuntimeMaterial(Material sourceTmpMat)
		{
			if (sourceTmpMat == null) return null;

			if (_fdiLabelRuntimeMat == null || _fdiLabelRuntimeMatSource != sourceTmpMat)
			{
				DestroyUnityObject(ref _fdiLabelRuntimeMat);
				_fdiLabelRuntimeMatSource = sourceTmpMat;
				_fdiLabelRuntimeMat = new Material(sourceTmpMat)
				{
					name = sourceTmpMat.name + "_FdiOutlineRuntime"
				};
			}

			return _fdiLabelRuntimeMat;
		}

		public Material ResolveSegmentedGingivaMaterial(Material backupDoubleSidedOriginalMat, Material fallbackRendererSharedMat)
		{
			EnsureInitialized();

			if (Config.Instance.preserveOriginalJawAppearance)
			{
				if (backupDoubleSidedOriginalMat != null)
					return backupDoubleSidedOriginalMat;

				Material fallbackClone = GetOrUpdateDoubleSidedClone(
					fallbackRendererSharedMat,
					ref _doubleSidedFallbackJawMatSource,
					ref _doubleSidedFallbackJawMatCache);

				if (fallbackClone != null)
					return fallbackClone;
			}

			Material customGingiva = GetOrUpdateDoubleSidedClone(
				Config.Instance.segmentedGingivaMaterial,
				ref _doubleSidedGingivaMatSource,
				ref _doubleSidedGingivaMatCache);

			return customGingiva != null ? customGingiva : _fallbackGingivaPinkMat;
		}

		public Material ResolveSegmentedToothNormalMaterial(Material backupDoubleSidedOriginalMat)
		{
			EnsureInitialized();

			if (Config.Instance.preserveOriginalJawAppearance && backupDoubleSidedOriginalMat != null)
				return backupDoubleSidedOriginalMat;

			Material customTooth = GetOrUpdateDoubleSidedClone(
				Config.Instance.segmentedToothMaterial,
				ref _doubleSidedToothMatSource,
				ref _doubleSidedToothMatCache);

			return customTooth != null ? customTooth : _fallbackTeethWhiteMat;
		}

		public Material ResolveSegmentedToothHighlightMaterial()
		{
			EnsureInitialized();

			Material customHighlight = GetOrUpdateDoubleSidedClone(
				Config.Instance.selectedToothHighlightMaterial,
				ref _doubleSidedHighlightMatSource,
				ref _doubleSidedHighlightMatCache);

			return customHighlight != null ? customHighlight : _fallbackSelectedCyanMat;
		}

		public static float GetMarkBaseScale()
		{
			return Config.Instance.markPrefab != null
				? Config.Instance.markPrefab.transform.localScale.x
				: (0.002f / Config.Instance.scanScale);
		}

		public static void SetRendererMaterial(GameObject obj, Material mat)
		{
			if (obj == null || mat == null) return;
			if (obj.TryGetComponent<MeshRenderer>(out var r) || (r = obj.GetComponentInChildren<MeshRenderer>()) != null)
				r.sharedMaterial = mat;
		}

		public static Material CreateDoubleSidedMaterialClone(Material source)
		{
			if (source == null) return null;
			Material mat = new(source)
			{
				name = source.name + "_DoubleSided"
			};
			ForceMaterialDoubleSided(mat);
			return mat;
		}

		public static void ForceMaterialDoubleSided(Material mat)
		{
			if (mat == null) return;
			if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", (float)CullMode.Off);
			if (mat.HasProperty("_CullMode")) mat.SetFloat("_CullMode", (float)CullMode.Off);
			if (mat.HasProperty("_RenderFace")) mat.SetFloat("_RenderFace", 0f);
			if (mat.HasProperty("_DoubleSidedEnable")) mat.SetFloat("_DoubleSidedEnable", 1f);
			mat.doubleSidedGI = true;
		}

		public void Dispose()
		{
			DestroyUnityObject(ref _fallbackDiskMat);
			DestroyUnityObject(ref _fallbackDiskSelectedMat);
			DestroyUnityObject(ref _fallbackCaliperMat);
			DestroyUnityObject(ref _fallbackCaliperSelectedMat);
			DestroyUnityObject(ref _fallbackAxisMat);
			DestroyUnityObject(ref _fallbackCrownDotMat);
			DestroyUnityObject(ref _fallbackTeethWhiteMat);
			DestroyUnityObject(ref _fallbackGingivaPinkMat);
			DestroyUnityObject(ref _fallbackSelectedCyanMat);

			DestroyUnityObject(ref _doubleSidedToothMatCache);
			_doubleSidedToothMatSource = null;

			DestroyUnityObject(ref _doubleSidedHighlightMatCache);
			_doubleSidedHighlightMatSource = null;

			DestroyUnityObject(ref _doubleSidedGingivaMatCache);
			_doubleSidedGingivaMatSource = null;

			DestroyUnityObject(ref _doubleSidedFallbackJawMatCache);
			_doubleSidedFallbackJawMatSource = null;

			DestroyUnityObject(ref _fdiLabelRuntimeMat);
			_fdiLabelRuntimeMatSource = null;

			DestroyUnityObject(ref _sharedDiskMesh);
			DestroyUnityObject(ref _sharedArrowheadMesh);
		}

		private static Material GetOrUpdateDoubleSidedClone(Material source, ref Material cachedSource, ref Material cachedClone)
		{
			if (source == null)
			{
				DestroyUnityObject(ref cachedClone);
				cachedSource = null;
				return null;
			}

			if (cachedClone == null || cachedSource != source)
			{
				DestroyUnityObject(ref cachedClone);
				cachedSource = source;
				cachedClone = CreateDoubleSidedMaterialClone(source);
			}

			return cachedClone;
		}

		private static void DestroyUnityObject<T>(ref T obj) where T : UnityEngine.Object
		{
			if (obj != null)
			{
				UnityEngine.Object.Destroy(obj);
				obj = null;
			}
		}

		private static Material CreateSolidFallbackMaterial(Shader shader, Color color)
		{
			Material mat = new(shader);
			mat.color = color;
			if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
			if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
			return mat;
		}

		private static Material CreateTranslucentFallbackMaterial(Shader shader, Color color)
		{
			Material mat = Config.Instance != null && Config.Instance.occlusalPlaneMaterial != null
				? new Material(Config.Instance.occlusalPlaneMaterial)
				: new Material(shader);

			mat.color = color;
			if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
			if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
			if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
			if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
			if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
			ForceMaterialDoubleSided(mat);
			mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
			mat.renderQueue = (int)RenderQueue.Transparent;
			return mat;
		}

		private static Mesh CreateDoubleSidedDiskMesh(int segments)
		{
			Vector3[] verts = new Vector3[segments + 1];
			int[] tris = new int[segments * 6];
			verts[0] = Vector3.zero;

			for (int i = 0; i < segments; i++)
			{
				float angle = (i / (float)segments) * Mathf.PI * 2f;
				verts[i + 1] = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f);
			}

			int t = 0;
			for (int i = 0; i < segments; i++)
			{
				int curr = i + 1;
				int next = ((i + 1) % segments) + 1;

				tris[t++] = 0; tris[t++] = curr; tris[t++] = next;
				tris[t++] = 0; tris[t++] = next; tris[t++] = curr;
			}

			Mesh m = new() { name = "InterproximalDiskMesh", vertices = verts, triangles = tris };
			m.RecalculateNormals();
			m.RecalculateBounds();
			return m;
		}

		private static Mesh CreateConeArrowheadMesh(int segments)
		{
			List<Vector3> verts = new(segments * 4 + 1);
			List<Vector3> norms = new(segments * 4 + 1);
			List<int> tris = new(segments * 6);

			for (int i = 0; i < segments; i++)
			{
				float a0 = (i / (float)segments) * Mathf.PI * 2f;
				float a1 = ((i + 1) / (float)segments) * Mathf.PI * 2f;
				float aMid = 0.5f * (a0 + a1);

				Vector3 p0 = new(Mathf.Cos(a0), 0f, Mathf.Sin(a0));
				Vector3 p1 = new(Mathf.Cos(a1), 0f, Mathf.Sin(a1));
				Vector3 n0 = new Vector3(Mathf.Cos(a0), 0.5f, Mathf.Sin(a0)).normalized;
				Vector3 n1 = new Vector3(Mathf.Cos(a1), 0.5f, Mathf.Sin(a1)).normalized;
				Vector3 nTip = new Vector3(Mathf.Cos(aMid), 0.5f, Mathf.Sin(aMid)).normalized;

				int baseIdx = verts.Count;
				verts.Add(Vector3.up); norms.Add(nTip);
				verts.Add(p1);         norms.Add(n1);
				verts.Add(p0);         norms.Add(n0);

				tris.Add(baseIdx);
				tris.Add(baseIdx + 1);
				tris.Add(baseIdx + 2);
			}

			int capCenter = verts.Count;
			verts.Add(Vector3.zero);
			norms.Add(Vector3.down);

			int capRingStart = verts.Count;
			for (int i = 0; i < segments; i++)
			{
				float angle = (i / (float)segments) * Mathf.PI * 2f;
				verts.Add(new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)));
				norms.Add(Vector3.down);
			}

			for (int i = 0; i < segments; i++)
			{
				int curr = capRingStart + i;
				int next = capRingStart + ((i + 1) % segments);
				tris.Add(capCenter);
				tris.Add(curr);
				tris.Add(next);
			}

			Mesh m = new()
			{
				name = "AxisArrowheadConeMesh",
				vertices = verts.ToArray(),
				normals = norms.ToArray(),
				triangles = tris.ToArray()
			};
			m.RecalculateBounds();
			return m;
		}
	}
}
