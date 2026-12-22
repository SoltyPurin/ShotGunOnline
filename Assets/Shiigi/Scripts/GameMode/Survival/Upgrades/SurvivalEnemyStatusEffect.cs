using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// サバイバルモードで敵に付与される属性状態異常（燃焼 DoT / 凍結スロウ）と、
/// ドット絵スプライトによる炎アニメーション・氷塊＆結晶アニメーションのローカル演出を管理するコンポーネント。
/// 通常の敵・軽量同期敵・中ボス・ボスすべてに動的にアタッチして動作する。
/// </summary>
public class SurvivalEnemyStatusEffect : MonoBehaviour
{
    private const int FlameWispCount = 4;
    private const int FrostShardCount = 3;

    private const string FlameSheetResourcePath = "SurvivalStatusVfx/StatusFlameAnim";
    private const string FrostCrystalResourcePath = "SurvivalStatusVfx/StatusFrostCrystalAnim";
    private const string FrostShardResourcePath = "SurvivalStatusVfx/StatusFrostShardAnim";

    private static Sprite[] s_flameFrames;
    private static Sprite[] s_frostCrystalFrames;
    private static Sprite[] s_frostShardFrames;
    private static Material s_cachedUnlitMaterial;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticCache()
    {
        s_flameFrames = null;
        s_frostCrystalFrames = null;
        s_frostShardFrames = null;
        s_cachedUnlitMaterial = null;
    }

    private struct FlameWisp
    {
        public Transform Transform;
        public SpriteRenderer Renderer;
        public float Phase;
        public float CycleSpeed;
        public float AnimFps;
        public float BaseX;
        public float BaseY;
        public float RiseHeight;
        public float BaseScale;
    }

    private struct FrostShard
    {
        public Transform Transform;
        public SpriteRenderer Renderer;
        public float Phase;
        public float BaseX;
        public float BaseY;
        public float DriftRadius;
        public float BaseScale;
    }

    private struct CachedBodyRenderer
    {
        public SpriteRenderer Renderer;
        public Color OriginalColor;
    }

    private EnemyTakeDamage _takeDamage;
    private EnemyMove _enemyMove;

    // --- サーバー側 状態異常ロジック ---
    private float _burnRemaining;
    private float _burnTickTimer;
    private float _burnTickInterval = 0.5f;
    private float _burnDamagePerTick;
    private ulong _burnAttackerClientId;

    private float _frostRemaining;

    // --- ローカル演出（共通キャッシュ） ---
    private readonly List<CachedBodyRenderer> _bodyRenderers = new List<CachedBodyRenderer>(4);
    private bool _cachedBodyRenderers;
    private float _visualRadius = 0.55f;
    private int _vfxSortingOrder = 15;

    // --- ローカル燃焼ビジュアル ---
    private float _burnVisualRemaining;
    private bool _isBurnVisualActive;
    private float _burnVisualTime;
    private GameObject _flameContainer;
    private FlameWisp[] _flameWisps;

    // --- ローカル凍結ビジュアル ---
    private float _frostVisualRemaining;
    private bool _isFrostVisualActive;
    private float _frostVisualTime;
    private GameObject _frostContainer;
    private SpriteRenderer _frostCrystalRenderer;
    private Transform _frostCrystalTransform;
    private FrostShard[] _frostShards;

    public static SurvivalEnemyStatusEffect EnsureAttached(GameObject enemyObj)
    {
        if (enemyObj == null) return null;
        if (!enemyObj.TryGetComponent<SurvivalEnemyStatusEffect>(out var status))
        {
            status = enemyObj.AddComponent<SurvivalEnemyStatusEffect>();
        }
        return status;
    }

    private void Awake()
    {
        _takeDamage = GetComponent<EnemyTakeDamage>();
        _enemyMove = GetComponent<EnemyMove>();
    }

    private void OnDisable()
    {
        _burnRemaining = 0f;
        _burnTickTimer = 0f;
        _frostRemaining = 0f;
        StopAllVisualsImmediate();
    }

