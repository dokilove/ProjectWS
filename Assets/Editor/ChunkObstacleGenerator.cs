using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 템플릿 청크(바닥/NavMesh 바닥/RenderGroup 구조)를 기반으로,
/// 크기·회전이 랜덤인 큐브 장애물이 겹치지 않게 배치된 청크 프리팹을 여러 개 생성합니다.
///
/// - 큐브는 템플릿의 RenderGroup/Walls 첫 번째 자식(벽)을 복제해 만들므로 머티리얼, 레이어(Obstacle), 콜라이더, Static 설정이 동일합니다.
/// - 각 장애물은 회전을 고려한 바닥 외접원 + 최소 간격으로 겹침을 검사해 차량/적이 지나갈 통로를 보장합니다.
/// - 청크 가장자리 여백을 두어 이웃 청크와의 경계가 막히지 않게 합니다.
/// - 통로 보장: 청크 중앙을 가로지르는 십자 통로를 비워 네 변이 항상 서로 이어지게 합니다 (90도 회전해도 동일).
/// - 청크 종류(Profile)별로 밀도/크기를 다르게 해서 종류별 하위 폴더에 생성합니다. (ChunkGridPlacer의 거리별 규칙에서 사용)
/// - 같은 시드로 다시 생성하면 같은 결과가 나옵니다.
/// 생성 후에는 씬의 NavMeshSurface를 다시 Bake 해야 합니다.
/// </summary>
public class ChunkObstacleGenerator : EditorWindow
{
    private const string DefaultTemplatePath = "Assets/Prefabs/Ground/Chunk_0_0.prefab";

    /// <summary>
    /// 청크 종류별 생성 설정 (예: Open = 전투용 넓은 공간, Dense = 빽빽한 장애 구간)
    /// </summary>
    [System.Serializable]
    public class ChunkProfile
    {
        public string name = "Normal";
        public bool enabled = true;
        [Tooltip("이 종류로 만들 청크 개수")]
        public int count = 10;
        public Vector2Int obstacleCountRange = new Vector2Int(6, 12);
        public Vector2 widthRange = new Vector2(2f, 10f);   // 로컬 X 크기
        public Vector2 depthRange = new Vector2(2f, 10f);   // 로컬 Z 크기
        public Vector2 heightRange = new Vector2(1.5f, 4f);
        [Tooltip("장애물 사이 최소 통로 폭")]
        public float minGap = 4f;
        [Tooltip("청크 중앙에 비워 둘 반경 (0이면 사용 안 함)")]
        public float centerClearRadius = 0f;
        [Tooltip("스포너를 놓을 수 있는 자리(SpawnSocket) 개수")]
        public int spawnSocketCount = 2;
    }

    [SerializeField] private GameObject templatePrefab;
    [SerializeField] private string outputFolder = "Assets/Prefabs/Ground/Generated";
    [SerializeField] private string namePrefix = "Chunk_";
    [SerializeField] private int startIndex = 1;
    [SerializeField] private int seed = 12345;

    [SerializeField] private float chunkSize = 80f;
    [SerializeField] private float rotationStep = 0f;                     // 0 = 자유 회전, 예: 15, 45, 90
    [SerializeField] private float edgeMargin = 6f;                       // 청크 가장자리에서 비워 둘 거리
    [SerializeField] private int maxAttemptsPerObstacle = 100;

    [SerializeField] private bool guaranteeCorridors = true;
    [SerializeField] private float corridorWidth = 10f;

    [SerializeField] private float socketClearRadius = 3f;               // 소켓 주변 비움 반경 (스포너 크기 + 여유)
    [SerializeField] private float socketMinDistance = 15f;              // 소켓끼리 최소 거리

    [SerializeField] private List<ChunkProfile> profiles = CreateDefaultProfiles();

    private Vector2 scroll;
    private SerializedObject serializedWindow;

