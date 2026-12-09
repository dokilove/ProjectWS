using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 적 피격 반응 연출.
/// 1) 흰색 플래시: 잠깐 언릿 단색으로 덮었다가 원래 색으로 페이드
/// 2) 스쿼시 &amp; 스트레치: 위로 늘어났다가 눌리며 원래 크기로 튕겨 돌아옴
/// 3) 짧은 넉백: 타격 방향으로 살짝 밀려남
/// 4) 스파크 + 섬광 파티클 (사망 시 더 크게)
/// EnemyHealth.TakeDamage에서 호출되며, 프리팹에 없으면 EnemyHealth가 기본값으로 자동 추가합니다.
/// </summary>
[DisallowMultipleComponent]
public class EnemyHitFeedback : MonoBehaviour
{
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");

    [Header("Flash (흰색 번쩍임)")]
    [SerializeField] private bool enableFlash = true;
    [SerializeField] private Color flashColor = new Color(1f, 0.95f, 0.88f, 1f);
    [Tooltip("완전히 단색으로 보이는 시간 (초)")]
    [SerializeField] private float flashHoldTime = 0.06f;
    [Tooltip("단색에서 원래 색으로 돌아오는 시간 (초)")]
    [SerializeField] private float flashFadeTime = 0.14f;
    [Tooltip("비워두면 코드에서 만든 URP Unlit 머티리얼 사용")]
    [SerializeField] private Material flashMaterial;

    [Header("Squash & Stretch")]
    [SerializeField] private bool enableSquash = true;
    [Tooltip("크기 변형을 적용할 대상 (비워두면 이 오브젝트)")]
    [SerializeField] private Transform visualRoot;
    [Tooltip("최대 세로 늘어남 비율 (0.3 = 30%)")]
    [SerializeField] private float stretchAmount = 0.3f;
    [SerializeField] private float squashDuration = 0.28f;
    [Tooltip("늘어남/눌림이 바뀌는 횟수 (3 = 늘어남→눌림→늘어남)")]
    [SerializeField] private float squashBounces = 3f;

    [Header("Knockback (짧은 밀려남)")]
    [SerializeField] private float knockbackDistance = 0.35f;
    [SerializeField] private float knockbackDuration = 0.08f;

    [Header("Sparks")]
    [SerializeField] private int sparkCount = 10;
    [SerializeField] private float sparkSpeed = 9f;
    [SerializeField] private Color sparkColor = new Color(1f, 0.55f, 0.2f, 1f);
    [SerializeField] private float impactFlashSize = 1.4f;
    [SerializeField] private Color impactFlashColor = new Color(1f, 0.85f, 0.6f, 1f);
    [Tooltip("사망 시 스파크 개수/섬광 크기 배율")]
    [SerializeField] private float deathBurstMultiplier = 2.2f;

    private struct RendererEntry
    {
        public Renderer renderer;
        public Material[] originalMaterials;
        public Material[] flashMaterials;
        public Material[] originalWithOverlay; // 오버레이(실루엣 등)를 덧붙인 배열 (없으면 원본과 같음)
        public Material[] flashWithOverlay;
        public Color[] originalColors;
        public int[] colorIds; // 머티리얼별 색상 속성 (-1이면 없음)
    }

    private readonly List<RendererEntry> entries = new List<RendererEntry>();
    private MaterialPropertyBlock propertyBlock;
    private EnemyAI enemyAI;
    private Vector3 baseScale;

    private float flashElapsed = -1f;  // < 0 이면 비활성
    private bool flashMaterialsApplied;
    private Material[] overlayMaterials = System.Array.Empty<Material>();
    private bool propertyBlocksApplied;
    private float squashElapsed = -1f;

    private void Awake()
    {
        if (visualRoot == null) visualRoot = transform;
        baseScale = visualRoot.localScale;
        propertyBlock = new MaterialPropertyBlock();
        enemyAI = GetComponent<EnemyAI>();
        if (enemyAI == null) enemyAI = GetComponentInParent<EnemyAI>();
        CacheRenderers();
    }

