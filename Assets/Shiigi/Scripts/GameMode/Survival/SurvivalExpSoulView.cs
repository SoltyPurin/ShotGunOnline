using UnityEngine;

/// <summary>
/// サバイバルモードで敵の撃破位置に落ちる経験値ソウルの見た目（軽量・テクスチャ共有）。
/// 消滅直前（残り3秒以内）に点滅してプレイヤーに知らせる。
/// </summary>
public class SurvivalExpSoulView : MonoBehaviour
{
    private static Sprite s_cachedSoulSprite;

    private SpriteRenderer _spriteRenderer;
    private Vector3 _basePosition;
    private Color _baseColor;
    private float _spawnTime;
    private float _lifetimeSeconds = 12f;
    private float _magnetRadius = 2.2f;
    private float _magnetSpeed = 6.5f;
    private bool _simulateLocalMagnet;
    private float _baseScale = 0.55f;

    public static SurvivalExpSoulView Create(
        int soulId,
        Vector3 position,
        int expValue,
        float lifetimeSeconds,
        float magnetRadius,
        float magnetSpeed,
        bool simulateLocalMagnet,
        Sprite customSprite = null)
    {
        var go = new GameObject($"SurvivalExpSoul_{soulId}");
        go.transform.position = position;

        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = customSprite != null ? customSprite : GetOrCreateDefaultSoulSprite();
        sr.sortingOrder = 14;

        bool isBig = expValue >= 5;
        bool isBoss = expValue >= 10;
        bool useCustomSprite = customSprite != null;
        Color baseColor = useCustomSprite
            ? (isBoss
                ? new Color(1.00f, 0.85f, 0.45f, 1f)
                : (isBig ? new Color(1.00f, 0.94f, 0.65f, 1f) : Color.white))
            : (isBoss
                ? new Color(1.00f, 0.78f, 0.28f, 0.98f)
                : (isBig ? new Color(0.98f, 0.88f, 0.45f, 0.96f) : new Color(0.36f, 0.92f, 1.00f, 0.95f)));
        sr.color = baseColor;

        var view = go.AddComponent<SurvivalExpSoulView>();
        view._spriteRenderer = sr;
        view._basePosition = position;
        view._baseColor = baseColor;
        view._spawnTime = Time.time;
        view._lifetimeSeconds = Mathf.Max(2f, lifetimeSeconds);
        view._magnetRadius = Mathf.Max(0f, magnetRadius);
        view._magnetSpeed = Mathf.Max(0.5f, magnetSpeed);
        view._simulateLocalMagnet = simulateLocalMagnet;
        view._baseScale = useCustomSprite
            ? (isBoss ? 1.40f : (isBig ? 1.15f : 0.90f))
            : (isBoss ? 0.95f : (isBig ? 0.75f : 0.55f));
        go.transform.localScale = Vector3.one * view._baseScale;
        return view;
    }

    public void SetBasePosition(Vector3 position)
    {
        _basePosition = position;
    }

    private void Update()
    {
        float age = Time.time - _spawnTime;
        if (_simulateLocalMagnet && _magnetRadius > 0.01f && age >= 0.15f)
        {
            TryPullTowardsNearestPlayerLocal(Time.deltaTime);
        }

        float bob = Mathf.Sin(age * 4.5f) * 0.10f;
        float pop = age < 0.25f ? Mathf.Sin((age / 0.25f) * Mathf.PI) * 0.22f : 0f;
        transform.position = _basePosition + new Vector3(0f, bob + pop, 0f);

        float pulse = _baseScale * (1f + Mathf.Sin(age * 6f) * 0.08f);
        transform.localScale = new Vector3(pulse, pulse, 1f);

        if (_spriteRenderer != null)
        {
            float remaining = _lifetimeSeconds - age;
            if (remaining <= 3.0f)
            {
                float blinkSpeed = remaining <= 1.2f ? 22f : 12f;
                float alphaFactor = 0.25f + 0.75f * (0.5f + 0.5f * Mathf.Sin(age * blinkSpeed));
                Color c = _baseColor;
                c.a = _baseColor.a * alphaFactor;
                _spriteRenderer.color = c;
            }
        }
    }

    private void TryPullTowardsNearestPlayerLocal(float dt)
    {
        var agents = SurvivalPlayerAgent.ActiveAgents;
        if (agents == null || agents.Count == 0) return;

        float radiusSqr = _magnetRadius * _magnetRadius;
        float bestDistSqr = radiusSqr;
        SurvivalPlayerAgent nearest = null;

        for (int i = 0; i < agents.Count; i++)
        {
            var agent = agents[i];
            if (agent == null) continue;
            var st = agent.State;
            if (st != null && st.IsIncapacitated) continue;

            Vector2 diff = (Vector2)agent.transform.position - (Vector2)_basePosition;
            float distSqr = diff.sqrMagnitude;
            if (distSqr <= bestDistSqr)
            {
                bestDistSqr = distSqr;
                nearest = agent;
            }
        }

        if (nearest != null)
        {
            Vector3 targetPos = nearest.transform.position;
            targetPos.z = _basePosition.z;
            _basePosition = Vector3.MoveTowards(_basePosition, targetPos, _magnetSpeed * dt);
        }
    }

    private static Sprite GetOrCreateDefaultSoulSprite()
    {
        if (s_cachedSoulSprite != null) return s_cachedSoulSprite;

        const int size = 32;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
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
                    float core = Mathf.Clamp01(1f - dist * 1.15f);
                    float glow = Mathf.Pow(1f - dist, 1.8f);
                    float alpha = Mathf.Clamp01(glow * 1.15f);
                    Color c = Color.Lerp(new Color(0.55f, 0.95f, 1f, alpha), new Color(1f, 1f, 1f, alpha), core);
                    tex.SetPixel(x, y, c);
                }
            }
        }
        tex.Apply(false, true);
        s_cachedSoulSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 32f);
        return s_cachedSoulSprite;
    }
}
