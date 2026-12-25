using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace ScanModule.Analysis
{
	/// <summary>
	/// Owns the 3 translucent anatomical reference plane visuals (Occlusal, Sagittal, Frontal)
	/// attached in scan-local space to the active Upper scan. Cleans up all procedural Meshes
	/// and runtime Materials deterministically in Dispose().
	/// </summary>
	public sealed class ReferencePlaneVisualizer : IDisposable
	{
		private GameObject _rootObj;
		private GameObject _occlusalObj;
		private GameObject _sagittalObj;
		private GameObject _frontalObj;

		private Mesh _sharedQuadMesh;
		private Material _occlusalMat;
		private Material _sagittalMat;
		private Material _frontalMat;

		private ScanController _attachedScan;

		public void AttachAndRefresh(
			ScanController upperScan,
			bool showAllPlanes,
			AnatomicalPlane? forcedHighlightPlane = null)
		{
			if (upperScan == null || !upperScan.ReferenceFrame.isValid)
			{
				SetAllVisible(false);
				return;
			}

			EnsureResources();

			if (_attachedScan != upperScan || _rootObj == null)
			{
				RebuildHierarchyUnder(upperScan);
			}

			AnatomicalReferenceFrame rf = upperScan.ReferenceFrame;
			float span = Mathf.Max(rf.footprintWidthLocal, rf.footprintDepthLocal, 40f) * 1.25f;
			float heightSpan = span * 0.75f;

			// Occlusal plane: lies in (lateral, anterior), normal = superior
			PositionPlane(_occlusalObj, rf.occlusalOriginLocal, rf.anteriorAxisLocal, rf.superiorAxisLocal, span, span);

			// Sagittal plane: lies in (anterior, superior), normal = lateral
			PositionPlane(_sagittalObj, rf.sagittalOriginLocal, rf.anteriorAxisLocal, rf.lateralAxisLocal, heightSpan, span);

			// Frontal plane: lies in (lateral, superior) at ABO back wall, normal = anterior
			PositionPlane(_frontalObj, rf.frontalOriginLocal, rf.superiorAxisLocal, rf.anteriorAxisLocal, span, heightSpan);

			RefreshMaterialColors(forcedHighlightPlane);

			bool visOcclusal = showAllPlanes || forcedHighlightPlane == AnatomicalPlane.Occlusal;
			bool visSagittal = showAllPlanes || forcedHighlightPlane == AnatomicalPlane.Sagittal;
			bool visFrontal  = showAllPlanes || forcedHighlightPlane == AnatomicalPlane.Frontal;

			if (_rootObj != null) _rootObj.SetActive(visOcclusal || visSagittal || visFrontal);
			if (_occlusalObj != null) _occlusalObj.SetActive(visOcclusal);
			if (_sagittalObj != null) _sagittalObj.SetActive(visSagittal);
			if (_frontalObj != null) _frontalObj.SetActive(visFrontal);
		}

		public void SetAllVisible(bool visible)
		{
			if (_rootObj != null) _rootObj.SetActive(visible);
		}

		public void Detach()
		{
			if (_rootObj != null)
			{
				UnityEngine.Object.Destroy(_rootObj);
				_rootObj = null;
				_occlusalObj = null;
				_sagittalObj = null;
				_frontalObj = null;
			}
			_attachedScan = null;
		}

		public void Dispose()
		{
			Detach();
			DestroyObj(ref _occlusalMat);
			DestroyObj(ref _sagittalMat);
			DestroyObj(ref _frontalMat);
			DestroyObj(ref _sharedQuadMesh);
		}

		private void EnsureResources()
		{
			if (_sharedQuadMesh == null)
			{
				_sharedQuadMesh = CreateDoubleSidedXZQuadMesh("AnalysisRefPlane_Quad");
			}

			Shader unlit = Shader.Find("Universal Render Pipeline/Unlit")
				?? Shader.Find("Sprites/Default")
				?? Shader.Find("Unlit/Color");

			if (_occlusalMat == null)
				_occlusalMat = CreateTranslucentPlaneMaterial(unlit, "AnalysisPlaneMat_Occlusal");
			if (_sagittalMat == null)
				_sagittalMat = CreateTranslucentPlaneMaterial(unlit, "AnalysisPlaneMat_Sagittal");
			if (_frontalMat == null)
				_frontalMat = CreateTranslucentPlaneMaterial(unlit, "AnalysisPlaneMat_Frontal");
		}

		private void RebuildHierarchyUnder(ScanController scan)
		{
			Detach();
			_attachedScan = scan;

			_rootObj = new GameObject("Analysis_ReferencePlanes");
			_rootObj.transform.SetParent(scan.transform, false);
			_rootObj.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
			_rootObj.transform.localScale = Vector3.one;

			_occlusalObj = CreatePlaneChild("AnalysisPlane_Occlusal", _occlusalMat);
			_sagittalObj = CreatePlaneChild("AnalysisPlane_Sagittal", _sagittalMat);
			_frontalObj  = CreatePlaneChild("AnalysisPlane_Frontal", _frontalMat);
		}

		private GameObject CreatePlaneChild(string name, Material mat)
		{
			GameObject obj = new(name);
			obj.transform.SetParent(_rootObj.transform, false);

			MeshFilter mf = obj.AddComponent<MeshFilter>();
			mf.sharedMesh = _sharedQuadMesh;

			MeshRenderer mr = obj.AddComponent<MeshRenderer>();
			mr.sharedMaterial = mat;
			mr.shadowCastingMode = ShadowCastingMode.Off;
			mr.receiveShadows = false;

			obj.SetActive(false);
			return obj;
		}

		private static void PositionPlane(GameObject obj, Vector3 localOrigin, Vector3 localForwardInPlane, Vector3 localNormal, float sizeX, float sizeZ)
		{
			if (obj == null) return;
			Vector3 safeNormal = localNormal.sqrMagnitude > 1e-6f ? localNormal.normalized : Vector3.up;
			Vector3 safeFwd = Vector3.ProjectOnPlane(localForwardInPlane, safeNormal);
			if (safeFwd.sqrMagnitude < 1e-6f)
			{
				safeFwd = Mathf.Abs(Vector3.Dot(safeNormal, Vector3.forward)) < 0.9f ? Vector3.forward : Vector3.right;
				safeFwd = Vector3.ProjectOnPlane(safeFwd, safeNormal);
			}
			safeFwd.Normalize();

			obj.transform.SetLocalPositionAndRotation(localOrigin, Quaternion.LookRotation(safeFwd, safeNormal));
			obj.transform.localScale = new Vector3(sizeX, 1f, sizeZ);
		}

		private void RefreshMaterialColors(AnatomicalPlane? highlight)
		{
			Color occlCol = Config.Instance != null ? Config.Instance.analysisOcclusalPlaneColor : new Color(0.10f, 0.45f, 0.91f, 0.16f);
			Color sagCol  = Config.Instance != null ? Config.Instance.analysisSagittalPlaneColor : new Color(0.90f, 0.54f, 0.00f, 0.16f);
			Color frntCol = Config.Instance != null ? Config.Instance.analysisFrontalPlaneColor  : new Color(0.00f, 0.62f, 0.45f, 0.16f);

			if (highlight == AnatomicalPlane.Occlusal) occlCol.a = Mathf.Clamp01(occlCol.a * 1.9f);
			if (highlight == AnatomicalPlane.Sagittal) sagCol.a  = Mathf.Clamp01(sagCol.a * 1.9f);
			if (highlight == AnatomicalPlane.Frontal)  frntCol.a = Mathf.Clamp01(frntCol.a * 1.9f);

			ApplyColor(_occlusalMat, occlCol);
			ApplyColor(_sagittalMat, sagCol);
			ApplyColor(_frontalMat, frntCol);
		}

		private static Material CreateTranslucentPlaneMaterial(Shader shader, string matName)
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

		private static Mesh CreateDoubleSidedXZQuadMesh(string meshName)
		{
			Vector3[] verts =
			{
				new(-0.5f, 0f, -0.5f),
				new( 0.5f, 0f, -0.5f),
				new( 0.5f, 0f,  0.5f),
				new(-0.5f, 0f,  0.5f)
			};
			int[] tris =
			{
				0, 2, 1, 0, 3, 2,
				0, 1, 2, 0, 2, 3
			};
			Mesh m = new()
			{
				name = meshName,
				vertices = verts,
				triangles = tris
			};
			m.RecalculateNormals();
			m.RecalculateBounds();
			return m;
		}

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
