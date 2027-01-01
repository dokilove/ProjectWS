using UnityEngine;
using UnityEngine.InputSystem;

public class UnitInput : MonoBehaviour
{
    // --- Dependencies ---
    private Unit _unit; // Reference to the coordinator

    // --- Input State ---
    private InputSystem_Actions playerActions;
    private Vector2 moveInput;
    private Vector2 lookInput;
    private Vector2 mousePositionInput;
    private bool isFireHeld = false;
    private Vector3 aimDirection;

    private enum InputDeviceType { None, Gamepad, MouseKeyboard }
    private InputDeviceType lastUsedInputDevice = InputDeviceType.None;

    /// <summary>
    /// 마지막으로 사용한 입력 장치가 게임패드인지 여부 (버튼 안내 표시용)
    /// </summary>
    public bool IsUsingGamepad => lastUsedInputDevice == InputDeviceType.Gamepad;

    private int groundLayerMask;
    private int enemyLayerMask;
    private Vector3? rangedAimPoint; // 이번 프레임 마우스 조준 지점 (커서가 가리키는 적의 몸 또는 지면 바로 위)

    // 빈 바닥을 겨눌 때 조준 지점의 지면 위 높이 (키 작은 적의 몸통 높이)
    private const float AimHeightAboveGround = 0.3f;

    private void Awake()
    {
        lookInput = Vector2.zero; // Ensure lookInput is zero at start
        groundLayerMask = LayerMask.GetMask("Ground"); // 매 프레임 문자열 조회 대신 캐시
        enemyLayerMask = LayerMask.GetMask("Enemy");
    }

    private void OnDestroy()
    {
        // new로 생성한 InputActionAsset 해제
        playerActions?.Dispose();
    }

    // --- Input Action Delegates ---
    private System.Action<InputAction.CallbackContext> onMovePerformed;
    private System.Action<InputAction.CallbackContext> onMoveCanceled;
    private System.Action<InputAction.CallbackContext> onLookPerformed;
    private System.Action<InputAction.CallbackContext> onLookCanceled;
    private System.Action<InputAction.CallbackContext> onMousePositionPerformed;
    private System.Action<InputAction.CallbackContext> onMousePositionCanceled;
    private System.Action<InputAction.CallbackContext> onEvadePerformed;
    private System.Action<InputAction.CallbackContext> onInteractPerformed;
    private System.Action<InputAction.CallbackContext> onFirePerformed;
    private System.Action<InputAction.CallbackContext> onFireHoldStarted;
    private System.Action<InputAction.CallbackContext> onFireHoldCanceled;
    private System.Action<InputAction.CallbackContext> onReloadPerformed;
    private System.Action<InputAction.CallbackContext> onMeleeChargeStarted;
    private System.Action<InputAction.CallbackContext> onMeleeChargeCanceled;
    private System.Action<InputAction.CallbackContext> onSwitchAttackModeStarted;
    private System.Action<InputAction.CallbackContext> onSwitchAttackModeCanceled;
    private System.Action<InputAction.CallbackContext> onMeleeAttackPerformed; // For forced melee switch

