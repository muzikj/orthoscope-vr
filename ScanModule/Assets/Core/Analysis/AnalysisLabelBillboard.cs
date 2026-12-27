using UnityEngine;

namespace ScanModule.Analysis
{
	/// <summary>
	/// Keeps 3D orthodontic measurement labels cleanly readable across every cast pose
	/// (Book-Open, Occluded, or manually grabbed/rotated) by billboarding toward the active VR camera,
	/// lifting along screen-up so text clears measurement rods, and pulling slightly toward the camera
	/// so labels sit comfortably in front of teeth and bases in VR stereo.
	/// </summary>
	public class AnalysisLabelBillboard : MonoBehaviour
	{
		private Vector3 _anchorLocalPos;
		private bool _hasAnchor;
		private float _screenUpMult = 1f;
		private float _cameraPullMult = 1f;

		public void SetAnchor(Vector3 anchorLocalPos, float screenUpMult = 1f, float cameraPullMult = 1f)
		{
			_anchorLocalPos = anchorLocalPos;
			_screenUpMult = screenUpMult;
			_cameraPullMult = cameraPullMult;
			_hasAnchor = true;
			ApplyPoseNow();
		}

		private void LateUpdate()
		{
			ApplyPoseNow();
		}

		private void ApplyPoseNow()
		{
			Transform parent = transform.parent;
			if (!_hasAnchor)
			{
				_anchorLocalPos = transform.localPosition;
				_hasAnchor = true;
			}

			Camera cam = Camera.main;
			if (cam == null)
			{
				transform.localPosition = _anchorLocalPos;
				return;
			}

			Vector3 anchorWorld = parent != null ? parent.TransformPoint(_anchorLocalPos) : _anchorLocalPos;
			Vector3 toAnchor = anchorWorld - cam.transform.position;
			float dist = toAnchor.magnitude;
			if (dist <= 1e-5f) return;

			Vector3 viewDir = toAnchor / dist;
			float parentScale = parent != null ? Mathf.Max(parent.lossyScale.x, 1e-5f) : 1f;

			float baseUpMm   = Config.Instance != null ? Config.Instance.analysisLabelScreenUpOffsetMm : 2.0f;
			float basePullMm = Config.Instance != null ? Config.Instance.analysisLabelCameraPullMm : 3.5f;

			float upWorld = MeasurementUnits.MillimetersToRawLocal(baseUpMm * _screenUpMult) * parentScale;
			float pullWorld = Mathf.Clamp(
				MeasurementUnits.MillimetersToRawLocal(basePullMm * _cameraPullMult) * parentScale,
				0f,
				dist * 0.45f);

			Vector3 finalWorld = anchorWorld + (cam.transform.up * upWorld) - (viewDir * pullWorld);
			transform.position = finalWorld;

			Vector3 finalToLabel = finalWorld - cam.transform.position;
			if (finalToLabel.sqrMagnitude > 1e-6f)
			{
				transform.rotation = Quaternion.LookRotation(finalToLabel, cam.transform.up);
			}
		}
	}
}
