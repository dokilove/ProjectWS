using UnityEngine;

/// <summary>
/// 피격 스파크와 순간 섬광을 뿌리는 전역 파티클 이미터.
/// 적마다 파티클 시스템을 두지 않고, 씬에 하나만 만들어 ParticleSystem.Emit으로 원하는 위치에 뿌립니다.
/// (적이 죽어 즉시 비활성화돼도 파티클은 계속 보임)
/// </summary>
public static class HitSparkEmitter
{
    private static ParticleSystem s_sparks;
    private static ParticleSystem s_flash;

    /// <summary>
    /// 피격 지점에서 타격 방향으로 퍼지는 스파크와 섬광을 생성합니다.
    /// </summary>
    /// <param name="position">피격 지점</param>
    /// <param name="direction">타격 방향(수평). 0이면 사방으로 퍼짐</param>
    /// <param name="sparkCount">스파크 개수</param>
    /// <param name="sparkSpeed">스파크 최대 속도</param>
    /// <param name="sparkColor">스파크 색</param>
    /// <param name="flashSize">섬광 크기 (0이면 섬광 생략)</param>
    /// <param name="flashColor">섬광 색</param>
    public static void Play(Vector3 position, Vector3 direction, int sparkCount, float sparkSpeed, Color sparkColor, float flashSize, Color flashColor)
    {
        if (!EnsureCreated()) return;

        direction.y = 0f;
        bool hasDirection = direction.sqrMagnitude > 0.0001f;
        if (hasDirection) direction.Normalize();

        var emit = new ParticleSystem.EmitParams { applyShapeToPosition = false };

        for (int i = 0; i < sparkCount; i++)
        {
            Vector3 dir;
            if (hasDirection)
            {
                // 타격 방향 기준 ±60도 부채꼴 + 약간 위로
                float yaw = Random.Range(-60f, 60f);
                dir = Quaternion.AngleAxis(yaw, Vector3.up) * direction;
            }
            else
            {
                Vector2 r = Random.insideUnitCircle.normalized;
                dir = new Vector3(r.x, 0f, r.y);
            }
            dir.y = Random.Range(0.15f, 0.9f);

            emit.position = position;
            emit.velocity = dir.normalized * (sparkSpeed * Random.Range(0.45f, 1f));
            emit.startLifetime = Random.Range(0.15f, 0.35f);
            emit.startSize = Random.Range(0.06f, 0.12f);
            emit.startColor = sparkColor;
            s_sparks.Emit(emit, 1);
        }

        if (flashSize > 0f)
        {
            var flash = new ParticleSystem.EmitParams
            {
                applyShapeToPosition = false,
                position = position,
                velocity = Vector3.zero,
                startLifetime = 0.09f,
                startSize = flashSize,
                startColor = flashColor
            };
            s_flash.Emit(flash, 1);
        }
    }

    private static bool EnsureCreated()
    {
        if (s_sparks != null && s_flash != null) return true;

        Material material = RuntimeMaterials.AdditiveParticle;
        if (material == null) return false;

        var root = new GameObject("[HitSparkEmitter]");
        s_sparks = CreateSystem(root.transform, "Sparks", material, true);
        s_flash = CreateSystem(root.transform, "Flash", material, false);
        return true;
    }

    private static ParticleSystem CreateSystem(Transform parent, string name, Material material, bool isSpark)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);

        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

        var main = ps.main;
        main.loop = true;
        main.playOnAwake = false;
        main.startSpeed = 0f;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = isSpark ? 1000 : 100;
        main.gravityModifier = isSpark ? 1.5f : 0f;
        main.scalingMode = ParticleSystemScalingMode.Hierarchy;

        // 수동 Emit만 사용
        var emission = ps.emission;
        emission.enabled = false;
        var shape = ps.shape;
        shape.enabled = false;

        // 수명에 따라 작아짐(스파크) / 커지며 사라짐(섬광)
        var sizeOverLifetime = ps.sizeOverLifetime;
        sizeOverLifetime.enabled = true;
        sizeOverLifetime.size = isSpark
            ? new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 0f))
            : new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, 0.6f, 1f, 1.3f));

        var colorOverLifetime = ps.colorOverLifetime;
        colorOverLifetime.enabled = true;
        var gradient = new Gradient();
        gradient.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(isSpark ? 0.8f : 0.6f, 0.5f), new GradientAlphaKey(0f, 1f) });
        colorOverLifetime.color = gradient;

        if (isSpark)
        {
            // 공기 저항으로 빠르게 감속 → 튀었다가 멈추는 느낌
            var limit = ps.limitVelocityOverLifetime;
            limit.enabled = true;
            limit.limit = 100f; // 속도 상한은 사실상 없음 (drag만 사용)
            limit.dampen = 0f;
            limit.drag = 4f;
        }

        var renderer = go.GetComponent<ParticleSystemRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        if (isSpark)
        {
            // 속도 방향으로 늘어난 선 형태
            renderer.renderMode = ParticleSystemRenderMode.Stretch;
            renderer.velocityScale = 0.05f;
            renderer.lengthScale = 2f;
        }
        else
        {
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
        }

        ps.Play();
        return ps;
    }
}