    [MenuItem("Tools/Chunk/Random Cube Chunk Generator")]
    public static void ShowWindow()
    {
        GetWindow<ChunkObstacleGenerator>("Cube Chunk Generator");
    }

    private static List<ChunkProfile> CreateDefaultProfiles()
    {
        return new List<ChunkProfile>
        {
            new ChunkProfile
            {
                name = "Open", count = 6,
                obstacleCountRange = new Vector2Int(2, 5),
                widthRange = new Vector2(2f, 6f), depthRange = new Vector2(2f, 6f), heightRange = new Vector2(1.5f, 3f),
                minGap = 6f, centerClearRadius = 18f, spawnSocketCount = 2
            },
            new ChunkProfile
            {
                name = "Normal", count = 10,
                obstacleCountRange = new Vector2Int(6, 12),
                widthRange = new Vector2(2f, 10f), depthRange = new Vector2(2f, 10f), heightRange = new Vector2(1.5f, 4f),
                minGap = 4f, centerClearRadius = 0f, spawnSocketCount = 3
            },
            new ChunkProfile
            {
                name = "Dense", count = 6,
                obstacleCountRange = new Vector2Int(16, 26),
                widthRange = new Vector2(2f, 6f), depthRange = new Vector2(2f, 6f), heightRange = new Vector2(1.5f, 4.5f),
                minGap = 3.5f, centerClearRadius = 0f, spawnSocketCount = 3
            },
        };
    }

    private void OnEnable()
    {
        if (templatePrefab == null)
        {
            templatePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(DefaultTemplatePath);
        }
        if (profiles == null || profiles.Count == 0)
        {
            profiles = CreateDefaultProfiles();
        }
    }

    private void OnGUI()
    {
        scroll = EditorGUILayout.BeginScrollView(scroll);

        EditorGUILayout.LabelField("Output", EditorStyles.boldLabel);
        templatePrefab = (GameObject)EditorGUILayout.ObjectField("Template Prefab", templatePrefab, typeof(GameObject), false);
        outputFolder = EditorGUILayout.TextField(new GUIContent("Output Folder", "종류별로 하위 폴더(Output Folder/종류 이름)에 저장됩니다"), outputFolder);
        namePrefix = EditorGUILayout.TextField(new GUIContent("Name Prefix", "파일 이름: Prefix + 종류 + _번호"), namePrefix);
        startIndex = EditorGUILayout.IntField("Start Index", startIndex);
        using (new EditorGUILayout.HorizontalScope())
        {
            seed = EditorGUILayout.IntField("Seed", seed);
            if (GUILayout.Button("Random", GUILayout.Width(70)))
            {
                seed = System.Environment.TickCount;
            }
        }

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Common", EditorStyles.boldLabel);
        chunkSize = EditorGUILayout.FloatField("Chunk Size", chunkSize);
        rotationStep = EditorGUILayout.FloatField(new GUIContent("Rotation Step", "0이면 자유 회전, 예: 15 / 45 / 90도 단위로 스냅"), rotationStep);
        edgeMargin = EditorGUILayout.FloatField(new GUIContent("Edge Margin", "청크 가장자리에서 비워 둘 거리 (이웃 청크와의 통로)"), edgeMargin);
        maxAttemptsPerObstacle = Mathf.Max(1, EditorGUILayout.IntField("Max Attempts / Obstacle", maxAttemptsPerObstacle));

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Corridor Rule (통로 보장)", EditorStyles.boldLabel);
        guaranteeCorridors = EditorGUILayout.Toggle(new GUIContent("Guarantee Corridors", "청크 중앙을 지나는 십자 통로를 비워, 네 변의 중앙이 항상 서로 이어지게 합니다"), guaranteeCorridors);
        using (new EditorGUI.DisabledScope(!guaranteeCorridors))
        {
            corridorWidth = Mathf.Max(0f, EditorGUILayout.FloatField(new GUIContent("Corridor Width", "통로 폭 (차량 폭보다 넉넉하게)"), corridorWidth));
        }

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Spawn Sockets (스포너 자리)", EditorStyles.boldLabel);
        socketClearRadius = Mathf.Max(0.5f, EditorGUILayout.FloatField(new GUIContent("Socket Clear Radius", "소켓 주변에 장애물이 없도록 비울 반경 (스포너 크기 + 여유)"), socketClearRadius));
        socketMinDistance = Mathf.Max(0f, EditorGUILayout.FloatField(new GUIContent("Socket Min Distance", "같은 청크 안 소켓끼리 최소 거리"), socketMinDistance));
        EditorGUILayout.HelpBox("소켓 개수는 Profile별 Spawn Socket Count로 정합니다. 소켓은 통로와 장애물을 피해 놓입니다.", MessageType.None);

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Chunk Profiles (종류별 밀도)", EditorStyles.boldLabel);
        if (serializedWindow == null) serializedWindow = new SerializedObject(this);
        serializedWindow.Update();
        EditorGUILayout.PropertyField(serializedWindow.FindProperty(nameof(profiles)), true);
        serializedWindow.ApplyModifiedProperties();
        if (GUILayout.Button("Reset Profiles to Default"))
        {
            Undo.RecordObject(this, "Reset Chunk Profiles");
            profiles = CreateDefaultProfiles();
            serializedWindow.Update();
        }

        EditorGUILayout.Space();
        EditorGUILayout.HelpBox("생성 후 Chunk Grid Placer로 배치한 다음, NavMeshSurface를 다시 Bake 해야 적이 새 장애물을 피해 다닙니다.", MessageType.Info);

        if (GUILayout.Button("Generate Chunk Prefabs", GUILayout.Height(30)))
        {
            Generate();
        }

        EditorGUILayout.EndScrollView();
    }

