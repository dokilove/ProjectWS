using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering.Universal;

/// <summary>
/// 스폰 토템 주변(기본 200m)에 낮게 깔려 천천히 흐르는 검은 안개층을 그립니다.
/// 플레이어 아래에 큰 평면 하나를 두고, 셰이더가 가까운 토템들의 기여를 합산해 토템에 가까울수록 짙게 칠합니다.
/// 움직임과 입체감은 모두 셰이더가 계산하므로 드로우콜은 1개이고, 화면 밖 토템의 방향도 안개 농도로 짐작할 수 있습니다.
/// SpawnerMiasma가 자동으로 생성하며, 값을 조절하려면 씬의 아무 오브젝트에 직접 붙이면 됩니다.
/// </summary>
[DisallowMultipleComponent]
public class MiasmaHaze : MonoBehaviour
{
    /// <summary>안개 발생원 하나 (토템). 세기를 0으로 줄이면 서서히 사라짐</summary>
    public class Source
    {
        public Vector3 position;
        public float strength = 1f;
        public float fadeSpeed;   // > 0이면 초당 이만큼 세기가 줄어들고 0이 되면 제거
    }

    /// <summary>토템이 파괴되어 갠 구역. 이웃 토템의 안개도 들어오지 않음</summary>
    private class ClearZone
    {
        public Vector3 position;
        public float age;
    }

    private const int MaxClearZones = 32; // 셰이더의 MIASMA_MAX_CLEAR와 같아야 함
    private const int MaxSources = 32; // 셰이더의 MIASMA_MAX_SOURCES와 같아야 함
    private const string ShaderName = "ProjectWS/MiasmaHaze";

    [Tooltip("토템에서 안개 기색이 닿는 반경 (m)")]
    [SerializeField] private float radius = 200f;

    [Tooltip("토템 바로 옆에서의 최대 불투명도 (멀어질수록 옅어짐)")]
    [Range(0f, 1f)]
    [SerializeField] private float maxAlpha = 0.8f;

    [Tooltip("농도 배율. 클수록 토템에서 먼 곳까지 짙게 깔림")]
    [SerializeField] private float density = 3f;

    [Tooltip("거리 감쇠 지수. 클수록 토템 근처에 몰리고 먼 곳은 더 옅어짐")]
    [SerializeField] private float falloffPower = 1.3f;

    [Tooltip("덩어리진 정도 (0이면 고르게 깔리고, 클수록 뭉글뭉글 솟으며 사이가 비침)")]
    [Range(0f, 1f)]
    [SerializeField] private float blotchAmount = 0.6f;

    [Tooltip("덩어리 사이 그늘진 골의 색")]
    [SerializeField] private Color color = new Color(0.05f, 0.015f, 0.08f, 1f);

    [Tooltip("덩어리의 빛 받는 윗면 색")]
    [SerializeField] private Color highlightColor = new Color(0.17f, 0.12f, 0.215f, 1f);

    [Tooltip("안개층 두께 (m). 이 높이까지 물체의 아랫부분이 잠김")]
    [SerializeField] private float fogHeight = 2f;

    [Tooltip("안개가 흐르는 속도 배율 (0이면 멈춤)")]
    [SerializeField] private float flowSpeed = 1f;

    [Tooltip("토템이 파괴되면 안개가 개는 반경 (m). 안쪽 절반은 완전히 걷히고 바깥으로 갈수록 이웃 안개와 이어짐. 0이면 개지 않음")]
    [SerializeField] private float clearedRadius = 35f;

    [Tooltip("파괴 후 안개가 다 개는 데 걸리는 시간 (초)")]
    [SerializeField] private float clearingTime = 2.5f;

    [Tooltip("지면에서 띄우는 높이 (m)")]
    [SerializeField] private float heightAboveGround = 0.08f;

    [Tooltip("평면 반쪽 크기 (m). 화면에 보이는 지면을 덮을 만큼")]
    [SerializeField] private float planeHalfSize = 150f;

    private static readonly int SourcesId = Shader.PropertyToID("_MiasmaSources");
    private static readonly int SourceCountId = Shader.PropertyToID("_MiasmaSourceCount");
    private static readonly int ParamsId = Shader.PropertyToID("_MiasmaHazeParams");
    private static readonly int ColorId = Shader.PropertyToID("_MiasmaHazeColor");
    private static readonly int Params2Id = Shader.PropertyToID("_MiasmaHazeParams2");
    private static readonly int HighlightId = Shader.PropertyToID("_MiasmaHazeHighlight");
    private static readonly int ClearZonesId = Shader.PropertyToID("_MiasmaClearZones");
    private static readonly int ClearCountId = Shader.PropertyToID("_MiasmaClearCount");
    private static readonly int NoiseTexId = Shader.PropertyToID("_MiasmaNoiseTex");

