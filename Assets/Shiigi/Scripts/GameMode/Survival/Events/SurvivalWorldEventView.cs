using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// ワールドイベント（祭壇リング・レア宝箱等）のクライアント側ワールド空間オブジェクト表示を担当するコンポーネント。
/// プレハブ上に配置して SerializeField で各 SpriteRenderer / Transform を割り当てて使用する。
/// （プレハブ未指定のプロトタイプ段階でも動作するよう最小限のワールド空間スプライトフォールバックを備える）
/// </summary>
public class SurvivalWorldEventView : MonoBehaviour
{
    private static Sprite s_fallbackRingSprite;
    private static Sprite s_offscreenArrowSprite;

    [Header("プレハブ内参照（ワールド空間オブジェクト）")]
    [SerializeField] private Transform _radiusRingTransform;
    [SerializeField] private SpriteRenderer _ringRenderer;
    [SerializeField] private SpriteRenderer _progressFillRenderer;
    [SerializeField] private SpriteRenderer _centerIconRenderer;

    [Header("移動ターゲット追従・見た目上書き（トレジャー敵など）")]
    [Tooltip("割り当てると、追従対象（SubjectClientId = NetworkObjectId）の SpriteRenderer へメタリック等のマテリアルを適用する")]
    [SerializeField] private Material _trackedObjectOverrideMaterial;
    [Min(0.5f)] [SerializeField] private float _trackedObjectScaleMultiplier = 1.25f;

