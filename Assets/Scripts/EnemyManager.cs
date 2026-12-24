using System.Collections.Generic;
using UnityEngine;

public class EnemyManager : MonoBehaviour
{
    public static EnemyManager Instance { get; private set; }

    [SerializeField]
    private int maxActiveEnemies = 50; // Global limit for all spawners

    [Header("동시 공격 제한 (한 대상을 동시에 공격할 수 있는 적 수)")]
    [SerializeField] private int maxRangedAttackersOnUnit = 3;
    [SerializeField] private int maxMeleeAttackersOnUnit = 2;
    [SerializeField] private int maxRangedAttackersOnVehicle = 6;
    [SerializeField] private int maxMeleeAttackersOnVehicle = 4;

    private HashSet<GameObject> activeEnemies = new HashSet<GameObject>();

    public int MaxActiveEnemies => maxActiveEnemies;

    public int GetAttackerLimit(bool targetIsVehicle, bool melee)
    {
        if (targetIsVehicle) return melee ? maxMeleeAttackersOnVehicle : maxRangedAttackersOnVehicle;
        return melee ? maxMeleeAttackersOnUnit : maxRangedAttackersOnUnit;
    }

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
    }

    public void RegisterEnemy(GameObject enemy)
    {
        activeEnemies.Add(enemy);
    }

    public void DeregisterEnemy(GameObject enemy)
    {
        activeEnemies.Remove(enemy);
    }

    public int GetActiveEnemyCount()
    {
        // 적은 비활성화/파괴 시 항상 OnDisable에서 등록 해제되므로 매번 정리할 필요 없음
        // (HUD 등에서 매 프레임 호출되므로 람다/순회 비용 제거)
        return activeEnemies.Count;
    }
}