    /// <summary>
    /// Initializes the Input component with a reference to the central Unit coordinator.
    /// </summary>
    public void Init(Unit unit)
    {
        _unit = unit;
        playerActions = new InputSystem_Actions();
        aimDirection = transform.forward; // Initialize aim direction

        // Initialize delegates
        onMovePerformed = ctx => { moveInput = ctx.ReadValue<Vector2>(); UpdateInputDevice(ctx.control.device); };
        onMoveCanceled = ctx => moveInput = Vector2.zero;
        onLookPerformed = ctx => { lookInput = ctx.ReadValue<Vector2>(); UpdateInputDevice(ctx.control.device); };
        onLookCanceled = ctx => lookInput = Vector2.zero;
        onMousePositionPerformed = ctx => { mousePositionInput = ctx.ReadValue<Vector2>(); UpdateInputDevice(ctx.control.device); };
        onMousePositionCanceled = ctx => mousePositionInput = Vector2.zero;
        
        onEvadePerformed = ctx => _unit.UnitMove.PerformEvade(moveInput);
        onInteractPerformed = ctx => OnInteract(ctx); // Placeholder for now

        // Attack Mode specific delegates
        onFirePerformed = ctx => { if (_unit.CurrentAttackMode == AttackMode.Ranged) _unit.UnitWeaponSystem.HandleFireInput(); };
        onFireHoldStarted = ctx => { if (_unit.CurrentAttackMode == AttackMode.Ranged) isFireHeld = true; };
        onFireHoldCanceled = ctx => { if (_unit.CurrentAttackMode == AttackMode.Ranged) isFireHeld = false; };
        onReloadPerformed = ctx => { _unit.UnitWeaponSystem.HandleReloadInput(); };

        onMeleeChargeStarted = ctx => { 
            if (_unit.CurrentAttackMode == AttackMode.Melee) 
            {
                HandleAiming();
                _unit.UnitMeleeSystem.HandleMeleeChargeInput(); 
            }
        };
        onMeleeChargeCanceled = ctx => { 
            if (_unit.CurrentAttackMode == AttackMode.Melee) 
            {
                HandleAiming();
                _unit.UnitMeleeSystem.HandleMeleeChargeReleaseInput(); 
            }
        };

        // Mode switching delegates
        onSwitchAttackModeStarted = ctx => { if (lastUsedInputDevice == InputDeviceType.MouseKeyboard) _unit.SetAttackMode(AttackMode.Ranged); };
        onSwitchAttackModeCanceled = ctx => { if (lastUsedInputDevice == InputDeviceType.MouseKeyboard) _unit.SetAttackMode(AttackMode.Melee); };
        onMeleeAttackPerformed = ctx => {
            // Only allow forced melee switch if Ranged mode input is NOT actively held.
            if (!_unit.UnitInput.IsRangedModeInputActive)
            {
                _unit.SetAttackMode(AttackMode.Melee);
                HandleAiming();
                _unit.UnitMeleeSystem.HandleMeleeComboInput();
            }
            else
            {
                CombatLog.Log("MeleeAttack ignored because Ranged mode input is actively held.");
            }
        };
    }

    private void UpdateInputDevice(InputControl device)
    {
        if (device is Gamepad) lastUsedInputDevice = InputDeviceType.Gamepad;
        else if (device is Mouse || device is Keyboard) lastUsedInputDevice = InputDeviceType.MouseKeyboard;
    }

    public void EnableInput()
    {
        playerActions.Player.Enable();
        playerActions.Player.Move.performed += onMovePerformed;
        playerActions.Player.Move.canceled += onMoveCanceled;
        playerActions.Player.Look.performed += onLookPerformed;
        playerActions.Player.Look.canceled += onLookCanceled;
        playerActions.Player.MousePosition.performed += onMousePositionPerformed;
        playerActions.Player.MousePosition.canceled += onMousePositionCanceled;
        playerActions.Player.Evade.performed += onEvadePerformed;
        playerActions.Player.Interact.performed += onInteractPerformed;
        playerActions.Player.Fire.performed += onFirePerformed;
        playerActions.Player.Fire_Hold.started += onFireHoldStarted;
        playerActions.Player.Fire_Hold.canceled += onFireHoldCanceled;
        playerActions.Player.Reload.performed += onReloadPerformed;
        playerActions.Player.MeleeAttack_Hold.started += onMeleeChargeStarted;
        playerActions.Player.MeleeAttack_Hold.canceled += onMeleeChargeCanceled;
        playerActions.Player.SwitchAttackMode.started += onSwitchAttackModeStarted;
        playerActions.Player.SwitchAttackMode.canceled += onSwitchAttackModeCanceled;
        playerActions.Player.MeleeAttack.performed += onMeleeAttackPerformed;
    }

    public void DisableInput()
    {
        if (playerActions == null) return;
        playerActions.Player.Disable();
        playerActions.Player.Move.performed -= onMovePerformed;
        playerActions.Player.Move.canceled -= onMoveCanceled;
        playerActions.Player.Look.performed -= onLookPerformed;
        playerActions.Player.Look.canceled -= onLookCanceled;
        playerActions.Player.MousePosition.performed -= onMousePositionPerformed;
        playerActions.Player.MousePosition.canceled -= onMousePositionCanceled;
        playerActions.Player.Evade.performed -= onEvadePerformed;
        playerActions.Player.Interact.performed -= onInteractPerformed;
        playerActions.Player.Fire.performed -= onFirePerformed;
        playerActions.Player.Fire_Hold.started -= onFireHoldStarted;
        playerActions.Player.Fire_Hold.canceled -= onFireHoldCanceled;
        playerActions.Player.Reload.performed -= onReloadPerformed;
        playerActions.Player.MeleeAttack_Hold.started -= onMeleeChargeStarted;
        playerActions.Player.MeleeAttack_Hold.canceled -= onMeleeChargeCanceled;
        playerActions.Player.SwitchAttackMode.started -= onSwitchAttackModeStarted;
        playerActions.Player.SwitchAttackMode.canceled -= onSwitchAttackModeCanceled;
        playerActions.Player.MeleeAttack.performed -= onMeleeAttackPerformed;

        // Reset state
        moveInput = Vector2.zero;
        lookInput = Vector2.zero;
        isFireHeld = false;
    }

