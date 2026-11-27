using UnityEngine;
using UnityEditor;
using System.Collections.Generic;

/// <summary>
/// 청크 프리팹을 N x N 그리드로 배치합니다.
/// - 기본 모드: 목록(또는 Chunk Prefab)에서 랜덤 선택
/// - 거리 규칙 모드: 시작 지점에서 몇 칸(링) 떨어졌는지에 따라 사용할 청크 종류(폴더)와 가중치를 정함
///   예) 시작 칸 = Open, 가까운 곳 = Open/Normal, 바깥쪽 = Normal/Dense
/// - 같은 프리팹이 상하좌우로 이웃하지 않게 할 수 있음
/// </summary>
public class ChunkGridPlacer : EditorWindow
{
    /// <summary>
    /// 거리 규칙의 한 단계. 시작 칸으로부터의 링 거리(체비쇼프 거리)가 maxRing 이하인 칸에 적용됩니다.
    /// 위에서부터 처음 맞는 단계가 사용됩니다.
    /// </summary>
    [System.Serializable]
    public class DistanceTier
    {
        [Tooltip("시작 칸으로부터 이 링 거리 이하인 칸에 적용 (0 = 시작 칸, 1 = 바로 주변 8칸)")]
        public int maxRing = 0;
        public List<TierEntry> entries = new List<TierEntry>();
    }

    [System.Serializable]
    public class TierEntry
    {
        [Tooltip("청크 프리팹 폴더 (예: Assets/Prefabs/Ground/Generated/Open)")]
        public string folder = "Assets/Prefabs/Ground/Generated/Normal";
        [Tooltip("선택 가중치 (클수록 자주 나옴)")]
        public float weight = 1f;
    }

    /// <summary>
    /// 스포너 배치 규칙의 한 단계 (시작 칸으로부터 링 거리 maxRing 이하인 청크에 적용)
    /// </summary>
    [System.Serializable]
    public class SpawnerTier
    {
        [Tooltip("시작 칸으로부터 이 링 거리 이하인 청크에 적용")]
        public int maxRing = 0;
        [Tooltip("청크 하나에 놓을 스포너 수 (Min / Max). 0 / 0 이면 이 구간에는 스포너 없음")]
        public Vector2Int perChunk = new Vector2Int(0, 1);
        [Tooltip("사용할 토템 데이터 (여러 개면 랜덤). 비어 있으면 스포너 프리팹의 기본값 사용")]
        public List<SpawnTotemData> totems = new List<SpawnTotemData>();
    }

    private GameObject chunkPrefab;

    // --- 스포너 배치 ---
    [SerializeField] private GameObject spawnerPrefab;
    [SerializeField] private string spawnerParentName = "Spawners_Auto";
    [SerializeField] private int spawnerSeed = 777;
    [SerializeField] private float spawnerMinDistance = 30f;
    [SerializeField] private List<SpawnerTier> spawnerTiers = CreateDefaultSpawnerTiers();

    private const string DefaultSpawnerPrefabPath = "Assets/Prefabs/EnemySpawner/EnemySpawner.prefab";

    // 여러 청크 프리팹 중 랜덤으로 골라 배치 (비어 있으면 chunkPrefab만 사용)
    [SerializeField] private List<GameObject> randomChunkPrefabs = new List<GameObject>();
    [SerializeField] private string randomPrefabFolder = "Assets/Prefabs/Ground/Generated";
    [SerializeField] private bool randomRotate90 = false;
    [SerializeField] private int placementSeed = 12345;

    // --- 배치 규칙 ---
    [SerializeField] private bool useDistanceRules = false;
    [SerializeField] private Vector3 startWorldPosition = Vector3.zero;
    [SerializeField] private List<DistanceTier> distanceTiers = CreateDefaultTiers();
    [SerializeField] private bool avoidSameNeighbor = true;

    private SerializedObject serializedWindow;
    private Vector2 scroll;

    // 스크립트 재컴파일 시 값이 초기화되지 않도록 직렬화
    [SerializeField] private int gridSizeN = 9;
    [SerializeField] private float chunkSize = 80f; // 청크의 월드 유닛 크기 (80x80)
    private Transform parentTransform;
    [SerializeField] private bool clearExistingChunks = true;
    [SerializeField] private string chunkRootTag = "Chunk_Root"; // 씬 내 청크 루트 GameObject를 찾기 위한 태그

