using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace ScanModule.Segmentation
{
	/// <summary>
	/// Pure 3D surface-topology tooth segmenter.
	/// Snaps each Stage 3 margin spline onto a closed geodesic mesh-edge loop via corridor-guided A*,
	/// runs parallel edge-barrier flood-fills per tooth, and resolves overlaps deterministically by Stage 1 width.
	/// </summary>
	public sealed class GeodesicToothSegmenter : IToothSegmenter
	{
		private struct DisjointToothJobInput
		{
			public int fdiNumber;
			public bool hasCrownSurfacePoint;
			public Vector3 crownCenterLocal;
			public Vector3 pairMidpointLocal;
			public float halfWidthLocal;     // Half of Stage 1 Mesial-Distal width (weights interproximal splits by tooth size)
			public Vector3 xMdLocal;         // Mesial -> Distal unit axis
			public Vector3 yAxisLocal;       // Stage 2 Tooth Long Axis (Crown -> Arrow Head)
			public Vector3 zBlLocal;         // Buccolingual unit axis

			public Vector3 loopCentroid3DLocal;
			public float loopMaxRadius3DLocal;
			public float minMarginY;
			public float maxMarginY;
			public float polyMinX;
			public float polyMaxX;
			public float polyMinZ;
			public float polyMaxZ;
			public Vector3[] denseSpline3DLocal;
			public Vector2[] loopPoly2D;
		}

		public async Task<SegmentationBatchResult> SegmentJawAsync(ScanController scan, ScanIntactMeshSnapshot intactMesh)
		{
			if (scan == null || !intactMesh.IsValid)
			{
				return new SegmentationBatchResult
				{
					extractedTeeth = new List<ExtractedToothMeshData>(),
					skippedTeeth = new List<SkippedToothInfo>()
				};
			}

			Vector3[] rawVerts = intactMesh.vertices;
			Vector3[] rawNormals = intactMesh.normals;
			Vector2[] rawUvs = intactMesh.uvs;
			int[] rawTris = intactMesh.triangles;
			Color[] rawColors = intactMesh.colors;
			Vector3 archUpLocal = intactMesh.archUpLocal;

			bool hasNormals = rawNormals != null && rawNormals.Length == rawVerts.Length;
			bool hasUvs = rawUvs != null && rawUvs.Length == rawVerts.Length;
			bool hasColors = rawColors != null && rawColors.Length == rawVerts.Length;
			bool capBottoms = Config.Instance.capExtractedToothBottoms;

			float barrierRadiusLocal = Config.Instance.toothMarginCutRadius / Config.Instance.scanScale;
			List<DisjointToothJobInput> jobs = new();
			List<SkippedToothInfo> preSkipped = new();

			var swPrep = System.Diagnostics.Stopwatch.StartNew();

			foreach (var kvp in scan.TeethData)
			{
				ToothData tooth = kvp.Value;
				if (!tooth.HasWidthPair || !tooth.HasClosedLoop || tooth.status == ToothStatus.Missing) continue;

				List<Vector3> rawLoopPts = tooth.marginSpline.GetSplinePoints();
				if (rawLoopPts == null || rawLoopPts.Count < 4)
				{
					preSkipped.Add(new SkippedToothInfo { fdiNumber = tooth.fdiNumber, reason = ToothSkipReason.LoopTooSmall });
					continue;
				}

				List<Vector3> denseLoop = DensifyClosedLoop(rawLoopPts, barrierRadiusLocal * 0.45f);

				Vector3 pM = tooth.mesialPointLocal.Value;
				Vector3 pD = tooth.distalPointLocal.Value;
				Vector3 pairMid = (pM + pD) * 0.5f;
				Vector3 yAxis = (tooth.axisDirectionLocal ?? archUpLocal).normalized;
				bool hasCrownSurface = tooth.crownSurfacePointLocal.HasValue;
				Vector3 crownCenter = tooth.crownSurfacePointLocal ?? pairMid;

				Vector3 xMd = Vector3.ProjectOnPlane(pD - pM, yAxis).normalized;
				if (xMd.sqrMagnitude < 1e-4f) xMd = (pD - pM).normalized;
				Vector3 zBl = Vector3.Cross(xMd, yAxis).normalized;
				xMd = Vector3.Cross(yAxis, zBl).normalized;

				float halfWidth = Mathf.Max(Vector3.Distance(pM, pD) * 0.5f, 1e-4f);

				Vector2[] poly2D = new Vector2[denseLoop.Count];
				Vector3 loopCentroid3D = Vector3.zero;
				float minY = float.MaxValue;
				float maxY = float.MinValue;
				float polyMinX = float.MaxValue;
				float polyMaxX = float.MinValue;
				float polyMinZ = float.MaxValue;
				float polyMaxZ = float.MinValue;

				for (int i = 0; i < denseLoop.Count; i++)
				{
					Vector3 pt = denseLoop[i];
					loopCentroid3D += pt;

					Vector3 rel = pt - crownCenter;
					float x = Vector3.Dot(rel, xMd);
					float y = Vector3.Dot(rel, yAxis);
					float z = Vector3.Dot(rel, zBl);

					poly2D[i] = new Vector2(x, z);
					if (y < minY) minY = y;
					if (y > maxY) maxY = y;
					if (x < polyMinX) polyMinX = x;
					if (x > polyMaxX) polyMaxX = x;
					if (z < polyMinZ) polyMinZ = z;
					if (z > polyMaxZ) polyMaxZ = z;
				}

				loopCentroid3D /= denseLoop.Count;
				float loopMaxRadiusSq = 0f;
				for (int i = 0; i < denseLoop.Count; i++)
				{
					float dSq = (denseLoop[i] - loopCentroid3D).sqrMagnitude;
					if (dSq > loopMaxRadiusSq) loopMaxRadiusSq = dSq;
				}
				float loopMaxRadius = Mathf.Max(Mathf.Sqrt(loopMaxRadiusSq), halfWidth * 0.5f);

				// One-time sanity check: verify this cut loop actually surrounds its own Stage 1 tooth
				// (3D bounding sphere handles steep Stage 2 axis tilts without letting wrong-tooth loops pass).
				bool loopOverlapsPair =
					(pairMid - loopCentroid3D).sqrMagnitude <= (loopMaxRadius * loopMaxRadius) ||
					MeshTopologyUtil.IsPointInPolygon2D(Vector2.zero, poly2D) ||
					IsPointInsideProjectedLoop(pairMid, crownCenter, xMd, zBl, poly2D) ||
					IsPointInsideProjectedLoop(Vector3.Lerp(pM, pD, 0.25f), crownCenter, xMd, zBl, poly2D) ||
					IsPointInsideProjectedLoop(Vector3.Lerp(pM, pD, 0.75f), crownCenter, xMd, zBl, poly2D);

				if (!loopOverlapsPair)
				{
					preSkipped.Add(new SkippedToothInfo { fdiNumber = tooth.fdiNumber, reason = ToothSkipReason.OutsideWidthPair });
					continue;
				}

				jobs.Add(new DisjointToothJobInput
				{
					fdiNumber = tooth.fdiNumber,
					hasCrownSurfacePoint = hasCrownSurface,
					crownCenterLocal = crownCenter,
					pairMidpointLocal = pairMid,
					halfWidthLocal = halfWidth,
					xMdLocal = xMd,
					yAxisLocal = yAxis,
					zBlLocal = zBl,
					loopCentroid3DLocal = loopCentroid3D,
					loopMaxRadius3DLocal = loopMaxRadius,
					minMarginY = minY,
					maxMarginY = maxY,
					polyMinX = polyMinX,
					polyMaxX = polyMaxX,
					polyMinZ = polyMinZ,
					polyMaxZ = polyMaxZ,
					denseSpline3DLocal = denseLoop.ToArray(),
					loopPoly2D = poly2D
				});
			}

			swPrep.Stop();

			if (jobs.Count == 0)
			{
				return new SegmentationBatchResult
				{
					extractedTeeth = new List<ExtractedToothMeshData>(),
					skippedTeeth = preSkipped
				};
			}

			UIEvents.RequestUIMessage($"Splitting {jobs.Count} teeth on '{scan.name}'...");

			string[] perfOut = new string[1];
			SegmentationBatchResult result = await Task.Run(() =>
				ExtractDisjointTeethThreaded(
					rawVerts, rawNormals, hasNormals, rawUvs, hasUvs,
					rawTris, rawColors, hasColors, jobs, barrierRadiusLocal, capBottoms, perfOut)
			);

			Debug.Log($"[SegPerf:Extract] '{scan.name}' ({jobs.Count} teeth, {rawTris.Length / 3} tris) | SplinePrep={swPrep.Elapsed.TotalMilliseconds:0.0}ms | {perfOut[0]}");

			if (preSkipped.Count > 0)
			{
				result.skippedTeeth ??= new List<SkippedToothInfo>();
				result.skippedTeeth.InsertRange(0, preSkipped);
			}

			return result;
		}

		private sealed class EdgeKeyComparer : IEqualityComparer<ulong>
		{
			public static readonly EdgeKeyComparer Instance = new();
			public bool Equals(ulong x, ulong y) => x == y;
			public int GetHashCode(ulong obj)
			{
				// SplitMix64 bit-mixer: avoids .NET's default ulong.GetHashCode() (hi ^ lo)
				// which cancels upper bits on nearby vertex indices and collapses edge buckets.
				obj ^= obj >> 30;
				obj *= 0xbf58476d1ce4e5b9UL;
				obj ^= obj >> 27;
				obj *= 0x94d049bb133111ebUL;
				obj ^= obj >> 31;
				return (int)obj;
			}
		}

		private struct EdgeTriPair
		{
			public int t0;
			public int slot0;
			public int t1;
			public int slot1;
		}

		private struct VertEdge
		{
			public int target;
			public float length;
		}

		private struct UniqueEdgeRecord
		{
			public int a;
			public int b;
			public float length;
		}

		private struct GridCellSpan
		{
			public int start;
			public int count;
		}

		private struct FlatSpatialGrid
		{
			public Dictionary<long, GridCellSpan> cells;
			public int[] items;
			public float cellSize;
			public float invCellSize;
		}

		private sealed class ToothWorkerScratch
		{
			public readonly float[] gScore;
			public readonly int[] parent;
			public readonly int[] stamp;
			public int stampCounter;
			public readonly AStarMinHeap openHeap = new();
			public readonly HashSet<ulong> barrierEdges = new(EdgeKeyComparer.Instance);
			public readonly HashSet<int> barrierVerts = new();

			public ToothWorkerScratch(int numVerts)
			{
				gScore = new float[numVerts];
				parent = new int[numVerts];
				stamp = new int[numVerts];
			}
		}

		private struct ToothPhase1Result
		{
			public HashSet<int> candidateTris;
			public bool hadNoSeed;
			public bool hadCandidates;
			public bool usedOcclusal2DSeed;
			public bool usedFallbackRibbon;
		}

		private sealed class AStarMinHeap
		{
			private readonly List<(float priority, int node)> _items = new(256);
			public int Count => _items.Count;

			public void Clear() => _items.Clear();

			public void Push(float priority, int node)
			{
				_items.Add((priority, node));
				int i = _items.Count - 1;
				while (i > 0)
				{
					int parent = (i - 1) >> 1;
					if (_items[parent].priority <= _items[i].priority) break;
					(_items[parent], _items[i]) = (_items[i], _items[parent]);
					i = parent;
				}
			}

			public (float priority, int node) Pop()
			{
				var top = _items[0];
				int last = _items.Count - 1;
				_items[0] = _items[last];
				_items.RemoveAt(last);

				int i = 0;
				int count = _items.Count;
				while (true)
				{
					int left = (i << 1) + 1;
					int right = left + 1;
					int smallest = i;

					if (left < count && _items[left].priority < _items[smallest].priority) smallest = left;
					if (right < count && _items[right].priority < _items[smallest].priority) smallest = right;
					if (smallest == i) break;

					(_items[i], _items[smallest]) = (_items[smallest], _items[i]);
					i = smallest;
				}

				return top;
			}
		}

		private static ulong MakeEdgeKey(int a, int b)
		{
			return a < b
				? (((ulong)(uint)a << 32) | (uint)b)
				: (((ulong)(uint)b << 32) | (uint)a);
		}

		private static long PackCellKey(int cx, int cy, int cz)
		{
			const long bias = 1L << 20;
			const long mask = (1L << 21) - 1L;
			return (((cx + bias) & mask) << 42) | (((cy + bias) & mask) << 21) | ((cz + bias) & mask);
		}

		private static FlatSpatialGrid BuildFlatSpatialGrid(Vector3[] points, int[] itemComp, float cellSize)
		{
			float invCellSize = 1f / cellSize;
			int n = points.Length;
			int[] itemCellId = new int[n];
			Dictionary<long, int> keyToCellId = new(n / 4 + 16);
			List<long> cellKeys = new(n / 4 + 16);
			List<int> cellCounts = new(n / 4 + 16);
			int validCount = 0;

			for (int i = 0; i < n; i++)
			{
				if (itemComp != null && itemComp[i] < 0)
				{
					itemCellId[i] = -1;
					continue;
				}

				Vector3 p = points[i];
				long key = PackCellKey(
					Mathf.FloorToInt(p.x * invCellSize),
					Mathf.FloorToInt(p.y * invCellSize),
					Mathf.FloorToInt(p.z * invCellSize));

				if (!keyToCellId.TryGetValue(key, out int cid))
				{
					cid = cellKeys.Count;
					keyToCellId[key] = cid;
					cellKeys.Add(key);
					cellCounts.Add(1);
				}
				else
				{
					cellCounts[cid]++;
				}

				itemCellId[i] = cid;
				validCount++;
			}

			int numCells = cellKeys.Count;
			Dictionary<long, GridCellSpan> cells = new(numCells);
			int[] cellCursors = new int[numCells];
			int offset = 0;
			for (int c = 0; c < numCells; c++)
			{
				int cnt = cellCounts[c];
				cells[cellKeys[c]] = new GridCellSpan { start = offset, count = cnt };
				cellCursors[c] = offset;
				offset += cnt;
			}

			int[] items = new int[validCount];
			for (int i = 0; i < n; i++)
			{
				int cid = itemCellId[i];
				if (cid < 0) continue;
				items[cellCursors[cid]++] = i;
			}

			return new FlatSpatialGrid
			{
				cells = cells,
				items = items,
				cellSize = cellSize,
				invCellSize = invCellSize
			};
		}

		private static float DistancePointToSegment3D(Vector3 pt, Vector3 a, Vector3 b)
		{
			Vector3 ab = b - a;
			float lenSq = ab.sqrMagnitude;
			if (lenSq < 1e-10f) return Vector3.Distance(pt, a);
			float t = Mathf.Clamp01(Vector3.Dot(pt - a, ab) / lenSq);
			Vector3 proj = a + (ab * t);
			return Vector3.Distance(pt, proj);
		}

		private static List<Vector3> DensifyClosedLoop(List<Vector3> loopPts, float maxStepDist)
		{
			if (maxStepDist <= 1e-5f || loopPts.Count < 2) return new List<Vector3>(loopPts);

			List<Vector3> dense = new(loopPts.Count * 2);
			for (int i = 0; i < loopPts.Count; i++)
			{
				Vector3 a = loopPts[i];
				Vector3 b = loopPts[(i + 1) % loopPts.Count];
				dense.Add(a);

				float dist = Vector3.Distance(a, b);
				int steps = Mathf.CeilToInt(dist / maxStepDist);
				for (int s = 1; s < steps; s++)
				{
					dense.Add(Vector3.Lerp(a, b, s / (float)steps));
				}
			}
			return dense;
		}

		private static bool IsPointInsideProjectedLoop(Vector3 ptLocal, Vector3 originLocal, Vector3 xAxis, Vector3 zAxis, Vector2[] poly2D)
		{
			Vector3 rel = ptLocal - originLocal;
			Vector2 pt2D = new(Vector3.Dot(rel, xAxis), Vector3.Dot(rel, zAxis));
			return MeshTopologyUtil.IsPointInPolygon2D(pt2D, poly2D);
		}

		private static float GetWidthNormalizedDistSq(Vector3 pointLocal, in DisjointToothJobInput job)
		{
			Vector3 rel = pointLocal - job.pairMidpointLocal;
			Vector3 radial = Vector3.ProjectOnPlane(rel, job.yAxisLocal);
			float invHalfWidth = 1f / job.halfWidthLocal;
			return radial.sqrMagnitude * (invHalfWidth * invHalfWidth);
		}

		private static float FindNearestSplineDistanceSq(Vector3 pointLocal, Vector3[] denseSpline, out Vector3 nearestPt)
		{
			float bestDistSq = float.MaxValue;
			nearestPt = Vector3.zero;
			for (int s = 0; s < denseSpline.Length; s++)
			{
				float dSq = (pointLocal - denseSpline[s]).sqrMagnitude;
				if (dSq < bestDistSq)
				{
					bestDistSq = dSq;
					nearestPt = denseSpline[s];
				}
			}
			return bestDistSq;
		}

		private static int FindNearestVertexInComponent(
			Vector3 targetPos, int requiredComp, Vector3[] verts, int[] vertComp,
			in FlatSpatialGrid vertGrid)
		{
			int cx = Mathf.FloorToInt(targetPos.x * vertGrid.invCellSize);
			int cy = Mathf.FloorToInt(targetPos.y * vertGrid.invCellSize);
			int cz = Mathf.FloorToInt(targetPos.z * vertGrid.invCellSize);

			int bestV = -1;
			float bestDistSq = float.MaxValue;

			for (int radius = 0; radius <= 3; radius++)
			{
				for (int dx = -radius; dx <= radius; dx++)
				{
					for (int dy = -radius; dy <= radius; dy++)
					{
						for (int dz = -radius; dz <= radius; dz++)
						{
							if (radius > 0 && Mathf.Abs(dx) < radius && Mathf.Abs(dy) < radius && Mathf.Abs(dz) < radius)
								continue;

							if (!vertGrid.cells.TryGetValue(PackCellKey(cx + dx, cy + dy, cz + dz), out GridCellSpan span))
								continue;

							int end = span.start + span.count;
							for (int k = span.start; k < end; k++)
							{
								int v = vertGrid.items[k];
								if (requiredComp >= 0 && vertComp[v] != requiredComp) continue;
								float dSq = (verts[v] - targetPos).sqrMagnitude;
								if (dSq < bestDistSq || (dSq == bestDistSq && v < bestV))
								{
									bestDistSq = dSq;
									bestV = v;
								}
							}
						}
					}
				}

				if (radius >= 1 && bestV >= 0)
				{
					float safeRad = radius * vertGrid.cellSize;
					if (bestDistSq < safeRad * safeRad)
						return bestV;
				}
			}

			// Exact fallback scan if the query sits far off the mesh
			bestV = -1;
			bestDistSq = float.MaxValue;
			for (int i = 0; i < verts.Length; i++)
			{
				if (requiredComp >= 0 && vertComp[i] != requiredComp) continue;
				float dSq = (verts[i] - targetPos).sqrMagnitude;
				if (dSq < bestDistSq)
				{
					bestDistSq = dSq;
					bestV = i;
				}
			}

			return bestV;
		}

		private static int FindNearestTriangleInComponent(
			Vector3 targetPos, int requiredComp, HashSet<int> excludeBarrierVerts,
			Vector3[] triCenters, int[] triComp, int[] tris,
			in FlatSpatialGrid triGrid)
		{
			int cx = Mathf.FloorToInt(targetPos.x * triGrid.invCellSize);
			int cy = Mathf.FloorToInt(targetPos.y * triGrid.invCellSize);
			int cz = Mathf.FloorToInt(targetPos.z * triGrid.invCellSize);

			int bestTri = -1;
			float bestDistSq = float.MaxValue;

			for (int radius = 0; radius <= 3; radius++)
			{
				for (int dx = -radius; dx <= radius; dx++)
				{
					for (int dy = -radius; dy <= radius; dy++)
					{
						for (int dz = -radius; dz <= radius; dz++)
						{
							if (radius > 0 && Mathf.Abs(dx) < radius && Mathf.Abs(dy) < radius && Mathf.Abs(dz) < radius)
								continue;

							if (!triGrid.cells.TryGetValue(PackCellKey(cx + dx, cy + dy, cz + dz), out GridCellSpan span))
								continue;

							int end = span.start + span.count;
							for (int k = span.start; k < end; k++)
							{
								int tIdx = triGrid.items[k];
								if (requiredComp >= 0 && triComp[tIdx] != requiredComp) continue;

								if (excludeBarrierVerts != null)
								{
									int v0 = tris[tIdx * 3], v1 = tris[tIdx * 3 + 1], v2 = tris[tIdx * 3 + 2];
									if (excludeBarrierVerts.Contains(v0) && excludeBarrierVerts.Contains(v1) && excludeBarrierVerts.Contains(v2))
										continue;
								}

								float dSq = (triCenters[tIdx] - targetPos).sqrMagnitude;
								if (dSq < bestDistSq || (dSq == bestDistSq && tIdx < bestTri))
								{
									bestDistSq = dSq;
									bestTri = tIdx;
								}
							}
						}
					}
				}

				if (radius >= 1 && bestTri >= 0)
				{
					float safeRad = radius * triGrid.cellSize;
					if (bestDistSq < safeRad * safeRad)
						return bestTri;
				}
			}

			// Exact fallback scan if target lies outside the 3-cell neighborhood
			bestTri = -1;
			bestDistSq = float.MaxValue;
			for (int i = 0; i < triCenters.Length; i++)
			{
				if (requiredComp >= 0 && triComp[i] != requiredComp) continue;

				if (excludeBarrierVerts != null)
				{
					int v0 = tris[i * 3], v1 = tris[i * 3 + 1], v2 = tris[i * 3 + 2];
					if (excludeBarrierVerts.Contains(v0) && excludeBarrierVerts.Contains(v1) && excludeBarrierVerts.Contains(v2))
						continue;
				}

				float dSq = (triCenters[i] - targetPos).sqrMagnitude;
				if (dSq < bestDistSq)
				{
					bestDistSq = dSq;
					bestTri = i;
				}
			}

			return bestTri;
		}

		private static int FindOcclusal2DSeedTriangle(
			in DisjointToothJobInput job, int targetComp, HashSet<int> barrierVerts,
			Vector3[] triCenters, int[] triComp, int[] tris)
		{
			int seedOcclusal2D = -1;
			float bestOcclusalScore = float.MinValue;
			int numTris = triCenters.Length;

			for (int i = 0; i < numTris; i++)
			{
				if (triComp[i] != targetComp) continue;

				Vector3 c = triCenters[i];
				Vector3 rel = c - job.crownCenterLocal;
				float y = Vector3.Dot(rel, job.yAxisLocal);
				if (y < job.minMarginY) continue;

				// 2D AABB guard skips ~95% of the arch in 4 float checks before touching IsPointInPolygon2D
				float px = Vector3.Dot(rel, job.xMdLocal);
				if (px < job.polyMinX || px > job.polyMaxX) continue;
				float pz = Vector3.Dot(rel, job.zBlLocal);
				if (pz < job.polyMinZ || pz > job.polyMaxZ) continue;

				int v0 = tris[i * 3], v1 = tris[i * 3 + 1], v2 = tris[i * 3 + 2];
				if (barrierVerts.Contains(v0) && barrierVerts.Contains(v1) && barrierVerts.Contains(v2))
					continue;

				if (!MeshTopologyUtil.IsPointInPolygon2D(new Vector2(px, pz), job.loopPoly2D))
					continue;

				float radialDistSq = Vector3.ProjectOnPlane(c - job.pairMidpointLocal, job.yAxisLocal).sqrMagnitude;
				float score = y - (radialDistSq * 2f);
				if (score > bestOcclusalScore)
				{
					bestOcclusalScore = score;
					seedOcclusal2D = i;
				}
			}

			return seedOcclusal2D;
		}

		private static bool FindShortestMeshEdgePath(
			int startV, int goalV, Vector3 segA, Vector3 segB, float avgEdgeLen,
			Vector3[] verts, int[] adjStart, VertEdge[] adjFlat,
			ToothWorkerScratch scratch)
		{
			if (startV < 0 || goalV < 0) return false;
			if (startV == goalV)
			{
				scratch.barrierVerts.Add(startV);
				return true;
			}

			// Fast path: already directly connected by a single mesh edge
			int startAdjBegin = adjStart[startV];
			int startAdjEnd = adjStart[startV + 1];
			for (int i = startAdjBegin; i < startAdjEnd; i++)
			{
				if (adjFlat[i].target == goalV)
				{
					scratch.barrierEdges.Add(MakeEdgeKey(startV, goalV));
					scratch.barrierVerts.Add(startV);
					scratch.barrierVerts.Add(goalV);
					return true;
				}
			}

			int stamp = ++scratch.stampCounter;
			AStarMinHeap openHeap = scratch.openHeap;
			float[] gScore = scratch.gScore;
			int[] parentV = scratch.parent;
			int[] visitStamp = scratch.stamp;

			openHeap.Clear();
			visitStamp[startV] = stamp;
			gScore[startV] = 0f;
			parentV[startV] = -1;

			Vector3 goalPos = verts[goalV];
			float segRefLen = Mathf.Max(Vector3.Distance(segA, segB), avgEdgeLen, 1e-4f);
			openHeap.Push(Vector3.Distance(verts[startV], goalPos), startV);

			const int maxExpansions = 6000;
			int expansions = 0;
			bool found = false;

			while (openHeap.Count > 0 && expansions < maxExpansions)
			{
				var (_, u) = openHeap.Pop();
				if (u == goalV)
				{
					found = true;
					break;
				}

				expansions++;
				int adjBegin = adjStart[u];
				int adjEnd = adjStart[u + 1];
				float gU = gScore[u];
				Vector3 posU = verts[u];

				for (int i = adjBegin; i < adjEnd; i++)
				{
					VertEdge edge = adjFlat[i];
					int w = edge.target;

					Vector3 mid = (posU + verts[w]) * 0.5f;
					float distToSeg = DistancePointToSegment3D(mid, segA, segB);
					float edgeCost = edge.length * (1f + 4f * (distToSeg / segRefLen));
					float tentativeG = gU + edgeCost;

					if (visitStamp[w] != stamp || tentativeG < gScore[w])
					{
						visitStamp[w] = stamp;
						gScore[w] = tentativeG;
						parentV[w] = u;
						float f = tentativeG + Vector3.Distance(verts[w], goalPos);
						openHeap.Push(f, w);
					}
				}
			}

			if (!found) return false;

			int curr = goalV;
			scratch.barrierVerts.Add(curr);
			while (curr != startV)
			{
				int prev = parentV[curr];
				if (prev < 0) return false;
				scratch.barrierEdges.Add(MakeEdgeKey(curr, prev));
				scratch.barrierVerts.Add(prev);
				curr = prev;
			}

			return true;
		}

		private static bool BuildGeodesicEdgeLoop(
			Vector3[] denseSpline, int targetComp, float avgEdgeLen,
			Vector3[] verts, int[] vertComp, int[] adjStart, VertEdge[] adjFlat,
			in FlatSpatialGrid vertGrid, ToothWorkerScratch scratch)
		{
			scratch.barrierEdges.Clear();
			scratch.barrierVerts.Clear();

			List<(int v, Vector3 pt)> snapped = new(denseSpline.Length);
			for (int i = 0; i < denseSpline.Length; i++)
			{
				int v = FindNearestVertexInComponent(denseSpline[i], targetComp, verts, vertComp, vertGrid);
				if (v < 0) continue;
				if (snapped.Count > 0 && snapped[^1].v == v) continue;

				// Collapse trivial 1-step backtracks (A -> B -> A) to prevent micro-spurs along the cut
				if (snapped.Count >= 2 && snapped[^2].v == v)
				{
					snapped.RemoveAt(snapped.Count - 1);
					continue;
				}

				snapped.Add((v, denseSpline[i]));
			}

			while (snapped.Count > 1 && snapped[^1].v == snapped[0].v)
				snapped.RemoveAt(snapped.Count - 1);

			if (snapped.Count < 3) return false;

			bool allConnected = true;
			for (int i = 0; i < snapped.Count; i++)
			{
				var a = snapped[i];
				var b = snapped[(i + 1) % snapped.Count];
				if (!FindShortestMeshEdgePath(
						a.v, b.v, a.pt, b.pt, avgEdgeLen,
						verts, adjStart, adjFlat, scratch))
				{
					allConnected = false;
				}
			}

			return allConnected && scratch.barrierEdges.Count >= 3;
		}

		private static void EnqueueEdgeAdjacentUnblockedNeighbors(
			int currTri, int[] tris, int[] triEdgeNeighbors,
			Dictionary<ulong, EdgeTriPair> edgeToTris,
			Dictionary<ulong, List<int>> extraEdgeTris,
			HashSet<ulong> barrierEdges,
			HashSet<int> visited, Queue<int> queue)
		{
			int baseSlot = currTri * 3;
			int v0 = tris[baseSlot];
			int v1 = tris[baseSlot + 1];
			int v2 = tris[baseSlot + 2];

			for (int eIdx = 0; eIdx < 3; eIdx++)
			{
				int nb = triEdgeNeighbors[baseSlot + eIdx];
				if (nb == -1) continue; // Mesh boundary edge

				int a = eIdx == 0 ? v0 : (eIdx == 1 ? v1 : v2);
				int b = eIdx == 0 ? v1 : (eIdx == 1 ? v2 : v0);
				ulong edgeKey = MakeEdgeKey(a, b);

				if (barrierEdges != null && barrierEdges.Contains(edgeKey))
					continue;

				if (nb >= 0)
				{
					if (visited.Add(nb))
						queue.Enqueue(nb);
				}
				else
				{
					// Non-manifold edge sentinel (-2): exact fallback across all incident triangles
					if (edgeToTris.TryGetValue(edgeKey, out EdgeTriPair pair))
					{
						if (pair.t0 != currTri && visited.Add(pair.t0))
							queue.Enqueue(pair.t0);
						if (pair.t1 >= 0 && pair.t1 != currTri && visited.Add(pair.t1))
							queue.Enqueue(pair.t1);
					}

					if (extraEdgeTris != null && extraEdgeTris.TryGetValue(edgeKey, out List<int> extras))
					{
						for (int k = 0; k < extras.Count; k++)
						{
							int nt = extras[k];
							if (nt != currTri && visited.Add(nt))
								queue.Enqueue(nt);
						}
					}
				}
			}
		}

		private static bool TryEdgeBarrierFloodFill(
			int seedTri, Vector3 loopCentroid3D, float maxAllowedRadSq,
			Vector3[] triCenters, int[] tris, int[] triEdgeNeighbors,
			Dictionary<ulong, EdgeTriPair> edgeToTris,
			Dictionary<ulong, List<int>> extraEdgeTris,
			HashSet<ulong> barrierEdges,
			out HashSet<int> claimedTris)
		{
			claimedTris = new HashSet<int>();
			if (seedTri < 0) return false;

			Queue<int> queue = new();
			claimedTris.Add(seedTri);
			queue.Enqueue(seedTri);

			while (queue.Count > 0)
			{
				int curr = queue.Dequeue();

				if ((triCenters[curr] - loopCentroid3D).sqrMagnitude > maxAllowedRadSq)
				{
					claimedTris.Clear();
					return false; // Escaped past the tooth's 3D safety envelope -> seed outside or unclosed barrier
				}

				EnqueueEdgeAdjacentUnblockedNeighbors(
					curr, tris, triEdgeNeighbors, edgeToTris, extraEdgeTris, barrierEdges, claimedTris, queue);
			}

			return claimedTris.Count >= 3;
		}

		private static void AbsorbSingleTrianglePinholes(
			HashSet<int> claimedTris, int[] tris, int[] triEdgeNeighbors,
			Dictionary<ulong, EdgeTriPair> edgeToTris)
		{
			HashSet<int> boundaryNeighbors = new();
			foreach (int t in claimedTris)
			{
				int baseSlot = t * 3;
				for (int eIdx = 0; eIdx < 3; eIdx++)
				{
					int nb = triEdgeNeighbors[baseSlot + eIdx];
					if (nb >= 0)
					{
						if (!claimedTris.Contains(nb)) boundaryNeighbors.Add(nb);
					}
					else if (nb == -2)
					{
						int v0 = tris[baseSlot], v1 = tris[baseSlot + 1], v2 = tris[baseSlot + 2];
						int a = eIdx == 0 ? v0 : (eIdx == 1 ? v1 : v2);
						int b = eIdx == 0 ? v1 : (eIdx == 1 ? v2 : v0);
						if (edgeToTris.TryGetValue(MakeEdgeKey(a, b), out EdgeTriPair pair))
						{
							if (!claimedTris.Contains(pair.t0)) boundaryNeighbors.Add(pair.t0);
							if (pair.t1 >= 0 && !claimedTris.Contains(pair.t1)) boundaryNeighbors.Add(pair.t1);
						}
					}
				}
			}

			foreach (int cand in boundaryNeighbors)
			{
				int baseSlot = cand * 3;
				int claimedEdges = 0;
				int existingEdges = 0;

				for (int eIdx = 0; eIdx < 3; eIdx++)
				{
					int nb = triEdgeNeighbors[baseSlot + eIdx];
					if (nb >= 0)
					{
						existingEdges++;
						if (claimedTris.Contains(nb)) claimedEdges++;
					}
					else if (nb == -2)
					{
						int v0 = tris[baseSlot], v1 = tris[baseSlot + 1], v2 = tris[baseSlot + 2];
						int a = eIdx == 0 ? v0 : (eIdx == 1 ? v1 : v2);
						int b = eIdx == 0 ? v1 : (eIdx == 1 ? v2 : v0);
						if (!edgeToTris.TryGetValue(MakeEdgeKey(a, b), out EdgeTriPair pair)) continue;

						int other = pair.t0 == cand ? pair.t1 : pair.t0;
						if (other >= 0)
						{
							existingEdges++;
							if (claimedTris.Contains(other)) claimedEdges++;
						}
					}
				}

				if (existingEdges > 0 && claimedEdges == existingEdges)
				{
					claimedTris.Add(cand);
				}
			}
		}

		private static HashSet<int> RunSplineRibbonFallbackFloodFill(
			int seedTri, in DisjointToothJobInput job, float barrierRadiusLocal, float maxAllowedRadSq,
			Vector3[] triCenters, Vector3[] triNormals, int[] tris, int[] triEdgeNeighbors,
			Dictionary<ulong, EdgeTriPair> edgeToTris,
			Dictionary<ulong, List<int>> extraEdgeTris)
		{
			HashSet<int> candidateTris = new();
			if (seedTri < 0) return candidateTris;

			float barrierRadSq = barrierRadiusLocal * barrierRadiusLocal;
			float marginRibbonRadSq = (barrierRadiusLocal * 1.35f) * (barrierRadiusLocal * 1.35f);
			float localSplineDownTolerance = barrierRadiusLocal * 0.45f;

			Queue<int> coreQueue = new();
			Queue<int> marginQueue = new();
			List<int> edgeNeighbors = new(6);

			candidateTris.Add(seedTri);
			if (barrierRadSq > 0f && FindNearestSplineDistanceSq(triCenters[seedTri], job.denseSpline3DLocal, out _) <= barrierRadSq)
				marginQueue.Enqueue(seedTri);
			else
				coreQueue.Enqueue(seedTri);

			while (coreQueue.Count > 0)
			{
				int curr = coreQueue.Dequeue();
				CollectEdgeAdjacentTriangles(curr, tris, triEdgeNeighbors, edgeToTris, extraEdgeTris, edgeNeighbors);

				for (int i = 0; i < edgeNeighbors.Count; i++)
				{
					int neighbor = edgeNeighbors[i];
					if (candidateTris.Contains(neighbor)) continue;

					Vector3 nCenter = triCenters[neighbor];
					if ((nCenter - job.loopCentroid3DLocal).sqrMagnitude > maxAllowedRadSq) continue;

					if (barrierRadSq > 0f)
					{
						float splineDistSq = FindNearestSplineDistanceSq(nCenter, job.denseSpline3DLocal, out Vector3 nearestSplinePt);
						if (splineDistSq <= barrierRadSq)
						{
							float localDeltaY = Vector3.Dot(nCenter - nearestSplinePt, job.yAxisLocal);
							if (localDeltaY >= -localSplineDownTolerance && Vector3.Dot(triNormals[neighbor], triNormals[curr]) > -0.1f)
							{
								candidateTris.Add(neighbor);
								marginQueue.Enqueue(neighbor);
							}
							continue;
						}
					}

					candidateTris.Add(neighbor);
					coreQueue.Enqueue(neighbor);
				}
			}

			while (marginQueue.Count > 0)
			{
				int curr = marginQueue.Dequeue();
				CollectEdgeAdjacentTriangles(curr, tris, triEdgeNeighbors, edgeToTris, extraEdgeTris, edgeNeighbors);

				for (int i = 0; i < edgeNeighbors.Count; i++)
				{
					int neighbor = edgeNeighbors[i];
					if (candidateTris.Contains(neighbor)) continue;

					Vector3 nCenter = triCenters[neighbor];
					if ((nCenter - job.loopCentroid3DLocal).sqrMagnitude > maxAllowedRadSq) continue;
					if (Vector3.Dot(triNormals[neighbor], triNormals[curr]) <= -0.1f) continue;

					float splineDistSq = FindNearestSplineDistanceSq(nCenter, job.denseSpline3DLocal, out Vector3 nearestSplinePt);
					if (splineDistSq > marginRibbonRadSq) continue;

					float localDeltaY = Vector3.Dot(nCenter - nearestSplinePt, job.yAxisLocal);
					if (localDeltaY < -localSplineDownTolerance) continue;

					candidateTris.Add(neighbor);
					marginQueue.Enqueue(neighbor);
				}
			}

			return candidateTris;
		}

		private static void CollectEdgeAdjacentTriangles(
			int currTri, int[] tris, int[] triEdgeNeighbors,
			Dictionary<ulong, EdgeTriPair> edgeToTris,
			Dictionary<ulong, List<int>> extraEdgeTris,
			List<int> outNeighbors)
		{
			outNeighbors.Clear();
			int baseSlot = currTri * 3;

			for (int eIdx = 0; eIdx < 3; eIdx++)
			{
				int nb = triEdgeNeighbors[baseSlot + eIdx];
				if (nb >= 0)
				{
					outNeighbors.Add(nb);
				}
				else if (nb == -2)
				{
					int v0 = tris[baseSlot], v1 = tris[baseSlot + 1], v2 = tris[baseSlot + 2];
					int a = eIdx == 0 ? v0 : (eIdx == 1 ? v1 : v2);
					int b = eIdx == 0 ? v1 : (eIdx == 1 ? v2 : v0);
					ulong edgeKey = MakeEdgeKey(a, b);

					if (edgeToTris.TryGetValue(edgeKey, out EdgeTriPair pair))
					{
						if (pair.t0 != currTri) outNeighbors.Add(pair.t0);
						if (pair.t1 >= 0 && pair.t1 != currTri) outNeighbors.Add(pair.t1);
					}

					if (extraEdgeTris != null && extraEdgeTris.TryGetValue(edgeKey, out List<int> extras))
					{
						for (int k = 0; k < extras.Count; k++)
						{
							int nt = extras[k];
							if (nt != currTri) outNeighbors.Add(nt);
						}
					}
				}
			}
		}

		private static ToothPhase1Result ComputeToothPhase1(
			in DisjointToothJobInput job, float avgEdgeLen, float barrierRadiusLocal,
			Vector3[] verts, Vector3[] triCenters, Vector3[] triNormals, int[] tris, int[] triEdgeNeighbors,
			int[] triComp, int[] vertComp, int[] adjStart, VertEdge[] adjFlat,
			Dictionary<ulong, EdgeTriPair> edgeToTris,
			Dictionary<ulong, List<int>> extraEdgeTris,
			in FlatSpatialGrid vertGrid, in FlatSpatialGrid triGrid,
			ToothWorkerScratch scratch)
		{
			// O(1) spatial-grid lookup to identify the connected component containing this tooth's crown
			Vector3 anchorTarget = job.hasCrownSurfacePoint
				? job.crownCenterLocal
				: (job.loopCentroid3DLocal + job.yAxisLocal * (job.halfWidthLocal * 0.5f));

			int anchorTri = FindNearestTriangleInComponent(
				anchorTarget, -1, null, triCenters, triComp, tris, triGrid);

			int targetComp = anchorTri >= 0 ? triComp[anchorTri] : -1;
			if (targetComp < 0)
			{
				return new ToothPhase1Result { hadNoSeed = true };
			}

			// Phase 1a: Build a watertight closed 3D geodesic mesh-edge loop directly beneath the Stage 3 margin spline
			bool loopClosedOnMesh = BuildGeodesicEdgeLoop(
				job.denseSpline3DLocal, targetComp, avgEdgeLen,
				verts, vertComp, adjStart, adjFlat, vertGrid, scratch);

			float maxAllowedRadius = Mathf.Max(job.loopMaxRadius3DLocal * 1.85f, job.halfWidthLocal * 3.0f);
			float maxAllowedRadSq = maxAllowedRadius * maxAllowedRadius;

			// Phase 1b: Lazy exact-priority seed selection (seedCrown -> seedOcclusal2D -> seedLiftedLoop).
			// Avoids scanning the entire arch for backup seeds whenever seedCrown succeeds directly.
			int seedCrown = job.hasCrownSurfacePoint
				? FindNearestTriangleInComponent(job.crownCenterLocal, targetComp, scratch.barrierVerts, triCenters, triComp, tris, triGrid)
				: -1;

			if (loopClosedOnMesh && seedCrown >= 0 &&
				TryEdgeBarrierFloodFill(
					seedCrown, job.loopCentroid3DLocal, maxAllowedRadSq,
					triCenters, tris, triEdgeNeighbors, edgeToTris, extraEdgeTris, scratch.barrierEdges,
					out HashSet<int> filledFromCrown))
			{
				AbsorbSingleTrianglePinholes(filledFromCrown, tris, triEdgeNeighbors, edgeToTris);
				return new ToothPhase1Result { candidateTris = filledFromCrown, hadCandidates = true };
			}

			int seedOcclusal2D = -1;
			bool computedOcclusal2D = false;

			if (loopClosedOnMesh)
			{
				seedOcclusal2D = FindOcclusal2DSeedTriangle(job, targetComp, scratch.barrierVerts, triCenters, triComp, tris);
				computedOcclusal2D = true;

				if (seedOcclusal2D >= 0 &&
					TryEdgeBarrierFloodFill(
						seedOcclusal2D, job.loopCentroid3DLocal, maxAllowedRadSq,
						triCenters, tris, triEdgeNeighbors, edgeToTris, extraEdgeTris, scratch.barrierEdges,
						out HashSet<int> filledFromOcclusal))
				{
					AbsorbSingleTrianglePinholes(filledFromOcclusal, tris, triEdgeNeighbors, edgeToTris);
					return new ToothPhase1Result { candidateTris = filledFromOcclusal, hadCandidates = true, usedOcclusal2DSeed = true };
				}
			}

			int seedLiftedLoop = -1;
			bool computedLiftedLoop = false;

			if (loopClosedOnMesh)
			{
				Vector3 liftedLoopTarget = job.loopCentroid3DLocal + (job.yAxisLocal * (job.halfWidthLocal * 0.55f));
				seedLiftedLoop = FindNearestTriangleInComponent(liftedLoopTarget, targetComp, scratch.barrierVerts, triCenters, triComp, tris, triGrid);
				computedLiftedLoop = true;

				if (seedLiftedLoop >= 0 &&
					TryEdgeBarrierFloodFill(
						seedLiftedLoop, job.loopCentroid3DLocal, maxAllowedRadSq,
						triCenters, tris, triEdgeNeighbors, edgeToTris, extraEdgeTris, scratch.barrierEdges,
						out HashSet<int> filledFromLifted))
				{
					AbsorbSingleTrianglePinholes(filledFromLifted, tris, triEdgeNeighbors, edgeToTris);
					return new ToothPhase1Result { candidateTris = filledFromLifted, hadCandidates = true, usedOcclusal2DSeed = true };
				}
			}

			// Resolve firstValidSeed in exact priority order (seedCrown -> seedOcclusal2D -> seedLiftedLoop) for fallback
			int firstValidSeed = seedCrown;
			if (firstValidSeed < 0)
			{
				if (!computedOcclusal2D)
					seedOcclusal2D = FindOcclusal2DSeedTriangle(job, targetComp, scratch.barrierVerts, triCenters, triComp, tris);
				firstValidSeed = seedOcclusal2D;
			}
			if (firstValidSeed < 0)
			{
				if (!computedLiftedLoop)
				{
					Vector3 liftedLoopTarget = job.loopCentroid3DLocal + (job.yAxisLocal * (job.halfWidthLocal * 0.55f));
					seedLiftedLoop = FindNearestTriangleInComponent(liftedLoopTarget, targetComp, scratch.barrierVerts, triCenters, triComp, tris, triGrid);
				}
				firstValidSeed = seedLiftedLoop;
			}

			if (firstValidSeed < 0)
			{
				return new ToothPhase1Result { hadNoSeed = true };
			}

			// Fallback if the scan mesh has an unwelded slit/crack under the spline: 3D distance-ribbon barrier (still zero 2D clipping)
			HashSet<int> fallbackTris = RunSplineRibbonFallbackFloodFill(
				firstValidSeed, job, barrierRadiusLocal, maxAllowedRadSq,
				triCenters, triNormals, tris, triEdgeNeighbors, edgeToTris, extraEdgeTris);

			if (fallbackTris == null || fallbackTris.Count == 0)
			{
				return new ToothPhase1Result { hadNoSeed = true, usedOcclusal2DSeed = computedOcclusal2D, usedFallbackRibbon = true };
			}

			return new ToothPhase1Result { candidateTris = fallbackTris, hadCandidates = true, usedOcclusal2DSeed = computedOcclusal2D, usedFallbackRibbon = true };
		}

		private SegmentationBatchResult ExtractDisjointTeethThreaded(
			Vector3[] verts, Vector3[] normals, bool hasNormals, Vector2[] uvs, bool hasUvs,
			int[] tris, Color[] colors, bool hasColors,
			List<DisjointToothJobInput> jobs, float barrierRadiusLocal, bool capBottoms,
			string[] perfOut = null)
		{
			var swTotal = System.Diagnostics.Stopwatch.StartNew();
			var swStep = System.Diagnostics.Stopwatch.StartNew();

			int numVerts = verts.Length;
			int numTris = tris.Length / 3;

			Vector3[] triCenters = new Vector3[numTris];
			Vector3[] triNormals = new Vector3[numTris];
			int[] triEdgeNeighbors = new int[numTris * 3];
			Array.Fill(triEdgeNeighbors, -1);

			Dictionary<ulong, EdgeTriPair> edgeToTris = new(numTris * 3 / 2, EdgeKeyComparer.Instance);
			Dictionary<ulong, List<int>> extraEdgeTris = null;

			int[] vertDegree = new int[numVerts];
			List<UniqueEdgeRecord> uniqueEdges = new(numTris * 3 / 2);
			double edgeLenSum = 0.0;

			for (int i = 0; i < numTris; i++)
			{
				int baseSlot = i * 3;
				int v0 = tris[baseSlot], v1 = tris[baseSlot + 1], v2 = tris[baseSlot + 2];
				Vector3 p0 = verts[v0], p1 = verts[v1], p2 = verts[v2];
				triCenters[i] = (p0 + p1 + p2) / 3f;
				Vector3 faceN = Vector3.Cross(p1 - p0, p2 - p0);
				triNormals[i] = faceN.sqrMagnitude > 1e-12f ? faceN.normalized : Vector3.up;

				for (int eIdx = 0; eIdx < 3; eIdx++)
				{
					int slot = baseSlot + eIdx;
					int a = eIdx == 0 ? v0 : (eIdx == 1 ? v1 : v2);
					int b = eIdx == 0 ? v1 : (eIdx == 1 ? v2 : v0);
					ulong key = MakeEdgeKey(a, b);

					if (!edgeToTris.TryGetValue(key, out EdgeTriPair pair))
					{
						edgeToTris[key] = new EdgeTriPair { t0 = i, slot0 = slot, t1 = -1, slot1 = -1 };
						float edgeLen = Vector3.Distance(verts[a], verts[b]);
						edgeLenSum += edgeLen;

						uniqueEdges.Add(new UniqueEdgeRecord { a = a, b = b, length = edgeLen });
						vertDegree[a]++;
						vertDegree[b]++;
					}
					else if (pair.t1 < 0)
					{
						pair.t1 = i;
						pair.slot1 = slot;
						edgeToTris[key] = pair;

						triEdgeNeighbors[pair.slot0] = i;
						triEdgeNeighbors[slot] = pair.t0;
					}
					else
					{
						extraEdgeTris ??= new Dictionary<ulong, List<int>>(EdgeKeyComparer.Instance);
						if (!extraEdgeTris.TryGetValue(key, out List<int> list))
						{
							list = new List<int>(2);
							extraEdgeTris[key] = list;
						}
						list.Add(i);

						// Mark all incident slots on this non-manifold edge with sentinel -2
						triEdgeNeighbors[pair.slot0] = -2;
						triEdgeNeighbors[pair.slot1] = -2;
						triEdgeNeighbors[slot] = -2;
					}
				}
			}

			// Build flat CSR vertex adjacency arrays (zero per-vertex List<> heap allocations, L1-cache friendly)
			int uniqueEdgeCount = uniqueEdges.Count;
			float avgEdgeLen = uniqueEdgeCount > 0 ? (float)(edgeLenSum / uniqueEdgeCount) : 0.01f;

			int[] adjStart = new int[numVerts + 1];
			for (int i = 0; i < numVerts; i++)
				adjStart[i + 1] = adjStart[i] + vertDegree[i];

			VertEdge[] adjFlat = new VertEdge[adjStart[numVerts]];
			int[] adjCursor = new int[numVerts];
			Array.Copy(adjStart, adjCursor, numVerts);

			for (int i = 0; i < uniqueEdgeCount; i++)
			{
				UniqueEdgeRecord ue = uniqueEdges[i];
				adjFlat[adjCursor[ue.a]++] = new VertEdge { target = ue.b, length = ue.length };
				adjFlat[adjCursor[ue.b]++] = new VertEdge { target = ue.a, length = ue.length };
			}

			double topoMs = swStep.Elapsed.TotalMilliseconds;
			swStep.Restart();

			// Label connected mesh components so snapping & geodesic paths stay on the tooth's actual surface shell
			int[] triComp = new int[numTris];
			int[] vertComp = new int[numVerts];
			Array.Fill(triComp, -1);
			Array.Fill(vertComp, -1);

			Queue<int> compQueue = new();
			List<int> compNeighbors = new(6);
			int nextCompId = 0;

			for (int i = 0; i < numTris; i++)
			{
				if (triComp[i] != -1) continue;
				int cid = nextCompId++;
				triComp[i] = cid;
				compQueue.Enqueue(i);

				while (compQueue.Count > 0)
				{
					int curr = compQueue.Dequeue();
					vertComp[tris[curr * 3]] = cid;
					vertComp[tris[curr * 3 + 1]] = cid;
					vertComp[tris[curr * 3 + 2]] = cid;

					CollectEdgeAdjacentTriangles(curr, tris, triEdgeNeighbors, edgeToTris, extraEdgeTris, compNeighbors);
					for (int k = 0; k < compNeighbors.Count; k++)
					{
						int nt = compNeighbors[k];
						if (triComp[nt] == -1)
						{
							triComp[nt] = cid;
							compQueue.Enqueue(nt);
						}
					}
				}
			}

			double compMs = swStep.Elapsed.TotalMilliseconds;
			swStep.Restart();

			// Flat CSR spatial grids for O(1) nearest-vertex and nearest-triangle queries
			float cellSize = Mathf.Max(avgEdgeLen * 4f, barrierRadiusLocal, 1e-4f);
			FlatSpatialGrid vertGrid = BuildFlatSpatialGrid(verts, vertComp, cellSize);
			FlatSpatialGrid triGrid = BuildFlatSpatialGrid(triCenters, triComp, cellSize);

			double gridMs = swStep.Elapsed.TotalMilliseconds;
			swStep.Restart();

			// Phase 1: Parallel geodesic edge-loop construction & 3D flood-fill across all teeth
			ToothPhase1Result[] phase1Results = new ToothPhase1Result[jobs.Count];

			if (jobs.Count == 1)
			{
				ToothWorkerScratch scratch = new(numVerts);
				phase1Results[0] = ComputeToothPhase1(
					jobs[0], avgEdgeLen, barrierRadiusLocal,
					verts, triCenters, triNormals, tris, triEdgeNeighbors, triComp, vertComp,
					adjStart, adjFlat, edgeToTris, extraEdgeTris, vertGrid, triGrid, scratch);
			}
			else
			{
				ParallelOptions parallelOpts = new()
				{
					MaxDegreeOfParallelism = Math.Min(jobs.Count, Math.Max(1, Math.Min(Environment.ProcessorCount, 8)))
				};

				Parallel.For(
					0, jobs.Count, parallelOpts,
					() => new ToothWorkerScratch(numVerts),
					(j, _, scratch) =>
					{
						phase1Results[j] = ComputeToothPhase1(
							jobs[j], avgEdgeLen, barrierRadiusLocal,
							verts, triCenters, triNormals, tris, triEdgeNeighbors, triComp, vertComp,
							adjStart, adjFlat, edgeToTris, extraEdgeTris, vertGrid, triGrid, scratch);
						return scratch;
					},
					_ => { });
			}

			double phase1Ms = swStep.Elapsed.TotalMilliseconds;
			swStep.Restart();

			// Phase 2: Deterministic sequential merge into global ownership table in exact j = 0..jobs.Count-1 order
			List<SkippedToothInfo> skippedTeeth = new();
			bool[] jobHadNoSeed = new bool[jobs.Count];
			bool[] jobHadCandidates = new bool[jobs.Count];
			int occlusal2DCount = 0;
			int fallbackRibbonCount = 0;

			int[] triOwnerJobIndex = new int[numTris];
			float[] triOwnerScore = new float[numTris];
			Array.Fill(triOwnerJobIndex, -1);
			Array.Fill(triOwnerScore, float.MaxValue);

			for (int j = 0; j < jobs.Count; j++)
			{
				ToothPhase1Result p1 = phase1Results[j];
				if (p1.usedOcclusal2DSeed) occlusal2DCount++;
				if (p1.usedFallbackRibbon) fallbackRibbonCount++;

				if (p1.hadNoSeed || p1.candidateTris == null || p1.candidateTris.Count == 0)
				{
					jobHadNoSeed[j] = true;
					skippedTeeth.Add(new SkippedToothInfo { fdiNumber = jobs[j].fdiNumber, reason = ToothSkipReason.NoMeshInsideLoop });
					continue;
				}

				jobHadCandidates[j] = p1.hadCandidates;
				DisjointToothJobInput job = jobs[j];

				foreach (int tIdx in p1.candidateTris)
				{
					float score = GetWidthNormalizedDistSq(triCenters[tIdx], job);
					if (triOwnerJobIndex[tIdx] == -1 || score < triOwnerScore[tIdx])
					{
						triOwnerJobIndex[tIdx] = j;
						triOwnerScore[tIdx] = score;
					}
				}
			}

			double phase2Ms = swStep.Elapsed.TotalMilliseconds;
			swStep.Restart();

			// Phase 3: Gather final triangle lists per tooth (exact edge-to-edge contact, zero safety-strip gap)
			List<int>[] claimedTrisPerJob = new List<int>[jobs.Count];
			for (int j = 0; j < jobs.Count; j++)
				claimedTrisPerJob[j] = new List<int>();

			for (int i = 0; i < numTris; i++)
			{
				int owner = triOwnerJobIndex[i];
				if (owner >= 0)
					claimedTrisPerJob[owner].Add(i);
			}

			List<ExtractedToothMeshData> extractedTeeth = new(jobs.Count);
			int[] vertexFdiLabels = new int[numVerts];

			for (int j = 0; j < jobs.Count; j++)
			{
				DisjointToothJobInput job = jobs[j];
				List<int> toothTris = claimedTrisPerJob[j];

				if (toothTris.Count < 3)
				{
					foreach (int tIdx in toothTris) triOwnerJobIndex[tIdx] = -1;
					if (!jobHadNoSeed[j])
					{
						ToothSkipReason reason = (jobHadCandidates[j] && toothTris.Count == 0)
							? ToothSkipReason.OverlappedByNeighbor
							: ToothSkipReason.TooFewTriangles;
						skippedTeeth.Add(new SkippedToothInfo { fdiNumber = job.fdiNumber, reason = reason });
					}
					continue;
				}

				Dictionary<int, int> oldToNew = new();
				List<Vector3> subVerts = new();
				List<Vector3> subNormals = new();
				List<Vector2> subUvs = new();
				List<int> subTris = new();
				List<Color> subColors = new();
				Vector3 centroidSum = Vector3.zero;

				foreach (int tIdx in toothTris)
				{
					for (int c = 0; c < 3; c++)
					{
						int oldV = tris[tIdx * 3 + c];
						vertexFdiLabels[oldV] = job.fdiNumber;

						if (!oldToNew.TryGetValue(oldV, out int newV))
						{
							newV = subVerts.Count;
							oldToNew[oldV] = newV;
							subVerts.Add(verts[oldV]);
							centroidSum += verts[oldV];
							if (hasNormals) subNormals.Add(normals[oldV]);
							if (hasUvs) subUvs.Add(uvs[oldV]);
							if (hasColors) subColors.Add(colors[oldV]);
						}
						subTris.Add(newV);
					}
				}

				if (capBottoms)
				{
					MeshTopologyUtil.CapToothBottomOpening(
						subVerts, subTris, subColors, hasColors,
						subNormals, hasNormals, subUvs, hasUvs);
					while (hasNormals && subNormals.Count < subVerts.Count) subNormals.Add(-job.yAxisLocal);
					while (hasUvs && subUvs.Count < subVerts.Count) subUvs.Add(Vector2.zero);
				}

				Vector3 localCentroid = centroidSum / oldToNew.Count;
				for (int i = 0; i < subVerts.Count; i++)
					subVerts[i] -= localCentroid;

				extractedTeeth.Add(new ExtractedToothMeshData
				{
					fdiNumber = job.fdiNumber,
					vertices = subVerts.ToArray(),
					normals = hasNormals ? subNormals.ToArray() : null,
					uvs = hasUvs ? subUvs.ToArray() : null,
					triangles = subTris.ToArray(),
					colors = hasColors ? subColors.ToArray() : null,
					localCentroid = localCentroid
				});
			}

			double phase3TeethMs = swStep.Elapsed.TotalMilliseconds;
			swStep.Restart();

			Dictionary<int, int> gingivaOldToNew = new();
			List<Vector3> gingivaVerts = new();
			List<Vector3> gingivaNormals = new();
			List<Vector2> gingivaUvs = new();
			List<int> gingivaTris = new();
			List<Color> gingivaColors = new();

			for (int i = 0; i < numTris; i++)
			{
				if (triOwnerJobIndex[i] != -1) continue;
				for (int c = 0; c < 3; c++)
				{
					int oldV = tris[i * 3 + c];
					if (!gingivaOldToNew.TryGetValue(oldV, out int newV))
					{
						newV = gingivaVerts.Count;
						gingivaOldToNew[oldV] = newV;
						gingivaVerts.Add(verts[oldV]);
						if (hasNormals) gingivaNormals.Add(normals[oldV]);
						if (hasUvs) gingivaUvs.Add(uvs[oldV]);
						if (hasColors) gingivaColors.Add(colors[oldV]);
					}
					gingivaTris.Add(newV);
				}
			}

			double phase3GingivaMs = swStep.Elapsed.TotalMilliseconds;
			swTotal.Stop();

			if (perfOut != null && perfOut.Length > 0)
			{
				perfOut[0] =
					$"Topo+CSR={topoMs:0.0}ms | Comp={compMs:0.0}ms | Grids={gridMs:0.0}ms | " +
					$"Phase1={phase1Ms:0.0}ms [occlusal2D={occlusal2DCount}, fallbackRibbon={fallbackRibbonCount}] | " +
					$"Phase2={phase2Ms:0.0}ms | Phase3Teeth={phase3TeethMs:0.0}ms | Phase3Gingiva={phase3GingivaMs:0.0}ms | " +
					$"WorkerTotal={swTotal.Elapsed.TotalMilliseconds:0.0}ms";
			}

			return new SegmentationBatchResult
			{
				extractedTeeth = extractedTeeth,
				skippedTeeth = skippedTeeth,
				remainingGingivaVertices = gingivaVerts.ToArray(),
				remainingGingivaNormals = hasNormals ? gingivaNormals.ToArray() : null,
				remainingGingivaUvs = hasUvs ? gingivaUvs.ToArray() : null,
				remainingGingivaTriangles = gingivaTris.ToArray(),
				remainingGingivaColors = hasColors ? gingivaColors.ToArray() : null,
				vertexFdiLabels = vertexFdiLabels
			};
		}
	}
}
