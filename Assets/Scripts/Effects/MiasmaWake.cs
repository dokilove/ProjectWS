using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 검은 안개(MiasmaHaze)가 플레이어, 차량, 폭발, 근접공격, 발사체에 밀려나고 소용돌이치게 하는 2D 유체 시뮬레이션 (Stable Fluids).
/// 플레이어 주변 지면을 덮는 작은 텍스처에서 안개의 속도를 계산하고, 그 흐름에 안개의 양과 무늬를 실어 나릅니다.
/// 걷힌 안개는 서서히 다시 채워집니다. 계산은 모두 GPU에서 하며, 비용은 물체 수와 거의 상관없이 텍스처 크기로 고정됩니다.
/// MiasmaHaze가 자동으로 추가하며, 값을 조절하려면 MiasmaHaze와 같은 오브젝트에 직접 붙이면 됩니다.
/// </summary>
[DisallowMultipleComponent]
public class MiasmaWake : MonoBehaviour
{
    private const int MaxStamps = 64; // 셰이더의 WAKE_MAX_STAMPS와 같아야 함
    private const string ShaderName = "Hidden/ProjectWS/MiasmaWake";

    [Header("Map (시뮬레이션 영역)")]
    [Tooltip("안개의 흐름(소용돌이)을 계산하는 영역의 한 변 (m). 플레이어를 따라다니며, 좁을수록 소용돌이가 세밀함")]
    [SerializeField] private float mapSize = 72f;

    [SerializeField] private int resolution = 256;

    [Tooltip("걷힌 자국을 기억하는 영역의 한 변 (m). 화면에 보이는 지면보다 넉넉히 넓어야 빠르게 달릴 때 자국의 꼬리가 화면 안에서 잘리지 않음")]
    [SerializeField] private float trailMapSize = 144f;

    [SerializeField] private int trailResolution = 512;

    [Tooltip("압력 계산 반복 횟수. 많을수록 흐름이 자연스럽고 비용이 늘어남")]
    [Range(4, 40)]
    [SerializeField] private int pressureIterations = 24;

    [Header("Flow (흐름)")]
    [Tooltip("휘저은 흐름이 잦아드는 시간 (초)")]
    [SerializeField] private float flowFadeTime = 5f;

    [Tooltip("소용돌이 강화. 클수록 흔적 가장자리가 잘게 말림")]
    [SerializeField] private float swirl = 9f;

    [Tooltip("흐르는 안개를 불규칙하게 휘젓는 힘")]
    [SerializeField] private float stir = 1.5f;

    [Tooltip("움직이는 물체가 안개를 끌고 가는 정도. 크면 지나간 자국까지 물체를 따라가 길이 남지 않음")]
    [Range(0f, 1f)]
    [SerializeField] private float carryAlong = 0.2f;

    [Header("Recovery (되돌아옴)")]
    [Tooltip("걷힌 안개가 다시 채워지는 데 걸리는 시간 (초)")]
    [SerializeField] private float refillTime = 12f;

    [Header("Unit (플레이어)")]
    [SerializeField] private float unitRadius = 2.2f;

    [Tooltip("이 속도(m/s) 이상이면 가장 강하게 밀어냄. 서 있으면 발밑만 살짝 걷힘")]
    [SerializeField] private float unitFullSpeed = 5f;

    [Header("Vehicle (차량)")]
    [SerializeField] private float vehicleRadius = 3.2f;

    [Tooltip("차체 중심에서 앞뒤로 안개를 밀어내는 길이 (m)")]
    [SerializeField] private float vehicleHalfLength = 2f;

    [SerializeField] private float vehicleFullSpeed = 8f;

    [Header("Blast (폭발)")]
    [Tooltip("폭발 피해 반경 대비 안개가 밀려나는 반경 배율")]
    [SerializeField] private float blastRadiusMultiplier = 1.8f;

    [Tooltip("폭발로 안개가 끝까지 밀려나는 데 걸리는 시간 (초)")]
    [SerializeField] private float blastDuration = 0.4f;

