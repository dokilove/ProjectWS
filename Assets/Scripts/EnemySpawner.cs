
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AI;

[System.Serializable]
public struct SpawnableEnemy
{
    public GameObject prefab;
    [Tooltip("이 값이 높을수록 더 자주 스폰됩니다.")]
    public float weight;
}

[System.Serializable]
public struct PhaseSpawnSettings
{
    public TimePhase phase;
    [Tooltip("이 시간대에 한 웨이브에 스폰할 적의 수")]
    public int enemiesPerWave;
    [Tooltip("이 시간대에 다음 웨이브까지의 대기 시간 (초)")]
    public float waveCooldown;
    [Tooltip("이 시간대에 웨이브 내에서 각 적의 스폰 간격")]
    public float spawnIntervalInWave;
}

public class EnemySpawner : MonoBehaviour
{
    [Header("Totem Data (스폰 토템 데이터)")]
    [Tooltip("스폰할 적 목록, 시간대별 웨이브 설정, 토템 체력 등을 담은 ScriptableObject")]
    [SerializeField] private SpawnTotemData totemData;

    [Header("Dependencies")]
    [SerializeField] private DayNightCycle dayNightCycle;

    [Header("Activation (활성 반경)")]
    [Tooltip("플레이어(또는 탑승 중인 차량)가 이 수평 거리 안에 있을 때만 스포너가 보충 생산하고, 적도 이 거리 안에서만 활동합니다. 0 이하면 거리와 무관하게 항상 활동")]
    [SerializeField] private float activationRange = 100f;

    [Header("Squad (분대)")]
    [Tooltip("소형(S) 적을 이 인원수의 분대로 묶어 함께 생성 (1 이하면 분대 없이 개별 생성)")]
    [SerializeField] private int smallEnemySquadSize = 3;

    [Tooltip("분대원 생성 시 리더 주변으로 퍼지는 반경")]
    [SerializeField] private float squadSpawnSpread = 2f;

    // --- State ---
    private float currentHealth;

    // 이 스포너가 생성한 적 (풀 재사용으로 다른 스포너 소속이 되거나 죽으면 정리)
    private readonly List<EnemyAI> ownedEnemies = new List<EnemyAI>();

    /// <summary>
    /// 현재 살아 있는 이 스포너 소속 적 수
    /// </summary>
    public int AliveCount
    {
        get
        {
            for (int i = ownedEnemies.Count - 1; i >= 0; i--)
            {
                EnemyAI e = ownedEnemies[i];
                if (e == null || !e.gameObject.activeInHierarchy || e.OwnerSpawner != this)
                {
                    ownedEnemies.RemoveAt(i);
                }
            }
            return ownedEnemies.Count;
        }
    }

    private int MaxAlive => totemData != null ? Mathf.Max(0, totemData.maxAlive) : 20;

    /// <summary>
    /// 모든 스포너가 공유하는 적 풀 (프리팹별). 스포너가 많아도 적 오브젝트를 스포너 수만큼 미리 만들지 않음.
    /// </summary>
    private static readonly Dictionary<GameObject, List<GameObject>> s_sharedPool = new Dictionary<GameObject, List<GameObject>>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetSharedPool()
    {
        // Enter Play Mode 옵션으로 도메인 리로드를 끈 경우에도 이전 플레이의 파괴된 참조가 남지 않도록
        s_sharedPool.Clear();
        s_isSmallCache.Clear();
    }
    private SpawnerMiasma miasma;
    private float totalSpawnWeight;
    private PhaseSpawnSettings defaultSettings; // Fallback settings

    // --- Public Properties ---
    public SpawnTotemData TotemData => totemData;
    public float CurrentHealth => currentHealth;
    public float MaxHealth => totemData != null ? totemData.maxHealth : 300f;
    public bool IsDead => currentHealth <= 0f;
    public EnemySize Size => totemData != null ? totemData.size : EnemySize.L;

    private PhaseSpawnSettings[] ActivePhaseSettings =>
        totemData != null ? totemData.phaseSettings : null;

    private List<SpawnableEnemy> ActiveSpawnableEnemies =>
        totemData != null ? totemData.spawnableEnemies : null;

    private int ActiveInitialPoolSize =>
        totemData != null ? totemData.initialPoolSize : 10;

