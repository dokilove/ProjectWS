using UnityEngine;

/// <summary>
/// 돌진 예고: 돌진할 길을 바닥에 띠로 표시합니다. 벽이 있으면 부딪힐 자리까지만 표시합니다.
/// </summary>
public class EnemyChargeTelegraph : EnemyGroundTelegraph
{
    private float width;

    /// <summary>
    /// 공격자의 중심에서 띠 끝까지의 길이
    /// </summary>
    public float Length { get; set; } = 1f;

    public static EnemyChargeTelegraph Create(float width)
    {
        var go = new GameObject("EnemyChargeTelegraph");
        go.SetActive(false);
        var instance = go.AddComponent<EnemyChargeTelegraph>();
        instance.width = width;

        // 전방(+Z)으로 길이 1, 폭 1 (XZ 평면, 위쪽이 앞면)
        var lane = new Mesh
        {
            name = "RuntimeEnemyChargeLane",
            vertices = new[] { new Vector3(-0.5f, 0f, 0f), new Vector3(-0.5f, 0f, 1f), new Vector3(0.5f, 0f, 1f), new Vector3(0.5f, 0f, 0f) },
            triangles = new[] { 0, 1, 2, 0, 2, 3 }
        };
        lane.RecalculateBounds();
        instance.Build(lane);
        return instance;
    }

    protected override Vector3 GetScale(float progress) => new Vector3(width, 1f, Length * progress);
}
