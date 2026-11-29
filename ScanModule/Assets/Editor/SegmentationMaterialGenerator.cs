#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// One-click Editor utility that generates the project's URP segmentation materials under
/// Assets/Art/Segmentation and assigns them to Config in the open scene.
/// Place this script inside an "Editor" folder (e.g. Assets/Editor/SegmentationMaterialGenerator.cs).
/// </summary>
public static class SegmentationMaterialGenerator
{
	private const string RootName = "Assets";
	private const string SubName = "Art";
	private const string SubSubName = "Segmentation";

	[MenuItem("Tools/Dental Scan/Generate & Assign Segmentation Materials")]
	public static void GenerateAndAssignMaterials()
	{
		string subFolderPath = EnsureFolderExists(RootName, SubName);
		string outFolderPath = EnsureFolderExists(subFolderPath, SubSubName);

		Shader simpleLit = Shader.Find("Universal Render Pipeline/Simple Lit")
			?? Shader.Find("Universal Render Pipeline/Lit")
			?? Shader.Find("Standard");

		Shader unlit = Shader.Find("Universal Render Pipeline/Unlit")
			?? Shader.Find("Unlit/Color")
			?? simpleLit;

		if (simpleLit == null || unlit == null)
		{
			Debug.LogError("[SegmentationMaterialGenerator] Could not locate URP Simple Lit / Unlit shaders.");
			return;
		}

		// --- Stage 1: Width Pairs & Calipers ---
		Material mesialMat = CreateOrUpdateMaterial(
			$"{outFolderPath}/M_Seg_MesialPoint.mat", simpleLit,
			new Color(0.839738f, 0.943396f, 0.200249f, 1f), // #D6F133
			transparent: false, doubleSided: false, smoothness: 0.25f, specularHighlights: false);

		Material distalMat = CreateOrUpdateMaterial(
			$"{outFolderPath}/M_Seg_DistalPoint.mat", simpleLit,
			new Color(0.835294f, 0.000000f, 0.407843f, 1f), // #D50068
			transparent: false, doubleSided: false, smoothness: 0.25f, specularHighlights: false);

		Material diskNormalMat = CreateOrUpdateMaterial(
			$"{outFolderPath}/M_Seg_DiskNormal.mat", unlit,
			new Color(0.436543f, 0.633832f, 0.849057f, 0.30f), // #6FA2D9 (a=0.30)
			transparent: true, doubleSided: true);

		Material diskSelectedMat = CreateOrUpdateMaterial(
			$"{outFolderPath}/M_Seg_DiskSelected.mat", unlit,
			new Color(0.000000f, 0.000000f, 0.000000f, 0.45f), // #000000 (a=0.45)
			transparent: true, doubleSided: true);

		Material caliperNormalMat = CreateOrUpdateMaterial(
			$"{outFolderPath}/M_Seg_CaliperNormal.mat", unlit,
			new Color(0.197268f, 0.238061f, 0.292453f, 1f), // #323D4B
			transparent: false, doubleSided: false);

		Material caliperSelectedMat = CreateOrUpdateMaterial(
			$"{outFolderPath}/M_Seg_CaliperSelected.mat", unlit,
			new Color(0.000000f, 0.024902f, 0.037736f, 1f), // #00060A
			transparent: false, doubleSided: false);

		// --- Stage 2: Tooth Long Axis ---
		Material crownAnchorMat = CreateOrUpdateMaterial(
			$"{outFolderPath}/M_Seg_CrownAnchor.mat", simpleLit,
			new Color(0.083437f, 0.707547f, 0.589183f, 1f), // #15B496
			transparent: false, doubleSided: false, smoothness: 0.25f, specularHighlights: false);

		Material axisRodMat = CreateOrUpdateMaterial(
			$"{outFolderPath}/M_Seg_AxisRod.mat", unlit,
			new Color(0.074912f, 0.069064f, 0.150943f, 1f), // #131226
			transparent: false, doubleSided: false);

		Material axisHandleMat = CreateOrUpdateMaterial(
			$"{outFolderPath}/M_Seg_AxisHandle.mat", simpleLit,
			new Color(0.050226f, 0.041429f, 0.179245f, 1f), // #0D0B2E
			transparent: false, doubleSided: false, smoothness: 0.28f, specularHighlights: false);

		Material axisArrowConeMat = CreateOrUpdateMaterial(
			$"{outFolderPath}/M_Seg_AxisArrowCone.mat", simpleLit,
			new Color(0.007854f, 0.002002f, 0.084906f, 1f), // #020116
			transparent: false, doubleSided: false, smoothness: 0.28f, specularHighlights: false);

		Material axisHoverMat = CreateOrUpdateMaterial(
			$"{outFolderPath}/M_Seg_AxisHoverHighlight.mat", simpleLit,
			Hex("#38BDF8"),
			transparent: false, doubleSided: false, smoothness: 0.33f, specularHighlights: false);

		// --- Stage 4: Extracted Meshes ---
		Material segToothMat = CreateOrUpdateMaterial(
			$"{outFolderPath}/M_Seg_ToothPorcelain.mat", simpleLit,
			Hex("#EFECE4"),
			transparent: false, doubleSided: true, smoothness: 0.22f, specularHighlights: false);

		Material segGingivaMat = CreateOrUpdateMaterial(
			$"{outFolderPath}/M_Seg_GingivaRoseClay.mat", simpleLit,
			Hex("#C47F88"),
			transparent: false, doubleSided: true, smoothness: 0.18f, specularHighlights: false);

		Material segToothSelectedMat = CreateOrUpdateMaterial(
			$"{outFolderPath}/M_Seg_ToothSelectedCyan.mat", simpleLit,
			new Color(0.097321f, 0.615795f, 0.764151f, 1f), // #199DC3
			transparent: false, doubleSided: true, smoothness: 0.28f, specularHighlights: false);

		AssetDatabase.SaveAssets();
		AssetDatabase.Refresh();

		// Wire directly into Config in the currently open scene (if found)
		Config cfg = Object.FindFirstObjectByType<Config>(FindObjectsInactive.Include);
		if (cfg != null)
		{
			Undo.RecordObject(cfg, "Assign Generated Segmentation Materials");

			cfg.toothMesialMat = mesialMat;
			cfg.toothDistalMat = distalMat;
			cfg.toothDiskMat = diskNormalMat;
			cfg.toothDiskSelectedMat = diskSelectedMat;
			cfg.toothCaliperBracketMat = caliperNormalMat;
			cfg.toothCaliperBracketSelectedMat = caliperSelectedMat;

			cfg.toothCrownAnchorMat = crownAnchorMat;
			cfg.toothAxisMat = axisRodMat;
			cfg.toothAxisHandleMat = axisHandleMat;
			cfg.toothAxisArrowConeMat = axisArrowConeMat;
			cfg.toothAxisHoverHighlightMat = axisHoverMat;

			cfg.fdiNumberTextColor = Color.white;
			cfg.fdiNumberOutlineColor = Color.black;

			cfg.segmentedToothMaterial = segToothMat;
			cfg.segmentedGingivaMaterial = segGingivaMat;
			cfg.selectedToothHighlightMaterial = segToothSelectedMat;

			EditorUtility.SetDirty(cfg);
			if (cfg.gameObject.scene.IsValid())
			{
				EditorSceneManager.MarkSceneDirty(cfg.gameObject.scene);
			}

			Debug.Log($"[SegmentationMaterialGenerator] Generated 14 materials in '{outFolderPath}' and assigned all slots on Config ('{cfg.gameObject.name}'). Press Ctrl+S to save the scene.");
		}
		else
		{
			Debug.LogWarning($"[SegmentationMaterialGenerator] Generated 14 materials in '{outFolderPath}', but no Config component was found in the open scene. Open your main scene and re-run to auto-assign.");
		}

		Object folderAsset = AssetDatabase.LoadAssetAtPath<Object>(outFolderPath);
		if (folderAsset != null) EditorGUIUtility.PingObject(folderAsset);
	}

