using UnityEngine;

/// <summary>
/// 적 스폰 토템에서 검은 안개(장기)가 스멀스멀 뿜어져 나와 주변으로 퍼지는 연출.
/// HUD 인디케이터 대신, 안개가 짙어지는 방향으로 가면 토템을 찾을 수 있게 하는 길잡이 역할입니다.
/// 두 층으로 구성됩니다.
/// - 원거리(기본 200m): MiasmaHaze가 그리는 지면에 낮게 깔려 흐르는 안개층 (토템 수와 상관없이 드로우콜 1개)
/// - 근거리: 토템에서 피어올라 퍼지는 파티클. 플레이어 거리에 따라 단계별로 갱신
///     가까움 → 재생 / 중간 → 일시정지(그대로 보이지만 계산 안 함) / 멀리 → 끄기
/// 토템이 파괴되면 발생원이 사라지고, 남은 안개와 원거리 기색이 서서히 흩어진 뒤 정리됨 (Dissipate)
/// EnemySpawner가 없으면 자동으로 추가합니다.
/// </summary>
[DisallowMultipleComponent]
public class SpawnerMiasma : MonoBehaviour
{
    [Header("Spread (퍼짐)")]
    [Tooltip("안개가 퍼져 나가는 대략적인 반경 (m). 속도 × 수명으로 계산됨")]
    [SerializeField] private float spreadRadius = 22f;

    [Tooltip("안개 덩어리 수명 (초). 길수록 느리고 넓게 퍼짐")]
    [SerializeField] private float particleLifetime = 20f;

    [Tooltip("초당 생성되는 안개 덩어리 수")]
    [SerializeField] private float emissionRate = 5f;

    [Tooltip("안개 덩어리 처음 크기 (최소~최대, m)")]
    [SerializeField] private Vector2 puffSize = new Vector2(5f, 9f);

    [Tooltip("퍼져 나가며 커지는 배율 (수명 끝 기준). 너무 크면 덩어리끼리 뭉개져 윤곽이 사라짐")]
    [SerializeField] private float edgeSizeMultiplier = 2f;

    [Tooltip("토템에서 안개가 솟아나는 원 반경 (m)")]
    [SerializeField] private float sourceRadius = 2f;

    [Tooltip("안개 높이 (지면 기준, m)")]
    [SerializeField] private float height = 1f;

    [Header("Look (색)")]
    [Tooltip("덩어리의 밝은 윗면 색. 그늘진 아랫면은 텍스처 명암에 따라 이보다 어두워짐")]
    [SerializeField] private Color fogColor = new Color(0.2f, 0.15f, 0.25f, 1f);

    [Tooltip("안개 한 덩어리의 최대 불투명도. 여러 덩어리가 겹치는 중심부가 짙어짐")]
    [Range(0.05f, 1f)]
    [SerializeField] private float maxAlpha = 0.45f;

    [Tooltip("일렁임 세기")]
    [SerializeField] private float turbulence = 0.5f;

    [Header("Update LOD (거리별 갱신)")]
    [Tooltip("플레이어가 (파티클 반경 + 이 거리) 안이면 파티클이 움직임 (m)")]
    [SerializeField] private float animateMargin = 25f;

    [Tooltip("움직이는 범위 밖에서 이 거리만큼은 파티클을 멈춘 채 보여줌 (m). 그보다 멀면 끄고 원거리 기색만 남김")]
    [SerializeField] private float frozenMargin = 45f;

    [Header("Dissipate")]
    [Tooltip("토템 파괴 후 남은 안개가 완전히 사라지기까지 걸리는 시간 (초)")]
    [SerializeField] private float dissipateDuration = 3f;

    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private const float RangeHysteresis = 8f;

    private enum Tier { Off, Frozen, Animated }

    private ParticleSystem ps;
    private Material material;
    private Tier tier = Tier.Off;
    private bool running => tier != Tier.Off;
    private float nextCheckTime;
    private MiasmaHaze.Source hazeSource;

