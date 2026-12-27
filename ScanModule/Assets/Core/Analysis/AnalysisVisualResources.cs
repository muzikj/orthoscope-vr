using System;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace ScanModule.Analysis
{
	/// <summary>
	/// Owns shared procedural meshes and URP materials for Orthodontic Analysis 3D annotations
	/// (distances, polylines, angles, helper projections, plane feet, and billboarded TMP labels).
	/// Disposed deterministically by OrthodonticAnalysisManager.OnDestroy().
	/// </summary>
	public sealed class AnalysisVisualResources : IDisposable
	{
		private bool _initialized;

		public Mesh SharedSphereMesh { get; private set; }
		public Mesh SharedRodMesh { get; private set; }
		public Mesh SharedDiamondMesh { get; private set; }
		public Mesh SharedDiskMesh { get; private set; }

		public Material DistancePointMaterial { get; private set; }
		public Material DistanceLineMaterial { get; private set; }
		public Material DistanceSelectedMaterial { get; private set; }
		public Material PolylineTerminalMaterial { get; private set; }

		public Material AnglePointMaterial { get; private set; }
		public Material AngleLineMaterial { get; private set; }
		public Material AngleSelectedMaterial { get; private set; }
		public Material AngleArcFillMaterial { get; private set; }

		public Material HelperLineMaterial { get; private set; }

		private Material _labelSourceMat;
		private Material _labelRuntimeMat;
		private bool _labelRuntimeAlwaysOnTop;

		public void EnsureInitialized()
		{
			if (_initialized) return;
			_initialized = true;

			SharedSphereMesh  = BuildUvSphereMesh("Analysis_SharedSphere", 12, 16);
			SharedRodMesh     = BuildUnitCylinderMesh("Analysis_SharedRod", 12);
			SharedDiamondMesh = BuildOctahedronMesh("Analysis_SharedTerminalDiamond");
			SharedDiskMesh    = BuildFlatDiskMesh("Analysis_SharedPlaneFootDisk", 20);

			Shader simpleLit = Shader.Find("Universal Render Pipeline/Simple Lit")
				?? Shader.Find("Universal Render Pipeline/Lit")
				?? Shader.Find("Standard");

			Shader unlit = Shader.Find("Universal Render Pipeline/Unlit")
				?? Shader.Find("Sprites/Default")
				?? Shader.Find("Unlit/Color");

			DistancePointMaterial    = CreateOpaqueMaterial(simpleLit, "AnalysisMat_DistancePoint");
			DistanceLineMaterial     = CreateOpaqueMaterial(unlit,     "AnalysisMat_DistanceLine");
			DistanceSelectedMaterial = CreateOpaqueMaterial(unlit,     "AnalysisMat_DistanceSelected");
			PolylineTerminalMaterial = CreateOpaqueMaterial(simpleLit, "AnalysisMat_PolylineTerminal");

			AnglePointMaterial       = CreateOpaqueMaterial(simpleLit, "AnalysisMat_AnglePoint");
			AngleLineMaterial        = CreateOpaqueMaterial(unlit,     "AnalysisMat_AngleLine");
			AngleSelectedMaterial    = CreateOpaqueMaterial(unlit,     "AnalysisMat_AngleSelected");
			AngleArcFillMaterial     = CreateTranslucentMaterial(unlit, "AnalysisMat_AngleArcFill");

			HelperLineMaterial       = CreateTranslucentMaterial(unlit, "AnalysisMat_HelperLine");

			RefreshColorsFromConfig();
		}

		public void RefreshColorsFromConfig()
		{
			if (!_initialized) return;

			Color distCol     = Config.Instance != null ? Config.Instance.analysisDistanceColor         : new Color(0.10f, 0.45f, 0.91f, 1.00f);
			Color distSelCol  = Config.Instance != null ? Config.Instance.analysisDistanceSelectedColor : new Color(0.22f, 0.74f, 0.97f, 1.00f);
			Color polyEndCol  = Config.Instance != null ? Config.Instance.analysisPolylineTerminalColor : new Color(0.00f, 0.72f, 0.58f, 1.00f);
			Color angleCol    = Config.Instance != null ? Config.Instance.analysisAngleColor            : new Color(0.90f, 0.54f, 0.00f, 1.00f);
			Color angleSelCol = Config.Instance != null ? Config.Instance.analysisAngleSelectedColor    : new Color(0.22f, 0.74f, 0.97f, 1.00f);
			Color arcFillCol  = Config.Instance != null ? Config.Instance.analysisAngleArcFillColor     : new Color(0.90f, 0.54f, 0.00f, 0.28f);
			Color helperCol   = Config.Instance != null ? Config.Instance.analysisHelperLineColor       : new Color(0.39f, 0.45f, 0.55f, 0.75f);

			ApplyColor(DistancePointMaterial, distCol);
			ApplyColor(DistanceLineMaterial, distCol);
			ApplyColor(DistanceSelectedMaterial, distSelCol);
			ApplyColor(PolylineTerminalMaterial, polyEndCol);

			ApplyColor(AnglePointMaterial, angleCol);
			ApplyColor(AngleLineMaterial, angleCol);
			ApplyColor(AngleSelectedMaterial, angleSelCol);
			ApplyColor(AngleArcFillMaterial, arcFillCol);

			ApplyColor(HelperLineMaterial, helperCol);
		}

		public Material GetOrCreateLabelRuntimeMaterial(Material sourceTmpMat)
		{
			if (sourceTmpMat == null) return null;
			bool wantOverlay = Config.Instance == null || Config.Instance.analysisLabelsAlwaysOnTop;

			if (_labelRuntimeMat == null || _labelSourceMat != sourceTmpMat || _labelRuntimeAlwaysOnTop != wantOverlay)
			{
				if (_labelRuntimeMat != null)
					UnityEngine.Object.Destroy(_labelRuntimeMat);

				_labelSourceMat = sourceTmpMat;
				_labelRuntimeAlwaysOnTop = wantOverlay;
				_labelRuntimeMat = new Material(sourceTmpMat)
				{
					name = wantOverlay ? "AnalysisLabel_RuntimeSDF_Overlay" : "AnalysisLabel_RuntimeSDF"
				};

				if (wantOverlay)
				{
					bool sourceIsMobile = sourceTmpMat.shader != null &&
						sourceTmpMat.shader.name.IndexOf("Mobile", StringComparison.OrdinalIgnoreCase) >= 0;
					Shader overlayShader = sourceIsMobile
						? (Shader.Find("TextMeshPro/Mobile/Distance Field Overlay") ?? Shader.Find("TextMeshPro/Distance Field Overlay"))
						: (Shader.Find("TextMeshPro/Distance Field Overlay") ?? Shader.Find("TextMeshPro/Mobile/Distance Field Overlay"));

					if (overlayShader != null)
					{
						_labelRuntimeMat.shader = overlayShader;
					}

					if (_labelRuntimeMat.HasProperty("unity_GUIZTestMode"))
						_labelRuntimeMat.SetFloat("unity_GUIZTestMode", (float)CompareFunction.Always);
					if (_labelRuntimeMat.HasProperty("_ZTest"))
						_labelRuntimeMat.SetFloat("_ZTest", (float)CompareFunction.Always);
					_labelRuntimeMat.renderQueue = (int)RenderQueue.Overlay;
				}
			}

			ShaderUtilities.GetShaderPropertyIDs();
			float outlineW = Config.Instance != null ? Mathf.Clamp01(Config.Instance.fdiNumberOutlineWidth) : 0.22f;
			if (outlineW > 0.001f) _labelRuntimeMat.EnableKeyword("OUTLINE_ON");
			else _labelRuntimeMat.DisableKeyword("OUTLINE_ON");

			if (_labelRuntimeMat.HasProperty(ShaderUtilities.ID_OutlineWidth))
				_labelRuntimeMat.SetFloat(ShaderUtilities.ID_OutlineWidth, outlineW);
			if (_labelRuntimeMat.HasProperty(ShaderUtilities.ID_OutlineColor))
				_labelRuntimeMat.SetColor(ShaderUtilities.ID_OutlineColor, Config.Instance != null ? Config.Instance.fdiNumberOutlineColor : Color.black);

			return _labelRuntimeMat;
		}

		public static float GetPointLocalDiameter()
		{
			float markBase = (Config.Instance != null && Config.Instance.markPrefab != null)
				? Config.Instance.markPrefab.transform.localScale.x
				: 0.20f;
			float mult = Config.Instance != null ? Config.Instance.analysisPointScaleMult : 0.50f;
			return markBase * mult;
		}

		public static float GetMainLineLocalRadius()
		{
			float splineR = Config.Instance != null ? Config.Instance.splineRadius : 0.0025f;
			float scanS   = (Config.Instance != null && Config.Instance.scanScale > 1e-6f) ? Config.Instance.scanScale : 0.01f;
			float mult    = Config.Instance != null ? Config.Instance.analysisLineThicknessMult : 0.22f;
			return (splineR * mult) / scanS;
		}

		public static float GetHelperLineLocalRadius()
		{
			float splineR = Config.Instance != null ? Config.Instance.splineRadius : 0.0025f;
			float scanS   = (Config.Instance != null && Config.Instance.scanScale > 1e-6f) ? Config.Instance.scanScale : 0.01f;
			float mult    = Config.Instance != null ? Config.Instance.analysisHelperLineThicknessMult : 0.10f;
			return (splineR * mult) / scanS;
		}

		public void Dispose()
		{
			DestroyObj(ref _labelRuntimeMat);
			_labelSourceMat = null;

			DestroyMaterial(DistancePointMaterial); DistancePointMaterial = null;
			DestroyMaterial(DistanceLineMaterial); DistanceLineMaterial = null;
			DestroyMaterial(DistanceSelectedMaterial); DistanceSelectedMaterial = null;
			DestroyMaterial(PolylineTerminalMaterial); PolylineTerminalMaterial = null;
			DestroyMaterial(AnglePointMaterial); AnglePointMaterial = null;
			DestroyMaterial(AngleLineMaterial); AngleLineMaterial = null;
			DestroyMaterial(AngleSelectedMaterial); AngleSelectedMaterial = null;
			DestroyMaterial(AngleArcFillMaterial); AngleArcFillMaterial = null;
			DestroyMaterial(HelperLineMaterial); HelperLineMaterial = null;

			DestroyMesh(SharedSphereMesh); SharedSphereMesh = null;
			DestroyMesh(SharedRodMesh); SharedRodMesh = null;
			DestroyMesh(SharedDiamondMesh); SharedDiamondMesh = null;
			DestroyMesh(SharedDiskMesh); SharedDiskMesh = null;

			_initialized = false;
		}

		private static Material CreateOpaqueMaterial(Shader shader, string matName)
		{
			Material mat = new(shader) { name = matName };
			if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 0f);
			if (mat.HasProperty("_SpecularHighlights")) mat.SetFloat("_SpecularHighlights", 0f);
			if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.22f);
			if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", (float)CullMode.Back);
			return mat;
		}

		private static Material CreateTranslucentMaterial(Shader shader, string matName)
		{
			Material mat = new(shader) { name = matName };
			if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
			if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
			if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
			if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
			if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
			if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", (float)CullMode.Off);
			if (mat.HasProperty("_RenderFace")) mat.SetFloat("_RenderFace", 0f);
			mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
			mat.SetOverrideTag("RenderType", "Transparent");
			mat.renderQueue = (int)RenderQueue.Transparent;
			return mat;
		}

		private static void ApplyColor(Material mat, Color color)
		{
			if (mat == null) return;
			mat.color = color;
			if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
			if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
		}

		private static Mesh BuildUvSphereMesh(string name, int latSegs, int lonSegs)
		{
			// Unit diameter (radius 0.5) to match Unity's built-in Sphere scale conventions
			const float radius = 0.5f;
			int vertCount = (latSegs + 1) * (lonSegs + 1);
			Vector3[] verts = new Vector3[vertCount];
			Vector3[] norms = new Vector3[vertCount];
			int[] tris = new int[latSegs * lonSegs * 6];

			int v = 0;
			for (int lat = 0; lat <= latSegs; lat++)
			{
				float theta = (lat / (float)latSegs) * Mathf.PI;
				float sinT = Mathf.Sin(theta);
				float cosT = Mathf.Cos(theta);

				for (int lon = 0; lon <= lonSegs; lon++)
				{
					float phi = (lon / (float)lonSegs) * Mathf.PI * 2f;
					Vector3 n = new(sinT * Mathf.Cos(phi), cosT, sinT * Mathf.Sin(phi));
					norms[v] = n;
					verts[v] = n * radius;
					v++;
				}
			}

			int t = 0;
			int stride = lonSegs + 1;
			for (int lat = 0; lat < latSegs; lat++)
			{
				for (int lon = 0; lon < lonSegs; lon++)
				{
					int a = lat * stride + lon;
					int b = a + stride;
					// Unity left-handed clockwise winding viewed from outside
					tris[t++] = a; tris[t++] = a + 1; tris[t++] = b;
					tris[t++] = a + 1; tris[t++] = b + 1; tris[t++] = b;
				}
			}

			Mesh m = new() { name = name, vertices = verts, normals = norms, triangles = tris };
			m.RecalculateBounds();
			return m;
		}

		private static Mesh BuildUnitCylinderMesh(string name, int radialSegs)
		{
			// Radius 1.0, Y from -0.5 to +0.5 (total height 1.0) so scale = (radius, length, radius)
			int vertCount = (radialSegs + 1) * 2;
			Vector3[] verts = new Vector3[vertCount];
			Vector3[] norms = new Vector3[vertCount];
			int[] tris = new int[radialSegs * 6];

			for (int i = 0; i <= radialSegs; i++)
			{
				float ang = (i / (float)radialSegs) * Mathf.PI * 2f;
				float x = Mathf.Cos(ang);
				float z = Mathf.Sin(ang);
				Vector3 n = new(x, 0f, z);

				verts[i * 2]     = new Vector3(x, -0.5f, z);
				norms[i * 2]     = n;
				verts[i * 2 + 1] = new Vector3(x,  0.5f, z);
				norms[i * 2 + 1] = n;
			}

			int t = 0;
			for (int i = 0; i < radialSegs; i++)
			{
				int b0 = i * 2;
				int t0 = b0 + 1;
				int b1 = b0 + 2;
				int t1 = b0 + 3;

				tris[t++] = b0; tris[t++] = t0; tris[t++] = b1;
				tris[t++] = b1; tris[t++] = t0; tris[t++] = t1;
			}

			Mesh m = new() { name = name, vertices = verts, normals = norms, triangles = tris };
			m.RecalculateBounds();
			return m;
		}

		private static Mesh BuildOctahedronMesh(string name)
		{
			const float r = 0.62f;
			Vector3 top = new(0f, r, 0f);
			Vector3 bot = new(0f, -r, 0f);
			Vector3 px  = new(r, 0f, 0f);
			Vector3 nx  = new(-r, 0f, 0f);
			Vector3 pz  = new(0f, 0f, r);
			Vector3 nz  = new(0f, 0f, -r);

			Vector3[] verts =
			{
				top, pz, px,  top, px, nz,  top, nz, nx,  top, nx, pz,
				bot, px, pz,  bot, nz, px,  bot, nx, nz,  bot, pz, nx
			};
			int[] tris = new int[verts.Length];
			for (int i = 0; i < tris.Length; i++) tris[i] = i;

			Mesh m = new() { name = name, vertices = verts, triangles = tris };
			m.RecalculateNormals();
			m.RecalculateBounds();
			return m;
		}

		private static Mesh BuildFlatDiskMesh(string name, int segs)
		{
			Vector3[] verts = new Vector3[segs + 1];
			int[] tris = new int[segs * 6];
			verts[0] = Vector3.zero;
			for (int i = 0; i < segs; i++)
			{
				float a = (i / (float)segs) * Mathf.PI * 2f;
				verts[i + 1] = new Vector3(Mathf.Cos(a) * 0.5f, 0f, Mathf.Sin(a) * 0.5f);
			}

			int t = 0;
			for (int i = 0; i < segs; i++)
			{
				int next = ((i + 1) % segs) + 1;
				tris[t++] = 0; tris[t++] = next; tris[t++] = i + 1;
				tris[t++] = 0; tris[t++] = i + 1; tris[t++] = next;
			}

			Mesh m = new() { name = name, vertices = verts, triangles = tris };
			m.RecalculateNormals();
			m.RecalculateBounds();
			return m;
		}

		private static void DestroyMaterial(Material m) { if (m != null) UnityEngine.Object.Destroy(m); }
		private static void DestroyMesh(Mesh m) { if (m != null) UnityEngine.Object.Destroy(m); }
		private static void DestroyObj<T>(ref T obj) where T : UnityEngine.Object
		{
			if (obj != null)
			{
				UnityEngine.Object.Destroy(obj);
				obj = null;
			}
		}
	}
}
