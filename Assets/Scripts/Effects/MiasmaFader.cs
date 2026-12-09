using UnityEngine;

/// <summary>
/// 발생원(스폰 토템)이 파괴된 뒤 남은 검은 안개를 서서히 흩어지게 하고 정리합니다. (SpawnerMiasma.Dissipate에서 추가)
/// </summary>
public class MiasmaFader : MonoBehaviour
{
    private static readonly int ColorId = Shader.PropertyToID("_Color");

    private Material material;
    private Color startTint = Color.white;
    private float duration = 3f;
    private float elapsed;

    /// <param name="ownedMaterial">이 안개 전용 머티리얼 (페이드 후 함께 파괴)</param>
    public void Begin(Material ownedMaterial, float fadeDuration)
    {
        material = ownedMaterial;
        duration = Mathf.Max(0.01f, fadeDuration);
        elapsed = 0f;
        if (material != null) startTint = material.GetColor(ColorId);
    }

    private void Update()
    {
        elapsed += Time.deltaTime;
        float t = elapsed / duration;

        if (material != null)
        {
            Color c = startTint;
            c.a *= 1f - Mathf.SmoothStep(0f, 1f, t);
            material.SetColor(ColorId, c);
        }

        if (t >= 1f) Destroy(gameObject);
    }

    private void OnDestroy()
    {
        if (material != null) Destroy(material);
    }
}