    private void OnEnable()
    {
        if (ps == null) Build();
        hazeSource = MiasmaHaze.Register(transform.position);
        nextCheckTime = Time.time + Random.Range(0f, 0.5f); // 토템마다 검사 시점 분산
    }

    private void OnDisable()
    {
        // 토템이 Dissipate 없이 비활성화되면(씬 정리 등) 그냥 멈춤
        if (ps != null) ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        tier = Tier.Off;
        MiasmaHaze.Unregister(hazeSource);
        hazeSource = null;
    }

    private void OnDestroy()
    {
        if (material != null) Destroy(material);
    }

    private void Update()
    {
        if (Time.time < nextCheckTime || ps == null) return;

        float distance = float.PositiveInfinity;
        Transform player = PlayerPawnManager.ActivePlayerTransform;
        if (player != null)
        {
            Vector3 d = player.position - transform.position;
            d.y = 0f;
            distance = d.magnitude;
        }

        // 경계에서 깜빡이지 않도록 현재 단계를 유지하는 쪽으로 여유를 둠
        float animateRange = spreadRadius + animateMargin + (tier == Tier.Animated ? RangeHysteresis : 0f);
        float frozenRange = spreadRadius + animateMargin + frozenMargin + (tier != Tier.Off ? RangeHysteresis : 0f);

        Tier next = distance <= animateRange ? Tier.Animated : distance <= frozenRange ? Tier.Frozen : Tier.Off;
        SetTier(next);

        // 검사 빈도도 거리별로: 가까우면 자주, 멀면 드물게
        float interval = next == Tier.Animated ? 0.5f : next == Tier.Frozen ? 1f : 2f;
        nextCheckTime = Time.time + interval;
    }

    private void SetTier(Tier next)
    {
        if (next == tier) return;

        switch (next)
        {
            case Tier.Animated:
                ps.Play(true); // 꺼져 있었으면 prewarm으로 이미 퍼진 상태에서 시작, 멈춰 있었으면 이어서 재생
                break;
            case Tier.Frozen:
                if (tier == Tier.Off)
                {
                    // 퍼진 상태까지 한 번에 계산한 뒤 멈춘 채로 둠 (Simulate는 시스템을 일시정지 상태로 남김)
                    ps.Simulate(Mathf.Max(1f, particleLifetime), true, true);
                }
                else
                {
                    ps.Pause(true); // 움직이던 안개를 그대로 멈춘 채 보여줌 (계산 비용 없음)
                }
                break;
            case Tier.Off:
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                break;
        }
        tier = next;
    }

    /// <summary>
    /// 발생원(토템)이 사라질 때 호출: 안개를 토템에서 떼어내 새로 뿜지 않고, 남은 안개를 서서히 흩어지게 한 뒤 제거합니다.
    /// 토템 오브젝트를 비활성화하기 직전에 호출해야 합니다.
    /// </summary>
    public void Dissipate()
    {
        // 원거리 기색도 함께 서서히 사라짐
        MiasmaHaze.FadeOut(hazeSource, dissipateDuration * 2f);
        MiasmaHaze.ClearArea(transform.position); // 이웃 토템의 안개도 이 주변에서는 갬
        hazeSource = null; // OnDisable에서 즉시 제거하지 않도록 (페이드 후 매니저가 제거)

        if (ps == null) return;

        if (!running)
        {
            // 멀리 있어서 보이지 않던 안개는 바로 정리
            Destroy(ps.gameObject);
            ps = null;
            return;
        }

        GameObject fog = ps.gameObject;
        fog.transform.SetParent(null, true);
        if (tier == Tier.Frozen) ps.Play(true); // 멈춰 있던 안개도 흩어지도록 재생
        ps.Stop(true, ParticleSystemStopBehavior.StopEmitting);

        // 분리된 안개 오브젝트가 스스로 페이드 후 파괴 (머티리얼 소유권도 넘김)
        MiasmaFader fader = fog.AddComponent<MiasmaFader>();
        fader.Begin(material, dissipateDuration);

        // 흩어지면서 바깥으로 조금 더 밀려나는 느낌
        var main = ps.main;
        main.simulationSpeed = 1.8f;

        ps = null;
        material = null; // 소유권을 fader로 이전
        tier = Tier.Off;
    }

