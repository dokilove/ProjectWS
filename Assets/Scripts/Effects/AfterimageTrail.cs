using System.Collections.Generic;
using ProjectWS.Utility;
using UnityEngine;

/// <summary>
/// 불릿 타임 중 캐릭터가 움직이면 일정 간격으로 현재 포즈를 복사한 반투명 잔상을 남깁니다. (산데비스탄 스타일)
/// - SkinnedMeshRenderer.BakeMesh로 그 순간의 포즈를 메시로 굽고, 가산 블렌딩 단색으로 그림
/// - 잔상마다 색상(Hue)이 조금씩 바뀌어 무지개빛 띠처럼 보임
/// - 불릿 타임(timeScale 감소)과 무관하게 실제 시간 기준으로 생성/소멸
/// - 메시/오브젝트는 풀링해서 재사용
/// Unit이 자동으로 추가합니다.
/// </summary>
[DisallowMultipleComponent]
public class AfterimageTrail : MonoBehaviour
{
    [Tooltip("불릿 타임 중에만 잔상 생성 (끄면 항상 생성 — 테스트용)")]
    [SerializeField] private bool onlyDuringBulletTime = true;

    [Tooltip("잔상 생성 간격 (실제 시간, 초)")]
    [SerializeField] private float spawnInterval = 0.05f;

    [Tooltip("이 거리 이상 움직였을 때만 새 잔상 생성 (제자리에서 겹쳐 쌓이지 않게)")]
    [SerializeField] private float minMoveDistance = 0.12f;

    [Tooltip("잔상이 사라지기까지 걸리는 시간 (실제 시간, 초)")]
    [SerializeField] private float lifetime = 0.45f;

    [Tooltip("잔상 시작 불투명도")]
    [Range(0f, 1f)]
    [SerializeField] private float startAlpha = 0.55f;

    [Tooltip("잔상 색 순환: 시작 Hue / 한 잔상마다 Hue 변화량")]
    [Range(0f, 1f)]
    [SerializeField] private float startHue = 0.33f; // 연두
    [SerializeField] private float hueStepPerGhost = 0.07f;
    [Range(0f, 1f)]
    [SerializeField] private float saturation = 0.85f;

    [Tooltip("동시에 존재할 수 있는 최대 잔상 수")]
    [SerializeField] private int maxGhosts = 16;

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");

    private class GhostPart
    {
        public GameObject go;
        public MeshFilter filter;
        public MeshRenderer renderer;
        public Mesh mesh;
    }

    private class Ghost
    {
        public GameObject root;
        public readonly List<GhostPart> parts = new List<GhostPart>();
        public float spawnTime;
        public Color color;
    }

    private SkinnedMeshRenderer[] sources;
    private readonly List<Ghost> active = new List<Ghost>();
    private readonly Stack<Ghost> pool = new Stack<Ghost>();
    private MaterialPropertyBlock block;
    private Transform ghostContainer;
    private float nextSpawnTime;
    private Vector3 lastSpawnPosition;
    private float currentHue;

    private void Awake()
    {
        block = new MaterialPropertyBlock();
        CacheSources();
    }

    /// <summary>
    /// 잔상 원본이 될 스킨드 메시 (모델이 바뀌면 다시 호출)
    /// </summary>
    public void CacheSources()
    {
        sources = GetComponentsInChildren<SkinnedMeshRenderer>(true);
    }

    private bool ShouldEmit()
    {
        if (!onlyDuringBulletTime) return true;
        return BulletTimeManager.Instance != null && BulletTimeManager.Instance.IsBulletTimeActive;
    }

    private void LateUpdate()
    {
        float now = Time.unscaledTime;

        if (sources != null && sources.Length > 0 && ShouldEmit())
        {
            if (now >= nextSpawnTime)
            {
                Vector3 position = transform.position;
                bool moved = (position - lastSpawnPosition).sqrMagnitude >= minMoveDistance * minMoveDistance;
                if (moved || active.Count == 0)
                {
                    SpawnGhost(now);
                    lastSpawnPosition = position;
                }
                nextSpawnTime = now + spawnInterval;
            }
        }
        else
        {
            // 다음 불릿 타임 시작 시 첫 잔상이 바로 나오도록
            lastSpawnPosition = transform.position;
            currentHue = startHue;
        }

        UpdateGhosts(now);
    }