    private void Generate()
    {
        if (templatePrefab == null)
        {
            EditorUtility.DisplayDialog("Cube Chunk Generator", "Template Prefab을 지정해 주세요.", "OK");
            return;
        }

        if (!outputFolder.StartsWith("Assets"))
        {
            EditorUtility.DisplayDialog("Cube Chunk Generator", "Output Folder는 Assets/ 아래여야 합니다.", "OK");
            return;
        }

        // 생성 목록 (종류, 번호)
        var jobs = new List<(int profileIndex, int index)>();
        var usedNames = new HashSet<string>();
        for (int p = 0; p < profiles.Count; p++)
        {
            ChunkProfile profile = profiles[p];
            if (profile == null || !profile.enabled || profile.count <= 0) continue;
            if (string.IsNullOrWhiteSpace(profile.name) || profile.name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                EditorUtility.DisplayDialog("Cube Chunk Generator", $"{p}번 Profile 이름이 비어 있거나 파일 이름으로 쓸 수 없습니다.", "OK");
                return;
            }
            if (!usedNames.Add(profile.name))
            {
                EditorUtility.DisplayDialog("Cube Chunk Generator", $"Profile 이름 '{profile.name}'이(가) 중복됩니다.", "OK");
                return;
            }
            for (int i = startIndex; i < startIndex + profile.count; i++)
            {
                jobs.Add((p, i));
            }
        }

        if (jobs.Count == 0)
        {
            EditorUtility.DisplayDialog("Cube Chunk Generator", "생성할 Profile이 없습니다. (enabled / count 확인)", "OK");
            return;
        }

        // 덮어쓸 파일이 있으면 확인
        int existing = 0;
        foreach (var job in jobs)
        {
            if (File.Exists(GetPrefabPath(profiles[job.profileIndex], job.index))) existing++;
        }
        if (existing > 0 &&
            !EditorUtility.DisplayDialog("Cube Chunk Generator", $"이미 존재하는 프리팹 {existing}개를 덮어씁니다. 계속할까요?", "덮어쓰기", "취소"))
        {
            return;
        }

        int created = 0;
        int totalPlaced = 0;
        int underfilled = 0;
        try
        {
            for (int j = 0; j < jobs.Count; j++)
            {
                ChunkProfile profile = profiles[jobs[j].profileIndex];
                int index = jobs[j].index;
                EnsureFolder(GetProfileFolder(profile));
                EditorUtility.DisplayProgressBar("Cube Chunk Generator", GetPrefabName(profile, index), (float)j / jobs.Count);

                // 종류마다 다른 난수열 (같은 시드 + 같은 설정이면 같은 결과)
                int chunkSeed = unchecked(seed + index * 7919 + StableHash(profile.name) * 104729);
                int placed = GenerateOne(profile, index, chunkSeed, out int target);
                totalPlaced += placed;
                if (placed < target) underfilled++;
                created++;
            }
        }
        finally
        {
            EditorUtility.ClearProgressBar();
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }

        Debug.Log($"[ChunkObstacleGenerator] {created}개 청크 생성 완료 (장애물 총 {totalPlaced}개) → {outputFolder}/<종류>");
        if (underfilled > 0)
        {
            Debug.LogWarning($"[ChunkObstacleGenerator] {underfilled}개 청크는 공간이 부족해 목표 장애물 수를 다 채우지 못했습니다. (Min Gap / 통로 폭 / 크기 범위를 줄여 보세요)");
        }
    }

