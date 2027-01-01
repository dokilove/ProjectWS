using UnityEngine;
using Unity.Cinemachine;

/// <summary>
/// 원거리 조준 중에 조준하는 쪽으로 카메라를 밀어, 그 방향을 더 멀리 볼 수 있게 합니다.
/// 커서의 화면 위치를 기준으로 하므로 카메라가 움직여도 계속 밀려나지 않습니다.
/// </summary>
[DisallowMultipleComponent]
public class AimCameraOffset : CinemachineExtension
{
    [Tooltip("커서가 화면 끝에 있을 때 카메라를 미는 거리(m)")]
    [SerializeField] private float maxOffset = 3.5f;

    [Tooltip("커서가 화면 중앙에서 이 비율 안에 있으면 밀지 않음")]
    [Range(0f, 0.9f)]
    [SerializeField] private float deadZone = 0.2f;

    [Tooltip("미는 위치까지 따라가는 데 걸리는 시간(초)")]
    [SerializeField] private float smoothTime = 0.2f;

    private Vector3 offset;
    private Vector3 offsetVelocity;
    private float lastUpdateTime;

    protected override void PostPipelineStageCallback(CinemachineVirtualCameraBase vcam, CinemachineCore.Stage stage, ref CameraState state, float deltaTime)
    {
        if (stage != CinemachineCore.Stage.Finalize || !Application.isPlaying) return;

        // 불릿 타임 중에도 플레이어처럼 실제 시간 기준으로 움직임. 일시정지 중에는 멈춤
        float elapsed = Time.timeScale > 0.01f ? Mathf.Min(Time.unscaledTime - lastUpdateTime, 0.1f) : 0f;
        lastUpdateTime = Time.unscaledTime;
        if (elapsed > 0f)
        {
            offset = Vector3.SmoothDamp(offset, GetTargetOffset(state.GetFinalOrientation()), ref offsetVelocity, smoothTime, Mathf.Infinity, elapsed);
        }

        state.PositionCorrection += offset;
    }

    private Vector3 GetTargetOffset(Quaternion cameraRotation)
    {
        Unit unit = PlayerPawnManager.ActiveUnit;
        if (unit == null || unit.UnitInput == null) return Vector3.zero;

        Vector2 aim = unit.UnitInput.CameraAimInput;
        float strength = Mathf.InverseLerp(deadZone, 1f, aim.magnitude);
        if (strength <= 0f) return Vector3.zero;

        Vector3 right = cameraRotation * Vector3.right;
        right.y = 0f;
        right.Normalize();
        Vector3 forward = Vector3.Cross(right, Vector3.up);
        Vector2 direction = aim.normalized;
        return (right * direction.x + forward * direction.y) * (maxOffset * strength);
    }
}
