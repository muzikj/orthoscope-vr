using UnityEngine;
using System.Collections.Generic;

[RequireComponent(typeof(AnnotationTube))]
public class AnnotationManager : MonoBehaviour
{
	private static readonly List<AnnotationManager> _activeInstances = new();
	public static IReadOnlyList<AnnotationManager> ActiveInstances => _activeInstances;

	public bool bClosed = false;
	public int PointCount => _markLocations.Count;
	public GameObject LastPlacedMarkObj { get; private set; }

	private AnnotationTube _tubeRenderer;
	private List<Vector3> _markLocations = new();
	private List<Vector3> _markNormals = new();
	private List<GameObject> _markObjects = new();

	public enum SplineRole
	{
		GumSkirt,
		ToothMargin
	}

	public SplineRole role = SplineRole.GumSkirt;

	private float RoleScaleMultiplier => (role == SplineRole.ToothMargin && Config.Instance != null)
		? Config.Instance.toothSplineRadiusMult
		: 1f;

	private void Awake()
	{
		_tubeRenderer = GetComponent<AnnotationTube>();
	}

	private void OnEnable()
	{
		if (!_activeInstances.Contains(this))
			_activeInstances.Add(this);
		UIEvents.OnScaleRequested += HandleScaleRequested;
	}

	private void OnDisable()
	{
		_activeInstances.Remove(this);
		UIEvents.OnScaleRequested -= HandleScaleRequested;
		_tubeRenderer?.SetPulseRadiusScale(1f);
	}

	public void SetClosePreviewPulse(float radiusScale)
	{
		_tubeRenderer?.SetPulseRadiusScale(radiusScale);
	}

	private void OnDestroy()
	{
		_activeInstances.Remove(this);
	}

	public bool WillSnapToStart(Vector3 position, out Vector3 snapPosition, out Vector3 snapNormal)
	{
		snapPosition = position;
		snapNormal = Vector3.up;
		if (_markLocations.Count < 3) return false;

		Vector3 firstPointWorld = transform.TransformPoint(_markLocations[0]); // has to be world-space, so it's not scaled

		float distanceToStart = Vector3.Distance(position, firstPointWorld);
		float currentMarkWorldSize = Config.Instance.markPrefab != null
			? Config.Instance.markPrefab.transform.localScale.x * RoleScaleMultiplier * transform.lossyScale.x
			: 1f;
		float scaledSnapDistance = Config.Instance.closeLoopSnappingThresholdMult * currentMarkWorldSize;

		if (distanceToStart <= scaledSnapDistance)
		{
			snapPosition = firstPointWorld;
			snapNormal = transform.TransformDirection(_markNormals[0]);
			return true;
		}
		return false;
	}

	public void AddSplinePoint(Vector3 position, Vector3 normal, bool spawnVisualMark = true)
	{
		if (bClosed) return;

		Vector3 localPosition = transform.InverseTransformPoint(position);
		Vector3 localNormal = transform.InverseTransformDirection(normal);

		LastPlacedMarkObj = null;

		// closing a loop point
		if (WillSnapToStart(position, out _, out _))
		{
			ForceCloseLoop();
			return; // we don't want a new mark here
		}

		// regular point addition
		if (spawnVisualMark && Config.Instance.markPrefab != null)
		{
			GameObject mark = Instantiate(Config.Instance.markPrefab, position, Quaternion.LookRotation(normal));
			mark.transform.SetParent(transform, true);
			mark.transform.localScale = Config.Instance.markPrefab.transform.localScale * RoleScaleMultiplier;
			_markObjects.Add(mark);
			LastPlacedMarkObj = mark;
		}

		_markLocations.Add(localPosition);
		_markNormals.Add(localNormal);

		_tubeRenderer.RenderTube(GenerateProjectedSpline(), bClosed);
	}

	public bool TryRaycastPoint(Vector3 rayOrigin, Vector3 rayDir, float maxDist, out int bestIndex, out float bestDist, out float bestPerpSq, out GameObject bestMarkObj)
	{
		bestIndex = -1;
		bestDist = float.MaxValue;
		bestPerpSq = float.MaxValue;
		bestMarkObj = null;

		if (!gameObject.activeInHierarchy || _markLocations.Count == 0)
			return false;

		Vector3 dir = rayDir.normalized;
		float hoverMult = Config.Instance != null ? Config.Instance.pointHoverThresholdMult : 0.85f;

		for (int i = 0; i < _markLocations.Count; i++)
		{
			GameObject mark = (i < _markObjects.Count) ? _markObjects[i] : null;
			if (mark == null || !mark.activeInHierarchy) continue;

			Vector3 center = mark.transform.position;
			float hitRadius = Mathf.Max(mark.transform.lossyScale.x * hoverMult, 0.0002f);

			Vector3 oc = center - rayOrigin;
			float proj = Vector3.Dot(oc, dir);
			if (proj < 0f || proj > maxDist) continue;

			float perpSq = oc.sqrMagnitude - (proj * proj);
			if (perpSq <= hitRadius * hitRadius)
			{
				// Prefer the point closest to the center of the ray when depths are similar
				bool isBetter = bestIndex == -1
					|| (Mathf.Abs(proj - bestDist) < 0.025f ? perpSq < bestPerpSq : proj < bestDist);
				if (isBetter)
				{
					bestIndex = i;
					bestDist = proj;
					bestPerpSq = perpSq;
					bestMarkObj = mark;
				}
			}
		}

		return bestIndex != -1;
	}

