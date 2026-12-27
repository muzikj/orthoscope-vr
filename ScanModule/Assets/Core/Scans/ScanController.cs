using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

[RequireComponent(typeof(MeshRenderer), typeof(XRGrabInteractable))]
public class ScanController : MonoBehaviour
{
	private static int _nextImportOrder = 0;

	public int ImportOrder { get; private set; }
	public ScanController PairedScan { get; private set; }
	public AnatomicalReferenceFrame ReferenceFrame { get; private set; }

	public void SetReferenceFrame(AnatomicalReferenceFrame frame)
	{
		ReferenceFrame = frame;
	}

	public Dictionary<int, ToothData> TeethData { get; private set; } = new();

	public void InitializeTeethDictionary()
	{
		TeethData.Clear();
		foreach (int fdi in DentalAnatomyDatabase.UpperArchOrder)
			TeethData[fdi] = new ToothData { fdiNumber = fdi };
		foreach (int fdi in DentalAnatomyDatabase.LowerArchOrder)
			TeethData[fdi] = new ToothData { fdiNumber = fdi };
	}

	public void SetPairedScan(ScanController partner)
	{
		PairedScan = partner;
	}

	public void ClearPairedScan()
	{
		PairedScan = null;
	}

	/// <summary>
	/// Returns true if this scan has any actual placed segmentation data (pair points, axes,
	/// margin spline points, or extracted tooth meshes) in the requested arch.
	/// Deliberately ignores ToothStatus.Missing because Missing teeth contain no placed geometry.
	/// </summary>
	public bool HasPlacedDataInArch(bool upperArch)
	{
		int[] archOrder = upperArch ? DentalAnatomyDatabase.UpperArchOrder : DentalAnatomyDatabase.LowerArchOrder;
		foreach (int fdi in archOrder)
		{
			if (!TeethData.TryGetValue(fdi, out ToothData t) || t == null) continue;

			bool hasPairPoints = t.mesialPointLocal.HasValue || t.distalPointLocal.HasValue;
			bool hasAxis = t.HasAxis;
			bool hasBounds = t.marginSpline != null && t.marginSpline.PointCount > 0;
			bool hasSegmented = t.IsSegmented;

			if (hasPairPoints || hasAxis || hasBounds || hasSegmented)
				return true;
		}
		return false;
	}

	public DentalScanTheme modelTheme;

	public bool Selected { get; private set; } = false;

	public enum JawType
	{
		Unassigned,
		Upper,
		Lower
	}

	public JawType jawType = JawType.Unassigned;

	private MeshRenderer _renderer;
	private XRGrabInteractable _grabInteractable;
	private Mesh _ownedScanMesh;

	private Material _baseMaterialOverride;
	private Material _runtimeDefaultMat;
	private Material _runtimeDefaultSource;
	private Material _runtimeHighlightedMat;
	private Material _runtimeHighlightedSource;

	public Vector3 OriginalPosition { get; private set; }
	public Vector3 OriginalScale { get; private set; }
	public Quaternion OriginalRotation { get; private set; }

	private float _triggerStartTime = 0f;
	private bool _triggerHeld = false;
	private bool _triggerHeldForLongEnough = false;

	private bool _isLeader = false;
	private bool _isFollower = false;

	private Vector3 _offsetPosition;
	private Quaternion _offsetRotation;

	private void Awake()
	{
		ImportOrder = _nextImportOrder++;

		_renderer = GetComponent<MeshRenderer>();
		_grabInteractable = GetComponent<XRGrabInteractable>();

		OriginalPosition = transform.position;
		OriginalScale = transform.localScale;
		OriginalRotation = transform.localRotation;
	}

	private void Start()
	{
		ApplySelectionMaterial();
	}

	private void Update()
	{
		if (_triggerHeld && !_triggerHeldForLongEnough)
		{
			float threshold = Config.Instance.holdThreshold;
			float holdDuration = Time.time - _triggerStartTime;

			if (holdDuration >= threshold)
			{
				_triggerHeldForLongEnough = true;
				ToggleOptions();
			}
		}

		if (_isLeader)
		{
			UIEvents.RequestGroupMove(transform);
		}
	}

	private void OnEnable()
	{
		_grabInteractable.activated.AddListener(OnTriggerPulled);
		_grabInteractable.deactivated.AddListener(OnTriggeReleased);

		_grabInteractable.selectEntered.AddListener(OnGrabbed);
		_grabInteractable.selectExited.AddListener(OnReleased);

		UIEvents.OnGroupGrabStarted += HandleGroupGrabStarted;
		UIEvents.OnGroupMoved += HandleGroupMoved;
		UIEvents.OnGroupGrabEnded += HandleGroupGrabEnded;

		UIEvents.OnDeleteRequested += HandleDeleteRequested;
		UIEvents.OnResetRequested += HandleResetRequested;
		UIEvents.OnScaleRequested += HandleScaleRequested;
		UIEvents.OnSnapViewRequested += HandleSnapViewRequested;
	}

