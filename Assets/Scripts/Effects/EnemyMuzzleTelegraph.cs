using UnityEngine;

/// <summary>
/// 적 사격 예고: 준비하는 동안 총구의 빛이 점점 커지고, 조준이 고정되면 밝게 번쩍입니다.
/// 적의 비균일 스케일과 피격 스쿼시에 찌그러지지 않도록 자식으로 두지 않고 총구를 따라다닙니다.
/// </summary>
public class EnemyMuzzleTelegraph : EnemyAttackTelegraph
{
    private const float MinSize = 0.8f;
    private const float MaxSize = 2.4f;
    private const float LockedSize = 3.2f;
    private const float CameraOffset = 1.6f; // 적의 몸이나 바닥에 파묻히지 않도록 카메라 쪽으로 띄움
    private static readonly Color ChargeColor = new Color(1f, 0.12f, 0.04f, 1f);
    private static readonly Color LockedColor = new Color(1f, 0.85f, 0.15f, 1f);
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static Mesh s_quad;

    private Transform muzzle;
    private MeshRenderer meshRenderer;
    private MaterialPropertyBlock propertyBlock;

    public static EnemyMuzzleTelegraph Create(Transform muzzle)
    {
        if (s_quad == null) s_quad = Resources.GetBuiltinResource<Mesh>("Quad.fbx");

        var go = new GameObject("EnemyMuzzleTelegraph");
        go.SetActive(false);
        go.AddComponent<MeshFilter>().sharedMesh = s_quad;

        var instance = go.AddComponent<EnemyMuzzleTelegraph>();
        instance.muzzle = muzzle;
        instance.propertyBlock = new MaterialPropertyBlock();
        instance.propertyBlock.SetTexture("_MainTex", RuntimeMaterials.SoftDot);
        instance.meshRenderer = go.AddComponent<MeshRenderer>();
        // 밝은 바닥에서도 보이도록 가산이 아닌 알파 블렌딩 사용
        instance.meshRenderer.sharedMaterial = RuntimeMaterials.VertexColorUnlit;
        instance.meshRenderer.sortingOrder = 100; // 토템의 검은 안개에 가려지지 않도록 나중에 그림
        instance.meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        instance.meshRenderer.receiveShadows = false;
        return instance;
    }

    public override void Show()
    {
        Follow();
        base.Show();
    }

    public override void SetProgress(float progress, bool locked)
    {
        progress = Mathf.Clamp01(progress);
        transform.localScale = Vector3.one * (locked ? LockedSize : Mathf.Lerp(MinSize, MaxSize, progress));

        Color color = locked ? LockedColor : ChargeColor;
        color.a = locked ? 1f : Mathf.Lerp(0.4f, 1f, progress);
        propertyBlock.SetColor(ColorId, color);
        meshRenderer.SetPropertyBlock(propertyBlock);
    }

    private void LateUpdate()
    {
        Follow();
    }

    private void Follow()
    {
        if (muzzle == null) return;
        transform.position = muzzle.position;
        Camera cam = Camera.main;
        if (cam == null) return;
        transform.rotation = cam.transform.rotation;
        // 원근 카메라에서는 카메라를 향해 띄워야 화면에서 총구와 어긋나지 않음
        Vector3 toCamera = cam.orthographic ? -cam.transform.forward : (cam.transform.position - transform.position).normalized;
        transform.position += toCamera * CameraOffset;
    }
}
