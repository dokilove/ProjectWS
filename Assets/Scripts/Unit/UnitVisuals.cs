using UnityEngine;
using System.Collections;

public class UnitVisuals : MonoBehaviour
{
    [Header("Weapon Visualizers")]
    [SerializeField] private LineRenderer radiusVisualizer;
    [SerializeField] private FieldOfViewMesh attackRangeVisualizer;
    [SerializeField] private FieldOfViewMesh spreadAngleVisualizer;
    [SerializeField] private LineRenderer targetLineRenderer;
    [SerializeField] private Color aimLineColor = Color.yellow;

    [Header("Melee Visualizers")]
    [SerializeField] private FieldOfViewMesh meleeRangeVisualizer;

    [Header("VFX")]
    [SerializeField] private TrailRenderer evadeTrailRenderer;

    [Tooltip("켜면 회피 꼬리를 코드에서 가늘고 은은한 스타일로 덮어씀 (끄면 프리팹의 TrailRenderer 설정 그대로)")]
    [SerializeField] private bool styleEvadeTrail = true;
    [Tooltip("꼬리 시작 두께 (끝으로 갈수록 0으로 가늘어짐)")]
    [SerializeField] private float evadeTrailWidth = 0.3f;
    [Tooltip("꼬리 색 (알파 = 시작 불투명도, 끝으로 갈수록 투명)")]
    [SerializeField] private Color evadeTrailColor = new Color(0.8f, 1f, 0.85f, 0.35f);

    // --- Dependencies ---
    private Unit _unit;

    public void Init(Unit unit)
    {
        _unit = unit;
    }

    private void Awake()
    {
        if (radiusVisualizer != null)
        {
            radiusVisualizer.startWidth = 0.1f;
            radiusVisualizer.endWidth = 0.1f;
            radiusVisualizer.enabled = false; // Set to false initially
        }

        if (targetLineRenderer != null)
        {
            // 레거시 셰이더는 URP 빌드에서 제외될 수 있으므로, 없으면 항상 포함되는 Sprites/Default로 대체
            Shader lineShader = Shader.Find("Legacy Shaders/Particles/Alpha Blended Premultiply");
            if (lineShader == null) lineShader = Shader.Find("Sprites/Default");
            if (lineShader != null) targetLineRenderer.material = new Material(lineShader);
            targetLineRenderer.startWidth = 0.05f;
            targetLineRenderer.endWidth = 0.05f;
            targetLineRenderer.positionCount = 2;
            targetLineRenderer.enabled = false;
        }

        if (evadeTrailRenderer != null)
        {
            evadeTrailRenderer.enabled = false;
            if (styleEvadeTrail) ApplyEvadeTrailStyle();
        }
        if (meleeRangeVisualizer != null)
        {
            meleeRangeVisualizer.SetActive(false);
        }
        if (spreadAngleVisualizer != null)
        {
            spreadAngleVisualizer.SetActive(false); // Ensure it's off by default
        }
    }