	private void OnDisable()
	{
		_grabInteractable.activated.RemoveListener(OnTriggerPulled);
		_grabInteractable.deactivated.RemoveListener(OnTriggeReleased);

		_grabInteractable.selectEntered.RemoveListener(OnGrabbed);
		_grabInteractable.selectExited.RemoveListener(OnReleased);

		UIEvents.OnGroupGrabStarted -= HandleGroupGrabStarted;
		UIEvents.OnGroupMoved -= HandleGroupMoved;
		UIEvents.OnGroupGrabEnded -= HandleGroupGrabEnded;

		UIEvents.OnDeleteRequested -= HandleDeleteRequested;
		UIEvents.OnResetRequested -= HandleResetRequested;
		UIEvents.OnScaleRequested -= HandleScaleRequested;
		UIEvents.OnSnapViewRequested -= HandleSnapViewRequested;

		ToggleSelection(false);
	}

	private void OnDestroy()
	{
		if (PairedScan != null)
		{
			ScanController partner = PairedScan;
			PairedScan = null;
			if (partner.PairedScan == this)
				partner.ClearPairedScan();
		}

		OrthodonticAnalysisManager.Instance?.HandleScanDestroyed(this);
		ToothSegmentationManager.Instance?.HandleScanDestroyed(this);

		if (_runtimeDefaultMat != null)
		{
			Destroy(_runtimeDefaultMat);
			_runtimeDefaultMat = null;
		}
		if (_runtimeHighlightedMat != null)
		{
			Destroy(_runtimeHighlightedMat);
			_runtimeHighlightedMat = null;
		}

		DestroyOwnedScanMesh();
	}

	public void SetOwnedMesh(Mesh mesh)
	{
		_ownedScanMesh = mesh;
	}

	private void DestroyOwnedScanMesh()
	{
		Mesh filterMesh = null;
		if (TryGetComponent<MeshFilter>(out var mf))
		{
			filterMesh = mf.sharedMesh;
			if (filterMesh != null && (filterMesh == _ownedScanMesh || IsRuntimeMeshInstance(filterMesh)))
			{
				mf.sharedMesh = null;
			}
		}

		Mesh extraInstanceMesh = (filterMesh != null && filterMesh != _ownedScanMesh && IsRuntimeMeshInstance(filterMesh))
			? filterMesh
			: null;

		if (_ownedScanMesh == null && extraInstanceMesh == null) return;

		// Detach any MeshColliders in this scan hierarchy (e.g., RaycastHitBox, tightGrabCollider) before destroying
		MeshCollider[] colliders = GetComponentsInChildren<MeshCollider>(true);
		for (int i = 0; i < colliders.Length; i++)
		{
			MeshCollider col = colliders[i];
			if (col == null) continue;
			if ((_ownedScanMesh != null && col.sharedMesh == _ownedScanMesh) ||
				(extraInstanceMesh != null && col.sharedMesh == extraInstanceMesh))
			{
				col.sharedMesh = null;
			}
		}

		if (extraInstanceMesh != null)
		{
			Destroy(extraInstanceMesh);
		}
		if (_ownedScanMesh != null)
		{
			Destroy(_ownedScanMesh);
			_ownedScanMesh = null;
		}
	}

	private static bool IsRuntimeMeshInstance(Mesh mesh)
	{
		return mesh != null && mesh.name.EndsWith(" Instance", System.StringComparison.Ordinal);
	}

	private void OnTriggerPulled(ActivateEventArgs args)
	{
		_triggerStartTime = Time.time;

		_triggerHeld = true;
		_triggerHeldForLongEnough = false;
	}

	private void OnTriggeReleased(DeactivateEventArgs args)
	{
		_triggerHeld = false;

		if (!_triggerHeldForLongEnough)
		{
			ToggleSelection();
		}
	}

	private void ToggleOptions()
	{
		// TODO: implement this as a UI panel
		Debug.Log($"Context Menu toggled ON for: {gameObject.name}!");
	}

	/// <summary>
	/// Sets a resting base material override (e.g., Stage 4 segmented gingiva) while preserving
	/// selection state: if currently Selected, the scan stays highlighted until deselected.
	/// </summary>
	public void SetBaseMaterialOverride(Material overrideMat)
	{
		_baseMaterialOverride = overrideMat;
		ApplySelectionMaterial();
	}

	public void ClearBaseMaterialOverride()
	{
		_baseMaterialOverride = null;
		ApplySelectionMaterial();
	}

	public void SetSelected(bool selected) => ToggleSelection(selected);