    private const string GeneratedRoot = "Assets/Prefabs/Ground/Generated";

    [MenuItem("Tools/Chunk/Chunk Grid Placer")]
    public static void ShowWindow()
    {
        GetWindow<ChunkGridPlacer>("Chunk Grid Placer");
    }

    private static List<DistanceTier> CreateDefaultTiers()
    {
        return new List<DistanceTier>
        {
            new DistanceTier { maxRing = 0, entries = new List<TierEntry> { Entry("Open", 1f) } },
            new DistanceTier { maxRing = 1, entries = new List<TierEntry> { Entry("Open", 1f), Entry("Normal", 2f) } },
            new DistanceTier { maxRing = 3, entries = new List<TierEntry> { Entry("Normal", 2f), Entry("Dense", 1f) } },
            new DistanceTier { maxRing = 999, entries = new List<TierEntry> { Entry("Normal", 1f), Entry("Dense", 2f) } },
        };
    }

    private static List<SpawnerTier> CreateDefaultSpawnerTiers()
    {
        return new List<SpawnerTier>
        {
            new SpawnerTier { maxRing = 1, perChunk = new Vector2Int(0, 0) },   // 시작 주변은 안전 지대
            new SpawnerTier { maxRing = 2, perChunk = new Vector2Int(0, 1) },
            new SpawnerTier { maxRing = 3, perChunk = new Vector2Int(1, 1) },
            new SpawnerTier { maxRing = 999, perChunk = new Vector2Int(1, 2) },
        };
    }

    private void OnEnable()
    {
        if (spawnerPrefab == null)
        {
            spawnerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(DefaultSpawnerPrefabPath);
        }
    }

    private static TierEntry Entry(string profileName, float weight)
    {
        return new TierEntry { folder = $"{GeneratedRoot}/{profileName}", weight = weight };
    }

    private void OnGUI()
    {
        scroll = EditorGUILayout.BeginScrollView(scroll);
        if (serializedWindow == null) serializedWindow = new SerializedObject(this);
        serializedWindow.Update();

        GUILayout.Label("Chunk Grid Placement Settings", EditorStyles.boldLabel);
        gridSizeN = EditorGUILayout.IntField("Grid Size (N)", gridSizeN);
        chunkSize = EditorGUILayout.FloatField("Chunk Size", chunkSize);
        parentTransform = (Transform)EditorGUILayout.ObjectField("Parent Transform", parentTransform, typeof(Transform), true);
        chunkRootTag = EditorGUILayout.TextField("Chunk Root Tag", chunkRootTag);
        clearExistingChunks = EditorGUILayout.Toggle("Clear Existing Chunks", clearExistingChunks);
        placementSeed = EditorGUILayout.IntField("Placement Seed", placementSeed);
        randomRotate90 = EditorGUILayout.Toggle(new GUIContent("Random 90° Rotation", "청크를 0/90/180/270도로 랜덤 회전해 같은 프리팹도 다르게 보이게 함"), randomRotate90);
        avoidSameNeighbor = EditorGUILayout.Toggle(new GUIContent("Avoid Same Neighbor", "같은 프리팹이 상하좌우로 붙어 나오지 않게 함 (후보가 부족하면 허용)"), avoidSameNeighbor);

        EditorGUILayout.Space();
        useDistanceRules = EditorGUILayout.ToggleLeft("Use Distance Rules (시작 지점 거리별 청크 종류)", useDistanceRules, EditorStyles.boldLabel);

        if (useDistanceRules)
        {
            startWorldPosition = EditorGUILayout.Vector3Field(new GUIContent("Start World Position", "플레이어 시작 위치. 이 위치가 들어 있는 칸이 링 0"), startWorldPosition);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Use Selected Object Position"))
                {
                    if (Selection.activeTransform != null) startWorldPosition = Selection.activeTransform.position;
                }
                if (GUILayout.Button("Reset Tiers to Default"))
                {
                    Undo.RecordObject(this, "Reset Distance Tiers");
                    distanceTiers = CreateDefaultTiers();
                    serializedWindow.Update();
                }
            }
            EditorGUILayout.PropertyField(serializedWindow.FindProperty(nameof(distanceTiers)), true);
            EditorGUILayout.HelpBox("위 단계부터 순서대로, 링 거리가 Max Ring 이하인 첫 단계가 적용됩니다.\n폴더는 Cube Chunk Generator가 만든 종류별 폴더(Generated/Open, Normal, Dense 등)를 지정하세요.", MessageType.None);
        }
        else
        {
            chunkPrefab = (GameObject)EditorGUILayout.ObjectField("Chunk Prefab", chunkPrefab, typeof(GameObject), false);
            GUILayout.Label("Random Chunk Prefabs (목록이 비어 있으면 위 Chunk Prefab만 사용)", EditorStyles.miniBoldLabel);
            EditorGUILayout.PropertyField(serializedWindow.FindProperty(nameof(randomChunkPrefabs)), true);

            using (new EditorGUILayout.HorizontalScope())
            {
                randomPrefabFolder = EditorGUILayout.TextField("Folder", randomPrefabFolder);
                if (GUILayout.Button("Load Folder", GUILayout.Width(90)))
                {
                    serializedWindow.ApplyModifiedProperties();
                    LoadPrefabsFromFolder();
                }
            }
        }

