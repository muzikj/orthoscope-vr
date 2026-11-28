using UnityEngine;

namespace ScanModule.Segmentation
{
	/// <summary>
	/// Keeps FDI tooth badges readable from any VR viewing angle without clipping into the crown.
	/// </summary>
	public class FdiLabelBillboard : MonoBehaviour
	{
		private void LateUpdate()
		{
			Camera cam = Camera.main;
			if (cam == null) return;
			Vector3 toLabel = transform.position - cam.transform.position;
			if (toLabel.sqrMagnitude > 1e-6f)
			{
				transform.rotation = Quaternion.LookRotation(toLabel, cam.transform.up);
			}
		}
	}
}