    private void OnDestroy()
    {
        StopAllVisualsImmediate();
        if (_flameContainer != null)
        {
            Destroy(_flameContainer);
            _flameContainer = null;
            _flameWisps = null;
        }
        if (_frostContainer != null)
        {
            Destroy(_frostContainer);
            _frostContainer = null;
            _frostCrystalRenderer = null;
            _frostCrystalTransform = null;
            _frostShards = null;
        }
    }

    public void ApplyBurnServer(float durationSeconds, float damagePerTick, float tickInterval, ulong attackerClientId)
    {
        if (_takeDamage == null) _takeDamage = GetComponent<EnemyTakeDamage>();
        if (_takeDamage == null || _takeDamage.IsDead) return;

        float safeDuration = Mathf.Max(0.5f, durationSeconds);
        _burnRemaining = Mathf.Max(_burnRemaining, safeDuration);
        _burnTickInterval = Mathf.Clamp(tickInterval, 0.2f, 2.0f);
        _burnDamagePerTick = Mathf.Max(_burnDamagePerTick, Mathf.Max(1f, damagePerTick));
        _burnAttackerClientId = attackerClientId;
        if (_burnTickTimer <= 0f)
        {
            _burnTickTimer = _burnTickInterval;
        }

        PlayBurnVisualLocal(safeDuration);
    }

    public void ApplyFrostServer(float durationSeconds, float slowSpeedMultiplier)
    {
        if (_takeDamage == null) _takeDamage = GetComponent<EnemyTakeDamage>();
        if (_takeDamage == null || _takeDamage.IsDead) return;
        if (_enemyMove == null) _enemyMove = GetComponent<EnemyMove>();

        float safeDuration = Mathf.Max(0.5f, durationSeconds);
        _frostRemaining = Mathf.Max(_frostRemaining, safeDuration);

        if (_enemyMove != null)
        {
            _enemyMove.ApplySlowServer(Mathf.Clamp(slowSpeedMultiplier, 0.25f, 0.95f), safeDuration);
        }

        PlayFrostVisualLocal(safeDuration);
    }

    /// <summary>
    /// 敵本体を赤く明滅させ、ドット絵の炎スプライトがアニメーションしながらちらつく演出を再生する。
    /// </summary>
    public void PlayBurnVisualLocal(float durationSeconds)
    {
        if (_takeDamage == null) _takeDamage = GetComponent<EnemyTakeDamage>();
        if (_takeDamage != null && _takeDamage.IsDead) return;

        float safeDuration = Mathf.Max(0.4f, durationSeconds);
        _burnVisualRemaining = Mathf.Max(_burnVisualRemaining, safeDuration);

        if (!_isBurnVisualActive)
        {
            _isBurnVisualActive = true;
            _burnVisualTime = Random.Range(0f, 10f);
            CacheBodyRenderersIfNeeded();
            EnsureFlameWispsCreated();
            if (_flameContainer != null)
            {
                _flameContainer.SetActive(true);
            }
        }
    }

    /// <summary>
    /// 敵本体を青白く着色し、ドット絵の氷塊オーバーレイ＋周囲の氷結晶アニメーションで凍結演出を再生する。
    /// </summary>
    public void PlayFrostVisualLocal(float durationSeconds)
    {
        if (_takeDamage == null) _takeDamage = GetComponent<EnemyTakeDamage>();
        if (_takeDamage != null && _takeDamage.IsDead) return;

        float safeDuration = Mathf.Max(0.4f, durationSeconds);
        _frostVisualRemaining = Mathf.Max(_frostVisualRemaining, safeDuration);

        if (!_isFrostVisualActive)
        {
            _isFrostVisualActive = true;
            _frostVisualTime = Random.Range(0f, 10f);
            CacheBodyRenderersIfNeeded();
            EnsureFrostVisualCreated();
            if (_frostContainer != null)
            {
                _frostContainer.SetActive(true);
            }
        }
    }