    void Awake()
    {
        // 공격 판정(근접, 발사체, 차량 박치기)이 감지할 수 있도록 Default 레이어인 경우 자동으로 Enemy 레이어로 설정
        int enemyLayer = LayerMask.NameToLayer("Enemy");
        if (enemyLayer >= 0)
        {
            if (gameObject.layer == 0)
            {
                gameObject.layer = enemyLayer;
            }
            foreach (Collider col in GetComponentsInChildren<Collider>(true))
            {
                if (col.gameObject.layer == 0)
                {
                    col.gameObject.layer = enemyLayer;
                }
            }
        }

        if (totemData == null)
        {
            Debug.LogWarning($"[EnemySpawner] '{gameObject.name}'에 SpawnTotemData가 할당되지 않았습니다!", this);
        }

        currentHealth = MaxHealth;

        // 토템에서 뿜어져 나오는 검은 안개 (프리팹에 직접 붙여 값을 조절할 수 있고, 없으면 기본값으로 자동 추가)
        miasma = GetComponent<SpawnerMiasma>();
        if (miasma == null) miasma = gameObject.AddComponent<SpawnerMiasma>();

        InitializePool();
        CalculateTotalWeight();
        // Create a default setting entry as a fallback
        defaultSettings = new PhaseSpawnSettings { enemiesPerWave = 5, waveCooldown = 20f, spawnIntervalInWave = 1f };
    }

    private void OnEnable()
    {
        currentHealth = MaxHealth;
    }

    void Start()
    {
        if (totemData == null)
        {
            enabled = false;
            return;
        }

        SpawnInitialGarrison();

        if (dayNightCycle == null)
        {
            dayNightCycle = FindFirstObjectByType<DayNightCycle>();
            if (dayNightCycle == null)
            {
                Debug.LogError("DayNightCycle reference is not set in the EnemySpawner!", this);
                enabled = false;
                return;
            }
        }
        StartCoroutine(SpawnEnemiesRoutine());
    }

    public void TakeDamage(float damage)
    {
        if (IsDead) return;

        currentHealth -= damage;
        currentHealth = Mathf.Max(currentHealth, 0f);
        CombatLog.Log($"[SpawnTotem] {gameObject.name} took {damage} damage. Current HP: {currentHealth}/{MaxHealth}");

        string hitTag = totemData != null ? totemData.hitEffectPoolTag : "hit01";
        if (!string.IsNullOrEmpty(hitTag) && EffectPoolManager.Instance != null)
        {
            EffectPoolManager.Instance.GetPooledObject(hitTag, transform.position, Quaternion.identity);
        }

        if (DamageIndicatorManager.Instance != null)
        {
            DamageIndicatorManager.Instance.ShowDamage(transform.position, Mathf.RoundToInt(damage));
        }

        if (currentHealth <= 0f)
        {
            DestroyTotem();
        }
    }

    private void DestroyTotem()
    {
        CombatLog.Log($"[SpawnTotem] {gameObject.name} has been destroyed!");

        string destroyTag = totemData != null && !string.IsNullOrEmpty(totemData.destroyEffectPoolTag)
            ? totemData.destroyEffectPoolTag
            : (totemData != null ? totemData.hitEffectPoolTag : "hit01");

        if (!string.IsNullOrEmpty(destroyTag) && EffectPoolManager.Instance != null)
        {
            EffectPoolManager.Instance.GetPooledObject(destroyTag, transform.position, Quaternion.identity);
        }

        StopAllCoroutines();

        // 안개 발생원이 사라짐: 남은 안개는 토템에서 떨어져 서서히 흩어짐
        if (miasma != null) miasma.Dissipate();

        gameObject.SetActive(false);
    }

    private void InitializePool()
    {
        var enemies = ActiveSpawnableEnemies;
        if (enemies == null) return;

        // 공유 풀을 initialPoolSize까지만 채움 (다른 스포너가 이미 채웠으면 추가 생성 없음)
        int poolCount = ActiveInitialPoolSize;
        foreach (SpawnableEnemy spawnable in enemies)
        {
            if (spawnable.prefab == null) continue;

            List<GameObject> pool = GetSharedPool(spawnable.prefab);
            pool.RemoveAll(e => e == null);
            for (int i = pool.Count; i < poolCount; i++)
            {
                GameObject enemy = Instantiate(spawnable.prefab);
                enemy.SetActive(false);
                pool.Add(enemy);
            }
        }
    }

    private static List<GameObject> GetSharedPool(GameObject prefab)
    {
        if (!s_sharedPool.TryGetValue(prefab, out List<GameObject> pool))
        {
            pool = new List<GameObject>();
            s_sharedPool[prefab] = pool;
        }
        return pool;
    }