	private void ToggleSelection(bool? forceSelected = null)
	{
		Selected = forceSelected ?? !Selected;
		ApplySelectionMaterial();
	}

	private void ApplySelectionMaterial()
	{
		if (_renderer == null) return;

		if (Selected)
		{
			Material hiMat = (modelTheme != null)
				? GetOrCreateDoubleSidedMaterial(modelTheme.highlightedMaterial, ref _runtimeHighlightedSource, ref _runtimeHighlightedMat)
				: null;
			if (hiMat != null)
			{
				_renderer.sharedMaterial = hiMat;
			}
		}
		else if (_baseMaterialOverride != null)
		{
			_renderer.sharedMaterial = _baseMaterialOverride;
		}
		else
		{
			Material defMat = (modelTheme != null)
				? GetOrCreateDoubleSidedMaterial(modelTheme.defaultMaterial, ref _runtimeDefaultSource, ref _runtimeDefaultMat)
				: null;
			if (defMat != null)
			{
				_renderer.sharedMaterial = defMat;
			}
		}
	}

	private static Material GetOrCreateDoubleSidedMaterial(Material source, ref Material cachedSource, ref Material cachedClone)
	{
		if (source == null) return null;

		if (cachedClone == null || cachedSource != source)
		{
			if (cachedClone != null) Destroy(cachedClone);
			cachedSource = source;
			cachedClone = new Material(source)
			{
				name = source.name + "_ScanDoubleSided"
			};
			if (cachedClone.HasProperty("_Cull")) cachedClone.SetFloat("_Cull", (float)CullMode.Off);
			if (cachedClone.HasProperty("_CullMode")) cachedClone.SetFloat("_CullMode", (float)CullMode.Off);
			if (cachedClone.HasProperty("_RenderFace")) cachedClone.SetFloat("_RenderFace", 0f);
			if (cachedClone.HasProperty("_DoubleSidedEnable")) cachedClone.SetFloat("_DoubleSidedEnable", 1f);
			cachedClone.doubleSidedGI = true;
		}

		return cachedClone;
	}

	private void HandleDeleteRequested()
	{
		if (!Selected) return;

		Destroy(gameObject);
	}

	private void HandleResetRequested()
	{
		if (!Selected) return;

		transform.position = OriginalPosition;
		transform.localScale = OriginalScale;
		transform.localRotation = OriginalRotation;
	}

	private void HandleScaleRequested(float scaleFactor)
	{
		if (!Selected) return;

		transform.localScale = OriginalScale * scaleFactor;
	}

	private void HandleSnapViewRequested(OrthoView view)
	{
		if (!Selected) return;

		Quaternion targetRotation = OriginalRotation;

		switch (view)
		{
			case OrthoView.Front:
				targetRotation = OriginalRotation;
				break;

			case OrthoView.Back:
				targetRotation = Quaternion.Euler(0f, 180f, 0f) * OriginalRotation;
				break;

			case OrthoView.Left:
				targetRotation = Quaternion.Euler(0f, -90f, 0f) * OriginalRotation;
				break;

			case OrthoView.Right:
				targetRotation = Quaternion.Euler(0f, 90f, 0f) * OriginalRotation;
				break;

			case OrthoView.Top:
				targetRotation = Quaternion.Euler(90f, 0f, 0f) * OriginalRotation;
				break;

			case OrthoView.Bottom:
				targetRotation = Quaternion.Euler(-90f, 0f, 0f) * OriginalRotation;
				break;
		}

		transform.localRotation = targetRotation;
	}

	private void OnGrabbed(SelectEnterEventArgs args)
	{
		if (!Selected) return;

		_isLeader = true;

		UIEvents.RequestGroupGrabStart(transform);
	}

	private void OnReleased(SelectExitEventArgs args)
	{
		if (_isLeader)
		{
			_isLeader = false;

			UIEvents.RequestGroupGrabEnd();
		}
	}

	private void HandleGroupGrabStarted(Transform leaderTransform)
	{
		if (!Selected || _isLeader) return;

		_isFollower = true;

		_offsetPosition = leaderTransform.InverseTransformPoint(transform.position);
		_offsetRotation = Quaternion.Inverse(leaderTransform.rotation) * transform.rotation;
	}

	private void HandleGroupMoved(Transform leaderTransform)
	{
		if (!_isFollower) return;

		transform.SetPositionAndRotation(leaderTransform.TransformPoint(_offsetPosition), leaderTransform.rotation * _offsetRotation);
	}

	private void HandleGroupGrabEnded()
	{
		_isFollower = false;
	}

	public void UpdateOriginalState()
	{
		OriginalPosition = transform.position;
		OriginalRotation = transform.localRotation;
		OriginalScale = transform.localScale;
	}
}