    private void CacheRenderers()
    {
        entries.Clear();
        Material flash = flashMaterial != null ? flashMaterial : RuntimeMaterials.HitFlash;

        var renderers = GetComponentsInChildren<Renderer>(true);
        foreach (Renderer r in renderers)
        {
            // 메시 렌더러만 대상 (파티클/라인/트레일 등 제외)
            if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;

            Material[] originals = r.sharedMaterials;
            var entry = new RendererEntry
            {
                renderer = r,
                originalMaterials = originals,
                flashMaterials = new Material[originals.Length],
                originalColors = new Color[originals.Length],
                colorIds = new int[originals.Length]
            };

            for (int i = 0; i < originals.Length; i++)
            {
                entry.flashMaterials[i] = flash != null ? flash : originals[i];
                Material m = originals[i];
                if (m != null && m.HasProperty(BaseColorId))
                {
                    entry.colorIds[i] = BaseColorId;
                    entry.originalColors[i] = m.GetColor(BaseColorId);
                }
                else if (m != null && m.HasProperty(ColorId))
                {
                    entry.colorIds[i] = ColorId;
                    entry.originalColors[i] = m.GetColor(ColorId);
                }
                else
                {
                    entry.colorIds[i] = -1;
                    entry.originalColors[i] = Color.white;
                }
            }
            entry.originalWithOverlay = AppendOverlay(entry.originalMaterials, overlayMaterials);
            entry.flashWithOverlay = AppendOverlay(entry.flashMaterials, overlayMaterials);
            entries.Add(entry);
        }
    }

    /// <summary>
    /// 모든 메시 렌더러 끝에 덧붙일 머티리얼을 지정합니다. (null이면 제거)
    /// 피격 번쩍임이 머티리얼 배열을 바꿔도 오버레이가 유지되도록 이 컴포넌트가 함께 관리합니다.
    /// </summary>
    public void SetOverlayMaterial(Material overlay)
    {
        SetOverlayMaterials(overlay != null ? new[] { overlay } : null);
    }

    /// <summary>
    /// 모든 메시 렌더러 끝에 덧붙일 머티리얼 목록을 지정합니다. (null 또는 빈 배열이면 제거)
    /// </summary>
    public void SetOverlayMaterials(Material[] overlays)
    {
        if (overlays == null) overlays = System.Array.Empty<Material>();
        if (SameMaterials(overlayMaterials, overlays)) return;
        overlayMaterials = (Material[])overlays.Clone();
        Material[] overlay = overlayMaterials;

        for (int k = 0; k < entries.Count; k++)
        {
            RendererEntry e = entries[k];
            e.originalWithOverlay = AppendOverlay(e.originalMaterials, overlay);
            e.flashWithOverlay = AppendOverlay(e.flashMaterials, overlay);
            entries[k] = e;

            if (e.renderer != null)
            {
                e.renderer.sharedMaterials = flashMaterialsApplied ? e.flashWithOverlay : e.originalWithOverlay;
            }
        }
    }

    private static Material[] AppendOverlay(Material[] source, Material[] overlays)
    {
        if (overlays == null || overlays.Length == 0) return source;
        var result = new Material[source.Length + overlays.Length];
        System.Array.Copy(source, result, source.Length);
        System.Array.Copy(overlays, 0, result, source.Length, overlays.Length);
        return result;
    }