    private string GetProfileFolder(ChunkProfile profile) => $"{outputFolder}/{profile.name}";

    private string GetPrefabName(ChunkProfile profile, int index) => $"{namePrefix}{profile.name}_{index}";

    private string GetPrefabPath(ChunkProfile profile, int index) => $"{GetProfileFolder(profile)}/{GetPrefabName(profile, index)}.prefab";

    /// <summary>
    /// string.GetHashCode는 실행마다 달라질 수 있으므로 시드용 고정 해시 사용
    /// </summary>
    private static int StableHash(string text)
    {
        unchecked
        {
            int hash = 23;
            foreach (char c in text) hash = hash * 31 + c;
            return hash;
        }
    }

    private int GenerateOne(ChunkProfile profile, int index, int chunkSeed, out int targetCount)
    {
        targetCount = 0;

        // 프리팹 연결 없는 복사본으로 만들어야 템플릿의 기존 벽을 삭제할 수 있음
        GameObject instance = Instantiate(templatePrefab);
        instance.name = GetPrefabName(profile, index);
        int placed = 0;

        try
        {
            Transform renderGroup = instance.transform.Find("RenderGroup");
            if (renderGroup == null)
            {
                Debug.LogError($"[ChunkObstacleGenerator] 템플릿에 'RenderGroup'이 없습니다: {templatePrefab.name}");
                return 0;
            }

            Transform walls = renderGroup.Find("Walls");
            if (walls == null)
            {
                walls = new GameObject("Walls").transform;
                walls.SetParent(renderGroup, false);
                walls.gameObject.layer = renderGroup.gameObject.layer;
            }

            // 첫 번째 기존 벽을 큐브 원본으로 사용 (머티리얼/레이어/콜라이더/Static 유지)
            GameObject obstacleSource = walls.childCount > 0 ? walls.GetChild(0).gameObject : null;
            if (obstacleSource == null)
            {
                obstacleSource = CreateFallbackCube(walls.gameObject.layer);
            }
            obstacleSource.SetActive(false); // 원본은 복제 후 삭제

            // 기존 벽 제거 (원본은 마지막에 삭제)
            for (int c = walls.childCount - 1; c >= 0; c--)
            {
                GameObject child = walls.GetChild(c).gameObject;
                if (child != obstacleSource)
                {
                    DestroyImmediate(child);
                }
            }

            var rng = new System.Random(chunkSeed);
            List<PlacedObstacle> obstacles = PlaceObstacles(profile, walls, obstacleSource, rng, out targetCount);
            placed = obstacles.Count;

            DestroyImmediate(obstacleSource);

            // 템플릿에 이미 소켓이 있었다면 제거 후 새로 배치
            Transform oldSockets = instance.transform.Find(SocketGroupName);
            if (oldSockets != null) DestroyImmediate(oldSockets.gameObject);
            int sockets = PlaceSpawnSockets(profile, instance.transform, obstacles, rng);
            if (sockets < profile.spawnSocketCount)
            {
                Debug.LogWarning($"[ChunkObstacleGenerator] {instance.name}: 스포너 소켓 {profile.spawnSocketCount}개 중 {sockets}개만 배치했습니다. (빈 공간 부족)");
            }

            TrySetTag(instance, "Chunk_Root");
            PrefabUtility.SaveAsPrefabAsset(instance, GetPrefabPath(profile, index));
        }
        finally
        {
            DestroyImmediate(instance);
        }

        return placed;
    }