    // ───────────── 파티클 시스템 구성 ─────────────

    private void Build()
    {
        var go = new GameObject("Miasma");
        go.transform.SetParent(transform, false);
        go.transform.localPosition = new Vector3(0f, height, 0f);
        go.transform.localRotation = Quaternion.Euler(90f, 0f, 0f); // 원형 방출면을 지면과 수평으로

        ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear); // 설정 변경 전 정지 (AddComponent 시 자동 재생)

        float lifetime = Mathf.Max(1f, particleLifetime);
        float speed = Mathf.Max(0.05f, (spreadRadius - sourceRadius) / lifetime);

        var main = ps.main;
        main.loop = true;
        main.prewarm = true;
        main.playOnAwake = false;
        main.duration = 5f;
        main.startLifetime = new ParticleSystem.MinMaxCurve(lifetime * 0.75f, lifetime);
        main.startSpeed = new ParticleSystem.MinMaxCurve(speed * 0.8f, speed * 1.15f);
        main.startSize = new ParticleSystem.MinMaxCurve(puffSize.x, puffSize.y);
        main.startRotation = new ParticleSystem.MinMaxCurve(-0.35f, 0.35f); // 명암(위가 밝음)이 뒤집히지 않도록 조금만 기울임
        main.startColor = Color.white; // 색은 Color over Lifetime + 머티리얼 틴트로
        main.simulationSpace = ParticleSystemSimulationSpace.World; // 토템에서 떼어내도 제자리에 남도록
        main.scalingMode = ParticleSystemScalingMode.Hierarchy;
        main.maxParticles = Mathf.CeilToInt(emissionRate * lifetime * 1.2f) + 10;
        main.gravityModifier = 0f;

        var emission = ps.emission;
        emission.rateOverTime = emissionRate;

        var shape = ps.shape;
        shape.enabled = true;
        shape.shapeType = ParticleSystemShapeType.Circle;
        shape.radius = sourceRadius;
        shape.radiusThickness = 1f;
        shape.arc = 360f;

        // 위로 살짝 떠오름 (월드 Y)
        var velocity = ps.velocityOverLifetime;
        velocity.enabled = true;
        velocity.space = ParticleSystemSimulationSpace.World;
        velocity.x = new ParticleSystem.MinMaxCurve(0f, 0f);
        velocity.y = new ParticleSystem.MinMaxCurve(0.05f, 0.25f);
        velocity.z = new ParticleSystem.MinMaxCurve(0f, 0f);

        // 일정한 속도로 퍼지므로 중심에서 멀수록 같은 면적에 덩어리가 적어지고(1/거리), 수명에 따라 옅어져 자연스럽게 농도 차이가 생김
        var rotation = ps.rotationOverLifetime;
        rotation.enabled = true;
        rotation.z = new ParticleSystem.MinMaxCurve(-0.03f, 0.03f);