        serializedWindow.ApplyModifiedProperties();

        EditorGUILayout.Space();
        if (GUILayout.Button("Place Chunks", GUILayout.Height(28)))
        {
            PlaceChunks();
        }

        if (GUILayout.Button("Clear All Chunks (by Tag)"))
        {
            ClearChunksByTag();
        }

        // --- 스포너 배치 ---
        EditorGUILayout.Space(12);
        GUILayout.Label("Spawner Placement (청크의 SpawnSocket에 스포너 배치)", EditorStyles.boldLabel);
        serializedWindow.Update();
        spawnerPrefab = (GameObject)EditorGUILayout.ObjectField("Spawner Prefab", spawnerPrefab, typeof(GameObject), false);
        spawnerParentName = EditorGUILayout.TextField(new GUIContent("Parent Name", "자동 배치된 스포너를 담을 씬 오브젝트 이름 (다시 배치 시 이 아래를 비움)"), spawnerParentName);
        spawnerSeed = EditorGUILayout.IntField("Spawner Seed", spawnerSeed);
        spawnerMinDistance = Mathf.Max(0f, EditorGUILayout.FloatField(new GUIContent("Min Distance", "스포너끼리 최소 거리 (청크 경계를 넘어서도 적용)"), spawnerMinDistance));
        if (!useDistanceRules)
        {
            startWorldPosition = EditorGUILayout.Vector3Field(new GUIContent("Start World Position", "플레이어 시작 위치. 이 위치에 가장 가까운 청크가 링 0"), startWorldPosition);
        }
        EditorGUILayout.PropertyField(serializedWindow.FindProperty(nameof(spawnerTiers)), true);
        serializedWindow.ApplyModifiedProperties();

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Place Spawners", GUILayout.Height(26)))
            {
                PlaceSpawners();
            }
            if (GUILayout.Button("Clear Auto Spawners", GUILayout.Height(26)))
            {
                ClearAutoSpawners();
            }
        }
        if (GUILayout.Button("Delete Manually Placed Spawners (자동 배치 외 전부)"))
        {
            DeleteManualSpawners();
        }
        if (GUILayout.Button("Reset Spawner Tiers to Default"))
        {
            Undo.RecordObject(this, "Reset Spawner Tiers");
            spawnerTiers = CreateDefaultSpawnerTiers();
            serializedWindow.Update();
        }

        EditorGUILayout.EndScrollView();
    }

    private void LoadPrefabsFromFolder()
    {
        if (!AssetDatabase.IsValidFolder(randomPrefabFolder))
        {
            EditorUtility.DisplayDialog("Chunk Grid Placer", $"폴더를 찾을 수 없습니다: {randomPrefabFolder}", "OK");
            return;
        }

        randomChunkPrefabs.Clear();
        randomChunkPrefabs.AddRange(LoadPrefabs(randomPrefabFolder));
        serializedWindow?.Update();
        Debug.Log($"[ChunkGridPlacer] {randomChunkPrefabs.Count}개 프리팹을 불러왔습니다: {randomPrefabFolder}");
    }

    /// <summary>
    /// 폴더(하위 폴더 포함) 안의 프리팹을 경로 순으로 불러옵니다. (순서가 고정돼야 시드 재현 가능)
    /// </summary>
    private static List<GameObject> LoadPrefabs(string folder)
    {
        var result = new List<GameObject>();
        if (!AssetDatabase.IsValidFolder(folder)) return result;

        var paths = new List<string>();
        foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { folder }))
        {
            paths.Add(AssetDatabase.GUIDToAssetPath(guid));
        }
        paths.Sort(System.StringComparer.Ordinal);

        foreach (string path in paths)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab != null) result.Add(prefab);
        }
        return result;
    }

    /// <summary>
    /// 한 칸에서 고를 수 있는 후보 (프리팹 + 가중치)
    /// </summary>
    private class CandidatePool
    {
        public readonly List<GameObject> prefabs = new List<GameObject>();
        public readonly List<float> weights = new List<float>();
        public float totalWeight;

        public void Add(GameObject prefab, float weight)
        {
            if (prefab == null || weight <= 0f) return;
            prefabs.Add(prefab);
            weights.Add(weight);
            totalWeight += weight;
        }
    }

    private CandidatePool BuildSimplePool()
    {
        var pool = new CandidatePool();
        foreach (GameObject prefab in randomChunkPrefabs)
        {
            pool.Add(prefab, 1f);
        }
        if (pool.prefabs.Count == 0 && chunkPrefab != null)
        {
            pool.Add(chunkPrefab, 1f);
        }
        return pool;
    }

    /// <summary>
    /// 단계별 후보 풀 생성. 종류(폴더) 가중치를 그 폴더의 프리팹 수로 나눠,
    /// 폴더 안 프리팹 개수와 상관없이 종류 비율이 가중치대로 나오게 합니다.
    /// </summary>
    private List<CandidatePool> BuildTierPools(Dictionary<string, List<GameObject>> folderCache)
    {
        var pools = new List<CandidatePool>();
        foreach (DistanceTier tier in distanceTiers)
        {
            var pool = new CandidatePool();
            if (tier != null && tier.entries != null)
            {
                foreach (TierEntry entry in tier.entries)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.folder) || entry.weight <= 0f) continue;

                    if (!folderCache.TryGetValue(entry.folder, out List<GameObject> prefabs))
                    {
                        prefabs = LoadPrefabs(entry.folder);
                        folderCache[entry.folder] = prefabs;
                        if (prefabs.Count == 0)
                        {
                            Debug.LogWarning($"[ChunkGridPlacer] 폴더에 프리팹이 없습니다: {entry.folder}");
                        }
                    }

                    if (prefabs.Count == 0) continue;
                    float perPrefab = entry.weight / prefabs.Count;
                    foreach (GameObject prefab in prefabs)
                    {
                        pool.Add(prefab, perPrefab);
                    }
                }
            }
            pools.Add(pool);
        }
        return pools;
    }

    private void PlaceChunks()
    {
        if (gridSizeN <= 0)
        {
            Debug.LogError("[ChunkGridPlacer] Grid Size는 1 이상이어야 합니다.");
            return;
        }

        CandidatePool simplePool = null;
        List<CandidatePool> tierPools = null;

        if (useDistanceRules)
        {
            if (distanceTiers == null || distanceTiers.Count == 0)
            {
                Debug.LogError("[ChunkGridPlacer] Distance Tier가 없습니다.");
                return;
            }
            tierPools = BuildTierPools(new Dictionary<string, List<GameObject>>());
            for (int i = 0; i < tierPools.Count; i++)
            {
                if (tierPools[i].prefabs.Count == 0)
                {
                    EditorUtility.DisplayDialog("Chunk Grid Placer",
                        $"{i}번 단계(Max Ring {distanceTiers[i].maxRing})에 사용할 프리팹이 없습니다.\n폴더 경로와 가중치를 확인하거나, Cube Chunk Generator로 먼저 생성하세요.", "OK");
                    return;
                }
            }
        }
        else
        {
            simplePool = BuildSimplePool();
            if (simplePool.prefabs.Count == 0)
            {
                Debug.LogError("Chunk Prefab is not assigned!");
                return;
            }
        }

        var rng = new System.Random(placementSeed);

        if (clearExistingChunks)
        {
            ClearChunksByTag();
        }

        // 그리드의 시작점 계산 (중앙 정렬)
        // 청크 프리팹의 피벗은 청크 중심이므로, 첫 청크 중심 = -(N-1)/2 * 크기 (홀수/짝수 모두 동일)
        float startX = -(gridSizeN - 1) * 0.5f * chunkSize;
        float startZ = -(gridSizeN - 1) * 0.5f * chunkSize;

        // 시작 지점이 들어 있는 칸 (링 0)
        int startCellX = Mathf.Clamp(Mathf.RoundToInt((startWorldPosition.x - startX) / chunkSize), 0, gridSizeN - 1);
        int startCellZ = Mathf.Clamp(Mathf.RoundToInt((startWorldPosition.z - startZ) / chunkSize), 0, gridSizeN - 1);

        var placedGrid = new GameObject[gridSizeN, gridSizeN];
        var typeCounts = new Dictionary<int, int>();

        for (int x = 0; x < gridSizeN; x++)
        {
            for (int z = 0; z < gridSizeN; z++)
            {
                Vector3 position = new Vector3(startX + x * chunkSize, 0, startZ + z * chunkSize);

                CandidatePool pool = simplePool;
                if (useDistanceRules)
                {
                    int ring = Mathf.Max(Mathf.Abs(x - startCellX), Mathf.Abs(z - startCellZ));
                    int tierIndex = GetTierIndex(ring);
                    pool = tierPools[tierIndex];
                    typeCounts.TryGetValue(tierIndex, out int c);
                    typeCounts[tierIndex] = c + 1;
                }

                // 이미 배치된 이웃 (왼쪽, 아래쪽) — 순서상 오른쪽/위쪽은 아직 비어 있음
                GameObject left = x > 0 ? placedGrid[x - 1, z] : null;
                GameObject down = z > 0 ? placedGrid[x, z - 1] : null;

                GameObject prefabToPlace = Pick(pool, rng, left, down);
                placedGrid[x, z] = prefabToPlace;

                // PrefabUtility.InstantiatePrefab을 사용하여 프리팹을 올바르게 인스턴스화
                GameObject newChunk = (GameObject)PrefabUtility.InstantiatePrefab(prefabToPlace);

                // Undo 시스템에 등록하여 실행 취소 가능하게 함
                Undo.RegisterCreatedObjectUndo(newChunk, "Place Chunk");

                newChunk.transform.position = position;
                // 정사각형 청크이므로 90도 단위 회전은 경계가 그대로 맞물림
                newChunk.transform.rotation = randomRotate90 ? Quaternion.Euler(0f, 90f * rng.Next(4), 0f) : Quaternion.identity;

                if (parentTransform != null)
                {
                    newChunk.transform.SetParent(parentTransform);
                }

                // 청크 루트 태그 설정
                newChunk.tag = chunkRootTag;
            }
        }

        string detail = "";
        if (useDistanceRules)
        {
            var parts = new List<string>();
            foreach (var pair in typeCounts)
            {
                parts.Add($"단계{pair.Key}(≤링{distanceTiers[pair.Key].maxRing}): {pair.Value}칸");
            }
            detail = $" [시작 칸 ({startCellX},{startCellZ}) / {string.Join(", ", parts)}]";
        }
        Debug.Log($"Successfully placed {gridSizeN * gridSizeN} chunks.{detail}");
    }

    /// <summary>
    /// 링 거리에 맞는 첫 단계. 어느 단계에도 맞지 않으면 마지막 단계 사용.
    /// </summary>
    private int GetTierIndex(int ring)
    {
        for (int i = 0; i < distanceTiers.Count; i++)
        {
            if (distanceTiers[i] != null && ring <= distanceTiers[i].maxRing) return i;
        }
        return distanceTiers.Count - 1;
    }

    /// <summary>
    /// 가중치 랜덤 선택. avoidSameNeighbor면 이웃과 같은 프리팹을 제외하고 고르며,
    /// 제외하면 남는 후보가 없을 때만 이웃과 같은 프리팹을 허용합니다.
    /// </summary>
    private GameObject Pick(CandidatePool pool, System.Random rng, GameObject left, GameObject down)
    {
        float total = 0f;
        if (avoidSameNeighbor)
        {
            for (int i = 0; i < pool.prefabs.Count; i++)
            {
                if (pool.prefabs[i] != left && pool.prefabs[i] != down) total += pool.weights[i];
            }
        }

        bool filter = avoidSameNeighbor && total > 0f;
        if (!filter) total = pool.totalWeight;

        double roll = rng.NextDouble() * total;
        for (int i = 0; i < pool.prefabs.Count; i++)
        {
            if (filter && (pool.prefabs[i] == left || pool.prefabs[i] == down)) continue;
            roll -= pool.weights[i];
            if (roll < 0) return pool.prefabs[i];
        }

        // 부동소수점 오차 대비: 조건에 맞는 마지막 후보
        for (int i = pool.prefabs.Count - 1; i >= 0; i--)
        {
            if (!filter || (pool.prefabs[i] != left && pool.prefabs[i] != down)) return pool.prefabs[i];
        }
        return pool.prefabs[0];
    }

    // ───────────────────────── 스포너 배치 ─────────────────────────

    private int GetSpawnerTierIndex(int ring)
    {
        for (int i = 0; i < spawnerTiers.Count; i++)
        {
            if (spawnerTiers[i] != null && ring <= spawnerTiers[i].maxRing) return i;
        }
        return spawnerTiers.Count - 1;
    }

    private void PlaceSpawners()
    {
        if (spawnerPrefab == null)
        {
            EditorUtility.DisplayDialog("Chunk Grid Placer", "Spawner Prefab을 지정해 주세요.", "OK");
            return;
        }
        if (spawnerPrefab.GetComponentInChildren<EnemySpawner>(true) == null)
        {
            EditorUtility.DisplayDialog("Chunk Grid Placer", "Spawner Prefab에 EnemySpawner 컴포넌트가 없습니다.", "OK");
            return;
        }
        if (spawnerTiers == null || spawnerTiers.Count == 0)
        {
            Debug.LogError("[ChunkGridPlacer] Spawner Tier가 없습니다.");
            return;
        }

        GameObject[] chunks = GameObject.FindGameObjectsWithTag(chunkRootTag);
        if (chunks.Length == 0)
        {
            EditorUtility.DisplayDialog("Chunk Grid Placer", $"'{chunkRootTag}' 태그의 청크가 씬에 없습니다. 먼저 Place Chunks를 실행하세요.", "OK");
            return;
        }

        // 결과 재현을 위해 위치 순으로 정렬 (FindGameObjectsWithTag 순서는 보장되지 않음)
        System.Array.Sort(chunks, (a, b) =>
        {
            Vector3 pa = a.transform.position, pb = b.transform.position;
            int cx = pa.x.CompareTo(pb.x);
            return cx != 0 ? cx : pa.z.CompareTo(pb.z);
        });

        // 시작 지점에 가장 가까운 청크 = 링 0
        Vector3 startChunkPos = chunks[0].transform.position;
        float best = float.MaxValue;
        foreach (GameObject chunk in chunks)
        {
            Vector3 d = chunk.transform.position - startWorldPosition;
            d.y = 0f;
            if (d.sqrMagnitude < best)
            {
                best = d.sqrMagnitude;
                startChunkPos = chunk.transform.position;
            }
        }

        ClearAutoSpawners();
        Transform parent = GetOrCreateSpawnerParent();

        var rng = new System.Random(spawnerSeed);
        var placedPositions = new List<Vector3>();
        int chunksWithoutSockets = 0;
        int shortfall = 0;
        var socketBuffer = new List<SpawnSocket>();

        foreach (GameObject chunk in chunks)
        {
            Vector3 offset = chunk.transform.position - startChunkPos;
            int ring = Mathf.Max(Mathf.RoundToInt(Mathf.Abs(offset.x) / chunkSize), Mathf.RoundToInt(Mathf.Abs(offset.z) / chunkSize));
            SpawnerTier tier = spawnerTiers[GetSpawnerTierIndex(ring)];
            if (tier == null) continue;

            int min = Mathf.Max(0, Mathf.Min(tier.perChunk.x, tier.perChunk.y));
            int max = Mathf.Max(tier.perChunk.x, tier.perChunk.y);
            int want = rng.Next(min, max + 1);
            if (want <= 0) continue;

            socketBuffer.Clear();
            chunk.GetComponentsInChildren(true, socketBuffer);
            if (socketBuffer.Count == 0)
            {
                chunksWithoutSockets++;
                continue;
            }

            // 소켓 순서 섞기 (Fisher-Yates)
            for (int i = socketBuffer.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (socketBuffer[i], socketBuffer[j]) = (socketBuffer[j], socketBuffer[i]);
            }

            int placedHere = 0;
            foreach (SpawnSocket socket in socketBuffer)
            {
                if (placedHere >= want) break;

                Vector3 position = socket.transform.position;
                if (IsTooCloseToOtherSpawners(placedPositions, position)) continue;

                SpawnTotemData totem = (tier.totems != null && tier.totems.Count > 0)
                    ? tier.totems[rng.Next(tier.totems.Count)]
                    : null;
                CreateSpawner(parent, position, Quaternion.Euler(0f, rng.Next(4) * 90f, 0f), totem, placedPositions.Count);
                placedPositions.Add(position);
                placedHere++;
            }
            shortfall += want - placedHere;
        }

        Debug.Log($"[ChunkGridPlacer] 스포너 {placedPositions.Count}개 배치 → '{spawnerParentName}'");
        if (placedPositions.Count == 0)
        {
            // 원인 진단: 어느 단계에서 걸러졌는지 보여줌
            int chunksWithSockets = 0, zeroByRule = 0, maxRing = 0;
            foreach (GameObject chunk in chunks)
            {
                if (chunk.GetComponentInChildren<SpawnSocket>(true) != null) chunksWithSockets++;
                Vector3 offset = chunk.transform.position - startChunkPos;
                int ring = Mathf.Max(Mathf.RoundToInt(Mathf.Abs(offset.x) / chunkSize), Mathf.RoundToInt(Mathf.Abs(offset.z) / chunkSize));
                maxRing = Mathf.Max(maxRing, ring);
                SpawnerTier tier = spawnerTiers[GetSpawnerTierIndex(ring)];
                if (tier == null || Mathf.Max(tier.perChunk.x, tier.perChunk.y) <= 0) zeroByRule++;
            }
            EditorUtility.DisplayDialog("Chunk Grid Placer",
                "스포너를 하나도 배치하지 못했습니다.\n\n" +
                $"- 씬의 청크: {chunks.Length}개\n" +
                $"- SpawnSocket이 있는 청크: {chunksWithSockets}개\n" +
                $"- 규칙상 스포너 0개인 청크: {zeroByRule}개\n" +
                $"- 가장 먼 링: {maxRing} (Chunk Size {chunkSize} 기준)\n\n" +
                "소켓 있는 청크가 0개면: 씬의 청크가 소켓 기능 이전 프리팹입니다. Use Distance Rules를 켜고(또는 Generated/Open·Normal·Dense를 목록에 넣고) Place Chunks를 다시 하세요.\n" +
                "규칙상 0개인 청크가 대부분이면: Spawner Tiers의 Per Chunk 값이나 Chunk Size/Start World Position을 확인하세요.",
                "OK");
        }
        if (chunksWithoutSockets > 0)
        {
            Debug.LogWarning($"[ChunkGridPlacer] SpawnSocket이 없는 청크 {chunksWithoutSockets}개는 건너뛰었습니다. (소켓 기능 이전에 생성된 청크 — Cube Chunk Generator로 다시 생성하세요)");
        }
        if (shortfall > 0)
        {
            Debug.Log($"[ChunkGridPlacer] 최소 거리/소켓 부족으로 {shortfall}개는 배치하지 못했습니다.");
        }
    }

    private bool IsTooCloseToOtherSpawners(List<Vector3> placed, Vector3 position)
    {
        float minSqr = spawnerMinDistance * spawnerMinDistance;
        for (int i = 0; i < placed.Count; i++)
        {
            Vector3 d = placed[i] - position;
            d.y = 0f;
            if (d.sqrMagnitude < minSqr) return true;
        }
        return false;
    }

    private void CreateSpawner(Transform parent, Vector3 position, Quaternion rotation, SpawnTotemData totem, int index)
    {
        var spawner = (GameObject)PrefabUtility.InstantiatePrefab(spawnerPrefab, parent);
        Undo.RegisterCreatedObjectUndo(spawner, "Place Spawner");
        spawner.name = $"{spawnerPrefab.name} ({index})";
        spawner.transform.SetPositionAndRotation(position, rotation);

        if (totem != null)
        {
            EnemySpawner component = spawner.GetComponentInChildren<EnemySpawner>(true);
            var so = new SerializedObject(component);
            SerializedProperty prop = so.FindProperty("totemData");
            if (prop != null)
            {
                prop.objectReferenceValue = totem;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
        }
    }

    private Transform GetOrCreateSpawnerParent()
    {
        GameObject existing = GameObject.Find(spawnerParentName);
        if (existing != null) return existing.transform;

        var go = new GameObject(spawnerParentName);
        Undo.RegisterCreatedObjectUndo(go, "Create Spawner Parent");
        return go.transform;
    }

    private void ClearAutoSpawners()
    {
        GameObject parent = GameObject.Find(spawnerParentName);
        if (parent == null) return;

        int count = parent.transform.childCount;
        for (int i = count - 1; i >= 0; i--)
        {
            Undo.DestroyObjectImmediate(parent.transform.GetChild(i).gameObject);
        }
        if (count > 0) Debug.Log($"[ChunkGridPlacer] 자동 배치 스포너 {count}개 제거");
    }

    private void DeleteManualSpawners()
    {
        GameObject autoParent = GameObject.Find(spawnerParentName);
        var targets = new List<GameObject>();
        foreach (EnemySpawner spawner in Object.FindObjectsByType<EnemySpawner>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (autoParent != null && spawner.transform.IsChildOf(autoParent.transform)) continue;
            // 스포너 프리팹 인스턴스의 루트 (청크 같은 다른 프리팹 안에 들어 있는 것은 삭제할 수 없으므로 제외)
            GameObject root = PrefabUtility.GetNearestPrefabInstanceRoot(spawner.gameObject);
            if (root == null) root = spawner.gameObject;
            Transform rootParent = root.transform.parent;
            if (rootParent != null && PrefabUtility.IsPartOfPrefabInstance(rootParent.gameObject)) continue;
            if (!targets.Contains(root)) targets.Add(root);
        }

        if (targets.Count == 0)
        {
            EditorUtility.DisplayDialog("Chunk Grid Placer", "수동 배치된 스포너가 없습니다.", "OK");
            return;
        }
        if (!EditorUtility.DisplayDialog("Chunk Grid Placer", $"자동 배치('{spawnerParentName}') 외의 스포너 {targets.Count}개를 삭제합니다. (Ctrl+Z로 되돌릴 수 있음)", "삭제", "취소"))
        {
            return;
        }

        foreach (GameObject target in targets)
        {
            if (target != null) Undo.DestroyObjectImmediate(target);
        }
        Debug.Log($"[ChunkGridPlacer] 수동 배치 스포너 {targets.Count}개 삭제");
    }

    private void ClearChunksByTag()
    {
        GameObject[] existingChunks = GameObject.FindGameObjectsWithTag(chunkRootTag);
        if (existingChunks.Length == 0)
        {
            Debug.Log($"No chunks with tag '{chunkRootTag}' found to clear.");
            return;
        }

        foreach (GameObject chunk in existingChunks)
        {
            Undo.DestroyObjectImmediate(chunk); // Undo 시스템에 등록하여 실행 취소 가능하게 함
        }
        Debug.Log($"Cleared {existingChunks.Length} chunks with tag '{chunkRootTag}'.");
    }
}