	public bool TryGetPointWorldPose(int index, out Vector3 worldPosition, out Vector3 worldNormal)
	{
		if (index < 0 || index >= _markLocations.Count)
		{
			worldPosition = Vector3.zero;
			worldNormal = Vector3.up;
			return false;
		}

		worldPosition = transform.TransformPoint(_markLocations[index]);
		worldNormal = transform.TransformDirection(_markNormals[index]).normalized;
		return true;
	}

	public void MoveSplinePoint(int index, Vector3 worldPosition, Vector3 worldNormal)
	{
		if (index < 0 || index >= _markLocations.Count) return;

		_markLocations[index] = transform.InverseTransformPoint(worldPosition);
		_markNormals[index] = transform.InverseTransformDirection(worldNormal).normalized;

		if (index < _markObjects.Count && _markObjects[index] != null)
		{
			_markObjects[index].transform.SetPositionAndRotation(worldPosition, Quaternion.LookRotation(worldNormal));
		}

		_tubeRenderer.RenderTube(GenerateProjectedSpline(), bClosed);
	}

	public void ForceCloseLoop()
	{
		if (_markLocations.Count < 3) return;
		bClosed = true;
		_tubeRenderer.SetTubeMaterial(Config.Instance.loopSplineMaterial);
		_tubeRenderer.RenderTube(GenerateProjectedSpline(), bClosed);
	}

	public void RemoveLastSplinePoint()
	{
		if (bClosed)
		{
			bClosed = false;
			_tubeRenderer.SetTubeMaterial(Config.Instance.splineMaterial);
			_tubeRenderer.RenderTube(GenerateProjectedSpline(), bClosed);
			return;
		}
		if (_markLocations.Count > 0)
		{
			_markLocations.RemoveAt(_markLocations.Count - 1);
			_markNormals.RemoveAt(_markNormals.Count - 1);
			if (_markObjects.Count > 0)
			{
				Destroy(_markObjects[^1]);
				_markObjects.RemoveAt(_markObjects.Count - 1);
			}
			_tubeRenderer.RenderTube(GenerateProjectedSpline(), bClosed);
		}
	}

	public void ClearSplineMarks()
	{
		bClosed = false;
		LastPlacedMarkObj = null;
		_tubeRenderer.SetTubeMaterial(Config.Instance.splineMaterial);
		_markLocations.Clear();
		_markNormals.Clear();
		foreach (GameObject mark in _markObjects) Destroy(mark);
		_markObjects.Clear();
		_tubeRenderer.RenderTube(_markLocations, bClosed);
	}

	private List<Vector3> GenerateProjectedSpline()
	{
		List<Vector3> splinePoints = new();
		if (_markLocations.Count < 2) return _markLocations;

		List<Vector3> pts = new(_markLocations);
		List<Vector3> nrms = new(_markNormals);

		// pad the lists for Catmull-Rom math to work on the first/last points
		if (bClosed)
		{
			pts.Insert(0, _markLocations[^1]);
			pts.Add(_markLocations[0]);
			pts.Add(_markLocations[1]);
			nrms.Insert(0, _markNormals[^1]);
			nrms.Add(_markNormals[0]);
			nrms.Add(_markNormals[1]);
		}
		else
		{
			pts.Insert(0, _markLocations[0]);
			pts.Add(_markLocations[^1]);
			nrms.Insert(0, _markNormals[0]);
			nrms.Add(_markNormals[^1]);
		}

		for (int i = 1; i < pts.Count - 2; i++)
		{
			for (int j = 0; j <= Config.Instance.splineCurveResolution; j++)
			{
				if (j == 0 && i > 1) continue; // prevent overlapping points at joints
				float t = j / (float)Config.Instance.splineCurveResolution;
				Vector3 rawPoint = GetCatmullRom(t, pts[i - 1], pts[i], pts[i + 1], pts[i + 2]);
				Vector3 rawNormal = Vector3.Lerp(nrms[i], nrms[i + 1], t).normalized;

				// shrink-wrap to stick to the dental scan surface
				Vector3 projectedPoint = ProjectOntoSurface(rawPoint, rawNormal);
				splinePoints.Add(projectedPoint);
			}
		}
		return splinePoints;
	}