    private static MiasmaHaze s_instance;
    private static readonly List<Source> s_sources = new List<Source>();
    private static readonly List<ClearZone> s_clearZones = new List<ClearZone>();

    private readonly Vector4[] uploadBuffer = new Vector4[MaxSources];
    private readonly Vector4[] clearBuffer = new Vector4[MaxClearZones];
    private readonly List<ClearZone> nearestZones = new List<ClearZone>(MaxClearZones);
    private readonly List<Source> nearest = new List<Source>(MaxSources);
    private Transform plane;
    private Material material;
    private float groundY;
    private float flowTime;
    private Camera depthCamera;
    private MiasmaWake wake;
    private float nextSelectTime;
    private const float SelectInterval = 0.5f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        s_instance = null;
        s_sources.Clear();
        s_clearZones.Clear();
    }

    /// <summary>
    /// 발생원을 등록합니다. 매니저가 없으면 생성합니다.
    /// </summary>
    public static Source Register(Vector3 position)
    {
        EnsureInstance();
        s_clearZones.RemoveAll(zone => HorizontalSqr(zone.position, position) < 1f); // 같은 자리에 토템이 되살아나면 다시 낌
        var source = new Source { position = position, strength = 1f };
        s_sources.Add(source);
        return source;
    }

    /// <summary>즉시 제거</summary>
    public static void Unregister(Source source)
    {
        if (source != null) s_sources.Remove(source);
    }

    /// <summary>duration초에 걸쳐 서서히 사라진 뒤 제거</summary>
    public static void FadeOut(Source source, float duration)
    {
        if (source == null) return;
        source.fadeSpeed = duration > 0f ? source.strength / duration : float.MaxValue;
    }

    /// <summary>토템이 파괴된 자리를 개게 합니다. 안개가 바깥으로 밀려난 뒤 계속 맑게 남습니다.</summary>
    public static void ClearArea(Vector3 position)
    {
        if (s_instance == null || s_instance.clearedRadius <= 0f) return;
        s_clearZones.Add(new ClearZone { position = position });
        s_instance.nextSelectTime = 0f; // 바로 반영
        MiasmaWake.AddBlast(position, s_instance.clearedRadius * 0.3f);
    }

    private static void EnsureInstance()
    {
        if (s_instance != null) return;
        s_instance = FindFirstObjectByType<MiasmaHaze>();
        if (s_instance == null)
        {
            s_instance = new GameObject("[MiasmaHaze]").AddComponent<MiasmaHaze>();
        }
    }

    private void Awake()
    {
        if (s_instance != null && s_instance != this)
        {
            Destroy(this);
            return;
        }
        s_instance = this;
        BuildPlane();
        wake = GetComponent<MiasmaWake>();
        if (wake == null) wake = gameObject.AddComponent<MiasmaWake>();
    }

    private void OnDestroy()
    {
        if (s_instance == this)
        {
            s_instance = null;
            s_clearZones.Clear(); // 씬을 다시 시작하면 안개도 처음 상태로
        }
        if (material != null) Destroy(material);
        if (plane != null) Destroy(plane.gameObject);
    }

    private void BuildPlane()
    {
        Shader shader = Shader.Find(ShaderName);
        if (shader == null)
        {
            Debug.LogWarning($"[MiasmaHaze] '{ShaderName}' 셰이더를 찾을 수 없어 원거리 안개를 표시하지 않습니다.");
            return;
        }

        var go = new GameObject("MiasmaHazePlane");
        go.transform.SetParent(transform, false);
        plane = go.transform;

        var mesh = new Mesh { name = "MiasmaHazePlane" };
        mesh.vertices = new[]
        {
            new Vector3(-1f, 0f, -1f), new Vector3(-1f, 0f, 1f),
            new Vector3(1f, 0f, 1f), new Vector3(1f, 0f, -1f)
        };
        mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();

        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = go.AddComponent<MeshRenderer>();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        material = new Material(shader) { name = "MiasmaHaze" };
        Shader.SetGlobalTexture(NoiseTexId, MiasmaNoise.Texture);
        renderer.sharedMaterial = material;
    }

    private void LateUpdate()
    {
        // 세기 페이드 (파괴된 토템)
        float dt = Time.deltaTime;
        for (int i = s_sources.Count - 1; i >= 0; i--)
        {
            Source s = s_sources[i];
            if (s.fadeSpeed > 0f)
            {
                s.strength -= s.fadeSpeed * dt;
                if (s.strength <= 0f) s_sources.RemoveAt(i);
            }
        }

        for (int i = 0; i < s_clearZones.Count; i++) s_clearZones[i].age += dt;

        Transform player = PlayerPawnManager.ActivePlayerTransform;
        if (plane == null) return;
        if (player == null)
        {
            plane.gameObject.SetActive(false);
            return;
        }

        // 가까운 토템 선택과 지면 높이 갱신은 가끔만 (토템은 움직이지 않음)
        if (Time.time >= nextSelectTime)
        {
            nextSelectTime = Time.time + SelectInterval;
            SelectNearest(player.position);
            EnsureDepthTexture();
            groundY = NavMesh.SamplePosition(player.position, out NavMeshHit hit, 5f, NavMesh.AllAreas) ? hit.position.y : player.position.y;
        }

        bool any = nearest.Count > 0;
        plane.gameObject.SetActive(any);
        if (!any) return;

        plane.position = new Vector3(player.position.x, groundY + heightAboveGround + fogHeight, player.position.z);
        plane.localScale = new Vector3(planeHalfSize, 1f, planeHalfSize);

        int count = 0;
        for (int i = 0; i < nearest.Count; i++)
        {
            Source s = nearest[i];
            if (s.strength <= 0f || !s_sources.Contains(s)) continue;
            uploadBuffer[count++] = new Vector4(s.position.x, s.position.y, s.position.z, Mathf.Clamp01(s.strength));
        }
        for (int i = count; i < MaxSources; i++) uploadBuffer[i] = Vector4.zero;

        for (int i = 0; i < nearestZones.Count; i++)
        {
            ClearZone zone = nearestZones[i];
            float t = 1f - Mathf.Clamp01(zone.age / Mathf.Max(0.01f, clearingTime));
            clearBuffer[i] = new Vector4(zone.position.x, zone.position.y, zone.position.z, clearedRadius * (1f - t * t)); // 빠르게 열리다 느려짐
        }
        Shader.SetGlobalVectorArray(ClearZonesId, clearBuffer);
        Shader.SetGlobalFloat(ClearCountId, nearestZones.Count);

        Shader.SetGlobalVectorArray(SourcesId, uploadBuffer);
        Shader.SetGlobalFloat(SourceCountId, count);
        Shader.SetGlobalVector(ParamsId, new Vector4(radius, maxAlpha, falloffPower, blotchAmount));
        Shader.SetGlobalColor(ColorId, color);
        Shader.SetGlobalColor(HighlightId, highlightColor);
        flowTime += dt * flowSpeed;
        Shader.SetGlobalVector(Params2Id, new Vector4(density, groundY + heightAboveGround, fogHeight, flowTime));

        // 플레이어, 차량, 폭발이 안개를 밀어낸 흔적
        wake.Tick(player.position, groundY + heightAboveGround, fogHeight, dt);
    }

    /// <summary>
    /// 안개에 잠긴 물체를 구분하려면 깊이 텍스처가 필요하므로 메인 카메라에서 켭니다.
    /// </summary>
    private void EnsureDepthTexture()
    {
        Camera cam = Camera.main;
        if (cam == null || cam == depthCamera) return;
        depthCamera = cam;
        cam.GetUniversalAdditionalCameraData().requiresDepthTexture = true;
    }

    /// <summary>
    /// 화면에 영향을 줄 수 있는(평면 범위 + 안개 반경 안) 토템 중 가까운 순으로 최대 32개
    /// </summary>
    private void SelectNearest(Vector3 center)
    {
        nearest.Clear();
        float reach = radius + planeHalfSize * 1.42f;
        float reachSqr = reach * reach;

        for (int i = 0; i < s_sources.Count; i++)
        {
            Source s = s_sources[i];
            float dx = s.position.x - center.x;
            float dz = s.position.z - center.z;
            if (dx * dx + dz * dz <= reachSqr) nearest.Add(s);
        }

        if (nearest.Count > MaxSources)
        {
            nearest.Sort((a, b) =>
                HorizontalSqr(a.position, center).CompareTo(HorizontalSqr(b.position, center)));
            nearest.RemoveRange(MaxSources, nearest.Count - MaxSources);
        }

        // 화면에 보일 수 있는 갠 구역
        nearestZones.Clear();
        float zoneReach = clearedRadius + planeHalfSize * 1.42f;
        for (int i = 0; i < s_clearZones.Count; i++)
        {
            if (HorizontalSqr(s_clearZones[i].position, center) <= zoneReach * zoneReach) nearestZones.Add(s_clearZones[i]);
        }
        if (nearestZones.Count > MaxClearZones)
        {
            nearestZones.Sort((a, b) =>
                HorizontalSqr(a.position, center).CompareTo(HorizontalSqr(b.position, center)));
            nearestZones.RemoveRange(MaxClearZones, nearestZones.Count - MaxClearZones);
        }
    }

    private static float HorizontalSqr(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x;
        float dz = a.z - b.z;
        return dx * dx + dz * dz;
    }
}
