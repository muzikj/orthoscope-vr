using System;
using UnityEngine;

namespace ScanModule.Segmentation
{
	/// <summary>
	/// Handles Stage 2 (Edit Tooth Long Axes): auto-computing crown surface anchors & default axes,
	/// analytic sphere raycasting on axis handles/cones, VR handle dragging, pointer tilting, and axis reset.
	/// </summary>
	public sealed class ToothAxisEditor
	{
		private readonly SegmentationContext _context;
		private readonly ScanMeshBackupStore _backupStore;
		private readonly ToothVisualPresenter _visualPresenter;
		private readonly OdontogramCoordinator _odontogram;

		public ToothAxisEditor(
			SegmentationContext context,
			ScanMeshBackupStore backupStore,
			ToothVisualPresenter visualPresenter,
			OdontogramCoordinator odontogram)
		{
			_context = context ?? throw new ArgumentNullException(nameof(context));
			_backupStore = backupStore ?? throw new ArgumentNullException(nameof(backupStore));
			_visualPresenter = visualPresenter ?? throw new ArgumentNullException(nameof(visualPresenter));
			_odontogram = odontogram ?? throw new ArgumentNullException(nameof(odontogram));
		}

		public void GenerateOrRefreshAllToothAxes(ScanController scan)
		{
			if (scan == null) return;
			_backupStore.EnsureScanInitialized(scan);
			Vector3 archUp = _backupStore.GetArchUpLocal(scan);
			MeshCollider raycastCol = ScanMeshBackupStore.GetScanRaycastCollider(scan);
			Transform scanT = scan.transform;

			foreach (var kvp in scan.TeethData)
			{
				ToothData tooth = kvp.Value;
				if (!tooth.HasWidthPair || tooth.status == ToothStatus.Missing) continue;

				if (!tooth.HasAxis)
				{
					Vector3 p1 = tooth.mesialPointLocal.Value;
					Vector3 p2 = tooth.distalPointLocal.Value;
					Vector3 mid = (p1 + p2) * 0.5f;
					float width = Vector3.Distance(p1, p2);

					Vector3 xMd = (p2 - p1).normalized;
					Vector3 defaultAxis = Vector3.ProjectOnPlane(archUp, xMd).normalized;
					if (defaultAxis.sqrMagnitude < 1e-4f) defaultAxis = archUp;

					Vector3 crownSurfaceLocal = mid;
					if (raycastCol != null)
					{
						Vector3 rayOriginWorld = scanT.TransformPoint(mid + defaultAxis * (width * 1.5f));
						Vector3 rayDirWorld = scanT.TransformDirection(-defaultAxis).normalized;
						float maxDistWorld = width * 3.0f * scanT.lossyScale.x;

						if (raycastCol.Raycast(new Ray(rayOriginWorld, rayDirWorld), out RaycastHit hit, maxDistWorld))
						{
							crownSurfaceLocal = scanT.InverseTransformPoint(hit.point);
						}
						else
						{
							Vector3 flipOrigin = scanT.TransformPoint(mid - defaultAxis * (width * 1.5f));
							if (raycastCol.Raycast(new Ray(flipOrigin, -rayDirWorld), out RaycastHit flipHit, maxDistWorld))
							{
								defaultAxis = -defaultAxis;
								crownSurfaceLocal = scanT.InverseTransformPoint(flipHit.point);
							}
						}
					}

					tooth.crownSurfacePointLocal = crownSurfaceLocal;
					tooth.axisDirectionLocal = defaultAxis;
					tooth.defaultAxisDirectionLocal = defaultAxis;
				}

				_visualPresenter.BuildOrUpdatePairVisuals(
					scan,
					tooth,
					_context.CurrentStage,
					_context.CurrentToothFDI,
					_context.HoveredAxisFdi);
				_visualPresenter.BuildOrUpdateAxisVisuals(
					scan,
					tooth,
					_context.CurrentStage,
					_context.CurrentToothFDI,
					_context.HoveredAxisFdi);
			}
		}

