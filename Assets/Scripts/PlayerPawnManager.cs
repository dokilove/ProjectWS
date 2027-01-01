using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Cinemachine;
public class PlayerPawnManager : MonoBehaviour
{
    [Header("Pawn Prefabs")]
    [SerializeField] private GameObject unitPawnPrefab; // Assign the player character (Unit) prefab here
    [SerializeField] private GameObject vehiclePawnPrefab; // Assign the vehicle prefab here

    [Header("Spawning")]
    [SerializeField] private Transform playerSpawnPoint;
    [SerializeField] private Transform vehicleSpawnPoint;

    [Header("Camera")]
    [SerializeField] private CinemachineCamera playerCam; // Assign your Main Camera with ManualFollowCamera script here
    [SerializeField] private CinemachineCamera vehicleCam;

    [Header("Vehicle Interaction")]
    [SerializeField] private float vehicleDetectionRadius = 3f; // 탈것 탐지 반경
    [SerializeField] private float vehicleEnterHoldTime = 1.5f; // 탑승에 필요한 홀드 시간
    [SerializeField] private LayerMask vehicleLayer; // 탈것 레이어 (Unity Editor에서 설정 필요)
    [SerializeField] private LayerMask groundLayer; // 바닥 레이어 (Unity Editor에서 설정 필요)

    // --- Instantiated References ---
    private Unit unitPawn; 
    private IVehicle vehiclePawn;

    private Unit currentUnit; // Reference to the currently possessed Unit
    private IVehicle currentVehicle; // Reference to the currently possessed Vehicle

    // --- Interaction State ---
    private IVehicle _potentialVehicleTarget;
    private VehicleInteractionHandler _currentTargetHandler;
    private bool _isHoldingInteract;
    private float _interactHoldStartTime;

    private InputSystem_Actions playerActions;
    private InputSystem_Actions.PlayerActions playerOnFootActions; // For Unit control
    private InputSystem_Actions.VehicleActions playerInVehicleActions; // For Vehicle control

    public static Transform ActivePlayerTransform { get; private set; }
    public static Unit ActiveUnit { get; private set; }
    public static IVehicle ActiveVehicle { get; private set; }

    private void Awake()
    {
        playerActions = new InputSystem_Actions();
        playerOnFootActions = playerActions.Player;
        playerInVehicleActions = playerActions.Vehicle;
    }

    private void OnDestroy()
    {
        // new로 생성한 InputActionAsset 해제
        playerActions?.Dispose();
    }

    private void Update()
    {
        HandleVehicleInteraction();
    }

    private void Start()
    {
        // --- 0. Validate Dependencies ---
        if (playerCam == null)
        {
            Debug.LogError("PlayerPawnManager: 'playerCam' is not assigned in the Inspector! Please assign your main camera.");            
        }
        if (vehicleCam == null)
        {
            Debug.LogError("PlayerPawnManager: 'vehicleCam' is not assigned in the Inspector! Please assign your main camera.");
        }

        // --- 1. Spawn Pawns from Prefabs ---
        SpawnPawns();

        if (unitPawn == null)
        {
            Debug.LogError("PlayerPawnManager: Unit Pawn failed to spawn. Aborting Start().");
            return;
        }

        // --- 2. Initialize Pawns ---
        // Ensure both pawns start in a known, disabled state before placing them.
        unitPawn.DisableControl();
        vehiclePawn?.DisableControl();

        // Adjust initial positions to be on the ground.
        unitPawn.transform.position = FindGroundPosition(unitPawn.transform.position, unitPawn.transform);
        if (vehiclePawn != null)
        {
            vehiclePawn.transform.position = FindGroundPosition(vehiclePawn.transform.position, vehiclePawn.transform);
        }

        // --- 3. Start by possessing the Unit ---
        PossessUnit(unitPawn);
    }

