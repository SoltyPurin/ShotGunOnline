using UnityEngine;

/// <summary>
/// サバイバルモードで敵撃破時にドロップする回復オーブのクライアント側ビジュアル。
/// サーバーからの生成/回収通知で制御されるため NetworkObject 不要で安全に動作する。
/// </summary>
public class SurvivalHealOrbView : MonoBehaviour
{
    private static Sprite s_cachedOrbSprite;

    private Vector3 _basePosition;
    private float _spawnTime;
    private SpriteRenderer _renderer;

    public static SurvivalHealOrbView Create(int orbId, Vector3 position)
    {
        var go = new GameObject($"SurvivalHealOrb_{orbId}");
        go.transform.position = position;
        var view = go.AddComponent<SurvivalHealOrbView>();
        view.Initialize(position);
        return view;
    }

    private void Initialize(Vector3 position)
    {
        _basePosition = position;
        _spawnTime = Time.unscaledTime;

        _renderer = gameObject.AddComponent<SpriteRenderer>();
        _renderer.sprite = GetOrCreateOrbSprite();
        _renderer.color = new Color(0.36f, 0.92f, 0.80f, 0.95f);
        _renderer.sortingOrder = 15;
        transform.localScale = new Vector3(0.55f, 0.55f, 1f);
    }

    private void Update()
    {
        float elapsed = Time.unscaledTime - _spawnTime;
        float bob = Mathf.Sin(elapsed * 4.2f) * 0.12f;
        float pulse = 0.52f + Mathf.Sin(elapsed * 6.0f) * 0.07f;

        transform.position = _basePosition + new Vector3(0f, bob, 0f);
        transform.localScale = new Vector3(pulse, pulse, 1f);
    }

    private static Sprite GetOrCreateOrbSprite()
    {
        if (s_cachedOrbSprite != null) return s_cachedOrbSprite;

        const int size = 32;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };

        float center = (size - 1) * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x - center) / center;
                float dy = (y - center) / center;
                float dist = Mathf.Sqrt(dx * dx + dy * dy);
                if (dist > 1f)
                {
                    tex.SetPixel(x, y, Color.clear);
                }
                else if (dist < 0.42f)
                {
                    tex.SetPixel(x, y, new Color(0.95f, 1f, 0.95f, 1f));
                }
                else
                {
                    float alpha = Mathf.Clamp01(1f - (dist - 0.42f) / 0.58f);
                    tex.SetPixel(x, y, new Color(0.36f, 0.92f, 0.80f, alpha * alpha));
                }
            }
        }
        tex.Apply();
        s_cachedOrbSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 32f);
        return s_cachedOrbSprite;
    }
}
