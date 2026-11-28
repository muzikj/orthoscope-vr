using TMPro;
using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(Button))]
public class ToothButtonUI : MonoBehaviour
{
	[Tooltip("FDI Two-Digit Tooth Number (e.g., 11-18, 21-28, 31-38, 41-48)")]
	public int fdiNumber = 11;

	public Image buttonBackground;
	public Color unmarkedColor = new(0.85f, 0.85f, 0.85f, 1f);
	public Color inProgressColor = new(0.95f, 0.75f, 0.20f, 1f);
	public Color markedColor = new(0.25f, 0.80f, 0.40f, 1f);
	public Color missingColor = new(0.35f, 0.35f, 0.35f, 0.6f);
	public Color segmentedColor = new(0.25f, 0.65f, 0.95f, 1f);

	private Button _button;

	private void Awake()
	{
		_button = GetComponent<Button>();
		if (buttonBackground == null) buttonBackground = GetComponent<Image>();
		_button.onClick.AddListener(() => UIEvents.RequestSelectTooth(fdiNumber));

		if (_button.GetComponentInChildren<TextMeshProUGUI>() is TextMeshProUGUI textComponent)
		{
			textComponent.text = fdiNumber.ToString();
		}
	}

	private void OnEnable()
	{
		UIEvents.OnToothStatusUpdated += HandleToothStatusUpdated;
		ToothSegmentationManager.Instance?.SyncToothButtonUI(this);
	}

	private void OnDisable()
	{
		UIEvents.OnToothStatusUpdated -= HandleToothStatusUpdated;
	}

	public void SetVisible(bool visible)
	{
		if (gameObject.activeSelf != visible)
		{
			gameObject.SetActive(visible);
		}
	}

	public void ApplyStatus(ToothStatus status)
	{
		if (buttonBackground == null) buttonBackground = GetComponent<Image>();
		if (buttonBackground == null) return;

		buttonBackground.color = status switch
		{
			ToothStatus.Unmarked => unmarkedColor,
			ToothStatus.InProgress => inProgressColor,
			ToothStatus.Marked => markedColor,
			ToothStatus.Missing => missingColor,
			ToothStatus.Segmented => segmentedColor,
			_ => unmarkedColor
		};
	}

	private void HandleToothStatusUpdated(int updatedFdi, ToothStatus status)
	{
		if (updatedFdi != fdiNumber) return;
		ApplyStatus(status);
	}
}