    private void Update()
    {
        if (!_unit.IsControlledByPlayer) return;

        HandleAiming();
        _unit.UnitWeaponSystem.HandleFireHold(isFireHeld);

        // Gamepad Ranged Mode Switching
        if (lastUsedInputDevice == InputDeviceType.Gamepad)
        {
            if (lookInput.sqrMagnitude > 0.1f * 0.1f) // Deadzone check
            {
                _unit.SetAttackMode(AttackMode.Ranged);
            }
            else
            {
                _unit.SetAttackMode(AttackMode.Melee);
            }
        }
    }

    private void FixedUpdate()
    {
        if (!_unit.IsControlledByPlayer) return;

        _unit.UnitMove.HandleMovement(moveInput, aimDirection);
        // The animator component will also need this data in its own FixedUpdate
        _unit.UnitAnimator.SetMoveParameters(moveInput, aimDirection);
    }

    private void HandleAiming()
    {
        // In Melee mode, auto-aim is persistent if a target is found.
        // In Ranged mode, aiming is always player-controlled.

        if (_unit.CurrentAttackMode == AttackMode.Melee)
        {
            // 1순위: 이동 입력이 있을 때는 이동 방향으로 조준
            if (moveInput.sqrMagnitude > 0.01f)
            {
                if (Camera.main != null)
                {
                    Vector3 cameraRight = Camera.main.transform.right;
                    Vector3 cameraRightFlat = new Vector3(cameraRight.x, 0, cameraRight.z).normalized;
                    Vector3 cameraForwardFlat = Vector3.Cross(Vector3.up, cameraRightFlat);
                    Vector3 moveForward = -cameraForwardFlat;
                    Vector3 moveRight = cameraRightFlat;

                    Vector3 moveDirection = (moveForward * moveInput.y + moveRight * moveInput.x).normalized;
                    if (moveDirection != Vector3.zero)
                    {
                        aimDirection = moveDirection;
                    }
                }
                else
                {
                    Vector3 moveDirection = new Vector3(moveInput.x, 0, moveInput.y).normalized;
                    if (moveDirection != Vector3.zero)
                    {
                        aimDirection = moveDirection;
                    }
                }

                _unit.UnitMove.ResetAutoAim();
            }
            // 2순위: 이동 입력이 없고, Combo 2 이상이거나 차지 중일 때만 적 자동 추적
            else
            {
                bool canAutoAim = _unit.UnitMeleeSystem != null &&
                    (_unit.UnitMeleeSystem.ComboCounter > 0 || _unit.UnitMeleeSystem.IsMeleeChargePrimed);

                if (canAutoAim && _unit.UnitMeleeSystem.AutoAimTargetPosition != Vector3.zero)
                {
                    Vector3 dirToEnemy = _unit.UnitMeleeSystem.AutoAimTargetPosition - transform.position;
                    dirToEnemy.y = 0;
                    if (dirToEnemy.sqrMagnitude > 0.001f)
                    {
                        aimDirection = dirToEnemy.normalized;
                        _unit.UnitMove.SetIsAutoAiming(true);
                    }
                    else
                    {
                        Vector3 fwd = transform.forward;
                        fwd.y = 0;
                        if (fwd.sqrMagnitude > 0.001f)
                        {
                            aimDirection = fwd.normalized;
                        }
                        _unit.UnitMove.ResetAutoAim();
                    }
                }
                // 3순위: Combo 1 대기 상태이거나 적이 없을 때 전방 유지
                else
                {
                    Vector3 fwd = transform.forward;
                    fwd.y = 0;
                    if (fwd.sqrMagnitude > 0.001f)
                    {
                        aimDirection = fwd.normalized;
                    }

                    _unit.UnitMove.ResetAutoAim();
                }
            }
        }
        else // Ranged Mode
        {
            if (lastUsedInputDevice == InputDeviceType.Gamepad)
            {
                if (lookInput.sqrMagnitude > 0.1f * 0.1f)
                {
                    Vector3 camForward = Camera.main.transform.forward;
                    Vector3 camRight = Camera.main.transform.right;
                    camForward.y = 0;
                    camRight.y = 0;
                    camForward.Normalize();
                    camRight.Normalize();
                    Vector3 lookDirection = (camForward * lookInput.y + camRight * lookInput.x).normalized;
                    if (lookDirection != Vector3.zero) aimDirection = lookDirection;
                }
            }
            else if (lastUsedInputDevice == InputDeviceType.MouseKeyboard)
            {
                Ray ray = Camera.main.ScreenPointToRay(mousePositionInput);

                // 커서가 실제로 가리키는 위치(적의 몸, 없으면 적 몸통 높이의 바닥)를 조준 지점으로 사용
                // 발사 높이(~1.3m) 평면에 투영하면 화면에서는 적과 겹쳐 보여도 실제로는 1m 넘게 옆을 지나감
                // 발사체는 총구에서 이 지점까지 내려가며 날아가므로 화면에서도 커서와 어긋나지 않음
                Transform firePoint = _unit.UnitWeaponSystem.FirePoint;
                float fireHeight = firePoint != null ? firePoint.position.y : transform.position.y;
                bool hasPoint = false;
                Vector3 point = Vector3.zero;
                if (Physics.Raycast(ray, out RaycastHit enemyHit, Mathf.Infinity, enemyLayerMask, QueryTriggerInteraction.Ignore))
                {
                    point = enemyHit.point;
                    point.y = Mathf.Min(point.y, fireHeight); // 키 큰 대상은 수평으로 사격
                    hasPoint = true;
                }
                else
                {
                    // 지면을 벗어난 곳을 가리키면 발사 높이 평면으로 대체
                    float aimHeight = Physics.Raycast(ray, out RaycastHit groundHit, Mathf.Infinity, groundLayerMask)
                        ? Mathf.Min(groundHit.point.y + AimHeightAboveGround, fireHeight)
                        : fireHeight;
                    Plane aimPlane = new Plane(Vector3.up, new Vector3(0f, aimHeight, 0f));
                    if (aimPlane.Raycast(ray, out float enter))
                    {
                        point = ray.GetPoint(enter);
                        hasPoint = true;
                    }
                }

                if (hasPoint)
                {
                    rangedAimPoint = point;
                    Vector3 directionToMouse = point - transform.position;
                    directionToMouse.y = 0;
                    if (directionToMouse.sqrMagnitude > 0.01f) aimDirection = directionToMouse.normalized;
                }
            }
        }

        // Pass aim direction to other components that need it
        // 마우스 조준 시에는 조준 지점도 전달해, 무기가 실제 발사 위치(FirePoint)에서 그 지점을 향해 쏘도록 함
        _unit.UnitWeaponSystem.SetAim(aimDirection, rangedAimPoint);
        rangedAimPoint = null;
        // Melee system might also need it if attacks are directional
        _unit.UnitMeleeSystem.SetAim(aimDirection);
    }