    [Header("Melee (근접공격)")]
    [Tooltip("안개를 베는 칼날의 굵기 (반경, m)")]
    [SerializeField] private float slashWidth = 1.1f;

    [Tooltip("한 번 휘두른 궤적이 안개를 가르는 데 걸리는 시간 (초)")]
    [SerializeField] private float slashDuration = 0.14f;

    [Tooltip("휘두르는 방향으로 안개를 쓸어내는 속도 (m/s)")]
    [SerializeField] private float slashPush = 9f;

    [Tooltip("차량 몸통박치기가 부딪힌 곳에서 안개가 밀려나는 반경 (m)")]
    [SerializeField] private float ramRadius = 5f;

    [Header("Projectile (플레이어와 차량의 발사체)")]
    [Tooltip("발사체가 안개에 내는 길의 굵기 (반경, m)")]
    [SerializeField] private float trailRadius = 0.8f;

    [Tooltip("발사체가 안개를 걷어내는 정도. 작을수록 길이 옅고 빨리 메워짐")]
    [Range(0f, 1f)]
    [SerializeField] private float trailStrength = 0.65f;

    [Tooltip("발사체가 끌고 가는 바람의 속도 (m/s)")]
    [SerializeField] private float trailPush = 8f;

    private static readonly int StampSegmentsId = Shader.PropertyToID("_StampSegments");
    private static readonly int StampParamsId = Shader.PropertyToID("_StampParams");
    private static readonly int StampCountId = Shader.PropertyToID("_StampCount");
    private static readonly int MapRectId = Shader.PropertyToID("_MapRect");
    private static readonly int ShiftId = Shader.PropertyToID("_Shift");
    private static readonly int FogRectId = Shader.PropertyToID("_FogRect");
    private static readonly int FogShiftId = Shader.PropertyToID("_FogShift");
    private static readonly int StampMotionId = Shader.PropertyToID("_StampMotion");
    private static readonly int SimId = Shader.PropertyToID("_Sim");
    private static readonly int SwirlId = Shader.PropertyToID("_Swirl");
    private static readonly int VelocityTexId = Shader.PropertyToID("_VelocityTex");
    private static readonly int DivergenceTexId = Shader.PropertyToID("_DivergenceTex");
    private static readonly int WakeTexId = Shader.PropertyToID("_MiasmaWakeTex");
    private static readonly int WakeRectId = Shader.PropertyToID("_MiasmaWakeRect");

    private const int VelocityPass = 0;
    private const int DivergencePass = 1;
    private const int PressurePass = 2;
    private const int ProjectPass = 3;
    private const int FogPass = 4;

    private struct Blast
    {
        public Vector3 position;
        public float radius;
        public float age;
    }

    private struct Slash
    {
        public MeleeHitboxShape shape;
        public Vector3 position;
        public Vector3 forward;
        public float radius;
        public float halfAngle;   // 라디안. 부호가 휘두르는 방향
        public float width;
        public float length;
        public float offset;
        public float age;
    }

    private struct Trail
    {
        public Vector3 from;
        public Vector3 to;
    }

    // 발사체는 안개층 위 이 높이(m)까지 안개를 가름
    private const float TrailReachAboveFog = 1.5f;
    private const int MaxSlashes = 8;

    private static MiasmaWake s_instance;

    private readonly Vector4[] segments = new Vector4[MaxStamps];
    private readonly Vector4[] stampParams = new Vector4[MaxStamps];
    private readonly Vector4[] stampMotion = new Vector4[MaxStamps];
    private readonly List<Blast> blasts = new List<Blast>();
    private readonly List<Slash> slashes = new List<Slash>();
    private readonly List<Trail> trails = new List<Trail>(MaxStamps);
    private bool swingLeft;
    private readonly Dictionary<Transform, Vector3> lastPositions = new Dictionary<Transform, Vector3>();
    private int stampCount;