    private struct PlacedObstacle
    {
        public Vector2 center;
        public float radius; // 회전을 고려한 바닥 외접원 반지름
    }

    private const string SocketGroupName = "SpawnSockets";

    /// <summary>
    /// 장애물·통로·가장자리를 피한 빈 자리에 SpawnSocket을 배치합니다.
    /// </summary>
    private int PlaceSpawnSockets(ChunkProfile profile, Transform chunkRoot, List<PlacedObstacle> obstacles, System.Random rng)
    {
        if (profile.spawnSocketCount <= 0) return 0;

        var group = new GameObject(SocketGroupName).transform;
        group.SetParent(chunkRoot, false);

        float half = chunkSize * 0.5f;
        float limit = half - edgeMargin - socketClearRadius;
        if (limit <= 0f) return 0;

        var sockets = new List<Vector2>(profile.spawnSocketCount);
        int maxAttempts = maxAttemptsPerObstacle * 2;

        for (int n = 0; n < profile.spawnSocketCount; n++)
        {
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                Vector2 center = new Vector2(Range(rng, -limit, limit), Range(rng, -limit, limit));

                if (BlocksCorridor(center, socketClearRadius)) continue;
                // 장애물 외접원과 겹치지 않게 (여유 1m)
                if (Overlaps(obstacles, center, socketClearRadius, 1f)) continue;

                bool tooClose = false;
                for (int i = 0; i < sockets.Count; i++)
                {
                    if ((sockets[i] - center).sqrMagnitude < socketMinDistance * socketMinDistance)
                    {
                        tooClose = true;
                        break;
                    }
                }
                if (tooClose) continue;

                sockets.Add(center);
                var socketGO = new GameObject($"SpawnSocket ({sockets.Count - 1})");
                socketGO.transform.SetParent(group, false);
                socketGO.transform.localPosition = new Vector3(center.x, 0f, center.y);
                socketGO.AddComponent<SpawnSocket>().clearRadius = socketClearRadius;
                break;
            }
        }