    /// <summary>
    /// 회피 꼬리: 가늘게 시작해 끝으로 0까지 줄어들고, 반투명에서 완전 투명으로 사라지게 설정
    /// </summary>
    private void ApplyEvadeTrailStyle()
    {
        evadeTrailRenderer.widthMultiplier = evadeTrailWidth;
        evadeTrailRenderer.widthCurve = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, 0f));

        var gradient = new Gradient();
        gradient.SetKeys(
            new[] { new GradientColorKey(evadeTrailColor, 0f), new GradientColorKey(evadeTrailColor, 1f) },
            new[] { new GradientAlphaKey(evadeTrailColor.a, 0f), new GradientAlphaKey(0f, 1f) });
        evadeTrailRenderer.colorGradient = gradient;

        evadeTrailRenderer.numCapVertices = 2;
        evadeTrailRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        // 정점 색(그라디언트 알파)을 그대로 쓰는 머티리얼로 교체 (기존 머티리얼은 진한 단색이라 그라디언트가 무시될 수 있음)
        Material material = RuntimeMaterials.VertexColorUnlit;
        if (material != null) evadeTrailRenderer.sharedMaterial = material;
    }

    private void Start()
    {
        // Initial setup for evade trail
        if (evadeTrailRenderer != null && _unit.UnitMove.EvadeData != null)
        {
            evadeTrailRenderer.time = _unit.UnitMove.EvadeData.dodgeDuration + _unit.UnitMove.EvadeData.trailOffset;
        }
    }

    // --- Attack Mode Callbacks ---
    public void OnEnterRangedMode()
    {
        var weaponData = _unit.UnitWeaponSystem.WeaponData;
        if (weaponData != null)
        {
            UpdateRadiusVisualizerBasedOnMode(); // Update radius visualizer for ranged
            if (attackRangeVisualizer != null)
            {
                attackRangeVisualizer.GenerateMesh(weaponData.attackAngle, weaponData.lockOnRadius);
                attackRangeVisualizer.SetActive(true);
            }

            if (spreadAngleVisualizer != null)
            {
                if (weaponData.spreadAngle > 0)
                {
                    spreadAngleVisualizer.GenerateMesh(weaponData.spreadAngle, weaponData.lockOnRadius);
                    spreadAngleVisualizer.SetColor(new Color(1f, 0.5f, 0f, 0.15f));
                    spreadAngleVisualizer.SetActive(true);
                    spreadAngleVisualizer.transform.SetParent(_unit.UnitWeaponSystem.TurretTransform); // Use TurretTransform for correct rotation
                    spreadAngleVisualizer.transform.localPosition = Vector3.zero;
                    spreadAngleVisualizer.transform.localRotation = Quaternion.identity;
                }
                else
                {
                    spreadAngleVisualizer.SetActive(false);
                }
            }
        }
        // Ensure target line is active in ranged mode
        SetAimLineActive(true);
    }

    public void OnEnterMeleeMode()
    {
        if (radiusVisualizer != null)
        {
            radiusVisualizer.enabled = false;
        }

        if (spreadAngleVisualizer != null)
        {
            spreadAngleVisualizer.SetActive(false);
        }
        if (attackRangeVisualizer != null)
        {
            attackRangeVisualizer.SetActive(false);
        }
        // Ensure target line is inactive in melee mode
        SetAimLineActive(false);
    }

    /// <summary>
    /// Updates the main lock-on radius visualizer based on the current attack mode.
    /// </summary>
    private void UpdateRadiusVisualizerBasedOnMode()
    {
        if (radiusVisualizer == null) return;

        float currentRadius = 0f;
        if (_unit.CurrentAttackMode == AttackMode.Ranged && _unit.UnitWeaponSystem.WeaponData != null)
        {
            currentRadius = _unit.UnitWeaponSystem.WeaponData.lockOnRadius;
        }

        if (currentRadius > 0)
        {
            UpdateLockOnRadiusVisualizer(currentRadius);
            radiusVisualizer.enabled = true;
        }
        else
        {
            radiusVisualizer.enabled = false;
        }
    }

    private void Update()
    {
        if (_unit.IsControlledByPlayer)
        {
            // Update aim line based on current mode
            if (_unit.CurrentAttackMode == AttackMode.Ranged)
            {
                var weaponSystem = _unit.UnitWeaponSystem;
                if (weaponSystem != null && weaponSystem.WeaponData != null)
                {
                    // 발사와 같은 방향(GetFireDirection)으로 조준선을 그려 조준선 = 실제 탄도
                    Vector3 muzzle = weaponSystem.FirePoint.position;
                    if (weaponSystem.TryGetDescent(out float descentHeight, out float descentDistance))
                    {
                        UpdateAimLine(muzzle, weaponSystem.GetFireDirection(), weaponSystem.WeaponData.lockOnRadius, descentHeight, descentDistance);
                    }
                    else
                    {
                        UpdateAimLine(muzzle, weaponSystem.GetFireDirection(), weaponSystem.WeaponData.lockOnRadius);
                    }
                }
            }
            else // Melee Mode
            {
                // In melee mode, aim line might not be needed or could use meleeLockOnRadius
                // For now, let's keep it simple and disable it if not explicitly needed.
                SetAimLineActive(false);
            }
        }
        else
        {
            SetAimLineActive(false);
        }
    }

    public void UpdateAimLine(Vector3 startPoint, Vector3 direction, float length)
    {
        if (targetLineRenderer != null)
        {
            targetLineRenderer.enabled = true;
            targetLineRenderer.startColor = aimLineColor;
            targetLineRenderer.endColor = aimLineColor;
            targetLineRenderer.positionCount = 2;
            targetLineRenderer.SetPosition(0, startPoint);
            targetLineRenderer.SetPosition(1, startPoint + direction * length);
        }
    }

    /// <summary>
    /// 조준 지점 높이까지 내려간 뒤 수평으로 이어지는 조준선 (Projectile.SetDescent와 같은 경로)
    /// </summary>
    private void UpdateAimLine(Vector3 startPoint, Vector3 direction, float length, float descentHeight, float descentDistance)
    {
        UpdateAimLine(startPoint, direction, length);
        if (targetLineRenderer == null) return;

        float bend = Mathf.Min(descentDistance, length);
        Vector3 bendPoint = startPoint + direction * bend;
        bendPoint.y = Mathf.Lerp(startPoint.y, descentHeight, bend / descentDistance);
        Vector3 endPoint = startPoint + direction * length;
        endPoint.y = bendPoint.y;

        targetLineRenderer.positionCount = 3;
        targetLineRenderer.SetPosition(1, bendPoint);
        targetLineRenderer.SetPosition(2, endPoint);
    }

    public void SetAimLineActive(bool isActive)
    {
        if (targetLineRenderer != null)
        {
            targetLineRenderer.enabled = isActive;
        }
    }

    public void UpdateLockOnRadiusVisualizer(float radius)
    {
        if (radiusVisualizer == null) return;
        // 바닥에 평평하게 눕힌 원 (카메라 정렬로 찌그러지던 문제 수정)
        GroundRingUtility.Draw(radiusVisualizer, radius);
    }

    /// <summary>
    /// 지정된 히트박스 형태(부채꼴 / 박스 / 원형)에 맞춰 바닥에 공격 범위를 시각화합니다.
    /// </summary>
    public IEnumerator ShowMeleeVisualizer(
        MeleeHitboxShape shape,
        float radius,
        float angle,
        float boxWidth,
        float boxLength,
        float forwardOffset,
        Material overrideMaterial = null,
        float duration = 0.2f)
    {
        if (meleeRangeVisualizer == null) yield break;

        if (overrideMaterial != null)
        {
            meleeRangeVisualizer.SetMaterial(overrideMaterial);
        }

        switch (shape)
        {
            case MeleeHitboxShape.Sector:
                meleeRangeVisualizer.GenerateSectorMesh(angle, radius);
                break;

            case MeleeHitboxShape.Box:
                meleeRangeVisualizer.GenerateBoxMesh(boxWidth, boxLength, forwardOffset);
                break;

            case MeleeHitboxShape.Circle:
                meleeRangeVisualizer.GenerateCircleMesh(radius, forwardOffset);
                break;
        }

        meleeRangeVisualizer.SetActive(true);
        yield return new WaitForSeconds(duration);
        meleeRangeVisualizer.SetActive(false);

        if (overrideMaterial != null)
        {
            meleeRangeVisualizer.RevertMaterial();
        }
    }

    public IEnumerator ShowMeleeVisualizer(float radius, float angle, Material overrideMaterial = null)
    {
        return ShowMeleeVisualizer(MeleeHitboxShape.Sector, radius, angle, 0f, 0f, 0f, overrideMaterial, 0.2f);
    }

    public void SetEvadeTrail(bool isActive)
    {
        if (evadeTrailRenderer == null) return;
        if (isActive)
        {
            evadeTrailRenderer.Clear();
        }
        evadeTrailRenderer.enabled = isActive;
    }
}