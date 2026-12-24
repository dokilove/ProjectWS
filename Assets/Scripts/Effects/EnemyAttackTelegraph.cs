using UnityEngine;

/// <summary>
/// 적 공격 예고 연출의 공통 부분. EnemyAI가 준비 단계 동안 매 프레임 갱신합니다.
/// </summary>
public abstract class EnemyAttackTelegraph : MonoBehaviour
{
    public virtual void Show()
    {
        SetProgress(0f, false);
        gameObject.SetActive(true);
    }

    public void Hide()
    {
        gameObject.SetActive(false);
    }

    /// <param name="progress">준비 진행도 (0~1)</param>
    /// <param name="locked">조준 방향이 고정되었는지 여부</param>
    public abstract void SetProgress(float progress, bool locked);

    /// <param name="groundPosition">공격자의 발밑 위치</param>
    /// <param name="direction">공격 방향 (수평)</param>
    public virtual void SetAim(Vector3 groundPosition, Vector3 direction) { }
}
