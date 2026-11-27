using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 바닥에 얇은 원이 퍼지며 사라지는 절제된 링 이펙트 (저스트 회피 등).
/// 불릿 타임(timeScale 감소) 중에도 일정한 속도로 보이도록 unscaled time으로 재생합니다.
/// 오브젝트는 내부 풀에서 재사용합니다.
/// </summary>
public class DodgeRingEffect : MonoBehaviour
{
    private const int Segments = 48;
    private static readonly Stack<DodgeRingEffect> s_pool = new Stack<DodgeRingEffect>();
    private static Transform s_root;

    private LineRenderer line;
    private readonly Vector3[] points = new Vector3[Segments];
    private Vector3 center;
    private float startRadius;
    private float endRadius;
    private float duration;
    private float width;
    private Color color;
    private float elapsed;

    /// <summary>
    /// 링 이펙트를 재생합니다.
    /// </summary>
    /// <param name="position">중심 (바닥 높이로 사용)</param>
    /// <param name="color">색 (알파 = 시작 불투명도)</param>
    /// <param name="startRadius">시작 반지름</param>
    /// <param name="endRadius">끝 반지름</param>
    /// <param name="duration">재생 시간 (실제 시간 기준 초)</param>
    /// <param name="width">선 두께</param>
    public static void Play(Vector3 position, Color color, float startRadius, float endRadius, float duration, float width)
    {
        DodgeRingEffect effect = null;
        while (s_pool.Count > 0 && effect == null)
        {
            effect = s_pool.Pop(); // 씬 전환으로 파괴된 항목은 건너뜀
        }
        if (effect == null)
        {
            effect = Create();
            if (effect == null) return;
        }

        effect.center = position + Vector3.up * 0.05f;
        effect.color = color;
        effect.startRadius = startRadius;
        effect.endRadius = endRadius;
        effect.duration = Mathf.Max(0.01f, duration);
        effect.width = width;
        effect.elapsed = 0f;
        effect.gameObject.SetActive(true);
        effect.UpdateRing(0f);
    }

    private static DodgeRingEffect Create()
    {
        Material material = RuntimeMaterials.VertexColorUnlit;
        if (material == null) return null;

        if (s_root == null)
        {
            s_root = new GameObject("[DodgeRingEffects]").transform;
        }

        var go = new GameObject("DodgeRing");
        go.transform.SetParent(s_root, false);
        go.SetActive(false);

        var effect = go.AddComponent<DodgeRingEffect>();
        var line = go.AddComponent<LineRenderer>();
        line.useWorldSpace = true;
        line.loop = true;
        line.positionCount = Segments;
        line.numCornerVertices = 0;
        line.numCapVertices = 0;
        line.alignment = LineAlignment.View;
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        line.receiveShadows = false;
        line.sharedMaterial = material;
        effect.line = line;
        return effect;
    }

    private void Update()
    {
        elapsed += Time.unscaledDeltaTime;
        float t = elapsed / duration;
        if (t >= 1f)
        {
            gameObject.SetActive(false);
            s_pool.Push(this);
            return;
        }
        UpdateRing(t);
    }

    private void UpdateRing(float t)
    {
        // 빠르게 퍼졌다가 감속 (ease-out), 동시에 옅어지고 가늘어짐
        float eased = 1f - (1f - t) * (1f - t) * (1f - t);
        float radius = Mathf.Lerp(startRadius, endRadius, eased);

        float step = Mathf.PI * 2f / Segments;
        for (int i = 0; i < Segments; i++)
        {
            float a = step * i;
            points[i] = center + new Vector3(Mathf.Sin(a) * radius, 0f, Mathf.Cos(a) * radius);
        }
        line.SetPositions(points);

        float fade = 1f - t;
        Color c = color;
        c.a *= fade * fade;
        line.startColor = c;
        line.endColor = c;
        line.widthMultiplier = width * Mathf.Lerp(1f, 0.4f, t);
    }
}
