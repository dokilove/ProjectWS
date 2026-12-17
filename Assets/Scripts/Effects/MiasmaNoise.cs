using UnityEngine;

/// <summary>
/// 검은 안개(MiasmaHaze, SpawnerMiasma)가 함께 쓰는 이음매 없는 노이즈. 런타임에 한 번만 만들어 공유합니다.
/// </summary>
public static class MiasmaNoise
{
    private const int TextureSize = 256;
    private const int BasePeriod = 4; // 텍스처 한 장에 들어가는 가장 큰 덩어리의 수 (한 변 기준)

    private static Texture2D s_texture;

    /// <summary>반복 가능한 노이즈 텍스처. R = 부드러운 구름, G = 둥글게 부푼 덩어리 (0~1)</summary>
    public static Texture2D Texture
    {
        get
        {
            if (s_texture != null) return s_texture;

            var tex = new Texture2D(TextureSize, TextureSize, TextureFormat.RGBA32, true, true)
            {
                name = "MiasmaNoise",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear
            };

            var pixels = new Color32[TextureSize * TextureSize];
            for (int y = 0; y < TextureSize; y++)
            {
                for (int x = 0; x < TextureSize; x++)
                {
                    float u = (float)x / TextureSize;
                    float v = (float)y / TextureSize;
                    byte r = (byte)(Mathf.Clamp01(Cloud(u, v)) * 255f);
                    byte g = (byte)(Mathf.Clamp01(Billow(u, v)) * 255f);
                    pixels[y * TextureSize + x] = new Color32(r, g, 0, 255);
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(true, true);
            s_texture = tex;
            return tex;
        }
    }

    /// <summary>부드러운 구름 노이즈 (약 0~1, u/v가 1 늘 때마다 반복)</summary>
    public static float Cloud(float u, float v)
    {
        float sum = 0f;
        float amplitude = 0.5f;
        int period = BasePeriod;
        for (int i = 0; i < 5; i++)
        {
            sum += Gradient(u * period, v * period, period, i) * amplitude;
            period *= 2;
            amplitude *= 0.5f;
        }
        return 0.5f + sum * 1.1f;
    }

    private static float Billow(float u, float v)
    {
        float sum = 0f;
        float amplitude = 0.6f;
        int period = BasePeriod;
        for (int i = 0; i < 4; i++)
        {
            // 골은 좁고 봉우리는 둥근 뭉게구름 모양
            sum += Mathf.Sqrt(Mathf.Abs(Gradient(u * period, v * period, period, i + 11))) * amplitude;
            period *= 2;
            amplitude *= 0.45f;
        }
        return sum;
    }

    // 주기가 있는 그라디언트 노이즈 (약 -0.7~0.7)
    private static float Gradient(float x, float y, int period, int seed)
    {
        int x0 = Mathf.FloorToInt(x);
        int y0 = Mathf.FloorToInt(y);
        float fx = x - x0;
        float fy = y - y0;
        float ux = fx * fx * fx * (fx * (fx * 6f - 15f) + 10f);
        float uy = fy * fy * fy * (fy * (fy * 6f - 15f) + 10f);

        float bottom = Mathf.Lerp(Corner(x0, y0, fx, fy, period, seed), Corner(x0 + 1, y0, fx - 1f, fy, period, seed), ux);
        float top = Mathf.Lerp(Corner(x0, y0 + 1, fx, fy - 1f, period, seed), Corner(x0 + 1, y0 + 1, fx - 1f, fy - 1f, period, seed), ux);
        return Mathf.Lerp(bottom, top, uy);
    }

    private static float Corner(int ix, int iy, float dx, float dy, int period, int seed)
    {
        ix = ((ix % period) + period) % period;
        iy = ((iy % period) + period) % period;
        unchecked
        {
            uint h = (uint)(ix * 374761393 + iy * 668265263 + seed * 1442695041);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            float angle = (h & 0xFFFF) / 65536f * Mathf.PI * 2f;
            return Mathf.Cos(angle) * dx + Mathf.Sin(angle) * dy;
        }
    }
}