    private void Update()
    {
        var survival = SurvivalModeManager.Instance;
        if (survival == null || !survival.IsGameActive)
        {
            if (_isBurnVisualActive || _isFrostVisualActive)
            {
                StopAllVisualsImmediate();
            }
            return;
        }

        if (_takeDamage == null || _takeDamage.IsDead)
        {
            _burnRemaining = 0f;
            _frostRemaining = 0f;
            if (_isBurnVisualActive || _isFrostVisualActive)
            {
                StopAllVisualsImmediate();
            }
            return;
        }

        float dt = Time.deltaTime;

        // --- サーバー側 状態異常ティック ---
        if (_frostRemaining > 0f)
        {
            _frostRemaining = Mathf.Max(0f, _frostRemaining - dt);
        }

        if (_burnRemaining > 0f)
        {
            _burnRemaining -= dt;
            _burnTickTimer -= dt;
            if (_burnTickTimer <= 0f)
            {
                _burnTickTimer = _burnTickInterval;
                _takeDamage.ApplySurvivalSkillDamageServer(_burnDamagePerTick, _burnAttackerClientId);
            }

            if (_burnRemaining <= 0f)
            {
                _burnRemaining = 0f;
                _burnDamagePerTick = 0f;
            }
        }

        // --- ローカル ビジュアル更新 ---
        bool visualChanged = false;

        if (_isBurnVisualActive)
        {
            _burnVisualRemaining -= dt;
            if (_burnVisualRemaining <= 0f)
            {
                StopBurnVisualOnly();
                visualChanged = true;
            }
            else
            {
                UpdateFlameSpritesLocal(dt);
                visualChanged = true;
            }
        }

        if (_isFrostVisualActive)
        {
            _frostVisualRemaining -= dt;
            if (_frostVisualRemaining <= 0f)
            {
                StopFrostVisualOnly();
                visualChanged = true;
            }
            else
            {
                UpdateFrostSpritesLocal(dt);
                visualChanged = true;
            }
        }

        if (visualChanged)
        {
            UpdateBodyTintCombined();
        }
    }

    private void CacheBodyRenderersIfNeeded()
    {
        if (_cachedBodyRenderers) return;
        _cachedBodyRenderers = true;
        _bodyRenderers.Clear();

        int maxOrder = 10;
        float maxBoundsExtent = 0.45f;

        SpriteRenderer[] renderers = GetComponentsInChildren<SpriteRenderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            var sr = renderers[i];
            if (sr == null) continue;
            if (_flameContainer != null && sr.transform.IsChildOf(_flameContainer.transform)) continue;
            if (_frostContainer != null && sr.transform.IsChildOf(_frostContainer.transform)) continue;

            string lower = sr.gameObject.name.ToLowerInvariant();
            if (lower.Contains("shadow") || lower.Contains("dust") || lower.Contains("hp") ||
                lower.Contains("bar") || lower.Contains("aura") || lower.Contains("orb") ||
                lower.Contains("flame") || lower.Contains("fire") || lower.Contains("frost") ||
                lower.Contains("ice"))
            {
                continue;
            }

            _bodyRenderers.Add(new CachedBodyRenderer
            {
                Renderer = sr,
                OriginalColor = sr.color,
            });

            if (sr.sortingOrder > maxOrder)
            {
                maxOrder = sr.sortingOrder;
            }

            if (sr.sprite != null && sr.enabled && sr.gameObject.activeInHierarchy)
            {
                float ext = Mathf.Max(sr.bounds.extents.x, sr.bounds.extents.y);
                if (ext > maxBoundsExtent && ext < 5.0f)
                {
                    maxBoundsExtent = ext;
                }
            }
        }

        // 物理コライダーがある場合は敵本体の実寸として優先参照する（非表示エフェクトによる誤計測を防止）
        float measuredRadius = maxBoundsExtent;
        if (TryGetComponent<Collider2D>(out var rootCol) && rootCol.enabled)
        {
            float colExt = Mathf.Max(rootCol.bounds.extents.x, rootCol.bounds.extents.y);
            if (colExt > 0.15f && colExt < 6.0f)
            {
                measuredRadius = colExt;
            }
        }

