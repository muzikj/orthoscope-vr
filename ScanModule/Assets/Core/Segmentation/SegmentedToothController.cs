using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

public class SegmentedToothController : MonoBehaviour
{
	public int FdiNumber { get; private set; }
	public Vector3 InitialLocalPosition { get; private set; }
	public Quaternion InitialLocalRotation { get; private set; }

	private XRGrabInteractable _grab;

	public void Initialize(int fdiNumber, Vector3 initialLocalPos)
	{
		FdiNumber = fdiNumber;
		InitialLocalPosition = initialLocalPos;
		InitialLocalRotation = Quaternion.identity;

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
	}

	private void OnToothGrabbed(SelectEnterEventArgs args)
	{
		UIEvents.RequestUIMessage($"Moving Tooth {FdiNumber}.");
	}

	private void HandleResetRequested()
	{
		transform.SetLocalPositionAndRotation(InitialLocalPosition, InitialLocalRotation);
	}
}
