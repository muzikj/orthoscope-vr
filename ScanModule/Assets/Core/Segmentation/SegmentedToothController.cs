using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

public class SegmentedToothController : MonoBehaviour
{
	public int FdiNumber { get; private set; }
	public Vector3 InitialLocalPosition { get; private set; }
	public Quaternion InitialLocalRotation { get; private set; }

	private ScanController _parentScan;
	private XRGrabInteractable _grab;

	public void Initialize(int fdiNumber, Vector3 initialLocalPos)
	{
		FdiNumber = fdiNumber;
		InitialLocalPosition = initialLocalPos;
		InitialLocalRotation = Quaternion.identity;
		_parentScan = GetComponentInParent<ScanController>();

		_grab = GetComponent<XRGrabInteractable>();
		if (_grab != null)
		{
			_grab.selectEntered.RemoveListener(OnToothGrabbed);
			_grab.selectEntered.AddListener(OnToothGrabbed);
		}
	}

	private void OnEnable()
	{
		UIEvents.OnResetRequested += HandleResetRequested;
	}

	private void OnDisable()
	{
		UIEvents.OnResetRequested -= HandleResetRequested;
	}

	private void OnDestroy()
	{
		if (_grab != null)
		{
			_grab.selectEntered.RemoveListener(OnToothGrabbed);
		}

		// Clean up procedural visual & collider meshes if this tooth was destroyed directly
		// (e.g., deleting the parent scan in Stage 4 without calling ToothData.ClearSegmentedMesh).
		Mesh ownedVisualMesh = null;
		Mesh ownedColliderMesh = null;

		if (TryGetComponent<MeshFilter>(out var mf))
		{
			ownedVisualMesh = mf.sharedMesh;
			mf.sharedMesh = null;
		}
		if (TryGetComponent<MeshCollider>(out var mc))
		{
			ownedColliderMesh = mc.sharedMesh;
			mc.sharedMesh = null;
		}

		if (ownedColliderMesh != null && ownedColliderMesh != ownedVisualMesh)
		{
			Destroy(ownedColliderMesh);
		}
		if (ownedVisualMesh != null)
		{
			Destroy(ownedVisualMesh);
		}
	}

	private void OnToothGrabbed(SelectEnterEventArgs args)
	{
		UIEvents.RequestUIMessage($"Moving Tooth {FdiNumber}.");
	}

	private void HandleResetRequested()
	{
		if (_parentScan == null) _parentScan = GetComponentInParent<ScanController>();
		if (_parentScan != null && !_parentScan.Selected) return;

		transform.SetLocalPositionAndRotation(InitialLocalPosition, InitialLocalRotation);
	}
}