    private void SpawnGhost(float now)
    {
        // 상한 초과 시 가장 오래된 잔상부터 회수
        while (active.Count >= Mathf.Max(1, maxGhosts))
        {
            Release(active[0]);
            active.RemoveAt(0);
        }

        Ghost ghost = pool.Count > 0 ? pool.Pop() : CreateGhost();
        if (ghost == null) return;

        int partIndex = 0;
        foreach (SkinnedMeshRenderer source in sources)
        {
            if (source == null || !source.enabled || !source.gameObject.activeInHierarchy || source.sharedMesh == null) continue;

            GhostPart part = GetPart(ghost, partIndex++);
            // 현재 포즈를 메시로 굽기 (스케일 포함 → 잔상 오브젝트 스케일은 1)
            source.BakeMesh(part.mesh, true);
            part.go.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);
            part.go.transform.localScale = Vector3.one;

            EnsureGhostMaterials(part, Mathf.Max(1, part.mesh.subMeshCount));
            part.go.SetActive(true);
        }

        // 사용하지 않는 파트 숨김 (원본 렌더러가 꺼진 경우 등)
        for (int i = partIndex; i < ghost.parts.Count; i++)
        {
            ghost.parts[i].go.SetActive(false);
        }

        ghost.spawnTime = now;
        ghost.color = Color.HSVToRGB(Mathf.Repeat(currentHue, 1f), saturation, 1f);
        currentHue += hueStepPerGhost;

        ghost.root.SetActive(true);
        ApplyColor(ghost, startAlpha);
        active.Add(ghost);
    }

    /// <summary>
    /// 서브메시 수만큼 모든 슬롯에 잔상 머티리얼을 지정.
    /// 새로 추가한 MeshRenderer는 비어 있는(None) 머티리얼 슬롯을 가질 수 있는데,
    /// 슬롯 수만 비교하면 이 null 슬롯이 남아 분홍색(머티리얼 없음)으로 그려지므로 내용까지 검사합니다.
    /// </summary>
    private static void EnsureGhostMaterials(GhostPart part, int subMeshCount)
    {
        Material ghostMaterial = RuntimeMaterials.GhostAdditive;
        Material[] current = part.renderer.sharedMaterials;

        bool valid = current.Length == subMeshCount;
        for (int m = 0; valid && m < current.Length; m++)
        {
            if (current[m] != ghostMaterial) valid = false;
        }
        if (valid) return;

        var materials = new Material[subMeshCount];
        for (int m = 0; m < subMeshCount; m++) materials[m] = ghostMaterial;
        part.renderer.sharedMaterials = materials;
    }

    private void UpdateGhosts(float now)
    {
        for (int i = active.Count - 1; i >= 0; i--)
        {
            Ghost ghost = active[i];
            float t = (now - ghost.spawnTime) / Mathf.Max(0.01f, lifetime);
            if (t >= 1f)
            {
                Release(ghost);
                active.RemoveAt(i);
                continue;
            }

            float fade = 1f - t;
            ApplyColor(ghost, startAlpha * fade * fade);
        }
    }

    private void ApplyColor(Ghost ghost, float alpha)
    {
        Color c = ghost.color;
        c.a = alpha;
        block.Clear();
        block.SetColor(BaseColorId, c);
        block.SetColor(ColorId, c);
        foreach (GhostPart part in ghost.parts)
        {
            if (part.go.activeSelf) part.renderer.SetPropertyBlock(block);
        }
    }

    private Ghost CreateGhost()
    {
        if (RuntimeMaterials.GhostAdditive == null) return null;

        if (ghostContainer == null)
        {
            // 캐릭터를 따라 움직이지 않도록 월드 루트에 둠
            ghostContainer = new GameObject($"[Afterimages] {name}").transform;
        }

        var ghost = new Ghost { root = new GameObject("Ghost") };
        ghost.root.transform.SetParent(ghostContainer, false);
        ghost.root.SetActive(false);
        return ghost;
    }

    private GhostPart GetPart(Ghost ghost, int index)
    {
        while (ghost.parts.Count <= index)
        {
            var go = new GameObject("GhostPart");
            go.transform.SetParent(ghost.root.transform, false);
            var part = new GhostPart
            {
                go = go,
                filter = go.AddComponent<MeshFilter>(),
                renderer = go.AddComponent<MeshRenderer>(),
                mesh = new Mesh { name = "AfterimageMesh" }
            };
            part.mesh.MarkDynamic();
            part.filter.sharedMesh = part.mesh;
            part.renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            part.renderer.receiveShadows = false;
            part.renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            part.renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            ghost.parts.Add(part);
        }
        return ghost.parts[index];
    }

    private void Release(Ghost ghost)
    {
        if (ghost.root != null) ghost.root.SetActive(false);
        pool.Push(ghost);
    }

    private void OnDisable()
    {
        // 차량 탑승 등으로 캐릭터가 비활성화되면 남은 잔상 정리
        foreach (Ghost ghost in active) Release(ghost);
        active.Clear();
    }

    private void OnDestroy()
    {
        foreach (Ghost ghost in pool)
        {
            foreach (GhostPart part in ghost.parts)
            {
                if (part.mesh != null) Destroy(part.mesh);
            }
        }
        if (ghostContainer != null) Destroy(ghostContainer.gameObject);
    }
}