	private static Material CreateOrUpdateMaterial(
		string assetPath,
		Shader shader,
		Color color,
		bool transparent,
		bool doubleSided,
		float smoothness = 0.2f,
		bool specularHighlights = false)
	{
		Material mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
		bool isNew = mat == null;

		if (isNew)
		{
			mat = new Material(shader);
		}
		else if (mat.shader != shader)
		{
			mat.shader = shader;
		}

		mat.color = color;
		if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
		if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);

		if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
		if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.5f, 0.5f, 0.5f, smoothness));

		if (mat.HasProperty("_SpecularHighlights"))
		{
			mat.SetFloat("_SpecularHighlights", specularHighlights ? 1f : 0f);
			bool isSimpleLit = shader != null && shader.name.Contains("Simple Lit");

			if (isSimpleLit)
			{
				mat.DisableKeyword("_SPECULARHIGHLIGHTS_OFF");
				if (specularHighlights) mat.EnableKeyword("_SPECULAR_COLOR");
				else mat.DisableKeyword("_SPECULAR_COLOR");
			}
			else
			{
				if (specularHighlights) mat.DisableKeyword("_SPECULARHIGHLIGHTS_OFF");
				else mat.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
			}
		}

		float cullValue = doubleSided ? (float)CullMode.Off : (float)CullMode.Back;
		if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", cullValue);
		if (mat.HasProperty("_CullMode")) mat.SetFloat("_CullMode", cullValue);
		if (mat.HasProperty("_RenderFace")) mat.SetFloat("_RenderFace", doubleSided ? 0f : 2f);
		mat.doubleSidedGI = doubleSided;

		if (transparent)
		{
			if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
			if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
			if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
			if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
			if (mat.HasProperty("_SrcBlendAlpha")) mat.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
			if (mat.HasProperty("_DstBlendAlpha")) mat.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
			if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
			if (mat.HasProperty("_AlphaClip")) mat.SetFloat("_AlphaClip", 0f);
			mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
			mat.SetOverrideTag("RenderType", "Transparent");
			mat.renderQueue = (int)RenderQueue.Transparent;
		}
		else
		{
			if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 0f);
			if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)BlendMode.One);
			if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)BlendMode.Zero);
			if (mat.HasProperty("_SrcBlendAlpha")) mat.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
			if (mat.HasProperty("_DstBlendAlpha")) mat.SetFloat("_DstBlendAlpha", (float)BlendMode.Zero);
			if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 1f);
			if (mat.HasProperty("_AlphaClip")) mat.SetFloat("_AlphaClip", 0f);
			mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
			mat.SetOverrideTag("RenderType", "Opaque");
			mat.renderQueue = (int)RenderQueue.Geometry;
		}

		if (isNew)
		{
			AssetDatabase.CreateAsset(mat, assetPath);
		}
		else
		{
			EditorUtility.SetDirty(mat);
		}

		return mat;
	}

	private static string EnsureFolderExists(string parentFolder, string childFolderName)
	{
		string fullPath = $"{parentFolder}/{childFolderName}";
		if (!AssetDatabase.IsValidFolder(fullPath))
		{
			AssetDatabase.CreateFolder(parentFolder, childFolderName);
		}

		return fullPath;
	}

	private static Color Hex(string hex, float alpha = 1f)
	{
		if (ColorUtility.TryParseHtmlString(hex, out Color c))
		{
			c.a = alpha;
			return c;
		}
		return new Color(1f, 0f, 1f, alpha);
	}
}
#endif
