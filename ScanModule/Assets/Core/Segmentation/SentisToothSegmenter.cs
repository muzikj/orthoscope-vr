using System.Threading.Tasks;
using UnityEngine;

namespace ScanModule.Segmentation
{
	/// <summary>
	/// Placeholder strategy for next semester's Unity Sentis 3D AI tooth segmentation model.
	/// Keeps future AI/inference dependencies completely isolated from the manual geodesic solver.
	/// </summary>
	public sealed class SentisToothSegmenter : IToothSegmenter
	{
		public async Task<SegmentationBatchResult> SegmentJawAsync(ScanController scan, ScanIntactMeshSnapshot intactMesh)
		{
			await Task.Yield();
			UIEvents.RequestUIMessage("Auto (Sentis AI) segmentation stub ready for next semester.\nSwitch Segmentation Mode to Manual in Config.");
			Debug.LogWarning("[SentisToothSegmenter] AutoSentis mode called (stub ready for Unity Sentis).");
			return default;
		}
	}
}