    private void SpawnPawns()
    {
        // Determine spawn positions
        Vector3 unitSpawnPos = playerSpawnPoint != null ? playerSpawnPoint.position : transform.position;
        Quaternion unitSpawnRot = playerSpawnPoint != null ? playerSpawnPoint.rotation : transform.rotation;

        // Spawn Unit
        if (unitPawnPrefab != null)
        {
            GameObject unitGO = Instantiate(unitPawnPrefab, unitSpawnPos, unitSpawnRot);
            unitPawn = unitGO.GetComponent<Unit>();
            if (unitPawn == null)
            {
                Debug.LogError($"PlayerPawnManager: The prefab '{unitPawnPrefab.name}' does not have a Unit component.");
            }
        }
        else
        {
            Debug.LogError("PlayerPawnManager: Unit Pawn Prefab is not assigned!");
            return;
        }

        // Spawn Vehicle (optional)
        if (vehiclePawnPrefab != null)
        {
            Vector3 vehicleSpawnPos = vehicleSpawnPoint != null ? vehicleSpawnPoint.position : transform.position + Vector3.right * 5f; // Default offset
            Quaternion vehicleSpawnRot = vehicleSpawnPoint != null ? vehicleSpawnPoint.rotation : transform.rotation;

            GameObject vehicleGO = Instantiate(vehiclePawnPrefab, vehicleSpawnPos, vehicleSpawnRot);
            vehiclePawn = vehicleGO.GetComponent<IVehicle>();
            if (vehiclePawn == null)
            {
                Debug.LogError($"PlayerPawnManager: The prefab '{vehiclePawnPrefab.name}' does not have a component that implements IVehicle.");
            }
        }
    }

    private void OnEnable()
    {
        // 구독은 OnEnable에서 하고 OnDisable에서 해제 (비활성화 후 다시 켜져도 상호작용이 동작하도록)
        playerOnFootActions.Interact.performed += OnInteract;
        playerOnFootActions.Interact_Hold.started += OnInteractHold_Started;
        playerOnFootActions.Interact_Hold.performed += OnInteractHold_Performed;
        playerOnFootActions.Interact_Hold.canceled += OnInteractHold_Canceled;

        // Only enable the relevant action map based on current possession
        if (currentUnit != null && currentUnit.IsControlledByPlayer)
        {
            playerOnFootActions.Enable();
        }
        else if (currentVehicle != null && currentVehicle.IsControlledByPlayer)
        {
            playerInVehicleActions.Enable();
            playerInVehicleActions.Interact.performed += OnInteract;
        }
    }

    private void OnDisable()
    {
        playerOnFootActions.Disable();
        playerInVehicleActions.Disable();

        playerOnFootActions.Interact.performed -= OnInteract;
        playerOnFootActions.Interact_Hold.started -= OnInteractHold_Started;
        playerOnFootActions.Interact_Hold.performed -= OnInteractHold_Performed;
        playerOnFootActions.Interact_Hold.canceled -= OnInteractHold_Canceled;
        
        playerInVehicleActions.Interact.performed -= OnInteract;
    }

    private void HandleVehicleInteraction()
    {
        if (currentUnit == null || !currentUnit.IsControlledByPlayer)
        {
            if (_currentTargetHandler != null)
            {
                _currentTargetHandler.Hide();
                _currentTargetHandler = null;
            }
            _potentialVehicleTarget = null;
            return;
        }

        // Find the closest vehicle (NonAlloc: 매 프레임 배열 할당 방지)
        Vector3 unitPosition = currentUnit.transform.position;
        int hitCount = Physics.OverlapSphereNonAlloc(unitPosition, vehicleDetectionRadius, _vehicleDetectBuffer, vehicleLayer);
        IVehicle closestVehicle = null;
        float minSqrDistance = Mathf.Infinity;

        for (int i = 0; i < hitCount; i++)
        {
            if (_vehicleDetectBuffer[i].TryGetComponent<IVehicle>(out IVehicle vehicle) && vehicle as Object != currentVehicle as Object)
            {
                float sqrDistance = (vehicle.transform.position - unitPosition).sqrMagnitude;
                if (sqrDistance < minSqrDistance)
                {
                    minSqrDistance = sqrDistance;
                    closestVehicle = vehicle;
                }
            }
        }

        // 대상이 바뀐 경우에만 핸들러 탐색 및 Show/Hide 처리 (매 프레임 GetComponentInChildren/재그리기 방지)
        if (closestVehicle as Object != _potentialVehicleTarget as Object)
        {
            _potentialVehicleTarget = closestVehicle;
            var newTargetHandler = _potentialVehicleTarget?.transform.GetComponentInChildren<VehicleInteractionHandler>();

            if (_currentTargetHandler != null && _currentTargetHandler != newTargetHandler)
            {
                _currentTargetHandler.Hide();
            }

            _currentTargetHandler = newTargetHandler;
            if (_currentTargetHandler != null)
            {
                _currentTargetHandler.Show();
            }
        }

        // Only show progress if the target requires a hold
        if (_currentTargetHandler != null && _isHoldingInteract && !_currentTargetHandler.useTapToEnter)
        {
            float progress = (Time.time - _interactHoldStartTime) / vehicleEnterHoldTime;
            _currentTargetHandler.UpdateProgress(progress);
        }
    }