		public bool TryRaycastAxisHandle(Vector3 rayOrigin, Vector3 rayDir, float maxDist, out ToothAxisHandle bestHandle, out float bestDist)
		{
			bestHandle = null;
			bestDist = float.MaxValue;
			if (_context.CurrentStage != SegmentationStage.EditAxes) return false;

			Vector3 dir = rayDir.normalized;
			foreach (var scan in _context.GetActiveScans())
			{
				foreach (var kvp in scan.TeethData)
				{
					ToothData t = kvp.Value;
					if (t.axisRedHandleObj == null || t.axisHandleComponent == null ||
						!t.axisHandleComponent.IsInteractable || !t.axisRedHandleObj.activeInHierarchy)
						continue;

					float handleHitRadius = Mathf.Max(t.axisRedHandleObj.transform.lossyScale.x * 1.15f, 0.011f);
					if (RayIntersectsSphere(rayOrigin, dir, t.axisRedHandleObj.transform.position, handleHitRadius, maxDist, out float dHandle) && dHandle < bestDist)
					{
						bestDist = dHandle;
						bestHandle = t.axisHandleComponent;
					}

					if (t.axisArrowHeadObj != null && t.axisArrowHeadObj.activeInHierarchy)
					{
						float arrowHitRadius = Mathf.Max(t.axisArrowHeadObj.transform.lossyScale.y * 0.65f, 0.010f);
						if (RayIntersectsSphere(rayOrigin, dir, t.axisArrowHeadObj.transform.position, arrowHitRadius, maxDist, out float dArrow) && dArrow < bestDist)
						{
							bestDist = dArrow;
							bestHandle = t.axisHandleComponent;
						}
					}
				}
			}
			return bestHandle != null;
		}

		public void SetHoveredAxisHandle(int fdiNumber)
		{
			if (_context.HoveredAxisFdi == fdiNumber) return;
			_context.HoveredAxisFdi = fdiNumber;
			HighlightActiveToothAxis();
		}

		public void BeginAxisHandleDrag(ScanController scan, int fdiNumber)
		{
			if (scan == null || _context.CurrentStage != SegmentationStage.EditAxes) return;
			_context.CurrentToothFDI = fdiNumber;
			HighlightActiveToothAxis();
			_odontogram.RefreshOdontogramColorsForCurrentStage();
		}

		public void DragToothAxisTowardWorldPoint(ScanController scan, int fdiNumber, Vector3 targetWorldPos)
		{
			if (scan == null || _context.CurrentStage != SegmentationStage.EditAxes) return;
			if (!scan.TeethData.TryGetValue(fdiNumber, out ToothData tooth) || !tooth.HasWidthPair || !tooth.HasAxis) return;

			Vector3 targetLocal = scan.transform.InverseTransformPoint(targetWorldPos);
			ApplyAxisDirectionFromLocalTarget(scan, tooth, targetLocal, showBannerMessage: false);
		}

		public void EndAxisHandleDrag()
		{
			ScanController owner = _context.GetScanForFdi(_context.CurrentToothFDI);
			if (owner == null || !owner.TeethData.TryGetValue(_context.CurrentToothFDI, out ToothData tooth) || !tooth.HasAxis)
				return;

			float tilt = Vector3.Angle(tooth.defaultAxisDirectionLocal.Value, tooth.axisDirectionLocal.Value);
			UIEvents.RequestUIMessage($"[Stage 2: Axes] Tooth {_context.CurrentToothFDI} tilted {tilt:0.0}°.");
		}

		public void AdjustToothAxisFromPointer(ScanController targetScan, Vector3 worldPos)
		{
			ScanController owner = _context.GetScanForFdi(_context.CurrentToothFDI);
			if (owner != targetScan)
			{
				if (!_odontogram.TrySelectFirstAvailableToothOnScan(targetScan))
				{
					UIEvents.RequestUIMessage($"No width pairs found on '{targetScan.name}'!");
					return;
				}
				owner = targetScan;
			}

			if (owner == null || !owner.TeethData.TryGetValue(_context.CurrentToothFDI, out ToothData tooth) || !tooth.HasWidthPair || !tooth.HasAxis)
			{
				UIEvents.RequestUIMessage("Select a tooth with a width pair in the UI first!");
				return;
			}

			Vector3 clickLocal = owner.transform.InverseTransformPoint(worldPos);
			Vector3 crownPt = tooth.crownSurfacePointLocal.Value;
			Vector3 defaultAxis = tooth.defaultAxisDirectionLocal.Value;
			_visualPresenter.ComputeAxisDistances(tooth, defaultAxis, out float handleDist, out _, out _);

			Vector3 lateral = Vector3.ProjectOnPlane(clickLocal - crownPt, defaultAxis);
			Vector3 targetLocal = crownPt + (defaultAxis * handleDist) + lateral;

			ApplyAxisDirectionFromLocalTarget(owner, tooth, targetLocal, showBannerMessage: true);
		}