        var size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 0.5f, 1f, Mathf.Max(1f, edgeSizeMultiplier)));

        var noise = ps.noise;
        noise.enabled = turbulence > 0f;
        noise.separateAxes = true; // 수평으로만 일렁임 (위아래로 흔들리면 땅속에 묻혀 지면과 만나는 선이 보임)
        noise.strengthX = turbulence;
        noise.strengthY = 0f;
        noise.strengthZ = turbulence;
        noise.frequency = 0.15f;
        noise.scrollSpeed = 0.1f;
        noise.damping = true;
        noise.quality = ParticleSystemNoiseQuality.Low;

        // 서서히 나타났다가 퍼지면서 옅어짐
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var gradient = new Gradient();
        gradient.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[]
            {
                new GradientAlphaKey(0f, 0f),
                new GradientAlphaKey(maxAlpha, 0.06f),
                new GradientAlphaKey(maxAlpha * 0.8f, 0.4f),
                new GradientAlphaKey(maxAlpha * 0.45f, 0.75f),
                new GradientAlphaKey(0f, 1f)
            });
        col.color = new ParticleSystem.MinMaxGradient(gradient);

        // 덩어리 모양 4종 중 하나를 입자마다 무작위로 골라 수명 내내 유지
        var sheet = ps.textureSheetAnimation;
        sheet.enabled = true;
        sheet.numTilesX = PuffTiles;
        sheet.numTilesY = PuffTiles;
        sheet.animation = ParticleSystemAnimationType.WholeSheet;
        sheet.frameOverTime = new ParticleSystem.MinMaxCurve(0f);
        sheet.startFrame = new ParticleSystem.MinMaxCurve(0f, 0.9999f);

        var renderer = go.GetComponent<ParticleSystemRenderer>();
        renderer.renderMode = ParticleSystemRenderMode.Billboard;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.sortMode = ParticleSystemSortMode.Distance; // 명암이 있는 덩어리라 앞뒤 순서가 맞아야 함
        renderer.flip = new Vector3(0.5f, 0f, 0f);           // 절반은 좌우 반전해 모양을 더 다양하게
        renderer.pivot = new Vector3(0f, 0.45f, 0f);         // 아랫부분이 지면에 잘려 직선이 보이지 않도록 크기에 비례해 올림
        renderer.maxParticleSize = 1f; // 카메라 가까이에서 화면을 덮지 않도록 (화면 비율)

        Material baseMaterial = RuntimeMaterials.VertexColorUnlit;
        if (baseMaterial != null)
        {
            material = new Material(baseMaterial) { name = "MiasmaMaterial" };
            material.mainTexture = PuffTexture;
            material.SetColor(ColorId, fogColor);
            renderer.sharedMaterial = material;
        }

        tier = Tier.Off;
    }

    // ───────────── 연기 텍스처 (런타임 생성, 공유) ─────────────

    private const int PuffTiles = 2;     // 한 변의 칸 수 (2×2 = 모양 4종)
    private const int PuffTileSize = 96;

    private static Texture2D s_puffTexture;

    /// <summary>
    /// 노이즈로 가장자리가 흐트러진 연기 덩어리 4종. RGB = 명암, A = 농도
    /// </summary>
    private static Texture2D PuffTexture
    {
        get
        {
            if (s_puffTexture != null) return s_puffTexture;

            const int size = PuffTiles * PuffTileSize;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "MiasmaPuff",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            var pixels = new Color32[size * size];
            const float half = (PuffTileSize - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float px = (x % PuffTileSize - half) / half;
                    float py = (y % PuffTileSize - half) / half;

                    // 칸마다 노이즈의 다른 부분을 사용
                    float u = px * 0.22f + (x / PuffTileSize) * 0.5f;
                    float v = py * 0.22f + (y / PuffTileSize) * 0.5f;
                    float noise = MiasmaNoise.Cloud(u, v);

                    float body = Mathf.Clamp01(1f - Mathf.Sqrt(px * px + py * py));
                    float alpha = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(body * 1.9f + (noise - 0.5f) * 1.6f - 0.2f));
                    alpha *= Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(body * 5f)); // 칸 경계에서는 반드시 투명

                    // 위쪽 노이즈가 더 짙으면 그늘
                    float lit = Mathf.Clamp01(0.55f + (noise - MiasmaNoise.Cloud(u - 0.012f, v + 0.03f)) * 3f + py * 0.2f);
                    byte c = (byte)Mathf.RoundToInt(Mathf.Lerp(0.3f, 1f, lit) * 255f);
                    pixels[y * size + x] = new Color32(c, c, c, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            s_puffTexture = tex;
            return tex;
        }
    }
}
