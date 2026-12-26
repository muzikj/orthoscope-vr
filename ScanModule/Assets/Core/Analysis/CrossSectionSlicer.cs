using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace ScanModule.Analysis
{
	public struct CrossSectionPlaneFrame
	{
		public bool isValid;
		public Vector3 originLocal;       // Point on slicing plane in UpperScan-local space
		public Vector3 normalLocal;       // Unit normal of slicing plane (lateral direction)
		public Vector3 anteriorAxisLocal; // Unit vector in plane pointing anteriorly (labial)
		public Vector3 superiorAxisLocal; // Unit vector in plane pointing superiorly (occlusal normal)
		public Vector3 slideAxisLocal;    // Unit vector along tooth mesial-distal projection in occlusal plane
		public float rawToMmFactor;

		public Vector2 UpperLocalTo2DMm(Vector3 pointUpperLocal)
		{
			Vector3 rel = pointUpperLocal - originLocal;
			// Anterior/labial on the LEFT (-u), Posterior/palate on the RIGHT (+u) — matches OrthoAnalyzer
			float uMm = -Vector3.Dot(rel, anteriorAxisLocal) * rawToMmFactor;
			float vMm =  Vector3.Dot(rel, superiorAxisLocal) * rawToMmFactor;
			return new Vector2(uMm, vMm);
		}

		public Vector3 Mm2DToUpperLocal(Vector2 pt2DMm)
		{
			float inv = rawToMmFactor > 1e-8f ? (1f / rawToMmFactor) : 1f;
			return originLocal
				+ (anteriorAxisLocal * (-pt2DMm.x * inv))
				+ (superiorAxisLocal * ( pt2DMm.y * inv));
		}

		public Vector3 ProjectUpperLocalOntoPlane(Vector3 pointUpperLocal)
		{
			float signedDist = Vector3.Dot(pointUpperLocal - originLocal, normalLocal);
			return pointUpperLocal - (normalLocal * signedDist);
		}
	}

	public sealed class CrossSectionSliceResult
	{
		public int requestVersion;
		public int incisorFdi;
		public CrossSectionPlaneFrame frame;
		public List<Vector2> upperSegments2D = new(); // Pairs of (a, b) endpoints in 2D mm
		public List<Vector2> lowerSegments2D = new(); // Pairs of (a, b) endpoints in 2D mm
		public Rect boundsMm;
		public bool hasGeometry;

		public bool TrySnapToNearestOutline(
			Vector2 target2DMm,
			bool isUpperJaw,
			out Vector2 snapped2DMm,
			out Vector3 snappedUpperLocal,
			out float distanceMm)
		{
			snapped2DMm = target2DMm;
			snappedUpperLocal = frame.Mm2DToUpperLocal(target2DMm);
			distanceMm = float.MaxValue;

			List<Vector2> segs = isUpperJaw ? upperSegments2D : lowerSegments2D;
			if (segs == null || segs.Count < 2)
			{
				// Fallback to the other jaw only if requested jaw has zero segments
				return false;
			}

			float bestSq = float.MaxValue;
			Vector2 bestPt = target2DMm;

			for (int i = 0; i + 1 < segs.Count; i += 2)
			{
				Vector2 a = segs[i];
				Vector2 b = segs[i + 1];
				Vector2 ab = b - a;
				float lenSq = ab.sqrMagnitude;
				Vector2 cand;
				if (lenSq < 1e-10f)
				{
					cand = a;
				}
				else
				{
					float t = Mathf.Clamp01(Vector2.Dot(target2DMm - a, ab) / lenSq);
					cand = a + (ab * t);
				}

				float dSq = (cand - target2DMm).sqrMagnitude;
				if (dSq < bestSq)
				{
					bestSq = dSq;
					bestPt = cand;
				}
			}

			if (bestSq < float.MaxValue)
			{
				snapped2DMm = bestPt;
				snappedUpperLocal = frame.Mm2DToUpperLocal(bestPt);
				distanceMm = Mathf.Sqrt(bestSq);
				return true;
			}

			return false;
		}
	}

	/// <summary>
	/// Captures CPU mesh arrays from Upper & Lower scans (including ABO bases and any Stage 4 extracted teeth)
	/// and computes fast, zero-Unity-API background-thread triangle-plane cross-section intersections.
	/// </summary>
	public sealed class CrossSectionSlicer
	{
		private sealed class SubMeshSnapshot
		{
			public bool isUpper;
			public Vector3[] vertices;
			public int[] triangles;
			public Matrix4x4 subMeshToUpperLocal;
		}

		private readonly List<SubMeshSnapshot> _cachedMeshes = new();
		private ScanController _cachedUpper;
		private ScanController _cachedLower;
		private Matrix4x4 _cachedUpperMat;
		private Matrix4x4 _cachedLowerMat;
		private bool _hasCache;

		public void InvalidateCache()
		{
			_cachedMeshes.Clear();
			_hasCache = false;
			_cachedUpper = null;
			_cachedLower = null;
		}

		public void CaptureOrRefreshMeshSnapshots(ScanController upperScan, ScanController lowerScan, bool forceRefresh = false)
		{
			if (upperScan == null || lowerScan == null)
			{
				InvalidateCache();
				return;
			}

			Matrix4x4 uMat = upperScan.transform.localToWorldMatrix;
			Matrix4x4 lMat = lowerScan.transform.localToWorldMatrix;

			if (!forceRefresh && _hasCache && _cachedUpper == upperScan && _cachedLower == lowerScan &&
				uMat == _cachedUpperMat && lMat == _cachedLowerMat)
			{
				return;
			}

			_cachedMeshes.Clear();
			_cachedUpper = upperScan;
			_cachedLower = lowerScan;
			_cachedUpperMat = uMat;
			_cachedLowerMat = lMat;

			Matrix4x4 worldToUpperLocal = upperScan.transform.worldToLocalMatrix;

			CollectScanMeshes(upperScan, isUpper: true, worldToUpperLocal);
			CollectScanMeshes(lowerScan, isUpper: false, worldToUpperLocal);
			_hasCache = true;
		}

		private void CollectScanMeshes(ScanController scan, bool isUpper, Matrix4x4 worldToUpperLocal)
		{
			MeshFilter[] filters = scan.GetComponentsInChildren<MeshFilter>(includeInactive: false);
			for (int i = 0; i < filters.Length; i++)
			{
				MeshFilter mf = filters[i];
				if (mf == null || mf.sharedMesh == null) continue;
				if (!mf.TryGetComponent<MeshRenderer>(out var mr) || !mr.enabled) continue;
				if (ShouldIgnoreVisualObject(mf.gameObject)) continue;

				Mesh mesh = mf.sharedMesh;
				if (!mesh.isReadable || mesh.vertexCount == 0) continue;

				Vector3[] verts = mesh.vertices;
				int[] tris = mesh.triangles;
				if (verts == null || tris == null || tris.Length < 3) continue;

				_cachedMeshes.Add(new SubMeshSnapshot
				{
					isUpper = isUpper,
					vertices = verts,
					triangles = tris,
					subMeshToUpperLocal = worldToUpperLocal * mf.transform.localToWorldMatrix
				});
			}
		}

		private static bool ShouldIgnoreVisualObject(GameObject obj)
		{
			Transform cur = obj.transform;
			while (cur != null)
			{
				string n = cur.name;
				if (n.StartsWith("Analysis", StringComparison.Ordinal) ||
					n.StartsWith("AnnPt_", StringComparison.Ordinal) ||
					n.StartsWith("AnnLabel_", StringComparison.Ordinal) ||
					n.StartsWith("OverjetOverbite", StringComparison.Ordinal) ||
					n.StartsWith("CrossSection", StringComparison.Ordinal) ||
					n.StartsWith("Wala", StringComparison.Ordinal) ||
					n.StartsWith("ToothPairVisuals_", StringComparison.Ordinal) ||
					n.StartsWith("ToothAxis_", StringComparison.Ordinal) ||
					n.StartsWith("ToothMarginSpline_", StringComparison.Ordinal) ||
					n.StartsWith("Preview_", StringComparison.Ordinal) ||
					n.StartsWith("FDI_Label_", StringComparison.Ordinal) ||
					n.StartsWith("Mark", StringComparison.Ordinal) ||
					n.Contains("Spline"))
				{
					return true;
				}
				if (cur.GetComponent<ScanController>() != null)
					break;
				cur = cur.parent;
			}
			return false;
		}

		public Task<CrossSectionSliceResult> SliceAsync(int incisorFdi, CrossSectionPlaneFrame frame, int requestVersion)
		{
			// Copy list references safely for background worker
			SubMeshSnapshot[] workItems = _cachedMeshes.ToArray();

			return Task.Run(() => ComputeSliceWorker(workItems, incisorFdi, frame, requestVersion));
		}

		private static CrossSectionSliceResult ComputeSliceWorker(
			SubMeshSnapshot[] meshes,
			int incisorFdi,
			CrossSectionPlaneFrame frame,
			int requestVersion)
		{
			var result = new CrossSectionSliceResult
			{
				requestVersion = requestVersion,
				incisorFdi = incisorFdi,
				frame = frame
			};

			if (!frame.isValid || meshes == null || meshes.Length == 0)
				return result;

			const float eps = 1e-6f;
			Vector3 planeOrigin = frame.originLocal;
			Vector3 planeNormal = frame.normalLocal;
			Vector3 antAxis = frame.anteriorAxisLocal;
			Vector3 supAxis = frame.superiorAxisLocal;
			float toMm = frame.rawToMmFactor;

			float minU = float.MaxValue, maxU = float.MinValue;
			float minV = float.MaxValue, maxV = float.MinValue;

			Vector3[] hitPts = new Vector3[2];

			for (int m = 0; m < meshes.Length; m++)
			{
				SubMeshSnapshot snap = meshes[m];
				Vector3[] verts = snap.vertices;
				int[] tris = snap.triangles;
				Matrix4x4 xform = snap.subMeshToUpperLocal;
				List<Vector2> targetList = snap.isUpper ? result.upperSegments2D : result.lowerSegments2D;

				// Precompute signed plane distances in submesh vertex space (transformed plane normal/origin)
				int vCount = verts.Length;
				float[] dists = new float[vCount];
				Vector3[] upperVerts = new Vector3[vCount];

				for (int v = 0; v < vCount; v++)
				{
					Vector3 p = xform.MultiplyPoint3x4(verts[v]);
					upperVerts[v] = p;
					dists[v] = Vector3.Dot(p - planeOrigin, planeNormal);
				}

				for (int t = 0; t + 2 < tris.Length; t += 3)
				{
					int i0 = tris[t];
					int i1 = tris[t + 1];
					int i2 = tris[t + 2];

					float d0 = dists[i0];
					float d1 = dists[i1];
					float d2 = dists[i2];

					// Quick reject: all strictly on the same side of the plane
					if ((d0 > eps && d1 > eps && d2 > eps) || (d0 < -eps && d1 < -eps && d2 < -eps))
						continue;

					int hitCount = 0;

					TryEdgeIntersect(upperVerts[i0], d0, upperVerts[i1], d1, eps, hitPts, ref hitCount);
					TryEdgeIntersect(upperVerts[i1], d1, upperVerts[i2], d2, eps, hitPts, ref hitCount);
					if (hitCount < 2)
						TryEdgeIntersect(upperVerts[i2], d2, upperVerts[i0], d0, eps, hitPts, ref hitCount);

					if (hitCount == 2)
					{
						Vector3 relA = hitPts[0] - planeOrigin;
						Vector3 relB = hitPts[1] - planeOrigin;
						if ((relB - relA).sqrMagnitude < 1e-10f) continue;

						Vector2 a2 = new(-Vector3.Dot(relA, antAxis) * toMm, Vector3.Dot(relA, supAxis) * toMm);
						Vector2 b2 = new(-Vector3.Dot(relB, antAxis) * toMm, Vector3.Dot(relB, supAxis) * toMm);

						targetList.Add(a2);
						targetList.Add(b2);

						if (a2.x < minU) minU = a2.x; if (a2.x > maxU) maxU = a2.x;
						if (a2.y < minV) minV = a2.y; if (a2.y > maxV) maxV = a2.y;
						if (b2.x < minU) minU = b2.x; if (b2.x > maxU) maxU = b2.x;
						if (b2.y < minV) minV = b2.y; if (b2.y > maxV) maxV = b2.y;
					}
				}
			}

			if (minU < maxU && minV < maxV)
			{
				result.hasGeometry = true;
				result.boundsMm = Rect.MinMaxRect(minU, minV, maxU, maxV);
			}

			return result;
		}

		private static void TryEdgeIntersect(
			Vector3 pA, float dA, Vector3 pB, float dB, float eps,
			Vector3[] outHits, ref int hitCount)
		{
			if (hitCount >= 2) return;

			bool aZero = Mathf.Abs(dA) <= eps;
			bool bZero = Mathf.Abs(dB) <= eps;

			if (aZero && bZero)
			{
				AddUniqueHit(pA, outHits, ref hitCount);
				AddUniqueHit(pB, outHits, ref hitCount);
				return;
			}
			if (aZero)
			{
				AddUniqueHit(pA, outHits, ref hitCount);
				return;
			}
			if (bZero)
			{
				AddUniqueHit(pB, outHits, ref hitCount);
				return;
			}

			if ((dA > 0f && dB < 0f) || (dA < 0f && dB > 0f))
			{
				float t = dA / (dA - dB);
				Vector3 pt = pA + ((pB - pA) * t);
				AddUniqueHit(pt, outHits, ref hitCount);
			}
		}

		private static void AddUniqueHit(Vector3 pt, Vector3[] outHits, ref int hitCount)
		{
			if (hitCount == 0)
			{
				outHits[0] = pt;
				hitCount = 1;
			}
			else if (hitCount == 1 && (pt - outHits[0]).sqrMagnitude > 1e-10f)
			{
				outHits[1] = pt;
				hitCount = 2;
			}
		}
	}
}