	public List<Vector3> GetSplinePoints() => GenerateProjectedSpline();

	public void GetRawControlPointsLocal(out List<Vector3> localPositions, out List<Vector3> localNormals)
	{
		localPositions = new List<Vector3>(_markLocations);
		localNormals = new List<Vector3>(_markNormals);
	}

	public void LoadRawControlPointsLocal(List<Vector3> localPositions, List<Vector3> localNormals, bool closeLoop, bool spawnVisualMarks = true)
	{
		ClearSplineMarks();
		if (localPositions == null || localPositions.Count == 0) return;

		for (int i = 0; i < localPositions.Count; i++)
		{
			Vector3 localPos = localPositions[i];
			Vector3 localNorm = (localNormals != null && i < localNormals.Count && localNormals[i].sqrMagnitude > 1e-6f)
				? localNormals[i].normalized
				: Vector3.up;

			_markLocations.Add(localPos);
			_markNormals.Add(localNorm);

			if (spawnVisualMarks && Config.Instance != null && Config.Instance.markPrefab != null)
			{
				Vector3 worldPos = transform.TransformPoint(localPos);
				Vector3 worldNorm = transform.TransformDirection(localNorm).normalized;
				if (worldNorm.sqrMagnitude < 1e-6f) worldNorm = Vector3.up;

				GameObject mark = Instantiate(Config.Instance.markPrefab, worldPos, Quaternion.LookRotation(worldNorm));
				mark.transform.SetParent(transform, true);
				mark.transform.localScale = Config.Instance.markPrefab.transform.localScale * RoleScaleMultiplier;
				_markObjects.Add(mark);
				LastPlacedMarkObj = mark;
			}
		}

		bClosed = closeLoop && _markLocations.Count >= 3;
		if (_tubeRenderer != null && Config.Instance != null)
		{
			_tubeRenderer.SetTubeMaterial(bClosed ? Config.Instance.loopSplineMaterial : Config.Instance.splineMaterial);
			_tubeRenderer.RenderTube(GenerateProjectedSpline(), bClosed);
		}
	}

	private Vector3 ProjectOntoSurface(Vector3 localPoint, Vector3 localNormal)
	{
		Vector3 worldPoint = transform.TransformPoint(localPoint);
		Vector3 worldNormal = transform.TransformDirection(localNormal).normalized;
		if (worldNormal.sqrMagnitude < 1e-6f) worldNormal = Vector3.up;

		float scaleRatio = (Config.Instance != null && Config.Instance.scanScale > 1e-6f)
			? Mathf.Max(transform.lossyScale.x / Config.Instance.scanScale, 0.05f)
			: 1f;

		float baseProjDist = (role == SplineRole.ToothMargin)
			? Config.Instance.toothProjectionDistance
			: Config.Instance.projectionDistance;

		float projDist = baseProjDist * scaleRatio;
		float surfaceOffset = Config.Instance.splineSurfaceOffset * scaleRatio;

		Vector3 rayStart = worldPoint + (worldNormal * projDist);
		if (Physics.Raycast(rayStart, -worldNormal, out RaycastHit hit, projDist * 2f, Config.Instance.scanRaycastLayer))
		{
			Vector3 surfacePoint = hit.point + (hit.normal * surfaceOffset);
			return transform.InverseTransformPoint(surfacePoint);
		}

		// Wider fallback ray catches sharp convex/concave curves where Catmull-Rom bows slightly past projDist
		float fallbackDist = projDist * 2.5f;
		Vector3 fallbackStart = worldPoint + (worldNormal * fallbackDist);
		if (Physics.Raycast(fallbackStart, -worldNormal, out hit, fallbackDist * 2f, Config.Instance.scanRaycastLayer))
		{
			Vector3 surfacePoint = hit.point + (hit.normal * surfaceOffset);
			return transform.InverseTransformPoint(surfacePoint);
		}

		return localPoint;
	}

	private Vector3 GetCatmullRom(float t, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3)
	{
		Vector3 a = 2f * p1;
		Vector3 b = p2 - p0;
		Vector3 c = 2f * p0 - 5f * p1 + 4f * p2 - p3;
		Vector3 d = -p0 + 3f * p1 - 3f * p2 + p3;
		return 0.5f * (a + (b * t) + (t * t * c) + (t * t * t * d));
	}

	private void HandleScaleRequested(float scaleFactor)
	{
		_tubeRenderer.RenderTube(GenerateProjectedSpline(), bClosed);
	}
}
