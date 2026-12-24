using System;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// 알파와 함께 등장하는 하급 개체. 시작할 때 주변에 분대 단위로 한 번만 생성합니다. (토템과 달리 다시 생성되지 않음)
/// </summary>
public class AlphaEscort : MonoBehaviour
{
    [Serializable]
    private struct EscortSquad
    {
        public EnemyAI prefab;
        [Min(1)] public int count;
    }

    [SerializeField] private EscortSquad[] squads = new EscortSquad[0];

    [Tooltip("알파에서 분대까지의 거리")]
    [SerializeField] private float distance = 6f;

    [Tooltip("분대원끼리 떨어지는 거리")]
    [SerializeField] private float spacing = 1.5f;

    private void Start()
    {
        for (int i = 0; i < squads.Length; i++)
        {
            if (squads[i].prefab == null) continue;

            // 알파의 뒤쪽 반원에 분대를 고르게 배치
            float angle = 90f + 180f * (i + 0.5f) / squads.Length;
            Vector3 center = transform.position + Quaternion.AngleAxis(angle, Vector3.up) * transform.forward * distance;
            SpawnSquad(squads[i], center);
        }
    }

    private void SpawnSquad(EscortSquad data, Vector3 center)
    {
        var squad = new EnemySquad();
        for (int i = 0; i < data.count; i++)
        {
            Vector3 offset = Quaternion.AngleAxis(360f / data.count * i, Vector3.up) * Vector3.forward * spacing;
            if (!NavMesh.SamplePosition(center + offset, out NavMeshHit hit, 4f, NavMesh.AllAreas)) continue;
            EnemyAI enemy = Instantiate(data.prefab, hit.position, transform.rotation);
            enemy.JoinSquad(squad);
        }
    }
}
