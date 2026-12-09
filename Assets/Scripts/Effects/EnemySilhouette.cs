using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 장애물에 가려진 적을 실루엣으로 표시합니다.
/// - 교전(추격) 중인 적: 거리와 상관없이 경계 색 실루엣
/// - 대기/복귀 중인 적: 플레이어 근처(showRange)일 때만 기본 색 실루엣
/// 머티리얼 배열은 EnemyHitFeedback이 함께 관리합니다 (피격 번쩍임과 충돌하지 않도록).
/// EnemyAI가 없으면 자동으로 추가합니다.
/// </summary>
[DisallowMultipleComponent]
public class EnemySilhouette : MonoBehaviour
{
    private enum Mode { Off, Idle, Alert }

    [Tooltip("대기 중인 적은 플레이어와 이 거리 안일 때만 실루엣 표시 (0이면 대기 중에는 표시 안 함)")]
    [SerializeField] private float showRange = 25f;

    [Tooltip("교전(추격) 중인 적은 거리와 상관없이 표시")]
    [SerializeField] private bool alwaysShowWhenChasing = true;

    [SerializeField] private Color idleColor = new Color(0.85f, 0.85f, 0.85f, 0.4f);
    [SerializeField] private Color alertColor = new Color(1f, 0.25f, 0.2f, 0.6f);

    private const float UpdateInterval = 0.25f;
    private const string ShaderName = "ProjectWS/EnemySilhouette";
    private static readonly int ColorId = Shader.PropertyToID("_SilhouetteColor");

    // 표시(스텐실) 패스와 색칠 패스를 서로 다른 렌더 큐의 머티리얼로 분리:
    // 모든 적의 '보이는 부분 표시'가 끝난 뒤에 색칠해야, 여러 렌더러로 된 적이 자기 몸(다른 파츠)에 가린 부분을 칠하지 않음
    private const int MarkQueue = 3040;  // Transparent+40
    private const int DrawQueue = 3050;  // Transparent+50
    private const string MarkPassTag = "SRPDefaultUnlit";
    private const string DrawPassTag = "UniversalForwardOnly";

    // 같은 색은 머티리얼 하나를 공유 (SRP Batcher 유지)
    private static readonly Dictionary<Color, Material[]> s_materials = new Dictionary<Color, Material[]>();
    private static Material s_markMaterial;
    private static Shader s_shader;
    private static bool s_shaderMissingLogged;

    private EnemyAI enemyAI;
    private EnemyHitFeedback hitFeedback;
    private Mode currentMode = Mode.Off;
    private float nextUpdateTime;

    private void Awake()
    {
        enemyAI = GetComponent<EnemyAI>();
        if (enemyAI == null) enemyAI = GetComponentInParent<EnemyAI>();
    }

    private void Start()
    {
        // EnemyHealth.Awake에서 자동 추가되므로 Start에서 찾음
        hitFeedback = GetComponent<EnemyHitFeedback>();
        if (hitFeedback == null) hitFeedback = GetComponentInChildren<EnemyHitFeedback>();
        if (hitFeedback == null) hitFeedback = GetComponentInParent<EnemyHitFeedback>();
    }

    private void OnEnable()
    {
        nextUpdateTime = 0f;
    }

    private void OnDisable()
    {
        Apply(Mode.Off);
    }

    private void Update()
    {
        if (Time.time < nextUpdateTime) return;
        nextUpdateTime = Time.time + UpdateInterval;
        Apply(DecideMode());
    }

    private Mode DecideMode()
    {
        if (enemyAI == null || enemyAI.IsDormant) return Mode.Off;

        if (alwaysShowWhenChasing && enemyAI.State == EnemyAI.AIState.Chase) return Mode.Alert;

        if (showRange > 0f)
        {
            Transform player = PlayerPawnManager.ActivePlayerTransform;
            if (player != null)
            {
                Vector3 d = player.position - transform.position;
                d.y = 0f;
                if (d.sqrMagnitude <= showRange * showRange) return Mode.Idle;
            }
        }
        return Mode.Off;
    }

    private void Apply(Mode mode)
    {
        if (mode == currentMode) return;
        if (hitFeedback == null)
        {
            currentMode = Mode.Off;
            return;
        }

        currentMode = mode;
        Material[] overlays = mode == Mode.Off ? null : GetMaterials(mode == Mode.Alert ? alertColor : idleColor);
        hitFeedback.SetOverlayMaterials(overlays);
    }

    private static Material[] GetMaterials(Color color)
    {
        if (s_materials.TryGetValue(color, out Material[] mats) && mats[0] != null && mats[1] != null) return mats;

        if (s_shader == null) s_shader = Shader.Find(ShaderName);
        if (s_shader == null)
        {
            if (!s_shaderMissingLogged)
            {
                Debug.LogWarning($"[EnemySilhouette] '{ShaderName}' 셰이더를 찾을 수 없어 실루엣을 표시하지 않습니다.");
                s_shaderMissingLogged = true;
            }
            return null;
        }

        if (s_markMaterial == null)
        {
            s_markMaterial = new Material(s_shader) { name = "EnemySilhouette (Mark)", renderQueue = MarkQueue };
            s_markMaterial.SetShaderPassEnabled(DrawPassTag, false);
        }

        var draw = new Material(s_shader) { name = $"EnemySilhouette ({ColorUtility.ToHtmlStringRGBA(color)})", renderQueue = DrawQueue };
        draw.SetShaderPassEnabled(MarkPassTag, false);
        draw.SetColor(ColorId, color);

        mats = new[] { s_markMaterial, draw };
        s_materials[color] = mats;
        return mats;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        s_materials.Clear();
        s_markMaterial = null;
        s_shader = null;
        s_shaderMissingLogged = false;
    }
}
