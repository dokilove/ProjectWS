using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 발사체가 착탄/소멸해 비활성화될 때 남아 있던 트레일을 잠깐 유지했다가 서서히 사라지게 하는 잔상.
/// 발사체 오브젝트는 바로 풀로 돌아가고, 트레일 모양만 별도 LineRenderer로 복사해 페이드합니다. (자체 풀 사용)
/// </summary>
[RequireComponent(typeof(LineRenderer))]
public class TrailAfterimage : MonoBehaviour
{
    /// <summary>잔상 최소 유지 시간 (트레일 시간이 이보다 짧아도 이만큼은 보임)</summary>
    public static float MinDuration = 0.18f;

    /// <summary>트레일 시간 대비 잔상 유지 배율</summary>
    public static float DurationMultiplier = 1.5f;

    private static readonly List<TrailAfterimage> s_pool = new List<TrailAfterimage>();
    private static Vector3[] s_buffer = new Vector3[64];
    private static bool s_quitting;

    private LineRenderer line;
    private Color baseStartColor;
    private Color baseEndColor;
    private float baseWidth;
    private float duration;
    private float elapsed;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        s_pool.Clear();
        s_quitting = false;
        Application.quitting -= OnQuitting;
        Application.quitting += OnQuitting;
    }

    private static void OnQuitting() => s_quitting = true;

    /// <summary>
    /// 트레일의 현재 모양을 복사해 잔상을 생성합니다. headPosition은 발사체의 마지막 위치(착탄 지점).
    /// </summary>
    public static void Spawn(TrailRenderer trail, Vector3 headPosition)
    {
        if (s_quitting || trail == null || !trail.enabled) return;

        int count = trail.positionCount;
        if (count < 1) return;

        if (s_buffer.Length < count + 1) s_buffer = new Vector3[Mathf.NextPowerOfTwo(count + 1)];
        trail.GetPositions(s_buffer);

        // 0번이 머리(최신 점)가 되도록 정렬: 머리 위치에 더 가까운 쪽 끝을 앞으로
        bool lastIsNewest = (s_buffer[count - 1] - headPosition).sqrMagnitude < (s_buffer[0] - headPosition).sqrMagnitude;
        if (lastIsNewest) System.Array.Reverse(s_buffer, 0, count);

        // 머리 앞에 착탄 지점을 붙여 꼬리가 맞은 곳까지 이어지게
        System.Array.Copy(s_buffer, 0, s_buffer, 1, count);
        s_buffer[0] = headPosition;
        count++;

        TrailAfterimage ghost = GetFromPool();
        if (ghost == null) return;
        ghost.Begin(trail, s_buffer, count);
    }

    private static TrailAfterimage GetFromPool()
    {
        for (int i = s_pool.Count - 1; i >= 0; i--)
        {
            TrailAfterimage g = s_pool[i];
            if (g == null) { s_pool.RemoveAt(i); continue; }
            if (!g.gameObject.activeSelf) return g;
        }

        var go = new GameObject("TrailAfterimage");
        go.SetActive(false);
        var line = go.AddComponent<LineRenderer>();
        line.useWorldSpace = true;
        line.alignment = LineAlignment.View;
        line.numCapVertices = 2;
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        line.receiveShadows = false;
        var ghost = go.AddComponent<TrailAfterimage>();
        ghost.line = line;
        s_pool.Add(ghost);
        return ghost;
    }

    private void Begin(TrailRenderer trail, Vector3[] positions, int count)
    {
        if (line == null) line = GetComponent<LineRenderer>();

        line.sharedMaterial = trail.sharedMaterial;
        line.widthCurve = trail.widthCurve;
        baseWidth = trail.widthMultiplier;
        line.widthMultiplier = baseWidth;
        baseStartColor = trail.startColor;
        baseEndColor = trail.endColor;
        line.startColor = baseStartColor;
        line.endColor = baseEndColor;

        line.positionCount = count;
        line.SetPositions(positions);

        duration = Mathf.Max(MinDuration, trail.time * DurationMultiplier);
        elapsed = 0f;
        gameObject.SetActive(true);
    }

    private void Update()
    {
        elapsed += Time.deltaTime;
        float t = elapsed / duration;
        if (t >= 1f)
        {
            gameObject.SetActive(false);
            return;
        }

        // ease-out으로 투명해지며 살짝 가늘어짐
        float fade = 1f - t * t;
        line.startColor = new Color(baseStartColor.r, baseStartColor.g, baseStartColor.b, baseStartColor.a * fade);
        line.endColor = new Color(baseEndColor.r, baseEndColor.g, baseEndColor.b, baseEndColor.a * fade);
        line.widthMultiplier = baseWidth * Mathf.Lerp(1f, 0.4f, t);
    }
}