    private readonly Collider[] _vehicleDetectBuffer = new Collider[16];


    private void OnInteract(InputAction.CallbackContext context)
    {
        // Priority 1: Exit vehicle if we are in one.
        if (currentVehicle != null && currentVehicle.IsControlledByPlayer)
        {
            ExitVehicle();
            return;
        }

        // Priority 2: Enter vehicle if we are on foot and target is tap-to-enter.
        if (_currentTargetHandler != null && _currentTargetHandler.useTapToEnter)
        {
            if (_potentialVehicleTarget != null && currentUnit != null)
            {
                TryEnterVehicle(_potentialVehicleTarget);
            }
        }
    }

    private void OnInteractHold_Started(InputAction.CallbackContext context)
    {
        // Only start holding if there is a target and it's not a tap-to-enter vehicle
        if (_currentTargetHandler != null && !_currentTargetHandler.useTapToEnter)
        {
            _isHoldingInteract = true;
            _interactHoldStartTime = Time.time;
        }
    }

    private void OnInteractHold_Performed(InputAction.CallbackContext context)
    {
        if (_isHoldingInteract && _potentialVehicleTarget != null)
        {
            TryEnterVehicle(_potentialVehicleTarget);
        }
        
        // Reset state regardless
        _isHoldingInteract = false;
        if (_currentTargetHandler != null)
        {
            _currentTargetHandler.UpdateProgress(0);
        }
    }

    private void OnInteractHold_Canceled(InputAction.CallbackContext context)
    {
        // Released button early
        _isHoldingInteract = false;
        if (_currentTargetHandler != null)
        {
            _currentTargetHandler.UpdateProgress(0);
        }
    }
    
    private void PossessUnit(Unit unitToPossess)
    {
        if (unitToPossess == null)
        {
            Debug.LogError("PlayerPawnManager: Cannot possess null Unit!");
            return;
        }

        // Unpossess current if any
        if (currentUnit != null && currentUnit.IsControlledByPlayer)
        {
            currentUnit.DisableControl();
        }
        if (currentVehicle != null && currentVehicle.IsControlledByPlayer)
        {
            currentVehicle.DisableControl();
            playerInVehicleActions.Interact.performed -= OnInteract; // Unsubscribe Interact (TAP)
            playerInVehicleActions.Disable(); // Disable Vehicle actions
            // 차량에서 내릴 때 플레이어 카메라 위치를 차량 카메라 위치로 옮김
            // (도보와 차량 카메라의 각도가 다르므로 회전은 유지하고, 위치에 맞춰 바뀌는 축 값은 되돌림)
            CinemachineOrbitalFollow orbit = playerCam.GetComponent<CinemachineOrbitalFollow>();
            float horizontal = orbit != null ? orbit.HorizontalAxis.Value : 0f;
            float vertical = orbit != null ? orbit.VerticalAxis.Value : 0f;
            playerCam.ForceCameraPosition(vehicleCam.transform.position, playerCam.transform.rotation);
            if (orbit != null)
            {
                orbit.HorizontalAxis.Value = horizontal;
                orbit.VerticalAxis.Value = vertical;
            }
        }

        currentUnit = unitToPossess;
        currentVehicle = null; // Ensure no vehicle is possessed

        currentUnit.EnableControl(); // Enable Unit control
        playerOnFootActions.Enable(); // Enable Player actions

        ActivePlayerTransform = currentUnit.transform; // Set active transform
        ActiveUnit = currentUnit;
        ActiveVehicle = null;

        if (playerCam != null)
        {
            playerCam.Target.TrackingTarget = currentUnit.transform;
        }
        playerCam.Priority = 10;
        vehicleCam.Priority = 5;
        Debug.Log($"PlayerPawnManager: Possessed Unit: {currentUnit.name}");
    }