    private void OnInteract(InputAction.CallbackContext context)
    {
        // This can be expanded to find the closest interactable object
        CombatLog.Log("Unit Interact button pressed!");
    }

    /// <summary>
    /// 현재 이동 입력 벡터
    /// </summary>
    public Vector2 MoveInput => moveInput;

    /// <summary>
    /// 원거리 조준 중일 때 화면 중앙에서 조준 방향까지의 비율 (-1~1, 화면 가로·세로 기준). 조준 중이 아니면 0
    /// </summary>
    public Vector2 CameraAimInput
    {
        get
        {
            if (!IsRangedModeInputActive) return Vector2.zero;
            if (lastUsedInputDevice == InputDeviceType.Gamepad) return Vector2.ClampMagnitude(lookInput, 1f);

            Camera cam = Camera.main;
            if (cam == null) return Vector2.zero;
            Vector3 viewport = cam.ScreenToViewportPoint(mousePositionInput);
            return Vector2.ClampMagnitude(new Vector2(viewport.x * 2f - 1f, viewport.y * 2f - 1f), 1f);
        }
    }

    /// <summary>
    /// Checks if the input for Ranged Mode (SwitchAttackMode or Look stick) is currently active.
    /// </summary>
    public bool IsRangedModeInputActive
    {
        get
        {
            if (lastUsedInputDevice == InputDeviceType.MouseKeyboard)
            {
                return playerActions.Player.SwitchAttackMode.IsPressed();
            }
            else if (lastUsedInputDevice == InputDeviceType.Gamepad)
            {
                return playerActions.Player.Look.ReadValue<Vector2>().sqrMagnitude > 0.1f * 0.1f;
            }
            return false;
        }
    }

    /// <summary>
    /// Resets any active hold states for fire and melee charge.
    /// Called by Unit when the attack mode changes.
    /// </summary>
    public void ResetHoldStates()
    {
        isFireHeld = false;
        _unit.UnitMeleeSystem.CancelCharge();
    }
}