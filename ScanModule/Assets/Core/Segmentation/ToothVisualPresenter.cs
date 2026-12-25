using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ScanModule.Segmentation
{
	/// <summary>
	/// Owns construction, layout, styling, and per-stage visibility of all Stage 1-3 tooth visuals:
	/// separating disks, 3-sided caliper brackets, billboarded FDI labels, crown anchor dots,
	/// long-axis rods, conical arrowheads, and collider-less axis tilt handles.
	/// </summary>
	public sealed class ToothVisualPresenter
	{
		private readonly SegmentationVisualResources _resources;
		private readonly ScanMeshBackupStore _backupStore;

		public ToothVisualPresenter(SegmentationVisualResources resources, ScanMeshBackupStore backupStore)
		{
			_resources = resources ?? throw new ArgumentNullException(nameof(resources));
			_backupStore = backupStore ?? throw new ArgumentNullException(nameof(backupStore));
		}

		public SegmentationVisualComponents GetStageVisualMask(SegmentationStage stage)
		{
			if (Config.Instance == null) return SegmentationVisualComponents.Everything;
			return stage switch
			{
				SegmentationStage.MarkPairs       => Config.Instance.stage1PairsVisuals,
				SegmentationStage.EditAxes        => Config.Instance.stage2AxesVisuals,
				SegmentationStage.DefineBounds    => Config.Instance.stage3BoundsVisuals,
				SegmentationStage.ExtractedMeshes => Config.Instance.stage4ExtractedVisuals,
				_                                 => SegmentationVisualComponents.None
			};
		}

		public void ApplyStageVisualVisibility(ScanController scan, SegmentationStage currentStage)
		{
			if (scan == null) return;
			SegmentationVisualComponents mask = GetStageVisualMask(currentStage);
			bool handlesInteractable = (currentStage == SegmentationStage.EditAxes) && ((mask & SegmentationVisualComponents.AxisHandle) != 0);
			ApplyVisualMask(scan, mask, handlesInteractable);
		}

		public void ApplyVisualMask(ScanController scan, SegmentationVisualComponents mask, bool handlesInteractable = false)
		{
			if (scan == null) return;

			bool showPairPoints = (mask & SegmentationVisualComponents.MesialDistalPoints) != 0;
			bool showDisks      = (mask & SegmentationVisualComponents.SeparatingDisks) != 0;
			bool showCaliper    = (mask & SegmentationVisualComponents.CaliperBracket) != 0;
			bool showNumbers    = (mask & SegmentationVisualComponents.FdiNumbers) != 0;
			bool showCrownDot   = (mask & SegmentationVisualComponents.CrownAnchorDot) != 0;
			bool showAxisRod    = (mask & SegmentationVisualComponents.AxisRod) != 0;
			bool showAxisHandle = (mask & SegmentationVisualComponents.AxisHandle) != 0;
			bool showAxisArrow  = (mask & SegmentationVisualComponents.AxisArrowHead) != 0;
			bool showSplines    = (mask & SegmentationVisualComponents.MarginSplines) != 0;

			bool anyPairRootChild = showDisks || showCaliper || showNumbers;
			bool anyAxisRootChild = showCrownDot || showAxisRod || showAxisHandle || showAxisArrow;

			foreach (var kvp in scan.TeethData)
			{
				ToothData t = kvp.Value;

				if (t.mesialMarkObj != null) t.mesialMarkObj.SetActive(showPairPoints);
				if (t.distalMarkObj != null) t.distalMarkObj.SetActive(showPairPoints);

				if (t.pairVisualsRoot != null) t.pairVisualsRoot.SetActive(anyPairRootChild);
				if (t.mesialDiskObj != null) t.mesialDiskObj.SetActive(showDisks);
				if (t.distalDiskObj != null) t.distalDiskObj.SetActive(showDisks);
				if (t.caliperLeftArmObj != null) t.caliperLeftArmObj.SetActive(showCaliper);
				if (t.caliperTopBarObj != null) t.caliperTopBarObj.SetActive(showCaliper);
				if (t.caliperRightArmObj != null) t.caliperRightArmObj.SetActive(showCaliper);
				if (t.fdiLabelObj != null) t.fdiLabelObj.SetActive(showNumbers);

				if (t.axisVisualsRoot != null) t.axisVisualsRoot.SetActive(anyAxisRootChild);
				if (t.crownAnchorDotObj != null) t.crownAnchorDotObj.SetActive(showCrownDot);
				if (t.axisRodObj != null) t.axisRodObj.SetActive(showAxisRod);
				if (t.axisRedHandleObj != null) t.axisRedHandleObj.SetActive(showAxisHandle);
				if (t.axisArrowHeadObj != null) t.axisArrowHeadObj.SetActive(showAxisArrow);

				t.axisHandleComponent?.SetInteractable(handlesInteractable);

				if (t.marginSpline != null) t.marginSpline.gameObject.SetActive(showSplines);
			}
		}

		public void HandleVisualConfigChanged(
			IReadOnlyList<ScanController> activeScans,
			SegmentationStage currentStage,
			int currentToothFdi,
			int hoveredAxisFdi)
		{
			if (Config.Instance == null || activeScans == null || activeScans.Count == 0) return;

			_resources.EnsureInitialized();
			float markBaseScale = SegmentationVisualResources.GetMarkBaseScale();

			for (int i = 0; i < activeScans.Count; i++)
			{
				ScanController scan = activeScans[i];
				if (scan == null) continue;

				Vector3 archUp = _backupStore.GetArchUpLocal(scan);

				foreach (var kvp in scan.TeethData)
				{
					ToothData t = kvp.Value;

					if (t.mesialMarkObj != null)
					{
						t.mesialMarkObj.transform.localScale = Vector3.one * (markBaseScale * Config.Instance.toothPairMarkScaleMult);
						SegmentationVisualResources.SetRendererMaterial(t.mesialMarkObj, _resources.MesialPointMaterial);
					}
					if (t.distalMarkObj != null)
					{
						t.distalMarkObj.transform.localScale = Vector3.one * (markBaseScale * Config.Instance.toothPairMarkScaleMult);
						SegmentationVisualResources.SetRendererMaterial(t.distalMarkObj, _resources.DistalPointMaterial);
					}

					if (t.HasWidthPair)
					{
						float width = Vector3.Distance(t.mesialPointLocal.Value, t.distalPointLocal.Value);
						float diskRadius = width * Config.Instance.toothDiskRadiusMult;
						if (t.mesialDiskObj != null) t.mesialDiskObj.transform.localScale = Vector3.one * diskRadius;
						if (t.distalDiskObj != null) t.distalDiskObj.transform.localScale = Vector3.one * diskRadius;

						if (t.fdiLabelObj != null && t.fdiLabelObj.TryGetComponent<TextMeshPro>(out var tmp))
						{
							ApplyFdiLabelStyle(tmp, width);
						}

						Vector3 axisDir = (t.axisDirectionLocal ?? archUp).normalized;
						if (t.HasAxis)
						{
							UpdateAxisAndDiskTransformsInPlace(scan, t);
						}
						else
						{
							UpdateCaliperAndLabelTransforms(t, axisDir);
						}
					}

					if (t.crownAnchorDotObj != null)
					{
						t.crownAnchorDotObj.transform.localScale = Vector3.one * (markBaseScale * Config.Instance.crownAnchorDotScaleMult);
						SegmentationVisualResources.SetRendererMaterial(t.crownAnchorDotObj, _resources.CrownAnchorMaterial);
					}

					RefreshAxisHandleAppearance(t, currentStage, currentToothFdi, hoveredAxisFdi);
				}

				ApplyStageVisualVisibility(scan, currentStage);
			}
		}

		public float ComputeToothCrownTopOffsetLocal(ScanController scan, ToothData tooth, Vector3 yAxis)
		{
			Vector3 p1 = tooth.mesialPointLocal.Value;
			Vector3 p2 = tooth.distalPointLocal.Value;
			Vector3 mid = (p1 + p2) * 0.5f;
			float width = Vector3.Distance(p1, p2);

			Vector3 xMd = Vector3.ProjectOnPlane(p2 - p1, yAxis).normalized;
			if (xMd.sqrMagnitude < 1e-4f) xMd = (p2 - p1).normalized;
			Vector3 zBl = Vector3.Cross(xMd, yAxis).normalized;
			if (zBl.sqrMagnitude < 1e-4f) zBl = Vector3.forward;

			float maxHeight = Mathf.Max(
				Vector3.Dot(p1 - mid, yAxis),
				Vector3.Dot(p2 - mid, yAxis)
			);

			if (tooth.crownSurfacePointLocal.HasValue)
			{
				maxHeight = Mathf.Max(maxHeight, Vector3.Dot(tooth.crownSurfacePointLocal.Value - mid, yAxis));
			}

			MeshCollider raycastCol = ScanMeshBackupStore.GetScanRaycastCollider(scan);
			if (raycastCol != null)
			{
				Transform scanT = scan.transform;
				Vector3 rayDirWorld = scanT.TransformDirection(-yAxis).normalized;
				float maxDistWorld = width * 3.5f * scanT.lossyScale.x;
				float[] offsets = { -0.30f, 0f, 0.30f };

				foreach (float ox in offsets)
				{
					foreach (float oz in offsets)
					{
						Vector3 sampleBase = mid + (xMd * (ox * width)) + (zBl * (oz * width));
						Vector3 rayOriginWorld = scanT.TransformPoint(sampleBase + (yAxis * (width * 2.0f)));
						if (raycastCol.Raycast(new Ray(rayOriginWorld, rayDirWorld), out RaycastHit hit, maxDistWorld))
						{
							Vector3 hitLocal = scanT.InverseTransformPoint(hit.point);
							float h = Vector3.Dot(hitLocal - mid, yAxis);
							if (h > maxHeight && h < width * 1.6f)
							{
								maxHeight = h;
							}
						}
					}
				}
			}

			if (_backupStore.TryGetBackupVertices(scan, out Vector3[] verts))
			{
				float radSq = (width * 0.44f) * (width * 0.44f);
				float maxAllowedY = width * 1.6f;
				float minAllowedY = -width * 0.6f;

				for (int i = 0; i < verts.Length; i++)
				{
					Vector3 rel = verts[i] - mid;
					float y = Vector3.Dot(rel, yAxis);
					if (y <= maxHeight || y > maxAllowedY || y < minAllowedY) continue;

					Vector3 radial = rel - (yAxis * y);
					if (radial.sqrMagnitude <= radSq)
					{
						maxHeight = y;
					}
				}
			}

			return maxHeight;
		}

		public void BuildOrUpdatePairVisuals(
			ScanController scan,
			ToothData tooth,
			SegmentationStage currentStage,
			int currentToothFdi,
			int hoveredAxisFdi)
		{
			if (scan == null || tooth == null || !tooth.HasWidthPair) return;
			if (tooth.pairVisualsRoot != null) UnityEngine.Object.Destroy(tooth.pairVisualsRoot);

			_resources.EnsureInitialized();

			Transform scanT = scan.transform;
			Vector3 p1 = tooth.mesialPointLocal.Value;
			Vector3 p2 = tooth.distalPointLocal.Value;
			float width = Vector3.Distance(p1, p2);
			if (width < 1e-4f) return;

			Vector3 archUp = _backupStore.GetArchUpLocal(scan);
			Vector3 yAxis = (tooth.axisDirectionLocal ?? archUp).normalized;

			tooth.crownTopHeightLocal = ComputeToothCrownTopOffsetLocal(scan, tooth, yAxis);

			Vector3 xMd = (p2 - p1).normalized;
			Vector3 zBl = Vector3.Cross(xMd, yAxis).normalized;
			if (zBl.sqrMagnitude < 1e-4f) zBl = Vector3.forward;
			Vector3 diskNormal = Vector3.Cross(yAxis, zBl).normalized;

			GameObject root = new($"ToothPairVisuals_{tooth.fdiNumber}");
			root.transform.SetParent(scanT, false);
			tooth.pairVisualsRoot = root;

			float diskRadius = width * Config.Instance.toothDiskRadiusMult;
			tooth.mesialDiskObj = SpawnInterproximalDisk(root.transform, "Disk_Mesial", p1, diskNormal, yAxis, diskRadius);
			tooth.distalDiskObj = SpawnInterproximalDisk(root.transform, "Disk_Distal", p2, diskNormal, yAxis, diskRadius);

			Material bracketMat = _resources.CaliperNormalMaterial;
			tooth.caliperLeftArmObj = CreateThinBar(root.transform, "Caliper_LeftArm", bracketMat);
			tooth.caliperTopBarObj = CreateThinBar(root.transform, "Caliper_TopBar", bracketMat);
			tooth.caliperRightArmObj = CreateThinBar(root.transform, "Caliper_RightArm", bracketMat);

			GameObject labelObj = new($"FDI_Label_{tooth.fdiNumber}");
			labelObj.transform.SetParent(root.transform, false);
			labelObj.AddComponent<FdiLabelBillboard>();
			tooth.fdiLabelObj = labelObj;

			TextMeshPro tmp = labelObj.AddComponent<TextMeshPro>();
			tmp.text = tooth.fdiNumber.ToString();
			tmp.alignment = TextAlignmentOptions.Center;
			tmp.sortingOrder = 15;
			ApplyFdiLabelStyle(tmp, width);

			UpdateCaliperAndLabelTransforms(tooth, yAxis);
			RefreshAxisHandleAppearance(tooth, currentStage, currentToothFdi, hoveredAxisFdi);
		}

		public void UpdatePairVisualsInPlace(
			ScanController scan,
			ToothData tooth,
			SegmentationStage currentStage,
			int currentToothFdi,
			int hoveredAxisFdi)
		{
			if (scan == null || tooth == null || !tooth.HasWidthPair) return;
			if (tooth.pairVisualsRoot == null)
			{
				BuildOrUpdatePairVisuals(scan, tooth, currentStage, currentToothFdi, hoveredAxisFdi);
				ApplyStageVisualVisibility(scan, currentStage);
				return;
			}

			Vector3 p1 = tooth.mesialPointLocal.Value;
			Vector3 p2 = tooth.distalPointLocal.Value;
			float width = Vector3.Distance(p1, p2);
			if (width < 1e-4f) return;

			Vector3 archUp = _backupStore.GetArchUpLocal(scan);
			Vector3 yAxis = (tooth.axisDirectionLocal ?? archUp).normalized;
			Vector3 xMd = (p2 - p1).normalized;
			Vector3 zBl = Vector3.Cross(xMd, yAxis).normalized;
			if (zBl.sqrMagnitude < 1e-4f) zBl = Vector3.forward;
			Vector3 diskNormal = Vector3.Cross(yAxis, zBl).normalized;
			Quaternion diskRot = Quaternion.LookRotation(diskNormal, yAxis);
			float diskRadius = width * Config.Instance.toothDiskRadiusMult;

			if (tooth.mesialDiskObj != null)
			{
				tooth.mesialDiskObj.transform.SetLocalPositionAndRotation(p1, diskRot);
				tooth.mesialDiskObj.transform.localScale = Vector3.one * diskRadius;
			}
			if (tooth.distalDiskObj != null)
			{
				tooth.distalDiskObj.transform.SetLocalPositionAndRotation(p2, diskRot);
				tooth.distalDiskObj.transform.localScale = Vector3.one * diskRadius;
			}
			if (tooth.fdiLabelObj != null && tooth.fdiLabelObj.TryGetComponent<TextMeshPro>(out var tmp))
			{
				tmp.fontSize = width * Config.Instance.fdiNumberFontSizeMult;
			}

			UpdateCaliperAndLabelTransforms(tooth, yAxis);
		}

		public void UpdateCaliperAndLabelTransforms(ToothData tooth, Vector3 axisDir)
		{
			if (tooth == null || !tooth.HasWidthPair) return;

			Vector3 p1 = tooth.mesialPointLocal.Value;
			Vector3 p2 = tooth.distalPointLocal.Value;
			Vector3 mid = (p1 + p2) * 0.5f;
			float width = Vector3.Distance(p1, p2);
			axisDir = axisDir.normalized;

			float h1 = Vector3.Dot(p1 - mid, axisDir);
			float h2 = Vector3.Dot(p2 - mid, axisDir);
			float topPlaneOffset = Mathf.Max(h1, h2, tooth.crownTopHeightLocal) + (width * Config.Instance.caliperCrownClearanceMult);

			Vector3 topP1 = p1 + (axisDir * (topPlaneOffset - h1));
			Vector3 topP2 = p2 + (axisDir * (topPlaneOffset - h2));

			float barThickness = (Config.Instance.splineRadius * Config.Instance.caliperBarThicknessMult) / Config.Instance.scanScale;
			PositionCylinderBetween(tooth.caliperLeftArmObj, p1, topP1, barThickness);
			PositionCylinderBetween(tooth.caliperTopBarObj, topP1, topP2, barThickness);
			PositionCylinderBetween(tooth.caliperRightArmObj, p2, topP2, barThickness);

			if (tooth.fdiLabelObj != null)
			{
				float labelOffset = Mathf.Max(tooth.crownTopHeightLocal, Mathf.Max(h1, h2)) + (width * Config.Instance.fdiNumberExtraOffsetMult);
				tooth.fdiLabelObj.transform.localPosition = mid + (axisDir * labelOffset);
			}
		}

		public void ComputeAxisDistances(ToothData tooth, Vector3 axisDir, out float handleDist, out float arrowBaseDist, out float coneLength)
		{
			Vector3 p1 = tooth.mesialPointLocal.Value;
			Vector3 p2 = tooth.distalPointLocal.Value;
			Vector3 mid = (p1 + p2) * 0.5f;
			float width = Vector3.Distance(p1, p2);
			Vector3 crownPt = tooth.crownSurfacePointLocal.Value;

			float h1 = Vector3.Dot(p1 - mid, axisDir);
			float h2 = Vector3.Dot(p2 - mid, axisDir);
			float topPlaneOffset = Mathf.Max(h1, h2, tooth.crownTopHeightLocal) + (width * Config.Instance.caliperCrownClearanceMult);
			float crownOffset = Vector3.Dot(crownPt - mid, axisDir);
			float distToCaliperBar = Mathf.Max(topPlaneOffset - crownOffset, width * 0.25f);

			handleDist = distToCaliperBar + (width * Config.Instance.axisHandleHeightMult);
			coneLength = width * Config.Instance.axisArrowConeLengthMult;
			arrowBaseDist = handleDist + (width * Config.Instance.axisArrowHeightAboveHandleMult);
		}

		public void BuildOrUpdateAxisVisuals(
			ScanController scan,
			ToothData tooth,
			SegmentationStage currentStage,
			int currentToothFdi,
			int hoveredAxisFdi)
		{
			if (scan == null || tooth == null || !tooth.HasAxis || !tooth.HasWidthPair) return;
			if (tooth.axisVisualsRoot != null) UnityEngine.Object.Destroy(tooth.axisVisualsRoot);

			_resources.EnsureInitialized();

			Vector3 p1 = tooth.mesialPointLocal.Value;
			Vector3 p2 = tooth.distalPointLocal.Value;
			float width = Vector3.Distance(p1, p2);
			Vector3 crownPt = tooth.crownSurfacePointLocal.Value;
			Vector3 axisDir = tooth.axisDirectionLocal.Value.normalized;

			Vector3 xMd = (p2 - p1).normalized;
			Vector3 zBl = Vector3.Cross(xMd, axisDir).normalized;
			if (zBl.sqrMagnitude < 1e-4f) zBl = Vector3.forward;
			Quaternion handleRot = Quaternion.LookRotation(zBl, axisDir);

			ComputeAxisDistances(tooth, axisDir, out float handleDist, out float arrowBaseDist, out float coneLength);

			GameObject root = new($"ToothAxis_{tooth.fdiNumber}");
			root.transform.SetParent(scan.transform, false);
			tooth.axisVisualsRoot = root;

			float markBaseScale = SegmentationVisualResources.GetMarkBaseScale();
			Material rodMat = _resources.AxisRodMaterial;
			Material crownDotMat = _resources.CrownAnchorMaterial;
			Material coneMat = _resources.AxisArrowConeMaterial;

			// 1. Crown Surface Anchor Dot
			GameObject crownDot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
			UnityEngine.Object.Destroy(crownDot.GetComponent<Collider>());
			crownDot.name = "CrownAnchorDot";
			crownDot.transform.SetParent(root.transform, false);
			crownDot.transform.localPosition = crownPt;
			crownDot.transform.localScale = Vector3.one * (markBaseScale * Config.Instance.crownAnchorDotScaleMult);
			SegmentationVisualResources.SetRendererMaterial(crownDot, crownDotMat);
			tooth.crownAnchorDotObj = crownDot;

			// 2. Long Axis Rod extending from crownPt to the base of the Arrow Head
			GameObject shaft = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
			UnityEngine.Object.Destroy(shaft.GetComponent<Collider>());
			shaft.name = "AxisRod";
			shaft.transform.SetParent(root.transform, false);
			float rodThickness = (Config.Instance.splineRadius * Config.Instance.axisRodThicknessMult) / Config.Instance.scanScale;
			shaft.transform.localPosition = crownPt + (axisDir * (arrowBaseDist * 0.5f));
			shaft.transform.localRotation = Quaternion.FromToRotation(Vector3.up, axisDir);
			shaft.transform.localScale = new Vector3(rodThickness, arrowBaseDist * 0.5f, rodThickness);
			SegmentationVisualResources.SetRendererMaterial(shaft, rodMat);
			tooth.axisRodObj = shaft;

			// 3. Sharp 3D Conical Arrow Head pointing outward along the Tooth Long Axis
			GameObject arrowHead = new("AxisArrowHead");
			arrowHead.transform.SetParent(root.transform, false);
			arrowHead.transform.localPosition = crownPt + (axisDir * arrowBaseDist);
			arrowHead.transform.localRotation = Quaternion.FromToRotation(Vector3.up, axisDir);
			float coneRadius = width * Config.Instance.axisArrowConeRadiusMult;
			arrowHead.transform.localScale = new Vector3(coneRadius, coneLength, coneRadius);

			MeshFilter arrowMf = arrowHead.AddComponent<MeshFilter>();
			arrowMf.sharedMesh = _resources.SharedArrowheadMesh;
			MeshRenderer arrowMr = arrowHead.AddComponent<MeshRenderer>();
			arrowMr.sharedMaterial = coneMat;
			tooth.axisArrowHeadObj = arrowHead;

			// 4. Axis Handle Box (3D cube; NO Collider / NO XRGrabInteractable so G moves the whole scan cleanly!)
			GameObject axisHandle = GameObject.CreatePrimitive(PrimitiveType.Cube);
			UnityEngine.Object.Destroy(axisHandle.GetComponent<Collider>());
			axisHandle.name = $"AxisHandle_{tooth.fdiNumber}";
			axisHandle.transform.SetParent(root.transform, false);
			axisHandle.transform.SetLocalPositionAndRotation(crownPt + (axisDir * handleDist), handleRot);

			ToothAxisHandle handleComp = axisHandle.AddComponent<ToothAxisHandle>();
			handleComp.Initialize(scan, tooth.fdiNumber);
			handleComp.SetInteractable(currentStage == SegmentationStage.EditAxes);

			tooth.axisRedHandleObj = axisHandle;
			tooth.axisHandleComponent = handleComp;

			RefreshAxisHandleAppearance(tooth, currentStage, currentToothFdi, hoveredAxisFdi);
		}

		public void UpdateAxisAndDiskTransformsInPlace(ScanController scan, ToothData tooth)
		{
			if (tooth == null || !tooth.HasAxis || !tooth.HasWidthPair) return;

			Vector3 p1 = tooth.mesialPointLocal.Value;
			Vector3 p2 = tooth.distalPointLocal.Value;
			float width = Vector3.Distance(p1, p2);
			Vector3 crownPt = tooth.crownSurfacePointLocal.Value;
			Vector3 axisDir = tooth.axisDirectionLocal.Value.normalized;

			Vector3 xMd = (p2 - p1).normalized;
			Vector3 zBl = Vector3.Cross(xMd, axisDir).normalized;
			if (zBl.sqrMagnitude < 1e-4f) zBl = Vector3.forward;
			Quaternion handleRot = Quaternion.LookRotation(zBl, axisDir);

			ComputeAxisDistances(tooth, axisDir, out float handleDist, out float arrowBaseDist, out float coneLength);
			float rodThickness = (Config.Instance.splineRadius * Config.Instance.axisRodThicknessMult) / Config.Instance.scanScale;

			if (tooth.axisRodObj != null)
			{
				tooth.axisRodObj.transform.localPosition = crownPt + (axisDir * (arrowBaseDist * 0.5f));
				tooth.axisRodObj.transform.localRotation = Quaternion.FromToRotation(Vector3.up, axisDir);
				tooth.axisRodObj.transform.localScale = new Vector3(rodThickness, arrowBaseDist * 0.5f, rodThickness);
			}

			if (tooth.axisArrowHeadObj != null)
			{
				float coneRadius = width * Config.Instance.axisArrowConeRadiusMult;
				tooth.axisArrowHeadObj.transform.localPosition = crownPt + (axisDir * arrowBaseDist);
				tooth.axisArrowHeadObj.transform.localRotation = Quaternion.FromToRotation(Vector3.up, axisDir);
				tooth.axisArrowHeadObj.transform.localScale = new Vector3(coneRadius, coneLength, coneRadius);
			}

			if (tooth.axisRedHandleObj != null)
			{
				tooth.axisRedHandleObj.transform.SetLocalPositionAndRotation(crownPt + (axisDir * handleDist), handleRot);
			}

			Vector3 diskNormal = Vector3.Cross(axisDir, zBl).normalized;
			Quaternion diskRot = Quaternion.LookRotation(diskNormal, axisDir);

			if (tooth.mesialDiskObj != null) tooth.mesialDiskObj.transform.localRotation = diskRot;
			if (tooth.distalDiskObj != null) tooth.distalDiskObj.transform.localRotation = diskRot;

			UpdateCaliperAndLabelTransforms(tooth, axisDir);
		}

		public void SetAxisHandlesInteractable(ScanController scan, bool interactable)
		{
			if (scan == null) return;
			foreach (var kvp in scan.TeethData)
			{
				kvp.Value.axisHandleComponent?.SetInteractable(interactable);
			}
		}

		public void HighlightActiveToothAxis(
			IReadOnlyList<ScanController> activeScans,
			SegmentationStage currentStage,
			int currentToothFdi,
			int hoveredAxisFdi)
		{
			if (activeScans == null) return;
			for (int i = 0; i < activeScans.Count; i++)
			{
				ScanController scan = activeScans[i];
				if (scan == null) continue;
				foreach (var kvp in scan.TeethData)
				{
					RefreshAxisHandleAppearance(kvp.Value, currentStage, currentToothFdi, hoveredAxisFdi);
				}
			}
		}

		public void RefreshAxisHandleAppearance(
			ToothData t,
			SegmentationStage currentStage,
			int currentToothFdi,
			int hoveredAxisFdi)
		{
			if (t == null) return;
			_resources.EnsureInitialized();

			bool isSelected = (currentStage == SegmentationStage.EditAxes && t.fdiNumber == currentToothFdi);
			bool isHovered = (currentStage == SegmentationStage.EditAxes && t.fdiNumber == hoveredAxisFdi);
			bool isHighlighted = isHovered || isSelected;

			Material rodMat = _resources.AxisRodMaterial;
			Material handleMat = _resources.AxisHandleMaterial;
			Material coneMat = _resources.AxisArrowConeMaterial;
			Material hiMat = _resources.AxisHoverHighlightMaterial;

			if (t.axisRodObj != null)
			{
				SegmentationVisualResources.SetRendererMaterial(t.axisRodObj, rodMat);
			}

			if (t.axisRedHandleObj != null)
			{
				float markBaseScale = SegmentationVisualResources.GetMarkBaseScale();
				float scaleMult = isHovered
					? Config.Instance.axisHandleHoveredScaleMult
					: (isSelected ? Config.Instance.axisHandleSelectedScaleMult : Config.Instance.axisHandleScaleMult);
				t.axisRedHandleObj.transform.localScale = Vector3.one * (markBaseScale * scaleMult);
				SegmentationVisualResources.SetRendererMaterial(t.axisRedHandleObj, isHighlighted ? hiMat : handleMat);
			}

			if (t.axisArrowHeadObj != null)
			{
				SegmentationVisualResources.SetRendererMaterial(t.axisArrowHeadObj, isHighlighted ? hiMat : coneMat);
			}

			Material diskMat = isHighlighted ? _resources.DiskSelectedMaterial : _resources.DiskNormalMaterial;
			SegmentationVisualResources.SetRendererMaterial(t.mesialDiskObj, diskMat);
			SegmentationVisualResources.SetRendererMaterial(t.distalDiskObj, diskMat);

			Material caliperMat = isHighlighted ? _resources.CaliperSelectedMaterial : _resources.CaliperNormalMaterial;
			SegmentationVisualResources.SetRendererMaterial(t.caliperLeftArmObj, caliperMat);
			SegmentationVisualResources.SetRendererMaterial(t.caliperTopBarObj, caliperMat);
			SegmentationVisualResources.SetRendererMaterial(t.caliperRightArmObj, caliperMat);
		}

		private void ApplyFdiLabelStyle(TextMeshPro tmp, float toothWidth)
		{
			if (tmp == null || Config.Instance == null) return;

			ShaderUtilities.GetShaderPropertyIDs();
			tmp.fontSize = toothWidth * Config.Instance.fdiNumberFontSizeMult;

			Material customMat = Config.Instance.fdiNumberTextMaterial;
			bool customIsTmp = customMat != null && customMat.shader != null &&
				customMat.shader.name.IndexOf("TextMeshPro", StringComparison.OrdinalIgnoreCase) >= 0;

			Material sourceTmpMat = customIsTmp
				? customMat
				: (tmp.font != null && tmp.font.material != null ? tmp.font.material : tmp.fontSharedMaterial);

			Material runtimeMat = _resources.GetOrCreateFdiLabelRuntimeMaterial(sourceTmpMat);
			if (runtimeMat != null)
			{
				float outlineW = Mathf.Clamp01(Config.Instance.fdiNumberOutlineWidth);
				if (outlineW > 0.001f)
					runtimeMat.EnableKeyword("OUTLINE_ON");
				else
					runtimeMat.DisableKeyword("OUTLINE_ON");

				if (runtimeMat.HasProperty(ShaderUtilities.ID_OutlineWidth))
					runtimeMat.SetFloat(ShaderUtilities.ID_OutlineWidth, outlineW);
				if (runtimeMat.HasProperty(ShaderUtilities.ID_OutlineColor))
					runtimeMat.SetColor(ShaderUtilities.ID_OutlineColor, Config.Instance.fdiNumberOutlineColor);

				tmp.fontSharedMaterial = runtimeMat;
			}

			if (customMat != null && !customIsTmp)
			{
				Color matColor = customMat.HasProperty("_BaseColor")
					? customMat.GetColor("_BaseColor")
					: (customMat.HasProperty("_Color") ? customMat.GetColor("_Color") : Config.Instance.fdiNumberTextColor);
				tmp.color = matColor;
			}
			else
			{
				tmp.color = Config.Instance.fdiNumberTextColor;
			}

			tmp.UpdateMeshPadding();
			tmp.ForceMeshUpdate(true, true);
		}

		private GameObject SpawnInterproximalDisk(Transform parent, string name, Vector3 localPos, Vector3 normalLocal, Vector3 upLocal, float radius)
		{
			GameObject diskObj = new(name);
			diskObj.transform.SetParent(parent, false);
			diskObj.transform.localPosition = localPos;
			diskObj.transform.localRotation = Quaternion.LookRotation(normalLocal, upLocal);
			diskObj.transform.localScale = Vector3.one * radius;

			MeshFilter mf = diskObj.AddComponent<MeshFilter>();
			mf.sharedMesh = _resources.SharedDiskMesh;

			MeshRenderer mr = diskObj.AddComponent<MeshRenderer>();
			mr.sharedMaterial = _resources.DiskNormalMaterial;
			return diskObj;
		}

		private static GameObject CreateThinBar(Transform parent, string name, Material mat)
		{
			GameObject bar = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
			UnityEngine.Object.Destroy(bar.GetComponent<Collider>());
			bar.name = name;
			bar.transform.SetParent(parent, false);
			SegmentationVisualResources.SetRendererMaterial(bar, mat);
			return bar;
		}

		private static void PositionCylinderBetween(GameObject bar, Vector3 a, Vector3 b, float thickness)
		{
			if (bar == null) return;
			Vector3 diff = b - a;
			float len = diff.magnitude;
			if (len < 1e-6f)
			{
				bar.SetActive(false);
				return;
			}
			bar.transform.localPosition = (a + b) * 0.5f;
			bar.transform.localRotation = Quaternion.FromToRotation(Vector3.up, diff / len);
			bar.transform.localScale = new Vector3(thickness, len * 0.5f, thickness);
		}
	}
}
