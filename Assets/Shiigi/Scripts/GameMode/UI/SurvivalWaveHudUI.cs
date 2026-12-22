using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// サバイバルモードの画面上部ウェーブ・ポップタイマー・レベル/EXP HUD、
/// 画面中央のティア上昇/ボス出現バナー、低HP赤ビネット警告を管理する。
/// MP_SurvivalMode シーン上に直接配置され、すべてのUI要素をインスペクターで参照する。
/// </summary>
public class SurvivalWaveHudUI : MonoBehaviour
{
    private static readonly Color PopBarColor = new Color(0.361f, 0.918f, 0.800f, 1f);
    private static readonly Color PopImminentColor = new Color(0.976f, 0.827f, 0.427f, 1f);
    private static readonly Color BossPausedColor = new Color(0.940f, 0.420f, 0.350f, 1f);

    private struct BannerRequest
    {
        public string Title;
        public string SubTitle;
        public int StyleType; // 0: Start(Jade), 1: TierUp(Gold), 2: Boss(Crimson)
    }

    [Header("ウェーブ・ポップタイマー表示")]
    [SerializeField] private TMP_Text _waveNumberText;
    [SerializeField] private TMP_Text _bestWaveText;
    [SerializeField] private TMP_Text _phaseLabelText;
    [SerializeField] private TMP_Text _timerText;
    [SerializeField] private RectTransform _timerFillRect;
    [SerializeField] private Image _timerFillImage;

    [Header("敵強化・レベル/キル表示")]
    [SerializeField] private TMP_Text _scalingBadgeText;
    [SerializeField] private TMP_Text _teamStatsText;

    [Header("マイクラ風レベル・経験値バー表示")]
    [SerializeField] private Image _expBarFillImage;
    [SerializeField] private TMP_Text _expLevelNumberText;

    [Header("画面中央バナー通知（開始 / ティア上昇 / ボス出現）")]
    [SerializeField] private CanvasGroup _centerBannerGroup;
    [SerializeField] private RectTransform _centerBannerRect;
    [SerializeField] private TMP_Text _centerBannerTitleText;
    [SerializeField] private TMP_Text _centerBannerSubText;
    [SerializeField] private Image _centerBannerTopLine;
    [SerializeField] private Image _centerBannerBottomLine;

    [Header("低HP警告ビネット")]
    [SerializeField] private Image _lowHpVignetteImage;

    private float _vignettePulseTimer;
    private int _currentLevel = 1;
    private int _displayedExpLevel = -1;
    private int _currentExp;
    private int _expToNextLevel = 5;
    private float _displayedExpRatio;

    private readonly Queue<BannerRequest> _bannerQueue = new Queue<BannerRequest>();
    private bool _isPlayingBanner;
    private float _bannerElapsed;
    private const float BannerFadeIn = 0.22f;
    private const float BannerHold = 1.85f;
    private const float BannerFadeOut = 0.38f;
    public const float BannerTotalDuration = BannerFadeIn + BannerHold + BannerFadeOut;

    private void Awake()
    {
        if (_centerBannerGroup != null)
        {
            _centerBannerGroup.alpha = 0f;
            _centerBannerGroup.gameObject.SetActive(false);
        }
    }

