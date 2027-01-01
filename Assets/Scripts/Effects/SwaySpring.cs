using UnityEngine;

/// <summary>
/// 땋은 머리·코트 자락처럼 매달린 뼈의 끝점이 기준 자세에서 벗어난 거리를 용수철로 계산합니다. (BraidSway, CoatSway에서 사용)
/// 프레임 속도와 상관없이 같은 움직임이 되도록 잘게 나누어 계산합니다.
/// </summary>
public class SwaySpring
{
    private const float MaxStep = 1f / 120f;
    private const float VelocitySmoothTime = 0.05f;

    /// <summary>기준 자세의 끝점에서 벗어난 거리 (월드)</summary>
    public Vector3 Offset { get; private set; }

    /// <summary>부드럽게 만든 기준 끝점의 이동 속도 (월드)</summary>
    public Vector3 TargetVelocity { get; private set; }

    private Vector3 offsetVelocity;
    private Vector3 lastTarget;

    public void Reset(Vector3 target)
    {
        Offset = Vector3.zero;
        TargetVelocity = Vector3.zero;
        offsetVelocity = Vector3.zero;
        lastTarget = target;
    }

    public void Step(Vector3 target, float deltaTime, float frequency, float damping, float inertia, float windDrag, float maxOffset)
    {
        if (deltaTime <= 0f) return;

        Vector3 velocity = (target - lastTarget) / deltaTime;
        lastTarget = target;

        float omega = 2f * Mathf.PI * Mathf.Max(0.1f, frequency);
        int steps = Mathf.Max(1, Mathf.CeilToInt(deltaTime / MaxStep));
        float dt = deltaTime / steps;
        float smoothing = 1f - Mathf.Exp(-dt / VelocitySmoothTime);

        for (int i = 0; i < steps; i++)
        {
            // 끊기는 이동 속도를 부드럽게 만든 뒤, 속도 변화는 관성으로, 속도 자체는 바람으로 작용
            Vector3 velocityChange = (velocity - TargetVelocity) * smoothing;
            TargetVelocity += velocityChange;
            offsetVelocity -= inertia * velocityChange;
            offsetVelocity -= (omega * omega * Offset + 2f * damping * omega * offsetVelocity + windDrag * TargetVelocity) * dt;
            Offset += offsetVelocity * dt;
        }

        // 대시처럼 아주 빠른 이동 뒤에 제자리로 늦게 돌아오지 않도록 쌓이는 양을 제한
        Offset = Vector3.ClampMagnitude(Offset, maxOffset);
    }

    /// <summary>무언가에 부딪혔을 때 그쪽으로 향하던 속도를 없앱니다.</summary>
    public void CancelVelocityInto(Vector3 normal)
    {
        offsetVelocity -= normal * Mathf.Min(0f, Vector3.Dot(offsetVelocity, normal));
    }

    /// <summary>한계에 가까워질수록 천천히 늘어나게 해서, 한계에서 딱 멈추는 느낌을 없앱니다.</summary>
    public static Vector3 SoftLimit(Vector3 offset, float limit)
    {
        float size = offset.magnitude;
        if (size < 1e-5f || limit < 1e-5f) return Vector3.zero;
        return offset * (limit * (float)System.Math.Tanh(size / limit) / size);
    }
}