    private Material material;
    private RenderTexture fog, fogNext;
    private RenderTexture velocity, velocityNext;
    private RenderTexture pressure, pressureNext;
    private RenderTexture divergence;
    private Vector2 mapCenter;
    private Vector2 trailCenter;
    private float flowTime;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        s_instance = null;
    }

    /// <summary>
    /// 폭발로 안개를 원형으로 밀어냅니다. 안개가 없는 씬에서는 아무 일도 하지 않습니다.
    /// </summary>
    /// <param name="radius">폭발 피해 반경 (m)</param>
    public static void AddBlast(Vector3 position, float radius)
    {
        if (s_instance == null) return;
        s_instance.PushBlast(position, radius * s_instance.blastRadiusMultiplier);
    }

    /// <summary>차량 몸통박치기가 부딪힌 자리의 안개를 밀어냅니다.</summary>
    public static void AddRam(Vector3 position)
    {
        if (s_instance != null) s_instance.PushBlast(position, s_instance.ramRadius);
    }

    /// <summary>근접공격의 히트박스 모양대로 안개를 벱니다. (부채꼴 = 휘두르기, 박스 = 찌르기, 원형 = 사방으로 밀어내기)</summary>
    public static void AddSlash(MeleeHitboxShape shape, Vector3 position, Vector3 forward, float radius, float angle, float boxWidth, float boxLength, float forwardOffset)
    {
        if (s_instance == null) return;
        if (shape == MeleeHitboxShape.Circle)
        {
            s_instance.PushBlast(position + forward * forwardOffset, radius);
            return;
        }

        List<Slash> slashes = s_instance.slashes;
        if (slashes.Count >= MaxSlashes) slashes.RemoveAt(0);
        s_instance.swingLeft = !s_instance.swingLeft; // 연속 공격은 좌우로 번갈아 휘두름
        slashes.Add(new Slash
        {
            shape = shape,
            position = position,
            forward = forward,
            radius = radius,
            halfAngle = angle * 0.5f * Mathf.Deg2Rad * (s_instance.swingLeft ? -1f : 1f),
            width = boxWidth,
            length = boxLength,
            offset = forwardOffset
        });
    }

    /// <summary>발사체가 이번 프레임에 지나간 구간의 안개를 가릅니다. 매 프레임 호출합니다.</summary>
    public static void AddTrail(Vector3 from, Vector3 to)
    {
        if (s_instance == null || s_instance.trails.Count >= MaxStamps) return;
        s_instance.trails.Add(new Trail { from = from, to = to });
    }

    private void PushBlast(Vector3 position, float radius)
    {
        if (radius <= 0f) return;
        // 한 번에 그릴 수 있는 수를 넘으면 가장 오래된 폭발부터 버림 (이미 찍힌 흔적은 남음)
        if (blasts.Count >= MaxStamps / 4) blasts.RemoveAt(0);
        blasts.Add(new Blast { position = position, radius = radius });
    }

    private void Awake()
    {
        s_instance = this;
        Shader shader = Shader.Find(ShaderName);
        if (shader == null)
        {
            Debug.LogWarning($"[MiasmaWake] '{ShaderName}' 셰이더를 찾을 수 없어 안개가 반응하지 않습니다.");
            return;
        }
        material = new Material(shader) { name = "MiasmaWake" };
    }

    private void OnDestroy()
    {
        if (s_instance == this) s_instance = null;
        Shader.SetGlobalVector(WakeRectId, Vector4.zero); // 크기 0 = 흔적 없음
        if (material != null) Destroy(material);
        ReleaseMaps();
    }

    /// <summary>시뮬레이션을 한 프레임 진행합니다. (MiasmaHaze가 매 프레임 호출)</summary>
    public void Tick(Vector3 center, float groundY, float fogHeight, float deltaTime)
    {
        if (material == null || deltaTime <= 0f) return; // 일시정지 중에는 안개도 멈춤

        float texel = mapSize / resolution;
        // 픽셀 단위로만 이동시켜 맵이 따라 움직여도 안개가 흐려지거나 떨리지 않게 함
        Vector2 snapped = Snap(center, texel);
        float trailTexel = trailMapSize / trailResolution;
        Vector2 trailSnapped = Snap(center, trailTexel);
        if (fog == null || !fog.IsCreated())
        {
            CreateMaps();
            mapCenter = snapped;
            trailCenter = trailSnapped;
        }
        Vector2 shift = (snapped - mapCenter) / mapSize;
        Vector2 trailShift = (trailSnapped - trailCenter) / trailMapSize;
        mapCenter = snapped;
        trailCenter = trailSnapped;

        stampCount = 0;
        CollectMovers(deltaTime);
        CollectBlasts(groundY, fogHeight, deltaTime);
        CollectSlashes(deltaTime);
        CollectTrails(groundY + fogHeight + TrailReachAboveFog);

        // 프레임이 크게 끊겨도 안개가 튀지 않도록 한 걸음의 크기를 제한
        float step = Mathf.Min(deltaTime, 1f / 20f);
        flowTime += step;

        var rect = new Vector4(mapCenter.x, mapCenter.y, mapSize, texel);
        material.SetVectorArray(StampSegmentsId, segments);
        material.SetVectorArray(StampParamsId, stampParams);
        material.SetVectorArray(StampMotionId, stampMotion);
        material.SetInt(StampCountId, stampCount);
        material.SetVector(MapRectId, rect);
        material.SetVector(ShiftId, shift);
        var trailRect = new Vector4(trailCenter.x, trailCenter.y, trailMapSize, trailTexel);
        material.SetVector(FogRectId, trailRect);
        material.SetVector(FogShiftId, trailShift);
        material.SetVector(SimId, new Vector4(step, KeepRate(flowFadeTime, step), step / Mathf.Max(0.05f, refillTime), KeepRate(refillTime * 1.5f, step)));
        material.SetVector(SwirlId, new Vector4(swirl, stir, flowTime, 0f));

        RenderTexture previousActive = RenderTexture.active;

        Run(ref velocity, ref velocityNext, VelocityPass);
        Graphics.Blit(velocity, divergence, material, DivergencePass);
        material.SetTexture(DivergenceTexId, divergence);
        // 지난 프레임의 압력을 이어 쓰면 폭발이 끝난 뒤 남은 압력이 안개를 도로 빨아들이므로 매번 0에서 시작
        Clear(pressure);
        for (int i = 0; i < pressureIterations; i++)
        {
            Run(ref pressure, ref pressureNext, PressurePass);
        }
        material.SetTexture(VelocityTexId, velocity);
        Graphics.Blit(pressure, velocityNext, material, ProjectPass);
        (velocity, velocityNext) = (velocityNext, velocity);

        material.SetTexture(VelocityTexId, velocity);
        Run(ref fog, ref fogNext, FogPass);

        RenderTexture.active = previousActive;

        Shader.SetGlobalTexture(WakeTexId, fog);
        Shader.SetGlobalVector(WakeRectId, trailRect);
    }

    private static Vector2 Snap(Vector3 center, float texel)
    {
        return new Vector2(Mathf.Round(center.x / texel) * texel, Mathf.Round(center.z / texel) * texel);
    }

    private void Run(ref RenderTexture source, ref RenderTexture target, int pass)
    {
        Graphics.Blit(source, target, material, pass);
        (source, target) = (target, source);
    }

    /// <summary>time초 뒤 약 5%만 남도록 하는 한 걸음당 유지율</summary>
    private static float KeepRate(float time, float step)
    {
        return Mathf.Exp(-3f * step / Mathf.Max(0.05f, time));
    }

    private void CollectMovers(float deltaTime)
    {
        List<Vehicle> vehicles = Vehicle.ActiveVehicles;
        for (int i = 0; i < vehicles.Count; i++)
        {
            if (vehicles[i] == null) continue;
            Transform t = vehicles[i].transform;
            Vector2 motion = MeasureMotion(t, deltaTime, out _);
            float effort = Mathf.Clamp01(motion.magnitude / Mathf.Max(0.1f, vehicleFullSpeed));
            Vector3 half = t.forward * vehicleHalfLength;
            AddStamp(t.position - half, t.position + half, vehicleRadius, 1f, effort * 0.6f, effort * 3f, motion, effort * carryAlong);
        }

        // 차량에 타고 있으면 차량이 대신 밀어냄
        Unit unit = PlayerPawnManager.ActiveUnit;
        if (unit != null && PlayerPawnManager.ActiveVehicle == null && unit.gameObject.activeInHierarchy)
        {
            Transform t = unit.transform;
            Vector2 motion = MeasureMotion(t, deltaTime, out Vector3 last);
            float effort = Mathf.Clamp01(motion.magnitude / Mathf.Max(0.1f, unitFullSpeed));
            AddStamp(last, t.position, unitRadius, 0.95f, effort * 0.35f, effort * 1.5f, motion, effort * carryAlong);
        }
    }

    /// <summary>지난 프레임 위치와 비교한 수평 속도 (월드 xz, m/s)</summary>
    private Vector2 MeasureMotion(Transform t, float deltaTime, out Vector3 last)
    {
        Vector3 position = t.position;
        // 순간이동(승하차, 리스폰)은 이동으로 치지 않아 긴 줄이 그어지지 않게 함
        if (!lastPositions.TryGetValue(t, out last) || (position - last).sqrMagnitude > 9f) last = position;
        lastPositions[t] = position;

        Vector3 delta = (position - last) / deltaTime;
        return new Vector2(delta.x, delta.z);
    }

    private void CollectBlasts(float groundY, float fogHeight, float deltaTime)
    {
        for (int i = blasts.Count - 1; i >= 0; i--)
        {
            Blast blast = blasts[i];
            blast.age += deltaTime;

            // 안개층 위에서 터졌으면 구가 안개에 닿는 단면만큼만 밀어냄
            float above = Mathf.Max(0f, blast.position.y - (groundY + fogHeight));
            float reach = Mathf.Sqrt(Mathf.Max(0f, blast.radius * blast.radius - above * above));

            float t = Mathf.Clamp01(blast.age / Mathf.Max(0.01f, blastDuration));
            float radius = reach * (1f - (1f - t) * (1f - t)); // 빠르게 터져 나가다 느려짐
            float expansion = reach * 2f * (1f - t) / Mathf.Max(0.01f, blastDuration);
            if (radius > 0.1f) AddStamp(blast.position, blast.position, radius, 1f, 0.9f, expansion, Vector2.zero, 0f);

            if (t >= 1f) blasts.RemoveAt(i);
            else blasts[i] = blast;
        }
    }

    private void CollectSlashes(float deltaTime)
    {
        float duration = Mathf.Max(0.01f, slashDuration);
        for (int i = slashes.Count - 1; i >= 0; i--)
        {
            Slash slash = slashes[i];
            float before = Mathf.Clamp01(slash.age / duration);
            slash.age += deltaTime;
            float t = Mathf.Clamp01(slash.age / duration);

            if (slash.shape == MeleeHitboxShape.Box) StampThrust(slash, t);
            else StampSwing(slash, before, t);

            if (t >= 1f) slashes.RemoveAt(i);
            else slashes[i] = slash;
        }
    }

    /// <summary>앞으로 뻗어 나가는 찌르기</summary>
    private void StampThrust(Slash slash, float t)
    {
        float radius = Mathf.Max(0.3f, slash.width * 0.5f);
        float near = slash.offset + radius;
        float far = Mathf.Max(near, slash.offset + slash.length - radius);
        Vector3 from = slash.position + slash.forward * near;
        Vector3 to = slash.position + slash.forward * Mathf.Lerp(near, far, t);
        Vector3 push = slash.forward * slashPush;
        AddStamp(from, to, radius, 1f, 0.4f, 3f, new Vector2(push.x, push.z), 0.35f);
    }

    /// <summary>부채꼴을 쓸고 지나가는 휘두르기. 이번 프레임에 지나간 각도를 빈틈없이 칼날 여러 개로 채움</summary>
    private void StampSwing(Slash slash, float before, float t)
    {
        float width = Mathf.Min(slashWidth, slash.radius * 0.5f);
        float start = Mathf.Lerp(-slash.halfAngle, slash.halfAngle, before);
        float end = Mathf.Lerp(-slash.halfAngle, slash.halfAngle, t);
        int blades = Mathf.Clamp(Mathf.CeilToInt(Mathf.Abs(end - start) * slash.radius / width), 1, 6);
        for (int i = 1; i <= blades; i++)
        {
            float angle = Mathf.Lerp(start, end, (float)i / blades) * Mathf.Rad2Deg;
            Vector3 dir = Quaternion.AngleAxis(angle, Vector3.up) * slash.forward;
            Vector3 push = Vector3.Cross(Vector3.up, dir) * (Mathf.Sign(slash.halfAngle) * slashPush);
            AddStamp(slash.position + dir * width, slash.position + dir * (slash.radius - width), width, 1f, 0.4f, 2f,
                new Vector2(push.x, push.z), 0.35f);
        }
    }

    private void CollectTrails(float maxHeight)
    {
        for (int i = 0; i < trails.Count; i++)
        {
            Trail trail = trails[i];
            if (Mathf.Min(trail.from.y, trail.to.y) > maxHeight) continue; // 곡사탄이 안개 위로 높이 날 때는 닿지 않음
            Vector3 push = (trail.to - trail.from).normalized * trailPush;
            AddStamp(trail.from, trail.to, trailRadius, trailStrength, 0.2f, 1.5f, new Vector2(push.x, push.z), 0.3f);
        }
        trails.Clear();
    }

    private void AddStamp(Vector3 from, Vector3 to, float radius, float strength, float rim, float expansion, Vector2 motion, float carry)
    {
        if (stampCount >= MaxStamps) return;

        float reach = Mathf.Max(mapSize, trailMapSize) * 0.5f + radius * 2f;
        if (Mathf.Abs(to.x - mapCenter.x) > reach || Mathf.Abs(to.z - mapCenter.y) > reach) return;

        segments[stampCount] = new Vector4(from.x, from.z, to.x, to.z);
        stampParams[stampCount] = new Vector4(radius, strength, rim, expansion);
        stampMotion[stampCount] = new Vector4(motion.x, motion.y, carry, 0f);
        stampCount++;
    }

    private void CreateMaps()
    {
        ReleaseMaps();
        fog = CreateMap("Fog", RenderTextureFormat.ARGBHalf, trailResolution);
        fogNext = CreateMap("Fog", RenderTextureFormat.ARGBHalf, trailResolution);
        velocity = CreateMap("Velocity", RenderTextureFormat.RGHalf, resolution);
        velocityNext = CreateMap("Velocity", RenderTextureFormat.RGHalf, resolution);
        pressure = CreateMap("Pressure", RenderTextureFormat.RHalf, resolution);
        pressureNext = CreateMap("Pressure", RenderTextureFormat.RHalf, resolution);
        divergence = CreateMap("Divergence", RenderTextureFormat.RHalf, resolution);
    }

    private RenderTexture CreateMap(string label, RenderTextureFormat format, int size)
    {
        var map = new RenderTexture(size, size, 0, format, RenderTextureReadWrite.Linear)
        {
            name = "Miasma" + label,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };
        map.Create();
        Clear(map);
        return map;
    }

    private static void Clear(RenderTexture map)
    {
        RenderTexture previousActive = RenderTexture.active;
        RenderTexture.active = map;
        GL.Clear(false, true, Color.clear);
        RenderTexture.active = previousActive;
    }

    private void ReleaseMaps()
    {
        Release(ref fog);
        Release(ref fogNext);
        Release(ref velocity);
        Release(ref velocityNext);
        Release(ref pressure);
        Release(ref pressureNext);
        Release(ref divergence);
    }

    private static void Release(ref RenderTexture map)
    {
        if (map == null) return;
        map.Release();
        Destroy(map);
        map = null;
    }
}
