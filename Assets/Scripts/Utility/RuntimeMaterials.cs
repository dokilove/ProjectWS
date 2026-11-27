using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// 코드에서 생성하는 Line/Trail/Particle 렌더러 및 피격 연출용 기본 머티리얼을 한 번만 만들어 공유합니다.
/// (사용할 때마다 new Material을 만들면 머티리얼 인스턴스가 계속 늘어나므로)
/// </summary>
public static class RuntimeMaterials
{
    private static Material s_vertexColorUnlit;
    private static Material s_hitFlash;
    private static Material s_additiveParticle;
    private static Texture2D s_softDot;
    private static Material s_ghostAdditive;

    /// <summary>
    /// 잔상(Afterimage)용 가산 블렌딩 언릿 머티리얼. 색/알파는 MaterialPropertyBlock의 _BaseColor/_Color로 지정합니다.
    /// </summary>
    public static Material GhostAdditive
    {
        get
        {
            if (s_ghostAdditive == null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
                if (shader != null)
                {
                    var mat = new Material(shader) { name = "RuntimeGhostAdditive" };
                    mat.SetFloat("_Surface", 1f);   // Transparent
                    mat.SetFloat("_Blend", 2f);     // Additive
                    mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                    mat.SetFloat("_DstBlend", (float)BlendMode.One);
                    mat.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
                    mat.SetFloat("_DstBlendAlpha", (float)BlendMode.One);
                    mat.SetFloat("_ZWrite", 0f);
                    mat.SetFloat("_Cull", 2f);      // Back
                    mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    mat.renderQueue = (int)RenderQueue.Transparent;
                    mat.SetColor("_BaseColor", Color.white);
                    s_ghostAdditive = mat;
                }
                else
                {
                    shader = Shader.Find("Sprites/Default");
                    if (shader != null) s_ghostAdditive = new Material(shader) { name = "RuntimeGhostFallback" };
                }
            }
            return s_ghostAdditive;
        }
    }

    /// <summary>
    /// 정점 색상(Gradient)을 그대로 쓰는 알파 블렌딩 언릿 머티리얼.
    /// Sprites/Default는 항상 빌드에 포함되므로 URP에서도 안전하게 사용할 수 있습니다.
    /// </summary>
    public static Material VertexColorUnlit
    {
        get
        {
            if (s_vertexColorUnlit == null)
            {
                Shader shader = Shader.Find("Sprites/Default");
                if (shader != null)
                {
                    s_vertexColorUnlit = new Material(shader) { name = "RuntimeVertexColorUnlit" };
                }
            }
            return s_vertexColorUnlit;
        }
    }

    /// <summary>
    /// 피격 순간 메시 전체를 단색으로 덮는 불투명 언릿 머티리얼 (조명/밤낮과 무관하게 항상 밝게 보임).
    /// 색상은 MaterialPropertyBlock의 _BaseColor/_Color로 지정합니다.
    /// </summary>
    public static Material HitFlash
    {
        get
        {
            if (s_hitFlash == null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
                if (shader == null) shader = Shader.Find("Sprites/Default");
                if (shader != null)
                {
                    s_hitFlash = new Material(shader) { name = "RuntimeHitFlash" };
                    if (s_hitFlash.HasProperty("_BaseColor")) s_hitFlash.SetColor("_BaseColor", Color.white);
                    if (s_hitFlash.HasProperty("_Color")) s_hitFlash.SetColor("_Color", Color.white);
                }
            }
            return s_hitFlash;
        }
    }

    /// <summary>
    /// 스파크/섬광 파티클용 가산(Additive) 머티리얼. 부드러운 원형 텍스처를 사용합니다.
    /// URP Particles/Unlit이 없으면 Sprites/Default(알파 블렌딩)로 대체합니다.
    /// </summary>
    public static Material AdditiveParticle
    {
        get
        {
            if (s_additiveParticle == null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
                if (shader != null)
                {
                    var mat = new Material(shader) { name = "RuntimeAdditiveParticle" };
                    mat.SetFloat("_Surface", 1f);   // Transparent
                    mat.SetFloat("_Blend", 2f);     // Additive
                    mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                    mat.SetFloat("_DstBlend", (float)BlendMode.One);
                    mat.SetFloat("_ZWrite", 0f);
                    mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    mat.renderQueue = (int)RenderQueue.Transparent;
                    if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", SoftDot);
                    if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.white);
                    s_additiveParticle = mat;
                }
                else
                {
                    shader = Shader.Find("Sprites/Default");
                    if (shader != null)
                    {
                        s_additiveParticle = new Material(shader) { name = "RuntimeParticleFallback", mainTexture = SoftDot };
                    }
                }
            }
            return s_additiveParticle;
        }
    }

    /// <summary>
    /// 중심이 밝고 가장자리가 투명한 원형 텍스처 (파티클용).
    /// </summary>
    public static Texture2D SoftDot
    {
        get
        {
            if (s_softDot == null)
            {
                const int size = 32;
                s_softDot = new Texture2D(size, size, TextureFormat.RGBA32, false)
                {
                    name = "RuntimeSoftDot",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };

                var pixels = new Color32[size * size];
                float half = (size - 1) * 0.5f;
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        float dx = (x - half) / half;
                        float dy = (y - half) / half;
                        float d = Mathf.Clamp01(Mathf.Sqrt(dx * dx + dy * dy));
                        float a = 1f - d;
                        a *= a; // 중심부 집중
                        pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                    }
                }
                s_softDot.SetPixels32(pixels);
                s_softDot.Apply(false, true);
            }
            return s_softDot;
        }
    }
}