    private void PossessVehicle(IVehicle vehicleToPossess)
    {
        if (vehicleToPossess == null)
        {
            Debug.LogError("PlayerPawnManager: Cannot possess null Vehicle!");
            return;
        }

        // Hide and reset the prompt before possessing
        _isHoldingInteract = false;
        if (_currentTargetHandler != null)
        {
            _currentTargetHandler.Hide();
            _currentTargetHandler = null;
        }


        // Unpossess current if any
        if (currentUnit != null && currentUnit.IsControlledByPlayer)
        {
            currentUnit.DisableControl();
            playerOnFootActions.Disable(); // Disable Player actions
        }
        if (currentVehicle != null && currentVehicle.IsControlledByPlayer)
        {
            currentVehicle.DisableControl();
            playerInVehicleActions.Interact.performed -= OnInteract; // Unsubscribe Interact (TAP)
        }

        currentVehicle = vehicleToPossess;
        currentUnit = null; // Ensure no unit is possessed

        // Position vehicle on the ground
        currentVehicle.transform.position = FindGroundPosition(currentVehicle.transform.position, currentVehicle.transform);

        currentVehicle.EnableControl(); // Enable Vehicle control
        playerInVehicleActions.Enable(); // Enable Vehicle actions
        playerInVehicleActions.Interact.performed += OnInteract; // Subscribe to Interact (TAP)

        ActivePlayerTransform = currentVehicle.transform; // Set active transform
        ActiveUnit = unitPawn;
        ActiveVehicle = currentVehicle;

        if (vehicleCam != null)
        {
            vehicleCam.Target.TrackingTarget = currentVehicle.transform;
        }

        playerCam.Priority = 5;
        vehicleCam.Priority = 10;
        Debug.Log($"PlayerPawnManager: Possessed Vehicle: {currentVehicle.gameObject.name}");
    }

    [Header("Exit Collision")]
    [SerializeField] private LayerMask obstacleLayer; // Walls and other obstacles
    [SerializeField] private float playerSpawnCheckRadius = 0.5f; // Should match player's collider radius

    private Vector3 FindSafeExitPosition()
    {
        Transform vehicleTransform = currentVehicle.transform;

        // Define potential exit points relative to the vehicle (left, right, back)
        Vector3[] exitOffsets = new Vector3[]
        {
            -vehicleTransform.right * 2.5f, // Left side
            vehicleTransform.right * 2.5f,  // Right side
            -vehicleTransform.forward * 3f // Back side
        };

        foreach (var offset in exitOffsets)
        {
            // We check a bit above the ground to avoid hitting the floor
            Vector3 checkPosition = vehicleTransform.position + offset + Vector3.up * (playerSpawnCheckRadius + 0.1f);
            
            // Check if the area is clear of obstacles
            if (!Physics.CheckSphere(checkPosition, playerSpawnCheckRadius, obstacleLayer))
            {
                Debug.Log($"[ExitCheck] Found safe exit position near {checkPosition}");
                return vehicleTransform.position + offset; // Return the position at the vehicle's level
            }
        }

        // Fallback: If all else fails, spawn on top of the vehicle
        Debug.LogWarning("[ExitCheck] No safe exit position found. Spawning on top of vehicle as a fallback.");
        return vehicleTransform.position + Vector3.up * 2f;
    }

