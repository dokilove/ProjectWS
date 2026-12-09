using UnityEngine;

/// <summary>
/// 적 스폰 토템에서 검은 안개(장기)가 스멀스멀 뿜어져 나와 주변으로 퍼지는 연출.
/// HUD 인디케이터 대신, 안개가 짙어지는 방향으로 가면 토템을 찾을 수 있게 하는 길잡이 역할입니다.
/// 두 층으로 구성됩니다.
/// - 원거리(기본 200m): MiasmaHaze가 지면에 그리는 옅고 움직이지 않는 기색 (토템 수와 상관없이 드로우콜 1개)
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
    [SerializeField] private float spreadRadius = 35f;

    [Tooltip("안개 덩어리 수명 (초). 길수록 느리고 넓게 퍼짐")]
    [SerializeField] private float particleLifetime = 25f;

    [Tooltip("초당 생성되는 안개 덩어리 수")]
    [SerializeField] private float emissionRate = 6f;

    [Tooltip("안개 덩어리 처음 크기 (최소~최대, m)")]
    [SerializeField] private Vector2 puffSize = new Vector2(6f, 10f);

    [Tooltip("퍼져 나가며 커지는 배율 (수명 끝 기준). 바깥쪽은 큰 덩어리 몇 개로 넓게 덮어 파티클 수를 줄임")]
    [SerializeField] private float edgeSizeMultiplier = 2.5f;

    [Tooltip("토템에서 안개가 솟아나는 원 반경 (m)")]
    [SerializeField] private float sourceRadius = 2f;

    [Tooltip("안개 높이 (지면 기준, m)")]
    [SerializeField] private float height = 1f;

    [Header("Look (색)")]
    [SerializeField] private Color fogColor = new Color(0.06f, 0.02f, 0.09f, 1f);

    [Tooltip("안개 한 덩어리의 최대 불투명도. 여러 덩어리가 겹치는 중심부가 짙어짐")]
    [Range(0.05f, 1f)]
    [SerializeField] private float maxAlpha = 0.5f;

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
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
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
        rotation.z = new ParticleSystem.MinMaxCurve(-0.25f, 0.25f);

        var size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 0.6f, 1f, Mathf.Max(1f, edgeSizeMultiplier)));

        var noise = ps.noise;
        noise.enabled = turbulence > 0f;
        noise.strength = turbulence;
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
                new GradientAlphaKey(maxAlpha * 0.5f, 0.35f),
                new GradientAlphaKey(maxAlpha * 0.22f, 0.75f),
                new GradientAlphaKey(0f, 1f)
            });
        col.color = new ParticleSystem.MinMaxGradient(gradient);

        var renderer = go.GetComponent<ParticleSystemRenderer>();
        renderer.renderMode = ParticleSystemRenderMode.Billboard;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.sortMode = ParticleSystemSortMode.None;
        renderer.maxParticleSize = 1f; // 카메라 가까이에서 화면을 덮지 않도록 (화면 비율)

        Material baseMaterial = RuntimeMaterials.VertexColorUnlit;
        if (baseMaterial != null)
        {
            material = new Material(baseMaterial) { name = "MiasmaMaterial" };
            material.mainTexture = SoftPuffTexture;
            material.SetColor(ColorId, fogColor);
            renderer.sharedMaterial = material;
        }

        tier = Tier.Off;
    }

    // ───────────── 부드러운 안개 텍스처 (런타임 생성, 공유) ─────────────

    private static Texture2D s_puffTexture;

    private static Texture2D SoftPuffTexture
    {
        get
        {
            if (s_puffTexture != null) return s_puffTexture;

            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "MiasmaPuff",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            var pixels = new Color32[size * size];
            float half = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - half) / half;
                    float dy = (y - half) / half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    // 가장자리가 부드러운 원 + 약간의 얼룩 (덩어리처럼 보이도록)
                    float falloff = Mathf.Clamp01(1f - r);
                    falloff = falloff * falloff * (3f - 2f * falloff);
                    float blotch = Mathf.Lerp(0.7f, 1f, Mathf.PerlinNoise(x * 0.09f + 3.1f, y * 0.09f + 7.7f));
                    byte a = (byte)Mathf.RoundToInt(Mathf.Clamp01(falloff * blotch) * 255f);
                    pixels[y * size + x] = new Color32(255, 255, 255, a);
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            s_puffTexture = tex;
            return tex;
        }
    }
}
