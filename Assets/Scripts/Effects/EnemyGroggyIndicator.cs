using UnityEngine;

/// <summary>
/// 기절 표시: 머리 위에서 노란 빛 세 개가 돕니다.
/// </summary>
public class EnemyGroggyIndicator : MonoBehaviour
{
    private const int DotCount = 3;
    private const float DotSize = 0.55f;
    private const float TurnSpeed = 270f; // 초당 각도
    private const float CameraOffset = 12f; // 벽에 부딪혀 기절한 자리가 벽 뒤에 가려져도 보이도록 카메라 쪽으로 띄움 (직교 카메라)
    private static readonly Color DotColor = new Color(1f, 0.85f, 0.15f, 1f);

    private readonly Transform[] dots = new Transform[DotCount];
    private Transform target;
    private float height;
    private float radius;

    public static EnemyGroggyIndicator Create(Transform target, float height, float radius)
    {
        var go = new GameObject("EnemyGroggyIndicator");
        go.SetActive(false);
        var instance = go.AddComponent<EnemyGroggyIndicator>();
        instance.target = target;
        instance.height = height;
        instance.radius = radius;

        var quad = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
        var block = new MaterialPropertyBlock();
        block.SetTexture("_MainTex", RuntimeMaterials.SoftDot);
        block.SetColor("_Color", DotColor);
        for (int i = 0; i < DotCount; i++)
        {
            var dot = new GameObject("Dot");
            dot.transform.SetParent(go.transform, false);
            dot.transform.localScale = Vector3.one * DotSize;
            dot.AddComponent<MeshFilter>().sharedMesh = quad;
            var dotRenderer = dot.AddComponent<MeshRenderer>();
            dotRenderer.sharedMaterial = RuntimeMaterials.VertexColorUnlit;
            dotRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            dotRenderer.receiveShadows = false;
            dotRenderer.sortingOrder = 100; // 토템의 검은 안개보다 나중에 그림
            dotRenderer.SetPropertyBlock(block);
            instance.dots[i] = dot.transform;
        }
        return instance;
    }

    private void LateUpdate()
    {
        if (target == null) return;
        transform.position = target.position + Vector3.up * height;

        Camera cam = Camera.main;
        for (int i = 0; i < DotCount; i++)
        {
            float angle = Time.time * TurnSpeed + 360f / DotCount * i;
            dots[i].localPosition = Quaternion.AngleAxis(angle, Vector3.up) * Vector3.forward * radius;
            if (cam == null) continue;
            dots[i].rotation = cam.transform.rotation;
            if (cam.orthographic) dots[i].position -= cam.transform.forward * CameraOffset;
        }
    }
}