    /// <summary>
    /// 플레이어가 활성 반경 안에 있는지 (플레이어가 없으면 false)
    /// </summary>
    private bool IsPlayerInActivationRange()
    {
        if (activationRange <= 0f) return true;

        Transform player = PlayerPawnManager.ActivePlayerTransform;
        if (player == null) return false;

        Vector3 delta = player.position - transform.position;
        delta.y = 0f;
        return delta.sqrMagnitude <= activationRange * activationRange;
    }

    private void CalculateTotalWeight()
    {
        var enemies = ActiveSpawnableEnemies;
        totalSpawnWeight = enemies != null ? enemies.Sum(e => e.weight) : 0f;
    }

    private GameObject GetEnemyFromPool(GameObject prefab)
    {
        List<GameObject> pool = GetSharedPool(prefab);

        // LINQ(FirstOrDefault + 람다) 대신 단순 순회로 할당 제거
        for (int i = pool.Count - 1; i >= 0; i--)
        {
            GameObject pooled = pool[i];
            if (pooled == null)
            {
                pool.RemoveAt(i); // 씬 전환 등으로 파괴된 항목 정리
                continue;
            }
            if (!pooled.activeInHierarchy)
            {
                return pooled;
            }
        }

        // 풀 소진 시 스폰 위치에 비활성 상태로 생성 (호출부에서 위치 지정 후 활성화)
        GameObject enemy = Instantiate(prefab, transform.position, Quaternion.identity);
        enemy.SetActive(false);
        pool.Add(enemy);
        return enemy;
    }

    private GameObject GetRandomEnemyPrefab()
    {
        var enemies = ActiveSpawnableEnemies;
        if (enemies == null || enemies.Count == 0) return null;
        float randomValue = Random.Range(0, totalSpawnWeight);
        foreach (var spawnable in enemies)
        {
            if (randomValue <= spawnable.weight) return spawnable.prefab;
            randomValue -= spawnable.weight;
        }
        return enemies.Last().prefab;
    }

    private PhaseSpawnSettings GetCurrentPhaseSettings()
    {
        var settingsArray = ActivePhaseSettings;
        if (dayNightCycle != null && settingsArray != null)
        {
            TimePhase currentPhase = dayNightCycle.CurrentPhase;
            foreach (var setting in settingsArray)
            {
                if (setting.phase == currentPhase)
                {
                    return setting;
                }
            }
        }
        if (dayNightCycle != null)
        {
            Debug.LogWarning($"No spawn settings found for phase {dayNightCycle.CurrentPhase}. Using default fallback settings.");
        }
        return defaultSettings;
    }

    private IEnumerator SpawnEnemiesRoutine()
    {
        // 보충 규칙:
        // - 플레이어가 활성 반경 밖이면 대기 (스포너 휴면)
        // - 소속 적이 maxAlive 미만으로 줄면, 현재 시간대 웨이브 설정(한 번에 enemiesPerWave마리, spawnIntervalInWave 간격)으로 보충
        // - 보충 후 waveCooldown 동안 쉼
        var pollWait = new WaitForSeconds(0.5f);

        while (!IsDead)
        {
            if (!IsPlayerInActivationRange() || AliveCount >= MaxAlive)
            {
                yield return pollWait;
                continue;
            }

            PhaseSpawnSettings currentSettings = GetCurrentPhaseSettings();
            int toSpawn = Mathf.Min(currentSettings.enemiesPerWave, MaxAlive - AliveCount);

            int spawnedInWave = 0;
            while (spawnedInWave < toSpawn)
            {
                if (IsDead) yield break;

                // 보충 도중 플레이어가 멀어지거나 상한에 도달하면 중단
                if (!IsPlayerInActivationRange() || AliveCount >= MaxAlive) break;

                int n = SpawnOne();
                if (n <= 0) break;
                spawnedInWave += n;

                yield return new WaitForSeconds(currentSettings.spawnIntervalInWave);
            }

            yield return new WaitForSeconds(currentSettings.waveCooldown);
        }
    }

    /// <summary>
    /// 시작 시 스포너 주변에 기본 수비대를 배치합니다. (플레이어와 멀면 생성 직후 휴면)
    /// </summary>
    private void SpawnInitialGarrison()
    {
        Vector2Int range = totemData.initialGarrison;
        int min = Mathf.Max(0, Mathf.Min(range.x, range.y));
        int max = Mathf.Max(range.x, range.y);
        int count = Mathf.Min(Random.Range(min, max + 1), MaxAlive);

        // 소형 적은 분대 단위로 생성되므로 목표 수를 약간 넘을 수 있음 (maxAlive는 넘지 않음)
        int spawned = 0;
        while (spawned < count && AliveCount < MaxAlive)
        {
            int n = SpawnOne();
            if (n <= 0) break;
            spawned += n;
        }
    }