    private static bool SameMaterials(Material[] a, Material[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i]) return false;
        }
        return true;
    }

    /// <summary>
    /// 피격 연출을 재생합니다.
    /// </summary>
    /// <param name="hitDirection">타격 방향 (공격자 → 적). 0이면 방향 없음</param>
    /// <param name="isLethal">이번 피격으로 사망하는지 여부 (사망 시 파티클만 크게 재생)</param>
    public void Play(Vector3 hitDirection, bool isLethal)
    {
        hitDirection.y = 0f;
        if (hitDirection.sqrMagnitude > 0.0001f) hitDirection.Normalize();
        else hitDirection = Vector3.zero;

        // 파티클은 전역 이미터라 적이 바로 비활성화돼도 남아 있음
        float multiplier = isLethal ? deathBurstMultiplier : 1f;
        HitSparkEmitter.Play(GetHitPoint(hitDirection), hitDirection,
            Mathf.RoundToInt(sparkCount * multiplier), sparkSpeed * (isLethal ? 1.3f : 1f), sparkColor,
            impactFlashSize * (isLethal ? 1.5f : 1f), impactFlashColor);

        if (isLethal || !isActiveAndEnabled) return;

        if (enableFlash) StartFlash();
        if (enableSquash) squashElapsed = 0f;

        if (knockbackDistance > 0f && hitDirection != Vector3.zero && enemyAI != null &&
            enemyAI.CanBeStunned && !enemyAI.IsBeingPushed)
        {
            enemyAI.ApplySmoothPush(hitDirection * knockbackDistance, knockbackDuration);
        }
    }

    /// <summary>
    /// 메시 표면 중 공격자 쪽 지점 (스파크 시작 위치).
    /// </summary>
    private Vector3 GetHitPoint(Vector3 hitDirection)
    {
        if (entries.Count == 0) return transform.position + Vector3.up * 0.5f;

        Bounds bounds = entries[0].renderer.bounds;
        for (int i = 1; i < entries.Count; i++)
        {
            if (entries[i].renderer != null) bounds.Encapsulate(entries[i].renderer.bounds);
        }
        float radius = Mathf.Min(bounds.extents.x, bounds.extents.z);
        return bounds.center - hitDirection * radius;
    }

    private void StartFlash()
    {
        flashElapsed = 0f;
        if (!flashMaterialsApplied)
        {
            foreach (var e in entries)
            {
                if (e.renderer != null) e.renderer.sharedMaterials = e.flashWithOverlay;
            }
            flashMaterialsApplied = true;
        }
        SetAllColors(flashColor, 1f);
    }

    private void Update()
    {
        if (flashElapsed >= 0f) UpdateFlash();
        if (squashElapsed >= 0f) UpdateSquash();
    }

    private void UpdateFlash()
    {
        flashElapsed += Time.deltaTime;

        if (flashElapsed < flashHoldTime) return;

        // 단색 구간 종료 → 원래 (조명 받는) 머티리얼로 복구 후 색만 페이드
        if (flashMaterialsApplied) RestoreMaterials();

        float t = flashFadeTime > 0f ? (flashElapsed - flashHoldTime) / flashFadeTime : 1f;
        if (t >= 1f)
        {
            ClearPropertyBlocks();
            flashElapsed = -1f;
            return;
        }

        float eased = 1f - (1f - t) * (1f - t); // ease-out
        SetAllColors(flashColor, 1f - eased);
    }

    /// <summary>
    /// 각 머티리얼 색을 원래 색과 target 사이로 보간 (weight 1 = target).
    /// </summary>
    private void SetAllColors(Color target, float weight)
    {
        foreach (var e in entries)
        {
            if (e.renderer == null) continue;
            for (int i = 0; i < e.originalMaterials.Length; i++)
            {
                propertyBlock.Clear();
                Color c = Color.Lerp(e.originalColors[i], target, weight);
                propertyBlock.SetColor(BaseColorId, c);
                propertyBlock.SetColor(ColorId, c);
                e.renderer.SetPropertyBlock(propertyBlock, i);
            }
        }
        propertyBlocksApplied = true;
    }

    private void RestoreMaterials()
    {
        foreach (var e in entries)
        {
            if (e.renderer != null) e.renderer.sharedMaterials = e.originalWithOverlay;
        }
        flashMaterialsApplied = false;
    }

    private void ClearPropertyBlocks()
    {
        if (!propertyBlocksApplied) return;
        propertyBlock.Clear();
        foreach (var e in entries)
        {
            if (e.renderer == null) continue;
            for (int i = 0; i < e.originalMaterials.Length; i++)
            {
                e.renderer.SetPropertyBlock(propertyBlock, i);
            }
        }
        propertyBlocksApplied = false;
    }

    private void UpdateSquash()
    {
        squashElapsed += Time.deltaTime;
        float p = squashDuration > 0f ? squashElapsed / squashDuration : 1f;
        if (p >= 1f)
        {
            visualRoot.localScale = baseScale;
            squashElapsed = -1f;
            return;
        }

        // 감쇠 진동: 처음엔 위로 늘어나고(+) 이어서 눌림(-), 점점 작아짐
        float decay = (1f - p) * (1f - p);
        float s = stretchAmount * decay * Mathf.Cos(p * Mathf.PI * squashBounces);
        float y = 1f + s;
        float xz = 1f / Mathf.Sqrt(Mathf.Max(0.1f, y)); // 부피 보존
        visualRoot.localScale = new Vector3(baseScale.x * xz, baseScale.y * y, baseScale.z * xz);
    }

    private void OnDisable()
    {
        // 풀 재사용 대비: 연출 중 비활성화돼도 원래 상태로 복구
        if (flashMaterialsApplied) RestoreMaterials();
        ClearPropertyBlocks();
        flashElapsed = -1f;

        if (squashElapsed >= 0f && visualRoot != null) visualRoot.localScale = baseScale;
        squashElapsed = -1f;
    }
}
