using UnityEngine;

/// <summary>
/// Lightweight marker for a tooth's Stage 2 axis handle.
/// Intentionally has no Collider or XRGrabInteractable so Grab (G) always moves the whole scan,
/// while Trigger (N) tilts the axis cleanly via AnnotationXRMarker's analytic raycast.
/// </summary>
public class ToothAxisHandle : MonoBehaviour
{
	public ScanController Scan { get; private set; }
	public int FdiNumber { get; private set; }
	public bool IsInteractable { get; private set; }

	public void Initialize(ScanController scan, int fdiNumber)
	{
		Scan = scan;
		FdiNumber = fdiNumber;

		if (TryGetComponent<Collider>(out var col))
		{
			Destroy(col);
		}
	}

	public void SetInteractable(bool interactable)
	{
		IsInteractable = interactable;
	}
}