    /// <summary>
    /// 랜덤 적 하나(소형이면 분대 하나)를 스포너 주변 NavMesh 위에 생성하고 이 스포너 소속으로 등록합니다.
    /// 생성한 수를 반환합니다. (maxAlive를 넘지 않도록 분대 인원이 줄어들 수 있음)
    /// </summary>
    private int SpawnOne()
    {
        GameObject enemyPrefabToSpawn = GetRandomEnemyPrefab();
        if (enemyPrefabToSpawn == null) return 0;

        Vector3 center = GetSpawnPosition();
        Quaternion rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);

        int squadSize = IsSmallEnemy(enemyPrefabToSpawn) ? Mathf.Min(smallEnemySquadSize, MaxAlive - AliveCount) : 1;
        if (squadSize <= 1)
        {
            return SpawnEnemy(enemyPrefabToSpawn, center, rotation, null) ? 1 : 0;
        }

        // 분대: 첫 번째가 리더, 나머지는 리더 주변에 생성 (같은 방향을 바라봄)
        EnemySquad squad = new EnemySquad();
        int spawned = 0;
        for (int i = 0; i < squadSize; i++)
        {
            Vector3 pos = i == 0 ? center : GetNearbyNavMeshPosition(center, squadSpawnSpread);
            if (SpawnEnemy(enemyPrefabToSpawn, pos, rotation, squad)) spawned++;
        }
        return spawned;
    }

    private bool SpawnEnemy(GameObject prefab, Vector3 position, Quaternion rotation, EnemySquad squad)
    {
        GameObject enemy = GetEnemyFromPool(prefab);
        if (enemy == null) return false;

        enemy.transform.SetPositionAndRotation(position, rotation);

        EnemyAI ai = enemy.GetComponent<EnemyAI>();
        if (ai != null)
        {
            ai.AssignSpawner(this, activationRange);
            ai.JoinSquad(squad);
            ownedEnemies.Add(ai);
        }

        enemy.SetActive(true);
        return true;
    }

    // 프리팹별 소형 여부 캐시 (생성마다 GetComponent 방지)
    private static readonly Dictionary<GameObject, bool> s_isSmallCache = new Dictionary<GameObject, bool>();

    private static bool IsSmallEnemy(GameObject prefab)
    {
        if (!s_isSmallCache.TryGetValue(prefab, out bool small))
        {
            EnemyHealth health = prefab.GetComponentInChildren<EnemyHealth>(true);
            small = health != null && health.Size == EnemySize.S;
            s_isSmallCache[prefab] = small;
        }
        return small;
    }

    private static Vector3 GetNearbyNavMeshPosition(Vector3 center, float spread)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            Vector2 offset = Random.insideUnitCircle * spread;
            Vector3 candidate = center + new Vector3(offset.x, 0f, offset.y);
            if (NavMesh.SamplePosition(candidate, out NavMeshHit hit, 1.5f, NavMesh.AllAreas))
            {
                return hit.position;
            }
        }
        return center;
    }

    /// <summary>
    /// 스포너 주변 링(spawnRadius) 안의 랜덤 지점을 NavMesh에 맞춰 반환 (토템 콜라이더 안에서 생성되지 않도록)
    /// </summary>
    private Vector3 GetSpawnPosition()
    {
        Vector2 radius = totemData != null ? totemData.spawnRadius : new Vector2(3f, 8f);
        float minR = Mathf.Max(0f, Mathf.Min(radius.x, radius.y));
        float maxR = Mathf.Max(radius.x, radius.y);

        for (int attempt = 0; attempt < 6; attempt++)
        {
            Vector2 dir = Random.insideUnitCircle.normalized;
            if (dir == Vector2.zero) dir = Vector2.right;
            float r = Random.Range(minR, maxR);
            Vector3 candidate = transform.position + new Vector3(dir.x, 0f, dir.y) * r;

            if (NavMesh.SamplePosition(candidate, out NavMeshHit hit, 2f, NavMesh.AllAreas))
            {
                return hit.position;
            }
        }

        // 주변에 NavMesh가 없으면 스포너 위치 근처에서 가장 가까운 NavMesh 지점
        if (NavMesh.SamplePosition(transform.position, out NavMeshHit fallback, maxR + 5f, NavMesh.AllAreas))
        {
            return fallback.position;
        }
        return transform.position;
    }
}