        return sockets.Count;
    }

    private List<PlacedObstacle> PlaceObstacles(ChunkProfile profile, Transform parent, GameObject source, System.Random rng, out int targetCount)
    {
        float half = chunkSize * 0.5f;
        int minCount = Mathf.Max(0, Mathf.Min(profile.obstacleCountRange.x, profile.obstacleCountRange.y));
        int maxCount = Mathf.Max(profile.obstacleCountRange.x, profile.obstacleCountRange.y);
        targetCount = rng.Next(minCount, maxCount + 1);

        var placed = new List<PlacedObstacle>(targetCount);

        for (int n = 0; n < targetCount; n++)
        {
            for (int attempt = 0; attempt < maxAttemptsPerObstacle; attempt++)
            {
                float width = Range(rng, profile.widthRange);
                float depth = Range(rng, profile.depthRange);
                float height = Range(rng, profile.heightRange);
                float yaw = Range(rng, 0f, 360f);
                if (rotationStep > 0f)
                {
                    yaw = Mathf.Round(yaw / rotationStep) * rotationStep;
                }

                // 회전과 무관하게 안전한 외접원 반지름
                float radius = 0.5f * Mathf.Sqrt(width * width + depth * depth);
                float limit = half - edgeMargin - radius;
                if (limit <= 0f) continue; // 이 크기로는 청크 안에 들어가지 않음

                Vector2 center = new Vector2(Range(rng, -limit, limit), Range(rng, -limit, limit));

                if (profile.centerClearRadius > 0f && center.magnitude < profile.centerClearRadius + radius) continue;
                if (BlocksCorridor(center, radius)) continue;
                if (Overlaps(placed, center, radius, profile.minGap)) continue;

                placed.Add(new PlacedObstacle { center = center, radius = radius });
                CreateObstacle(parent, source, placed.Count - 1, center, width, depth, height, yaw);
                break;
            }
        }

        return placed;
    }

    /// <summary>
    /// 십자 통로(X축 띠 |z| &lt; w/2, Z축 띠 |x| &lt; w/2)를 침범하는지 검사
    /// </summary>
    private bool BlocksCorridor(Vector2 center, float radius)
    {
        if (!guaranteeCorridors || corridorWidth <= 0f) return false;
        float halfWidth = corridorWidth * 0.5f + radius;
        return Mathf.Abs(center.x) < halfWidth || Mathf.Abs(center.y) < halfWidth;
    }

    private static bool Overlaps(List<PlacedObstacle> placed, Vector2 center, float radius, float minGap)
    {
        for (int i = 0; i < placed.Count; i++)
        {
            float required = placed[i].radius + radius + minGap;
            if ((placed[i].center - center).sqrMagnitude < required * required)
            {
                return true;
            }
        }
        return false;
    }

    private static void CreateObstacle(Transform parent, GameObject source, int index, Vector2 center, float width, float depth, float height, float yaw)
    {
        GameObject obstacle = Instantiate(source, parent);
        obstacle.name = $"Obstacle ({index})";
        obstacle.SetActive(true);

        // 바닥(y=0) 위에 올려 놓기: 큐브 메시 중심 기준이므로 높이의 절반만큼 올림
        obstacle.transform.localPosition = new Vector3(center.x, height * 0.5f, center.y);
        obstacle.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
        obstacle.transform.localScale = new Vector3(width, height, depth);
    }

    private static GameObject CreateFallbackCube(int layer)
    {
        GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cube.layer = LayerMask.NameToLayer("Obstacle") >= 0 ? LayerMask.NameToLayer("Obstacle") : layer;
        GameObjectUtility.SetStaticEditorFlags(cube, (StaticEditorFlags)~0);
        return cube;
    }

    private static void TrySetTag(GameObject go, string tag)
    {
        try
        {
            go.tag = tag;
        }
        catch (UnityException)
        {
            // 태그가 정의되지 않은 프로젝트에서는 무시 (ChunkGridPlacer가 배치 시 태그를 지정)
        }
    }

    private static void EnsureFolder(string folder)
    {
        if (AssetDatabase.IsValidFolder(folder)) return;

        string[] parts = folder.Split('/');
        string current = parts[0];
        for (int i = 1; i < parts.Length; i++)
        {
            string next = $"{current}/{parts[i]}";
            if (!AssetDatabase.IsValidFolder(next))
            {
                AssetDatabase.CreateFolder(current, parts[i]);
            }
            current = next;
        }
    }

    private static float Range(System.Random rng, Vector2 range) => Range(rng, Mathf.Min(range.x, range.y), Mathf.Max(range.x, range.y));

    private static float Range(System.Random rng, float min, float max) => min + (float)rng.NextDouble() * (max - min);
}
