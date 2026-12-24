using UnityEngine;

/// <summary>
/// 바닥에 공격 범위를 표시하는 예고의 공통 부분. 범위 전체를 옅게 깔고 준비하는 동안 채웁니다.
/// </summary>
public abstract class EnemyGroundTelegraph : EnemyAttackTelegraph
{
    private const float GroundOffset = 0.05f;
    private static readonly Color AreaColor = new Color(1f, 0.12f, 0.04f, 0.25f);
    private static readonly Color FillColor = new Color(1f, 0.12f, 0.04f, 0.4f);
    private static readonly Color LockedColor = new Color(1f, 0.85f, 0.15f, 0.75f);
    private static readonly int ColorId = Shader.PropertyToID("_Color");

    private Mesh mesh;
    private MeshRenderer area;
    private MeshRenderer fill;
    private MaterialPropertyBlock propertyBlock;

    protected void Build(Mesh shape)
    {
        propertyBlock = new MaterialPropertyBlock();
        mesh = shape;
        area = CreatePart("Area", 100);
        fill = CreatePart("Fill", 101);
        SetColor(area, AreaColor);
    }

    /// <summary>
    /// 진행도(0~1)만큼 채웠을 때의 크기. 1이면 전체 범위
    /// </summary>
    protected abstract Vector3 GetScale(float progress);

    public override void SetProgress(float progress, bool locked)
    {
        area.transform.localScale = GetScale(1f);
        fill.transform.localScale = GetScale(locked ? 1f : Mathf.Clamp01(progress));
        SetColor(fill, locked ? LockedColor : FillColor);
    }

    public override void SetAim(Vector3 groundPosition, Vector3 direction)
    {
        transform.SetPositionAndRotation(groundPosition + Vector3.up * GroundOffset, Quaternion.LookRotation(direction));
    }

    private MeshRenderer CreatePart(string partName, int sortingOrder)
    {
        var part = new GameObject(partName);
        part.transform.SetParent(transform, false);
        part.AddComponent<MeshFilter>().sharedMesh = mesh;
        var partRenderer = part.AddComponent<MeshRenderer>();
        partRenderer.sharedMaterial = RuntimeMaterials.VertexColorUnlit;
        partRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        partRenderer.receiveShadows = false;
        partRenderer.sortingOrder = sortingOrder; // 토템의 검은 안개보다 나중에 그림
        return partRenderer;
    }

    private void SetColor(MeshRenderer target, Color color)
    {
        propertyBlock.SetColor(ColorId, color);
        target.SetPropertyBlock(propertyBlock);
    }

    private void OnDestroy()
    {
        if (mesh != null) Destroy(mesh);
    }
}