    private void TryEnterVehicle(IVehicle vehicleToEnter)
    {
        if (vehicleToEnter != null)
        {
            // Position unit near vehicle before possessing
            // This might not be needed if the player is already close
            // currentUnit.transform.position = vehicleToEnter.transform.position + vehicleToEnter.transform.forward * 2f; 
            PossessVehicle(vehicleToEnter);
        }
    }

    private void ExitVehicle()
    {
        if (currentVehicle != null)
        {
            // Find a safe position that isn't inside a wall
            Vector3 safeExitPosition = FindSafeExitPosition();
            
            // Place the player at the safe position, adjusted to the ground
            unitPawn.transform.position = FindGroundPosition(safeExitPosition, unitPawn.transform);

            // Snap the vehicle to its correct ground position before disabling it
            currentVehicle.transform.position = FindGroundPosition(currentVehicle.transform.position, currentVehicle.transform);

            PossessUnit(unitPawn);
        }
    }

    private Vector3 FindGroundPosition(Vector3 desiredPosition, Transform objectToPlace)
    {
        // Define a raycast origin slightly above the desired position
        float raycastOriginOffset = 10f; // Start 10 units above
        Vector3 rayOrigin = desiredPosition + Vector3.up * raycastOriginOffset;

        // Define the maximum distance for the raycast
        float raycastDistance = raycastOriginOffset + 20f; // 10 units down from origin + 20 more units

        Debug.Log($"[GroundCheck] Starting ground check for '{objectToPlace.name}' at position: {desiredPosition}. Raycasting from: {rayOrigin}");

        if (Physics.Raycast(rayOrigin, Vector3.down, out RaycastHit hit, raycastDistance, groundLayer)) // Use groundLayer
        {
            Debug.Log($"[GroundCheck] Success! Ground detected at: {hit.point} on object: {hit.collider.name}");

            var col = objectToPlace.GetComponent<Collider>();
            if (col != null)
            {
                float offset = 0f;
                // Check for specific collider types to get the most accurate offset from the pivot to the bottom.
                if (col is SphereCollider sphere)
                {
                    offset = sphere.radius - sphere.center.y;
                    Debug.Log($"[GroundCheck] Detected SphereCollider. Offset = radius({sphere.radius}) - center.y({sphere.center.y}) = {offset}");
                }
                else if (col is CapsuleCollider capsule)
                {
                    offset = (capsule.height / 2f) - capsule.center.y;
                    Debug.Log($"[GroundCheck] Detected CapsuleCollider. Offset = (height/2)({capsule.height / 2f}) - center.y({capsule.center.y}) = {offset}");
                }
                else if (col is BoxCollider box)
                {
                    offset = (box.size.y / 2f) - box.center.y;
                    Debug.Log($"[GroundCheck] Detected BoxCollider. Offset = (size.y/2)({box.size.y / 2f}) - center.y({box.center.y}) = {offset}");
                }
                else // Fallback for any other collider type
                {
                    // This is less accurate but better than nothing.
                    offset = col.bounds.extents.y;
                    Debug.Log($"[GroundCheck] Detected generic {col.GetType()}. Using world bounds.extents.y for offset: {offset}");
                }

                Vector3 finalPosition = hit.point + Vector3.up * offset;
                Debug.Log($"[GroundCheck] Calculated final position for '{objectToPlace.name}': {finalPosition}");
                return finalPosition;
            }
            else
            {
                Debug.LogWarning($"[GroundCheck] {objectToPlace.name} has no collider! Cannot apply height offset.");
                Debug.Log($"[GroundCheck] Calculated final position for '{objectToPlace.name}': {hit.point}");
                return hit.point; // Return original hit point if no collider
            }
        }
        else
        {
            Debug.LogWarning($"[GroundCheck] Failed! FindGroundPosition did not find ground for '{objectToPlace.name}'. Returning original position.");
            Debug.Log($"[GroundCheck] No position change for '{objectToPlace.name}'.");
            return desiredPosition;
        }
    }
}
