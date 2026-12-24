using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

[RequireComponent(typeof(UIDocument))]
public class VehicleInteractionHandler : MonoBehaviour
{
    [Tooltip("체크하면 홀드 없이 탭으로 탑승합니다.")]
    public bool useTapToEnter = false;

    private UIDocument _uiDocument;
    private VisualElement _promptContainer;
    private float _currentProgress = 0f;

    // This will be drawn by the custom painter
    private VisualElement _progressElement;
    private Camera _mainCamera;

    // 탑승 버튼 아이콘
    private const string GamepadClass = "button-icon--gamepad";
    private const string KeyboardClass = "button-icon--keyboard";
    private Label _buttonIcon;
    private bool _isVisible;
    private bool _showsGamepad;
    private static string s_gamepadPath;
    private static string s_keyboardText;

    void Awake()
    {
        _uiDocument = GetComponent<UIDocument>();
        _mainCamera = Camera.main;
    }

    void LateUpdate()
    {
        if (_mainCamera == null) return;

        // Billboard effect: Make the UI always face the camera
        transform.rotation = Quaternion.LookRotation(_mainCamera.transform.forward);

        // 표시 중에 입력 장치를 바꾸면 아이콘도 바로 전환
        if (_isVisible && _showsGamepad != IsUsingGamepad()) RefreshButtonIcon();
    }

    private static bool IsUsingGamepad()
    {
        Unit unit = PlayerPawnManager.ActiveUnit;
        return unit != null && unit.UnitInput != null && unit.UnitInput.IsUsingGamepad;
    }

    private void RefreshButtonIcon()
    {
        _showsGamepad = IsUsingGamepad();
        if (_buttonIcon == null) return;

        CacheBindings();
        _buttonIcon.EnableInClassList(GamepadClass, _showsGamepad);
        _buttonIcon.EnableInClassList(KeyboardClass, !_showsGamepad);
        if (_showsGamepad)
        {
            (_buttonIcon.text, _buttonIcon.style.color) = GetXboxButton(s_gamepadPath);
        }
        else
        {
            _buttonIcon.text = s_keyboardText;
            _buttonIcon.style.color = StyleKeyword.Null; // 스타일시트의 글자색 사용
        }
    }

    /// <summary>
    /// 입력 설정에서 탑승(Interact)에 연결된 게임패드 버튼과 키보드 키를 읽습니다.
    /// </summary>
    private static void CacheBindings()
    {
        if (s_keyboardText != null) return;

        s_gamepadPath = string.Empty;
        s_keyboardText = string.Empty;
        using var actions = new InputSystem_Actions();
        foreach (InputBinding binding in actions.Player.Interact.bindings)
        {
            if (binding.effectivePath.StartsWith("<Gamepad>")) s_gamepadPath = binding.effectivePath;
            else if (binding.effectivePath.StartsWith("<Keyboard>"))
            {
                s_keyboardText = InputControlPath.ToHumanReadableString(binding.effectivePath,
                    InputControlPath.HumanReadableStringOptions.OmitDevice).ToUpperInvariant();
            }
        }
    }

    /// <summary>
    /// 게임패드 버튼의 엑스박스 표기와 색
    /// </summary>
    private static (string text, Color color) GetXboxButton(string path)
    {
        switch (path)
        {
            case "<Gamepad>/buttonNorth": return ("Y", new Color(1f, 0.76f, 0.1f));
            case "<Gamepad>/buttonSouth": return ("A", new Color(0.45f, 0.8f, 0.25f));
            case "<Gamepad>/buttonEast": return ("B", new Color(0.95f, 0.3f, 0.25f));
            case "<Gamepad>/buttonWest": return ("X", new Color(0.25f, 0.6f, 1f));
            case "<Gamepad>/leftShoulder": return ("LB", Color.white);
            case "<Gamepad>/rightShoulder": return ("RB", Color.white);
            case "<Gamepad>/leftTrigger": return ("LT", Color.white);
            case "<Gamepad>/rightTrigger": return ("RT", Color.white);
            default:
                return (InputControlPath.ToHumanReadableString(path, InputControlPath.HumanReadableStringOptions.OmitDevice), Color.white);
        }
    }

    void OnEnable()
    {
        var root = _uiDocument.rootVisualElement;
        // Center the container within the UIDocument's rect
        root.style.justifyContent = Justify.Center;
        root.style.alignItems = Align.Center;

        _promptContainer = root.Q<VisualElement>("prompt-container");
        _buttonIcon = root.Q<Label>("button-icon");
        
        _progressElement = root.Q<VisualElement>("hold-progress");
        if (_progressElement != null)
        {
            _progressElement.generateVisualContent += OnGenerateVisualContent;
        }

        Hide(); // Start hidden
    }

    private void OnDisable()
    {
        if (_progressElement != null)
        {
            _progressElement.generateVisualContent -= OnGenerateVisualContent;
        }
    }

    private void OnGenerateVisualContent(MeshGenerationContext mgc)
    {
        if (useTapToEnter) return; // 탭 방식은 채울 진행도가 없으므로 버튼 아이콘만 표시

        var painter = mgc.painter2D;
        var rect = mgc.visualElement.contentRect;
        
        float width = rect.width;
        float height = rect.height;
        
        if (width <= 0 || height <= 0) return;

        // Draw background
        painter.fillColor = new Color(0, 0, 0, 0.5f);
        painter.BeginPath();
        painter.Arc(rect.center, width / 2, 0.0f, 360.0f);
        painter.Fill();

        // Draw progress arc
        if (_currentProgress > 0)
        {
            painter.fillColor = Color.white;
            painter.BeginPath();
            painter.MoveTo(rect.center);
            painter.Arc(rect.center, width / 2, -90.0f, 360.0f * _currentProgress); // -90 to start from the top
            painter.Fill();
        }
    }

    public void Show()
    {
        if (_promptContainer == null) return;
        _promptContainer.style.display = DisplayStyle.Flex;
        _isVisible = true;
        RefreshButtonIcon();
        UpdateProgress(0);
    }

    public void Hide()
    {
        _isVisible = false;
        if (_promptContainer == null) return;
        _promptContainer.style.display = DisplayStyle.None;
    }

    public void UpdateProgress(float progress)
    {
        _currentProgress = Mathf.Clamp01(progress);
        _progressElement?.MarkDirtyRepaint(); // Force the custom painter to redraw
    }
}
