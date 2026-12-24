using UnityEngine;

/// <summary>
/// 적 근접 공격 예고: 바닥에 실제 판정과 같은 부채꼴을 표시하고, 준비하는 동안 안쪽부터 채웁니다.
/// </summary>
public class EnemySwingTelegraph : EnemyGroundTelegraph
{
    private const int Segments = 24;

    private float radius;

    public static EnemySwingTelegraph Create(float radius, float angle)
    {
        var go = new GameObject("EnemySwingTelegraph");
        go.SetActive(false);
        var instance = go.AddComponent<EnemySwingTelegraph>();
        instance.radius = radius;
        instance.Build(BuildSector(angle));
        return instance;
    }

    protected override Vector3 GetScale(float progress) => Vector3.one * (radius * progress);

    /// <summary>
    /// 전방(+Z) 기준 반지름 1의 부채꼴 (XZ 평면, 위쪽이 앞면)
    /// </summary>
    private static Mesh BuildSector(float angle)
    {
        var vertices = new Vector3[Segments + 2];
        var triangles = new int[Segments * 3];
        for (int i = 0; i <= Segments; i++)
        {
            float a = Mathf.Deg2Rad * Mathf.Lerp(-angle * 0.5f, angle * 0.5f, (float)i / Segments);
            vertices[i + 1] = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a));
            if (i == Segments) break;
            triangles[i * 3] = 0;
            triangles[i * 3 + 1] = i + 1;
            triangles[i * 3 + 2] = i + 2;
        }
        var sector = new Mesh { name = "RuntimeEnemySwingSector", vertices = vertices, triangles = triangles };
        sector.RecalculateBounds();
        return sector;
    }
}