		public void ResetToothAxis(ScanController owner, ToothData tooth)
		{
			if (owner == null || tooth == null) return;
			if (tooth.HasAxis && tooth.defaultAxisDirectionLocal.HasValue)
			{
				tooth.axisDirectionLocal = tooth.defaultAxisDirectionLocal.Value;
				_visualPresenter.UpdateAxisAndDiskTransformsInPlace(owner, tooth);
				UIEvents.RequestUIMessage($"[Stage 2] Reset Tooth {tooth.fdiNumber} axis to default.");
			}
		}

		public void HighlightActiveToothAxis()
		{
			_visualPresenter.HighlightActiveToothAxis(
				_context.GetActiveScans(),
				_context.CurrentStage,
				_context.CurrentToothFDI,
				_context.HoveredAxisFdi);
		}

		private void ApplyAxisDirectionFromLocalTarget(ScanController scan, ToothData tooth, Vector3 targetLocal, bool showBannerMessage)
		{
			Vector3 p1 = tooth.mesialPointLocal.Value;
			Vector3 p2 = tooth.distalPointLocal.Value;
			Vector3 crownPt = tooth.crownSurfacePointLocal.Value;
			Vector3 defaultAxis = tooth.defaultAxisDirectionLocal.Value.normalized;
			float maxTilt = Config.Instance.maxAxisTiltDegrees;

			Vector3 delta = targetLocal - crownPt;
			if (delta.sqrMagnitude < 1e-6f) return;

			Vector3 newAxis;
			if (Config.Instance.constrainAxisTiltToMesialDistal)
			{
				Vector3 xMd = (p2 - p1).normalized;
				Vector3 zBl = Vector3.Cross(xMd, defaultAxis).normalized;
				Vector3 inPlane = Vector3.ProjectOnPlane(delta, zBl);
				if (inPlane.sqrMagnitude < 1e-6f) return;

				float signedAngle = Vector3.SignedAngle(defaultAxis, inPlane.normalized, zBl);
				float clamped = Mathf.Clamp(signedAngle, -maxTilt, maxTilt);
				newAxis = (Quaternion.AngleAxis(clamped, zBl) * defaultAxis).normalized;
			}
			else
			{
				Vector3 candidate = delta.normalized;
				float angle = Vector3.Angle(defaultAxis, candidate);
				if (angle > maxTilt)
				{
					Vector3 rotAxis = Vector3.Cross(defaultAxis, candidate).normalized;
					newAxis = rotAxis.sqrMagnitude > 1e-6f
						? (Quaternion.AngleAxis(maxTilt, rotAxis) * defaultAxis).normalized
						: defaultAxis;
				}
				else
				{
					newAxis = candidate;
				}
			}

			tooth.axisDirectionLocal = newAxis;
			_visualPresenter.UpdateAxisAndDiskTransformsInPlace(scan, tooth);

			if (showBannerMessage)
			{
				float tilt = Vector3.Angle(defaultAxis, newAxis);
				UIEvents.RequestUIMessage($"[Stage 2: Axes] Tooth {tooth.fdiNumber} tilted {tilt:0.0}°.");
			}
		}

		private static bool RayIntersectsSphere(Vector3 rayOrigin, Vector3 rayDirNorm, Vector3 center, float radius, float maxDist, out float hitDist)
		{
			hitDist = 0f;
			Vector3 oc = center - rayOrigin;
			float proj = Vector3.Dot(oc, rayDirNorm);
			if (proj < 0f || proj > maxDist) return false;

			float distSq = oc.sqrMagnitude - (proj * proj);
			if (distSq <= radius * radius)
			{
				hitDist = proj;
				return true;
			}
			return false;
		}
	}
}