    private Color _baseColor = new Color(1f, 0.82f, 0.28f, 0.85f);
    private float _radius = 2.5f;
    private float _progress01;
    private SurvivalWorldEventType _eventType = SurvivalWorldEventType.None;
    private SurvivalWorldEventPhase _phase = SurvivalWorldEventPhase.Started;
    private float _terminalTimer;
    private Vector3 _targetPosition;
    private bool _hasTargetPosition;
    private Vector3 _centerIconBaseLocalPos;
    private bool _hasCenterIconBasePos;
    private Transform _offscreenArrowTransform;
    private SpriteRenderer _offscreenArrowRenderer;
    private ulong _trackedNetworkObjectId;
    private Transform _trackedTarget;
    private bool _appliedTrackedScale;
    private readonly List<Material> _instancedOverrideMaterials = new List<Material>(4);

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
        view.EnsureRingSprites();
        view.EnsureOffscreenArrow();
        if (view._centerIconRenderer != null)
        {
            view._centerIconBaseLocalPos = view._centerIconRenderer.transform.localPosition;
            view._hasCenterIconBasePos = true;
        }
        view.transform.position = initialSnapshot.Position;
        view._targetPosition = initialSnapshot.Position;
        view._hasTargetPosition = true;
        view.ApplySnapshot(in initialSnapshot);
        return view;
    }

    private void EnsureRingSprites()
    {
        if (_ringRenderer != null && _ringRenderer.sprite == null)
        {
            _ringRenderer.sprite = GetOrCreateFallbackRingSprite(isOutlineRing: true);
        }
        if (_progressFillRenderer != null && _progressFillRenderer.sprite == null)
        {
            _progressFillRenderer.sprite = GetOrCreateFallbackRingSprite(isOutlineRing: false);
        }
    }

    public void ApplySnapshot(in SurvivalWorldEventSnapshot snapshot)
    {
        _eventType = snapshot.EventType;
        if (snapshot.EventType == SurvivalWorldEventType.TreasureEnemy && snapshot.SubjectClientId != 0)
        {
            if (_trackedNetworkObjectId != snapshot.SubjectClientId)
            {
                _trackedNetworkObjectId = snapshot.SubjectClientId;
                _trackedTarget = null;
                _appliedTrackedScale = false;
            }
            TryResolveAndStyleTrackedTarget();
        }

        _targetPosition = _trackedTarget != null ? _trackedTarget.position : snapshot.Position;
        if (!_hasTargetPosition || (transform.position - _targetPosition).sqrMagnitude > 25f)
        {
            transform.position = _targetPosition;
            _hasTargetPosition = true;
        }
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
        if (_eventType == SurvivalWorldEventType.TreasureEnemy && _trackedNetworkObjectId != 0 &&
            _phase != SurvivalWorldEventPhase.Completed &&
            _phase != SurvivalWorldEventPhase.Failed &&
            _phase != SurvivalWorldEventPhase.Cancelled)
        {
            TryResolveAndStyleTrackedTarget();
        }

        if (_trackedTarget == null && _hasTargetPosition)
        {
            transform.position = Vector3.Lerp(transform.position, _targetPosition, Mathf.Clamp01(Time.deltaTime * 14f));
        }

        if (_phase == SurvivalWorldEventPhase.Completed ||
            _phase == SurvivalWorldEventPhase.Failed ||
            _phase == SurvivalWorldEventPhase.Cancelled)
        {
            if (_offscreenArrowRenderer != null)
            {
                _offscreenArrowRenderer.enabled = false;
            }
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

        if (_centerIconRenderer != null && _hasCenterIconBasePos)
        {
            float bob = Mathf.Sin(Time.time * 3.2f) * 0.08f;
            _centerIconRenderer.transform.localPosition = _centerIconBaseLocalPos + new Vector3(0f, bob, 0f);
        }

        UpdateOffscreenArrow();
    }

    private void LateUpdate()
    {
        if (_trackedTarget != null &&
            _phase != SurvivalWorldEventPhase.Completed &&
            _phase != SurvivalWorldEventPhase.Failed &&
            _phase != SurvivalWorldEventPhase.Cancelled)
        {
            // 対象オブジェクトへ直接同期して追従ラグをゼロにする
            transform.position = _trackedTarget.position;
            UpdateOffscreenArrow();
        }
    }

    private void OnDestroy()
    {
        for (int i = 0; i < _instancedOverrideMaterials.Count; i++)
        {
            if (_instancedOverrideMaterials[i] != null)
            {
                Destroy(_instancedOverrideMaterials[i]);
            }
        }
        _instancedOverrideMaterials.Clear();
    }

    private void TryResolveAndStyleTrackedTarget()
    {
        if (_trackedTarget == null && _trackedNetworkObjectId != 0)
        {
            var nm = NetworkManager.Singleton;
            if (nm != null && nm.SpawnManager != null &&
                nm.SpawnManager.SpawnedObjects.TryGetValue(_trackedNetworkObjectId, out var netObj) &&
                netObj != null)
            {
                _trackedTarget = netObj.transform;
                transform.position = _trackedTarget.position;
            }
        }

        if (_trackedTarget == null) return;

        if (!_appliedTrackedScale && Mathf.Abs(_trackedObjectScaleMultiplier - 1f) > 0.01f)
        {
            _trackedTarget.localScale *= _trackedObjectScaleMultiplier;
            _appliedTrackedScale = true;
        }

        if (_trackedObjectOverrideMaterial != null)
        {
            var renderers = _trackedTarget.GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var sr = renderers[i];
                if (sr == null) continue;
                if (sr.sharedMaterial != null && sr.sharedMaterial.shader == _trackedObjectOverrideMaterial.shader)
                {
                    continue;
                }

                // DamageMaterial.Start() との互換のためインスタンス化して割り当てる
                Material instanced = new Material(_trackedObjectOverrideMaterial);
                _instancedOverrideMaterials.Add(instanced);
                sr.material = instanced;
                sr.color = Color.white;
            }
        }
    }

    private void EnsureOffscreenArrow()
    {
        if (_offscreenArrowRenderer != null) return;

        var arrowGo = new GameObject("OffscreenArrow");
        arrowGo.transform.SetParent(transform, false);
        var sr = arrowGo.AddComponent<SpriteRenderer>();
        sr.sprite = GetOrCreateOffscreenArrowSprite();
        sr.sortingOrder = 60;
        sr.color = _baseColor;
        sr.enabled = false;
        arrowGo.transform.localScale = new Vector3(0.95f, 0.95f, 1f);

        _offscreenArrowTransform = arrowGo.transform;
        _offscreenArrowRenderer = sr;
    }

    private void UpdateOffscreenArrow()
    {
        if (_offscreenArrowRenderer == null || _offscreenArrowTransform == null) return;

        Camera cam = Camera.main;
        if (cam == null)
        {
            _offscreenArrowRenderer.enabled = false;
            return;
        }

        Vector3 vp = cam.WorldToViewportPoint(transform.position);
        bool isOnScreen = vp.z > 0f && vp.x >= 0.04f && vp.x <= 0.96f && vp.y >= 0.06f && vp.y <= 0.94f;
        if (isOnScreen)
        {
            _offscreenArrowRenderer.enabled = false;
            return;
        }

        if (vp.z < 0f)
        {
            vp.x = 1f - vp.x;
            vp.y = 1f - vp.y;
        }

        Vector2 dirFromCenter = new Vector2(vp.x - 0.5f, vp.y - 0.5f);
        if (dirFromCenter.sqrMagnitude < 0.0001f)
        {
            dirFromCenter = Vector2.up;
        }

        const float marginX = 0.43f;
        const float marginY = 0.40f;
        float scaleX = Mathf.Abs(dirFromCenter.x) > 0.0001f ? marginX / Mathf.Abs(dirFromCenter.x) : float.MaxValue;
        float scaleY = Mathf.Abs(dirFromCenter.y) > 0.0001f ? marginY / Mathf.Abs(dirFromCenter.y) : float.MaxValue;
        float edgeScale = Mathf.Min(scaleX, scaleY);

        Vector2 clampedVp = new Vector2(0.5f, 0.5f) + dirFromCenter * edgeScale;
        float depth = Mathf.Abs(transform.position.z - cam.transform.position.z);
        Vector3 worldEdgePos = cam.ViewportToWorldPoint(new Vector3(clampedVp.x, clampedVp.y, depth));
        worldEdgePos.z = transform.position.z;

        _offscreenArrowTransform.position = worldEdgePos;
        float angleDeg = Mathf.Atan2(dirFromCenter.y, dirFromCenter.x) * Mathf.Rad2Deg - 90f;
        _offscreenArrowTransform.rotation = Quaternion.Euler(0f, 0f, angleDeg);

        float pulse = 0.85f + 0.15f * Mathf.Sin(Time.time * 6f);
        _offscreenArrowTransform.localScale = new Vector3(0.95f * pulse, 0.95f * pulse, 1f);
        Color arrowColor = _baseColor;
        arrowColor.a = 0.95f;
        _offscreenArrowRenderer.color = arrowColor;
        _offscreenArrowRenderer.enabled = true;
    }

    private static Sprite GetOrCreateOffscreenArrowSprite()
    {
        if (s_offscreenArrowSprite != null) return s_offscreenArrowSprite;

        const int size = 32;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp,
        };

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                // 上向き三角形＋黒縁取り
                float nx = (x - (size - 1) * 0.5f) / (size * 0.5f);
                float ny = (float)y / (size - 1);
                float halfWidth = Mathf.Lerp(0.75f, 0f, ny);
                float absX = Mathf.Abs(nx);

                if (ny >= 0.12f && ny <= 0.94f && absX <= halfWidth)
                {
                    bool isBorder = ny < 0.22f || absX > halfWidth - 0.14f;
                    tex.SetPixel(x, y, isBorder ? new Color(0.12f, 0.10f, 0.14f, 1f) : Color.white);
                }
                else
                {
                    tex.SetPixel(x, y, Color.clear);
                }
            }
        }

        tex.Apply(false, true);
        s_offscreenArrowSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size);
        return s_offscreenArrowSprite;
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