    public void RefreshState(
        int currentWave,
        int bestWave,
        int currentTierLevel,
        float popRemainingSeconds,
        float popIntervalSeconds,
        bool isSpawnerPaused,
        bool isWaitingForClearAll,
        int aliveEnemyCount,
        float enemyHpMul,
        float enemyDmgMul,
        int currentLevel,
        int currentExp,
        int expToNextLevel)
    {
        _currentLevel = currentLevel;
        _currentExp = currentExp;
        _expToNextLevel = Mathf.Max(1, expToNextLevel);

        if (_displayedExpLevel != _currentLevel)
        {
            // レベルアップ時はバーを一度新しい進捗へ即時反映する
            _displayedExpLevel = _currentLevel;
            _displayedExpRatio = Mathf.Clamp01((float)_currentExp / _expToNextLevel);
            if (_expBarFillImage != null)
            {
                _expBarFillImage.fillAmount = _displayedExpRatio;
            }
            if (_expLevelNumberText != null)
            {
                _expLevelNumberText.text = _currentLevel.ToString();
            }
        }

        if (_waveNumberText != null)
        {
            var survival = SurvivalModeManager.Instance;
            if (survival != null && survival.EnableFinalWaveClear)
            {
                int finalWave = survival.FinalBossWaveNumber;
                _waveNumberText.text = currentWave >= finalWave
                    ? "FINAL WAVE"
                    : $"WAVE {currentWave:00} / {finalWave:00}";
            }
            else
            {
                _waveNumberText.text = $"WAVE {currentWave:00}";
            }
        }

        if (_bestWaveText != null)
        {
            _bestWaveText.text = $"TIER {currentTierLevel}  BEST {bestWave:00}";
        }

        if (isSpawnerPaused)
        {
            if (_phaseLabelText != null)
            {
                var survival = SurvivalModeManager.Instance;
                bool isFinalBoss = survival != null && survival.IsFinalBossWave(currentWave);
                _phaseLabelText.text = isFinalBoss ? "FINAL BOSS" : "BOSS BATTLE";
                _phaseLabelText.color = BossPausedColor;
            }
            if (_timerText != null)
            {
                _timerText.text = "PAUSED";
            }
            SetTimerBar(1f, Color.Lerp(BossPausedColor, PopImminentColor, (0.72f + Mathf.Sin(Time.unscaledTime * 5f) * 0.25f) * 0.5f));
        }
        else if (isWaitingForClearAll)
        {
            if (_phaseLabelText != null)
            {
                _phaseLabelText.text = "CLEAR ENEMIES";
                _phaseLabelText.color = PopBarColor;
            }
            if (_timerText != null)
            {
                _timerText.text = $"のこり {Mathf.Max(0, aliveEnemyCount)}";
            }
            SetTimerBar(1f, PopBarColor);
        }
        else
        {
            if (_phaseLabelText != null)
            {
                _phaseLabelText.text = "NEXT POP";
                _phaseLabelText.color = popRemainingSeconds <= 1.2f ? PopImminentColor : PopBarColor;
            }

            if (_timerText != null)
            {
                _timerText.text = $"{Mathf.Max(0f, popRemainingSeconds):0.0}s";
            }

            float ratio = popIntervalSeconds > 0.01f ? Mathf.Clamp01(popRemainingSeconds / popIntervalSeconds) : 0f;
            SetTimerBar(ratio, popRemainingSeconds <= 1.2f ? PopImminentColor : PopBarColor);
        }

        if (_scalingBadgeText != null)
        {
            _scalingBadgeText.text = $"敵HP x{enemyHpMul:F2}  ATK x{enemyDmgMul:F2}";
        }
    }

    public void ShowCenterBanner(string title, string subTitle, int styleType)
    {
        if (_centerBannerGroup == null || string.IsNullOrEmpty(title)) return;
        _bannerQueue.Enqueue(new BannerRequest
        {
            Title = title,
            SubTitle = subTitle ?? string.Empty,
            StyleType = styleType
        });

        if (!_isPlayingBanner)
        {
            StartNextBanner();
        }
    }

    private void SetTimerBar(float ratio, Color color)
    {
        if (_timerFillRect != null)
        {
            _timerFillRect.anchorMin = Vector2.zero;
            _timerFillRect.anchorMax = new Vector2(Mathf.Clamp01(ratio), 1f);
            _timerFillRect.offsetMin = Vector2.zero;
            _timerFillRect.offsetMax = Vector2.zero;
        }
        if (_timerFillImage != null)
        {
            _timerFillImage.color = color;
        }
    }

    private void Update()
    {
        UpdateTeamKillsAndLevelText();
        UpdateExpLevelBar(Time.unscaledDeltaTime);
        UpdateLowHpVignette();
        UpdateCenterBanner(Time.unscaledDeltaTime);
    }

    private void UpdateExpLevelBar(float dt)
    {
        float targetRatio = Mathf.Clamp01((float)_currentExp / Mathf.Max(1, _expToNextLevel));
        _displayedExpRatio = Mathf.MoveTowards(_displayedExpRatio, targetRatio, dt * 2.8f);

        if (_expBarFillImage != null)
        {
            _expBarFillImage.fillAmount = _displayedExpRatio;
        }
        if (_expLevelNumberText != null && _displayedExpLevel != _currentLevel)
        {
            _displayedExpLevel = _currentLevel;
            _expLevelNumberText.text = _currentLevel.ToString();
        }
    }