        float minRadius;
        float maxRadius;
        if (GetComponent<BossHP>() != null)
        {
            minRadius = 2.0f;
            maxRadius = 3.4f;
        }
        else if (GetComponent<MediumArmorTakeDamage>() != null)
        {
            minRadius = 1.0f;
            maxRadius = 1.65f;
        }
        else
        {
            minRadius = 0.35f;
            maxRadius = 0.72f;
        }

        _vfxSortingOrder = maxOrder + 3;
        _visualRadius = Mathf.Clamp(measuredRadius * 0.90f, minRadius, maxRadius);
    }

    private void EnsureFlameWispsCreated()
    {
        if (_flameContainer != null && _flameWisps != null) return;

        Sprite[] frames = GetFlameFrames();
        Material unlitMat = GetOrCreateUnlitMaterial();

        _flameContainer = new GameObject("SurvivalBurnFlames");
        _flameContainer.transform.SetParent(transform, false);
        _flameContainer.transform.localPosition = Vector3.zero;

        _flameWisps = new FlameWisp[FlameWispCount];
        for (int i = 0; i < FlameWispCount; i++)
        {
            var obj = new GameObject($"Flame_{i}");
            obj.transform.SetParent(_flameContainer.transform, false);

            var sr = obj.AddComponent<SpriteRenderer>();
            if (frames != null && frames.Length > 0)
            {
                sr.sprite = frames[i % frames.Length];
            }
            sr.sortingOrder = _vfxSortingOrder + 2 + (i % 2);
            if (unlitMat != null)
            {
                sr.sharedMaterial = unlitMat;
            }

            float spreadRatio = (i - (FlameWispCount - 1) * 0.5f) / Mathf.Max(1f, FlameWispCount * 0.5f);
            float baseX = spreadRatio * _visualRadius * 0.78f;
            float baseY = -_visualRadius * 0.30f + ((i % 2) * _visualRadius * 0.28f);

            _flameWisps[i] = new FlameWisp
            {
                Transform = obj.transform,
                Renderer = sr,
                Phase = (i / (float)FlameWispCount) + Random.Range(0f, 0.25f),
                CycleSpeed = Random.Range(1.75f, 2.55f),
                AnimFps = Random.Range(9.5f, 12.5f),
                BaseX = baseX,
                BaseY = baseY,
                RiseHeight = _visualRadius * Random.Range(0.75f, 1.15f),
                BaseScale = Mathf.Clamp(_visualRadius * Random.Range(0.76f, 1.02f), 0.48f, 3.6f),
            };
        }
    }

    private void EnsureFrostVisualCreated()
    {
        if (_frostContainer != null && _frostCrystalRenderer != null) return;

        Sprite[] crystalFrames = GetFrostCrystalFrames();
        Sprite[] shardFrames = GetFrostShardFrames();
        Material unlitMat = GetOrCreateUnlitMaterial();

        _frostContainer = new GameObject("SurvivalFrostVisual");
        _frostContainer.transform.SetParent(transform, false);
        _frostContainer.transform.localPosition = Vector3.zero;

        // 1. 敵の体を包む半透明の氷塊オーバーレイ
        var crystalObj = new GameObject("FrostCrystalOverlay");
        crystalObj.transform.SetParent(_frostContainer.transform, false);
        crystalObj.transform.localPosition = new Vector3(0f, -_visualRadius * 0.05f, 0f);

        _frostCrystalTransform = crystalObj.transform;
        _frostCrystalRenderer = crystalObj.AddComponent<SpriteRenderer>();
        if (crystalFrames != null && crystalFrames.Length > 0)
        {
            _frostCrystalRenderer.sprite = crystalFrames[0];
        }
        _frostCrystalRenderer.sortingOrder = _vfxSortingOrder;
        if (unlitMat != null)
        {
            _frostCrystalRenderer.sharedMaterial = unlitMat;
        }

        // 2. 周囲にちらつく小さな氷の結晶
        _frostShards = new FrostShard[FrostShardCount];
        for (int i = 0; i < FrostShardCount; i++)
        {
            var shardObj = new GameObject($"FrostShard_{i}");
            shardObj.transform.SetParent(_frostContainer.transform, false);

            var sr = shardObj.AddComponent<SpriteRenderer>();
            if (shardFrames != null && shardFrames.Length > 0)
            {
                sr.sprite = shardFrames[i % shardFrames.Length];
            }
            sr.sortingOrder = _vfxSortingOrder + 1;
            if (unlitMat != null)
            {
                sr.sharedMaterial = unlitMat;
            }

            float angle = (i / (float)FrostShardCount) * Mathf.PI * 2f + 0.5f;
            _frostShards[i] = new FrostShard
            {
                Transform = shardObj.transform,
                Renderer = sr,
                Phase = i * 2.1f + Random.Range(0f, 1.5f),
                BaseX = Mathf.Cos(angle) * _visualRadius * 0.92f,
                BaseY = Mathf.Sin(angle) * _visualRadius * 0.72f + _visualRadius * 0.1f,
                DriftRadius = _visualRadius * 0.14f,
                BaseScale = Mathf.Clamp(_visualRadius * Random.Range(0.58f, 0.82f), 0.36f, 2.4f),
            };
        }
    }

    private void UpdateFlameSpritesLocal(float dt)
    {
        _burnVisualTime += dt;
        if (_flameContainer == null || _flameWisps == null) return;

        ApplyUnscaledContainerTransform(_flameContainer.transform);

        Sprite[] frames = GetFlameFrames();
        int frameCount = frames != null ? frames.Length : 0;
        float fadeOut = Mathf.Clamp01(_burnVisualRemaining / 0.35f);

        for (int i = 0; i < _flameWisps.Length; i++)
        {
            ref var w = ref _flameWisps[i];
            if (w.Transform == null || w.Renderer == null) continue;

            if (frameCount > 0)
            {
                int frameIdx = Mathf.FloorToInt((_burnVisualTime * w.AnimFps + i * 1.3f)) % frameCount;
                w.Renderer.sprite = frames[frameIdx];
            }

            float life = Mathf.Repeat(_burnVisualTime * w.CycleSpeed + w.Phase, 1f);
            float swayX = Mathf.Sin((_burnVisualTime * 9.5f) + i * 2.3f) * (_visualRadius * 0.14f);
            w.Transform.localPosition = new Vector3(w.BaseX + swayX, w.BaseY + life * w.RiseHeight, 0f);

            float envelope = Mathf.Sin(life * Mathf.PI);
            float flicker = 0.84f + 0.24f * Mathf.Sin(_burnVisualTime * 24f + i * 3.1f);
            float scale = w.BaseScale * Mathf.Lerp(0.65f, 1.15f, envelope) * flicker;
            w.Transform.localScale = new Vector3(scale, scale, 1f);

            Color c = Color.white;
            c.a = Mathf.Clamp01(envelope * 1.65f) * fadeOut;
            w.Renderer.color = c;
        }
    }

    private void UpdateFrostSpritesLocal(float dt)
    {
        _frostVisualTime += dt;
        if (_frostContainer == null || _frostCrystalRenderer == null) return;

        ApplyUnscaledContainerTransform(_frostContainer.transform);

        float fadeOut = Mathf.Clamp01(_frostVisualRemaining / 0.35f);
        // 氷が溶ける直前（残り0.45秒）はわずかにブルブル震えて割れる感じを出す
        float shakeAmp = _frostVisualRemaining < 0.45f ? 0.045f * (1f - _frostVisualRemaining / 0.45f) : 0f;
        float shakeX = shakeAmp > 0f ? Mathf.Sin(_frostVisualTime * 55f) * shakeAmp : 0f;

        Sprite[] crystalFrames = GetFrostCrystalFrames();
        if (crystalFrames != null && crystalFrames.Length > 0)
        {
            int idx = Mathf.FloorToInt(_frostVisualTime * 4.2f) % crystalFrames.Length;
            _frostCrystalRenderer.sprite = crystalFrames[idx];
        }

        if (_frostCrystalTransform != null)
        {
            float crystalScale = Mathf.Clamp(_visualRadius * 1.65f, 0.72f, 6.2f);
            float popIn = Mathf.Clamp01(_frostVisualTime / 0.10f);
            float s = crystalScale * Mathf.Lerp(0.75f, 1.0f, popIn);
            _frostCrystalTransform.localPosition = new Vector3(shakeX, -_visualRadius * 0.05f, 0f);
            _frostCrystalTransform.localScale = new Vector3(s, s, 1f);
        }

        Color crystalColor = Color.white;
        crystalColor.a = 0.88f * fadeOut;
        _frostCrystalRenderer.color = crystalColor;

        if (_frostShards == null) return;

        Sprite[] shardFrames = GetFrostShardFrames();
        int shardFrameCount = shardFrames != null ? shardFrames.Length : 0;

        for (int i = 0; i < _frostShards.Length; i++)
        {
            ref var sh = ref _frostShards[i];
            if (sh.Transform == null || sh.Renderer == null) continue;

            if (shardFrameCount > 0)
            {
                int idx = Mathf.FloorToInt(_frostVisualTime * 5.0f + i) % shardFrameCount;
                sh.Renderer.sprite = shardFrames[idx];
            }

            float ox = Mathf.Cos(_frostVisualTime * 2.2f + sh.Phase) * sh.DriftRadius;
            float oy = Mathf.Sin(_frostVisualTime * 2.8f + sh.Phase) * sh.DriftRadius;
            sh.Transform.localPosition = new Vector3(sh.BaseX + ox, sh.BaseY + oy, 0f);

            float twinkle = 0.72f + 0.35f * Mathf.Sin(_frostVisualTime * 9.5f + sh.Phase);
            float scale = sh.BaseScale * twinkle;
            sh.Transform.localScale = new Vector3(scale, scale, 1f);

            Color sc = Color.white;
            sc.a = Mathf.Clamp01(0.65f + 0.35f * twinkle) * fadeOut;
            sh.Renderer.color = sc;
        }
    }

    private void UpdateBodyTintCombined()
    {
        if (!_isBurnVisualActive && !_isFrostVisualActive)
        {
            RestoreOriginalBodyColors();
            return;
        }

        Color tint = Color.white;
        float tintStrength = 0f;

        if (_isBurnVisualActive)
        {
            float flicker = 0.5f + 0.5f * Mathf.Sin(_burnVisualTime * 19f) * Mathf.Cos(_burnVisualTime * 7.3f);
            float fadeOut = Mathf.Clamp01(_burnVisualRemaining / 0.35f);
            Color burnTint = Color.Lerp(
                new Color(1.0f, 0.28f, 0.16f, 1f),
                new Color(1.0f, 0.54f, 0.22f, 1f),
                flicker);
            tint = burnTint;
            tintStrength = 0.82f * fadeOut;
        }

        if (_isFrostVisualActive)
        {
            float shimmer = 0.5f + 0.5f * Mathf.Sin(_frostVisualTime * 6.5f);
            float fadeOut = Mathf.Clamp01(_frostVisualRemaining / 0.35f);
            Color frostTint = Color.Lerp(
                new Color(0.46f, 0.84f, 1.0f, 1f),
                new Color(0.72f, 0.94f, 1.0f, 1f),
                shimmer);

            if (_isBurnVisualActive)
            {
                tint = Color.Lerp(tint, frostTint, 0.5f);
                tintStrength = Mathf.Max(tintStrength, 0.75f * fadeOut);
            }
            else
            {
                tint = frostTint;
                tintStrength = 0.78f * fadeOut;
            }
        }

        for (int i = 0; i < _bodyRenderers.Count; i++)
        {
            var entry = _bodyRenderers[i];
            if (entry.Renderer == null) continue;
            entry.Renderer.color = Color.Lerp(entry.OriginalColor, new Color(
                entry.OriginalColor.r * tint.r,
                entry.OriginalColor.g * tint.g,
                entry.OriginalColor.b * tint.b,
                entry.OriginalColor.a), tintStrength);
        }
    }

    private void ApplyUnscaledContainerTransform(Transform container)
    {
        Vector3 lossy = transform.lossyScale;
        float invX = Mathf.Abs(lossy.x) > 0.01f ? 1f / lossy.x : 1f;
        float invY = Mathf.Abs(lossy.y) > 0.01f ? 1f / lossy.y : 1f;
        container.localScale = new Vector3(invX, invY, 1f);
    }

    private void RestoreOriginalBodyColors()
    {
        for (int i = 0; i < _bodyRenderers.Count; i++)
        {
            var entry = _bodyRenderers[i];
            if (entry.Renderer != null)
            {
                entry.Renderer.color = entry.OriginalColor;
            }
        }
    }

    private void StopBurnVisualOnly()
    {
        _burnVisualRemaining = 0f;
        _isBurnVisualActive = false;
        if (_flameContainer != null && _flameContainer.activeSelf)
        {
            _flameContainer.SetActive(false);
        }
    }

    private void StopFrostVisualOnly()
    {
        _frostVisualRemaining = 0f;
        _isFrostVisualActive = false;
        if (_frostContainer != null && _frostContainer.activeSelf)
        {
            _frostContainer.SetActive(false);
        }
    }

    private void StopAllVisualsImmediate()
    {
        bool hadAny = _isBurnVisualActive || _isFrostVisualActive;
        StopBurnVisualOnly();
        StopFrostVisualOnly();
        if (hadAny)
        {
            RestoreOriginalBodyColors();
        }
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

    private static Sprite[] GetFlameFrames()
    {
        if (s_flameFrames != null && s_flameFrames.Length > 0) return s_flameFrames;
        s_flameFrames = LoadSlicedFrames(FlameSheetResourcePath, 4, new Vector2(0.5f, 0.15f), 12f);
        return s_flameFrames;
    }

    private static Sprite[] GetFrostCrystalFrames()
    {
        if (s_frostCrystalFrames != null && s_frostCrystalFrames.Length > 0) return s_frostCrystalFrames;
        s_frostCrystalFrames = LoadSlicedFrames(FrostCrystalResourcePath, 3, new Vector2(0.5f, 0.48f), 14f);
        return s_frostCrystalFrames;
    }

    private static Sprite[] GetFrostShardFrames()
    {
        if (s_frostShardFrames != null && s_frostShardFrames.Length > 0) return s_frostShardFrames;
        s_frostShardFrames = LoadSlicedFrames(FrostShardResourcePath, 2, new Vector2(0.5f, 0.5f), 10f);
        return s_frostShardFrames;
    }

    private static Sprite[] LoadSlicedFrames(string resourcePath, int frameCount, Vector2 pivot, float pixelsPerUnit)
    {
        Texture2D tex = Resources.Load<Texture2D>(resourcePath);
        if (tex == null || frameCount <= 0)
        {
            return System.Array.Empty<Sprite>();
        }

        tex.filterMode = FilterMode.Point;
        int frameW = tex.width / frameCount;
        int frameH = tex.height;
        if (frameW <= 0 || frameH <= 0)
        {
            return System.Array.Empty<Sprite>();
        }

        var frames = new Sprite[frameCount];
        for (int i = 0; i < frameCount; i++)
        {
            frames[i] = Sprite.Create(
                tex,
                new Rect(i * frameW, 0, frameW, frameH),
                pivot,
                pixelsPerUnit);
        }
        return frames;
    }
}
