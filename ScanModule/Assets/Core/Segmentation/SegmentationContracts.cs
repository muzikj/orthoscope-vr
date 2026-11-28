using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace ScanModule.Segmentation
{
	public struct ExtractedToothMeshData
	{
		public int fdiNumber;
		public Vector3[] vertices;
		public Vector3[] normals;
		public Vector2[] uvs;
		public int[] triangles;
		public Color[] colors;
		public Vector3 localCentroid;
	}

	public enum ToothSkipReason
	{
		LoopTooSmall,
		OutsideWidthPair,
		NoMeshInsideLoop,
		OverlappedByNeighbor,
		TooFewTriangles
	}

	public struct SkippedToothInfo
	{
		public int fdiNumber;
		public ToothSkipReason reason;
	}

	public struct SegmentationBatchResult
	{
		public List<ExtractedToothMeshData> extractedTeeth;
		public List<SkippedToothInfo> skippedTeeth;
		public Vector3[] remainingGingivaVertices;
		public Vector3[] remainingGingivaNormals;
		public Vector2[] remainingGingivaUvs;
		public int[] remainingGingivaTriangles;
		public Color[] remainingGingivaColors;
		public int[] vertexFdiLabels;
	}

	/// <summary>
	/// Read-only snapshot of an intact jaw mesh passed into an IToothSegmenter
	/// so geometry solvers stay completely decoupled from scene backup storage.
	/// </summary>
	public readonly struct ScanIntactMeshSnapshot
	{
		public readonly Vector3[] vertices;
		public readonly int[] triangles;
		public readonly Vector3[] normals;
		public readonly Vector2[] uvs;
		public readonly Color[] colors;
		public readonly Vector3 archUpLocal;

		public bool IsValid => vertices != null && triangles != null && triangles.Length >= 3;

		public ScanIntactMeshSnapshot(
			Vector3[] vertices,
			int[] triangles,
			Vector3[] normals,
			Vector2[] uvs,
			Color[] colors,
			Vector3 archUpLocal)
		{
			this.vertices = vertices;
			this.triangles = triangles;
			this.normals = normals;
			this.uvs = uvs;
			this.colors = colors;
			this.archUpLocal = archUpLocal;
		}
	}

	public interface IToothSegmenter
	{
		Task<SegmentationBatchResult> SegmentJawAsync(ScanController scan, ScanIntactMeshSnapshot intactMesh);
	}
}