    private void StartNextBanner()
    {
        if (_centerBannerGroup == null || _bannerQueue.Count == 0)
        {
            _isPlayingBanner = false;
            if (_centerBannerGroup != null)
            {
                _centerBannerGroup.alpha = 0f;
                _centerBannerGroup.gameObject.SetActive(false);
            }
            return;
        }

        BannerRequest req = _bannerQueue.Dequeue();
        Color accent = req.StyleType switch
        {
            2 => BossPausedColor,
            1 => PopImminentColor,
            _ => PopBarColor
        };

        if (_centerBannerTitleText != null)
        {
            _centerBannerTitleText.text = req.Title;
            _centerBannerTitleText.color = req.StyleType == 2 ? BossPausedColor : new Color(0.984f, 0.953f, 0.886f, 1f);
        }
        if (_centerBannerSubText != null)
        {
            _centerBannerSubText.text = req.SubTitle;
            _centerBannerSubText.color = accent;
            _centerBannerSubText.gameObject.SetActive(!string.IsNullOrEmpty(req.SubTitle));
        }
        if (_centerBannerTopLine != null) _centerBannerTopLine.color = accent;
        if (_centerBannerBottomLine != null) _centerBannerBottomLine.color = accent;

        _centerBannerGroup.gameObject.SetActive(true);
        _centerBannerGroup.alpha = 0f;
        if (_centerBannerRect != null) _centerBannerRect.localScale = new Vector3(1.08f, 1.08f, 1f);

        _bannerElapsed = 0f;
        _isPlayingBanner = true;
    }

    private void UpdateCenterBanner(float dt)
    {
        if (!_isPlayingBanner || _centerBannerGroup == null) return;

        _bannerElapsed += dt;
        float total = BannerFadeIn + BannerHold + BannerFadeOut;

        if (_bannerElapsed < BannerFadeIn)
        {
            float t = Mathf.Clamp01(_bannerElapsed / BannerFadeIn);
            float eased = 1f - (1f - t) * (1f - t);
            _centerBannerGroup.alpha = eased;
            if (_centerBannerRect != null)
            {
                float s = Mathf.Lerp(1.08f, 1f, eased);
                _centerBannerRect.localScale = new Vector3(s, s, 1f);
            }
        }
        else if (_bannerElapsed < BannerFadeIn + BannerHold)
        {
            _centerBannerGroup.alpha = 1f;
            if (_centerBannerRect != null) _centerBannerRect.localScale = Vector3.one;
        }
        else if (_bannerElapsed < total)
        {
            float t = Mathf.Clamp01((_bannerElapsed - BannerFadeIn - BannerHold) / BannerFadeOut);
            _centerBannerGroup.alpha = 1f - t;
        }
        else
        {
            StartNextBanner();
        }
    }

    private void UpdateTeamKillsAndLevelText()
    {
        if (_teamStatsText == null) return;
        int totalKills = SurvivalModeManager.Instance != null ? SurvivalModeManager.Instance.GetTotalTeamKills() : 0;
        _teamStatsText.text = $"LV.{_currentLevel} ({_currentExp}/{_expToNextLevel})  KILLS {totalKills}";
    }

    private void UpdateLowHpVignette()
    {
        if (_lowHpVignetteImage == null) return;

        var localAgent = SurvivalPlayerAgent.FindLocalAgent();
        var state = localAgent != null ? localAgent.State : null;

        float targetAlpha = 0f;
        if (state != null && !state.IsDead)
        {
            if (state.IsDowned)
            {
                _vignettePulseTimer += Time.unscaledDeltaTime * 5f;
                targetAlpha = 0.24f + Mathf.Sin(_vignettePulseTimer) * 0.08f;
            }
            else
            {
                float ratio = (float)state.CurrentHp / Mathf.Max(1, state.MaxHp);
                if (ratio <= 0.30f)
                {
                    _vignettePulseTimer += Time.unscaledDeltaTime * 6f;
                    float severity = 1f - (ratio / 0.30f);
                    targetAlpha = Mathf.Lerp(0.06f, 0.22f, severity) + Mathf.Sin(_vignettePulseTimer) * 0.05f;
                }
            }
        }

        Color c = _lowHpVignetteImage.color;
        c.a = Mathf.MoveTowards(c.a, Mathf.Max(0f, targetAlpha), Time.unscaledDeltaTime * 1.8f);
        _lowHpVignetteImage.color = c;
    }
}
