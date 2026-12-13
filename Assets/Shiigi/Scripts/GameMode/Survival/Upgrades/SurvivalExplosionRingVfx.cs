using UnityEngine;

/// <summary>
/// 死体爆破などの範囲爆発スキル発動時にワールド空間で素早く拡大フェードアウトする軽量リングVFX。
/// </summary>
public class SurvivalExplosionRingVfx : MonoBehaviour
{
    private const float EffectDuration = 0.32f;

    private static Sprite s_cachedRingSprite;
    private static Material s_cachedUnlitMaterial;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticCache()
    {
        s_cachedRingSprite = null;
        s_cachedUnlitMaterial = null;
    }

    private SpriteRenderer _spriteRenderer;
    private float _targetDiameter;
    private float _elapsed;

    public static SurvivalExplosionRingVfx Spawn(Vector3 position, float radius, Color? customColor = null)
    {
        var go = new GameObject("SurvivalExplosionRingVfx");
        go.transform.position = position;
        go.transform.localScale = Vector3.one * 0.2f;

        Color ringColor = customColor ?? new Color(1.0f, 0.52f, 0.14f, 0.95f);

        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = GetOrCreateRingSprite();
        sr.sortingOrder = 16;
        sr.color = ringColor;
        Material unlit = GetOrCreateUnlitMaterial();
        if (unlit != null)
        {
            sr.sharedMaterial = unlit;
        }

        var vfx = go.AddComponent<SurvivalExplosionRingVfx>();
        vfx._spriteRenderer = sr;
        vfx._targetDiameter = Mathf.Max(1.0f, radius * 2f);
        return vfx;
    }

    private static Material GetOrCreateUnlitMaterial()
    {
        if (s_cachedUnlitMaterial != null) return s_cachedUnlitMaterial;

        Shader shader = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default")
                        ?? Shader.Find("Sprites/Default");
        if (shader != null)
        {
            s_cachedUnlitMaterial = new Material(shader)
            {
                hideFlags = HideFlags.HideAndDontSave,
            };
        }
        return s_cachedUnlitMaterial;
    }

    private void Update()
    {
        _elapsed += Time.deltaTime;
        float t = Mathf.Clamp01(_elapsed / EffectDuration);
        float easeOut = 1f - (1f - t) * (1f - t);

        float diameter = Mathf.Lerp(0.25f, _targetDiameter, easeOut);
        transform.localScale = new Vector3(diameter, diameter, 1f);

        if (_spriteRenderer != null)
        {
            Color c = _spriteRenderer.color;
            c.a = Mathf.Lerp(0.92f, 0f, t);
            _spriteRenderer.color = c;
        }

        if (_elapsed >= EffectDuration)
        {
            Destroy(gameObject);
        }
    }

    private static Sprite GetOrCreateRingSprite()
    {
        if (s_cachedRingSprite != null) return s_cachedRingSprite;

        const int size = 64;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
        };

        float half = (size - 1) * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x - half) / half;
                float dy = (y - half) / half;
                float dist = Mathf.Sqrt(dx * dx + dy * dy);
                if (dist > 1f)
                {
                    tex.SetPixel(x, y, Color.clear);
                }
                else
                {
                    float ring = 1f - Mathf.Abs(dist - 0.80f) / 0.20f;
                    float fill = (1f - dist) * 0.42f;
                    float alpha = Mathf.Clamp01(Mathf.Max(ring, fill));
                    // ニュートラルな白テクスチャにすることで、紫・深紅・黄金・シアン等のカスタムカラーが濁らず鮮やかに発色する
                    float brightness = Mathf.Lerp(0.85f, 1.0f, Mathf.Clamp01(ring));
                    tex.SetPixel(x, y, new Color(brightness, brightness, brightness, alpha));
                }
            }
        }

        tex.Apply(false, true);
        s_cachedRingSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size);
        return s_cachedRingSprite;
    }
}
