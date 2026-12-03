using UnityEngine;

/// <summary>
/// ワールドイベント（祭壇リング・レア宝箱等）のクライアント側ワールド空間オブジェクト表示を担当するコンポーネント。
/// プレハブ上に配置して SerializeField で各 SpriteRenderer / Transform を割り当てて使用する。
/// （プレハブ未指定のプロトタイプ段階でも動作するよう最小限のワールド空間スプライトフォールバックを備える）
/// </summary>
public class SurvivalWorldEventView : MonoBehaviour
{
    private static Sprite s_fallbackRingSprite;

    [Header("プレハブ内参照（ワールド空間オブジェクト）")]
    [SerializeField] private Transform _radiusRingTransform;
    [SerializeField] private SpriteRenderer _ringRenderer;
    [SerializeField] private SpriteRenderer _progressFillRenderer;
    [SerializeField] private SpriteRenderer _centerIconRenderer;

    private Color _baseColor = new Color(1f, 0.82f, 0.28f, 0.85f);
    private float _radius = 2.5f;
    private float _progress01;
    private SurvivalWorldEventPhase _phase = SurvivalWorldEventPhase.Started;
    private float _terminalTimer;

    public int EventInstanceId { get; private set; }

    public static SurvivalWorldEventView SpawnOrCreateFallback(
        int eventInstanceId,
        SurvivalWorldEventDefinitionSO definition,
        in SurvivalWorldEventSnapshot initialSnapshot)
    {
        SurvivalWorldEventView view;
        Color themeColor = definition != null ? definition.ThemeColor : ResolveDefaultTypeColor(initialSnapshot.EventType);

        if (definition != null && definition.ViewPrefab != null)
        {
            view = Instantiate(definition.ViewPrefab, initialSnapshot.Position, Quaternion.identity);
            view.name = $"SurvivalEventView_{eventInstanceId}_{initialSnapshot.EventType}";
        }
        else
        {
            view = CreateProceduralRingFallback(eventInstanceId, initialSnapshot.EventType, initialSnapshot.Position);
        }

        view.EventInstanceId = eventInstanceId;
        view._baseColor = themeColor;
        view.ApplySnapshot(in initialSnapshot);
        return view;
    }

    public void ApplySnapshot(in SurvivalWorldEventSnapshot snapshot)
    {
        transform.position = snapshot.Position;
        _radius = Mathf.Max(0.5f, snapshot.Radius);
        _progress01 = Mathf.Clamp01(snapshot.Progress01);
        _phase = snapshot.Phase;

        if (_radiusRingTransform != null)
        {
            float diameter = _radius * 2f;
            _radiusRingTransform.localScale = new Vector3(diameter, diameter, 1f);
        }

        if (_progressFillRenderer != null)
        {
            float fillDiameter = _radius * 2f * _progress01;
            _progressFillRenderer.transform.localScale = new Vector3(fillDiameter, fillDiameter, 1f);
            Color fillColor = _baseColor;
            fillColor.a = 0.28f;
            _progressFillRenderer.color = fillColor;
        }

        if (_ringRenderer != null)
        {
            Color ringColor = _phase switch
            {
                SurvivalWorldEventPhase.Completed => new Color(0.35f, 1.0f, 0.55f, 0.95f),
                SurvivalWorldEventPhase.Failed => new Color(0.95f, 0.32f, 0.32f, 0.85f),
                _ => _baseColor,
            };
            _ringRenderer.color = ringColor;
        }
    }

    private void Update()
    {
        if (_phase == SurvivalWorldEventPhase.Completed ||
            _phase == SurvivalWorldEventPhase.Failed ||
            _phase == SurvivalWorldEventPhase.Cancelled)
        {
            _terminalTimer += Time.deltaTime;
            float t = Mathf.Clamp01(_terminalTimer / 0.45f);
            if (_ringRenderer != null)
            {
                Color c = _ringRenderer.color;
                c.a = Mathf.Lerp(0.9f, 0f, t);
                _ringRenderer.color = c;
            }
            if (_progressFillRenderer != null)
            {
                Color c = _progressFillRenderer.color;
                c.a = Mathf.Lerp(0.28f, 0f, t);
                _progressFillRenderer.color = c;
            }
            if (_centerIconRenderer != null)
            {
                Color c = _centerIconRenderer.color;
                c.a = Mathf.Lerp(1f, 0f, t);
                _centerIconRenderer.color = c;
            }

            if (_terminalTimer >= 0.45f)
            {
                Destroy(gameObject);
            }
            return;
        }

        if (_ringRenderer != null)
        {
            float pulse = 0.70f + 0.25f * (0.5f + 0.5f * Mathf.Sin(Time.time * 4.5f));
            Color c = _baseColor;
            c.a = pulse;
            _ringRenderer.color = c;
        }
    }

    private static Color ResolveDefaultTypeColor(SurvivalWorldEventType eventType)
    {
        return eventType switch
        {
            SurvivalWorldEventType.SoulAltar => new Color(0.38f, 0.90f, 1.0f, 0.9f),
            SurvivalWorldEventType.GoldenChest => new Color(1.0f, 0.84f, 0.25f, 0.95f),
            SurvivalWorldEventType.TreasureEnemy => new Color(0.98f, 0.55f, 0.95f, 0.9f),
            SurvivalWorldEventType.BountyCompetition => new Color(1.0f, 0.45f, 0.32f, 0.9f),
            SurvivalWorldEventType.GreedAltar => new Color(0.85f, 0.28f, 0.95f, 0.9f),
            _ => new Color(1.0f, 0.82f, 0.28f, 0.9f),
        };
    }

    private static SurvivalWorldEventView CreateProceduralRingFallback(
        int instanceId,
        SurvivalWorldEventType eventType,
        Vector3 position)
    {
        var root = new GameObject($"SurvivalEventView_{instanceId}_{eventType}");
        root.transform.position = position;

        var ringGo = new GameObject("RadiusRing");
        ringGo.transform.SetParent(root.transform, false);
        var ringSr = ringGo.AddComponent<SpriteRenderer>();
        ringSr.sprite = GetOrCreateFallbackRingSprite(isOutlineRing: true);
        ringSr.sortingOrder = 5;

        var fillGo = new GameObject("ProgressFill");
        fillGo.transform.SetParent(root.transform, false);
        var fillSr = fillGo.AddComponent<SpriteRenderer>();
        fillSr.sprite = GetOrCreateFallbackRingSprite(isOutlineRing: false);
        fillSr.sortingOrder = 4;

        var view = root.AddComponent<SurvivalWorldEventView>();
        view._radiusRingTransform = ringGo.transform;
        view._ringRenderer = ringSr;
        view._progressFillRenderer = fillSr;
        return view;
    }

    private static Sprite s_fallbackDiscSprite;

    private static Sprite GetOrCreateFallbackRingSprite(bool isOutlineRing)
    {
        if (isOutlineRing && s_fallbackRingSprite != null) return s_fallbackRingSprite;
        if (!isOutlineRing && s_fallbackDiscSprite != null) return s_fallbackDiscSprite;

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
                else if (isOutlineRing)
                {
                    float edge = 1f - Mathf.Abs(dist - 0.92f) / 0.08f;
                    float alpha = Mathf.Clamp01(edge);
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
                else
                {
                    float alpha = Mathf.Clamp01((1f - dist) * 2.5f);
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
            }
        }

        tex.Apply(false, true);
        Sprite sprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size);
        if (isOutlineRing)
        {
            s_fallbackRingSprite = sprite;
        }
        else
        {
            s_fallbackDiscSprite = sprite;
        }
        return sprite;
    }
}
