using System;
using System.Collections.Generic;
using UnityEngine;

public static class MeshTopologyUtil
{
	public struct Edge : IEquatable<Edge>
	{
		public int v1, v2;
		public Edge(int a, int b) { v1 = Mathf.Min(a, b); v2 = Mathf.Max(a, b); }
		public readonly bool Equals(Edge other) => v1 == other.v1 && v2 == other.v2;
		public override readonly int GetHashCode() => HashCode.Combine(v1, v2);
	}

	/// <summary>
	/// Even-odd rule raycast for 2D polygon containment.
	/// </summary>
	public static bool IsPointInPolygon2D(Vector2 point, Vector2[] polygon)
	{
		bool isInside = false;

		for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
		{
			if (((polygon[i].y > point.y) != (polygon[j].y > point.y)) && (point.x < (polygon[j].x - polygon[i].x) * (point.y - polygon[i].y) / (polygon[j].y - polygon[i].y) + polygon[i].x))
			{
				isInside = !isInside;
			}
		}

		return isInside;
	}

	/// <summary>
	/// Finds the longest continuous open boundary loop in a triangle array.
	/// </summary>
	public static List<int> GetLongestBoundaryLoop(int[] triangles)
	{
		Dictionary<Edge, int> edgeCounts = new();
		Dictionary<Edge, (int from, int to)> directedEdgeMap = new();

		// count edges, preserving the original winding directions
		for (int i = 0; i < triangles.Length; i += 3)
		{
			for (int j = 0; j < 3; j++)
			{
				int vA = triangles[i + j];
				int vB = triangles[i + ((j + 1) % 3)];
				Edge e = new(vA, vB);

				if (!edgeCounts.ContainsKey(e))
				{
					edgeCounts[e] = 1;
					directedEdgeMap[e] = (vA, vB);
				}
				else
				{
					edgeCounts[e]++;
				}
			}
		}

		// isolate the boundary (if an edge is not shared by any other triangles, it is exposed)
		Dictionary<int, List<int>> boundaryLinks = new();
		foreach (var kvp in edgeCounts)
		{
			if (kvp.Value == 1)
			{
				var (from, to) = directedEdgeMap[kvp.Key];

				if (!boundaryLinks.ContainsKey(from))
				{
					boundaryLinks[from] = new List<int>();
				}

				boundaryLinks[from].Add(to);
			}
		}

		// chain edges into continuous loops using exact directed-edge keys (zero hash-collision breakouts)
		List<List<int>> loops = new();
		HashSet<(int from, int to)> visitedEdges = new();

		foreach (int startNode in boundaryLinks.Keys)
		{
			// try starting a new loop from each available outgoing edge
			foreach (int initialNextNode in boundaryLinks[startNode])
			{
				if (visitedEdges.Contains((startNode, initialNextNode))) continue;

				List<int> currentLoop = new();
				int curr = startNode;
				int next = initialNextNode;

				while (true)
				{
					if (!visitedEdges.Add((curr, next))) break; // we have closed the loop

					currentLoop.Add(curr);
					curr = next;

					// find the next unvisited outgoing edge from the current node
					bool foundNext = false;
					if (boundaryLinks.TryGetValue(curr, out List<int> nextNodes))
					{
						foreach (int potentialNext in nextNodes)
						{
							if (!visitedEdges.Contains((curr, potentialNext)))
							{
								next = potentialNext;
								foundNext = true;
								break; // take the first untraversed path
							}
						}
					}

					if (!foundNext) break; // dead end
				}

				if (currentLoop.Count > 0)
				{
					loops.Add(currentLoop);
				}
			}
		}

		// we are only interested in the longest loop, which should be the jaw cut loop, thus ignoring any micro-holes in teeth topology
		List<int> longestLoop = new();
		foreach (var loop in loops)
		{
			if (loop.Count > longestLoop.Count) longestLoop = loop;
		}

		return longestLoop;
	}

	/// <summary>
	/// Seals the cervical root opening of an extracted tooth mesh using its longest boundary loop.
	/// Duplicates the rim ring for the cap fan so the 90-degree cervical edge has crisp split normals
	/// (preserving intact crown wall normals with zero dark shading seam) and true averaged rim color.
	/// </summary>
	public static void CapToothBottomOpening(
		List<Vector3> verts,
		List<int> tris,
		List<Color> colors,
		bool hasColors,
		List<Vector3> normals = null,
		bool hasNormals = false,
		List<Vector2> uvs = null,
		bool hasUvs = false)
	{
		List<int> rimLoop = GetLongestBoundaryLoop(tris.ToArray());
		if (rimLoop.Count < 3) return;

		Vector3 rimCentroid = Vector3.zero;
		Color avgColor = hasColors ? Color.clear : Color.white;

		foreach (int vIdx in rimLoop)
		{
			rimCentroid += verts[vIdx];
			if (hasColors) avgColor += colors[vIdx];
		}
		rimCentroid /= rimLoop.Count;
		if (hasColors) avgColor /= rimLoop.Count;

		// Compute flat cap normal matching the cap fan's winding (next -> curr -> center)
		Vector3 capNormalSum = Vector3.zero;
		for (int i = 0; i < rimLoop.Count; i++)
		{
			Vector3 vCurr = verts[rimLoop[i]];
			Vector3 vNext = verts[rimLoop[(i + 1) % rimLoop.Count]];
			capNormalSum += Vector3.Cross(vCurr - vNext, rimCentroid - vNext);
		}
		Vector3 capNormal = capNormalSum.sqrMagnitude > 1e-10f ? capNormalSum.normalized : Vector3.down;

		// Duplicate rim vertices so the cap's flat normal never blends across the 90-degree crown wall seam
		int capRimStart = verts.Count;
		for (int i = 0; i < rimLoop.Count; i++)
		{
			int origV = rimLoop[i];
			verts.Add(verts[origV]);
			if (hasColors && colors != null) colors.Add(colors[origV]);
			if (hasNormals && normals != null) normals.Add(capNormal);
			if (hasUvs && uvs != null) uvs.Add(origV < uvs.Count ? uvs[origV] : Vector2.zero);
		}

		int centerVertIdx = verts.Count;
		verts.Add(rimCentroid);
		if (hasColors && colors != null) colors.Add(avgColor);
		if (hasNormals && normals != null) normals.Add(capNormal);
		if (hasUvs && uvs != null) uvs.Add(Vector2.zero);

		for (int i = 0; i < rimLoop.Count; i++)
		{
			int capCurr = capRimStart + i;
			int capNext = capRimStart + ((i + 1) % rimLoop.Count);
			// Reverse winding relative to boundary edge so cap normal faces root-ward
			tris.Add(capNext);
			tris.Add(capCurr);
			tris.Add(centerVertIdx);
		}
	}
}
