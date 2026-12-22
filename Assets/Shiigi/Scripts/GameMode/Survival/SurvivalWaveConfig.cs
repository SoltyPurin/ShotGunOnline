using System;
using System.Collections.Generic;
using UnityEngine;

public enum SurvivalPopTriggerMode
{
    [Tooltip("時間経過のみで次の敵をポップさせる")]
    TimerOnly = 0,
    [Tooltip("出現した敵をすべて倒したら次の敵をポップさせる")]
    ClearAllOnly = 1,
    [Tooltip("基本は時間経過でポップし、途中で全滅させたら待ち時間を短縮して即ポップ（おすすめ）")]
    TimerOrClearAll = 2,
}

[Serializable]
public struct SurvivalEnemySpawnEntry
{
    [Tooltip("出現させる敵プレハブ（NetworkPrefabsに登録済みのもの）")]
    public GameObject EnemyPrefab;

    [Tooltip("出現重み（数値が大きいほど出やすい）")]
    [Min(1)] public int Weight;

    [Tooltip("この敵プレハブのフィールド同時生存上限（0 = 無制限）")]
    [Min(0)] public int MaxAliveCount;
}

[Serializable]
public class SurvivalStageTier
{
    [Tooltip("管理用の表示名（例: TIER 1 / 序盤）")]
    public string TierName = "TIER 1";

    [Tooltip("このティアでの敵ポップ間隔（秒）")]
    [Min(1f)] public float PopIntervalSeconds = 5.0f;

    [Tooltip("1回のポップで出現させる最大数")]
    [Min(1)] public int MaxEnemiesPerPop = 6;

    [Tooltip("フィールド上の同時生存敵数上限")]
    [Min(4)] public int MaxAliveEnemies = 22;

    [Tooltip("スポーン半径（m）")]
    [Min(2)] public int SpawnRadius = 4;

    [Tooltip("このティアでの敵HP倍率")]
    [Min(0.1f)] public float EnemyHpMultiplier = 1.0f;

    [Tooltip("このティアでの敵攻撃力倍率")]
    [Min(0.1f)] public float EnemyDamageMultiplier = 1.0f;

    [Tooltip("このティアで出現する敵テーブルと出現重み")]
    public List<SurvivalEnemySpawnEntry> EnemyTable = new List<SurvivalEnemySpawnEntry>();
}

public struct SurvivalResolvedTier
{
    public int TierLevel;
    public string TierName;
    public float PopIntervalSeconds;
    public int MaxEnemiesPerPop;
    public int MaxAliveEnemies;
    public int SpawnRadius;
    public float EnemyHpMultiplier;
    public float EnemyDamageMultiplier;
    public IReadOnlyList<SurvivalEnemySpawnEntry> EnemyTable;
}

[Serializable]
public struct SurvivalPlayerCountScaling
{
    [Tooltip("雑魚の1回ポップ数・同時生存上限の倍率")]
    [Range(0.5f, 4f)] public float EnemyCountMultiplier;
    [Tooltip("雑魚敵のHP倍率")]
    [Range(0.3f, 3f)] public float MobHpMultiplier;
    [Tooltip("中ボス・大ボスのHP倍率")]
    [Range(0.5f, 4f)] public float BossHpMultiplier;
    [Tooltip("レベルアップ必要経験値の倍率")]
    [Range(0.5f, 3f)] public float ExpRequiredMultiplier;
    [Tooltip("タレット・アーマー等の個別同時上限(MaxAliveCount)への加算値")]
    [Min(0)] public int SpecialEnemyCapBonus;
}

/// <summary>
/// サバイバル（ゾンビ）モードのウェーブ進行・ポップ間隔・敵構成・強さ倍率を
/// インスペクターから一括調整するための ScriptableObject 設定アセット。
/// </summary>
[CreateAssetMenu(fileName = "SurvivalWaveConfig", menuName = "ShotGunOnline/Survival Wave Config")]
public class SurvivalWaveConfig : ScriptableObject
{
    [Header("ポップ発動ルール")]
    [Tooltip("次の敵ポップの条件（時間経過 / 全滅 / ハイブリッド）")]
    [SerializeField] private SurvivalPopTriggerMode _popTriggerMode = SurvivalPopTriggerMode.TimerOrClearAll;

    [Tooltip("全滅によって次のポップが早まるときの短い待ち時間（秒）")]
    [Min(0.1f)] [SerializeField] private float _clearAllNextPopDelaySeconds = 0.8f;

    [Header("ティア（ウェーブ内レベル）進行")]
    [Tooltip("何回敵がポップするごとにティア（ウェーブ内レベル）を上げるか")]
    [Min(1)] [SerializeField] private int _popsPerTier = 5;

    [Tooltip("ボス出現中に雑魚ポップを一時停止するか")]
    [SerializeField] private bool _pauseMobSpawnDuringBoss = true;

    [Header("最終ウェーブ・最終ボス撃破クリア設定")]
    [Tooltip("有効にすると FinalBossWaveNumber 到達時に覚醒・最終ボスが出現し、撃破でサバイバルクリアとなる")]
    [SerializeField] private bool _enableFinalWaveClear = true;
    [Min(5)] [SerializeField] private int _finalBossWaveNumber = 60;
    [Range(1f, 4f)] [SerializeField] private float _finalBossHpMultiplier = 1.65f;
    [SerializeField] private string _finalBossBannerTitle = "さいしゅうボス こうりん!";
    [SerializeField] private string _finalBossBannerSubTitle = "たおせば サバイバルクリア!";

    [Header("画面中央バナー文言")]
    [SerializeField] private string _startBannerTitle = "サバイバル スタート";
    [SerializeField] private string _startBannerSubTitle = "TIER 1";
    [SerializeField] private string _tierUpBannerSubTitle = "てきがつよくなった!";
    [SerializeField] private string _middleBossBannerTitle = "ちゅうボス しゅつげん!";
    [SerializeField] private string _bossBannerTitle = "ボス しゅつげん!";

    [Header("プレイヤー人数別スケーリング（1人〜4人、5人以上は自動外挿）")]
    [Tooltip("1人〜4人プレイ時の敵数・雑魚HP・ボスHP・必要経験値・特殊敵上限の補正テーブル")]
    [SerializeField] private SurvivalPlayerCountScaling[] _playerCountScalings = new SurvivalPlayerCountScaling[]
    {
        new SurvivalPlayerCountScaling { EnemyCountMultiplier = 1.00f, MobHpMultiplier = 0.75f, BossHpMultiplier = 0.80f, ExpRequiredMultiplier = 1.00f, SpecialEnemyCapBonus = 0 },
        new SurvivalPlayerCountScaling { EnemyCountMultiplier = 1.40f, MobHpMultiplier = 1.00f, BossHpMultiplier = 1.25f, ExpRequiredMultiplier = 1.20f, SpecialEnemyCapBonus = 0 },
        new SurvivalPlayerCountScaling { EnemyCountMultiplier = 1.80f, MobHpMultiplier = 1.15f, BossHpMultiplier = 1.70f, ExpRequiredMultiplier = 1.40f, SpecialEnemyCapBonus = 1 },
        new SurvivalPlayerCountScaling { EnemyCountMultiplier = 2.35f, MobHpMultiplier = 1.30f, BossHpMultiplier = 2.15f, ExpRequiredMultiplier = 1.55f, SpecialEnemyCapBonus = 2 },
    };

    [Header("ソロ補正（旧互換・未設定時フォールバック）")]
    [Range(0.3f, 1f)] [SerializeField] private float _soloEnemyHpMultiplier = 0.75f;

    [Header("ティア別設定（上から TIER 1, TIER 2, ...）")]
    [SerializeField] private List<SurvivalStageTier> _tiers = new List<SurvivalStageTier>();

    [Header("最終ティア以降のエンドレス加算設定")]
    [Tooltip("最終ティアを超えた後、1ティアごとに伸ばすポップ間隔（秒）")]
    [Min(0f)] [SerializeField] private float _extraTierPopIntervalAdd = 0.5f;

    [Tooltip("ポップ間隔の上限（秒）")]
    [Min(2f)] [SerializeField] private float _maxPopIntervalSeconds = 12.0f;

    [Tooltip("最終ティアを超えた後、1ティアごとに加算する敵HP倍率")]
    [Min(0f)] [SerializeField] private float _extraTierHpMultiplierAdd = 0.30f;

    [Tooltip("最終ティアを超えた後、1ティアごとに加算する敵攻撃力倍率")]
    [Min(0f)] [SerializeField] private float _extraTierDamageMultiplierAdd = 0.15f;

    [Tooltip("最終ティアを超えた後、1ティアごとに増やす1ポップあたり敵数")]
    [Min(0)] [SerializeField] private int _extraTierEnemiesPerPopAdd = 2;

    [Tooltip("最終ティアを超えた後、1ティアごとに増やす同時生存上限")]
    [Min(0)] [SerializeField] private int _extraTierMaxAliveAdd = 4;

    [Tooltip("パフォーマンス・クラッシュ防止のための同時生存敵数の絶対上限")]
    [Range(20, 150)] [SerializeField] private int _hardMaxAliveEnemies = 110;

    public SurvivalPopTriggerMode PopTriggerMode => _popTriggerMode;
    public float ClearAllNextPopDelaySeconds => Mathf.Max(0.1f, _clearAllNextPopDelaySeconds);
    public int PopsPerTier => Mathf.Max(1, _popsPerTier);
    public bool PauseMobSpawnDuringBoss => _pauseMobSpawnDuringBoss;
    public float SoloEnemyHpMultiplier => _soloEnemyHpMultiplier;
    public int HardMaxAliveEnemies => Mathf.Max(20, _hardMaxAliveEnemies);
    public IReadOnlyList<SurvivalStageTier> Tiers => _tiers;

    public static SurvivalPlayerCountScaling GetDefaultPlayerCountScaling(int playerCount)
    {
        int safeCount = Mathf.Max(1, playerCount);
        var baseScaling = safeCount switch
        {
            1 => new SurvivalPlayerCountScaling { EnemyCountMultiplier = 1.00f, MobHpMultiplier = 0.75f, BossHpMultiplier = 0.80f, ExpRequiredMultiplier = 1.00f, SpecialEnemyCapBonus = 0 },
            2 => new SurvivalPlayerCountScaling { EnemyCountMultiplier = 1.40f, MobHpMultiplier = 1.00f, BossHpMultiplier = 1.25f, ExpRequiredMultiplier = 1.20f, SpecialEnemyCapBonus = 0 },
            3 => new SurvivalPlayerCountScaling { EnemyCountMultiplier = 1.80f, MobHpMultiplier = 1.15f, BossHpMultiplier = 1.70f, ExpRequiredMultiplier = 1.40f, SpecialEnemyCapBonus = 1 },
            _ => new SurvivalPlayerCountScaling { EnemyCountMultiplier = 2.35f, MobHpMultiplier = 1.30f, BossHpMultiplier = 2.15f, ExpRequiredMultiplier = 1.55f, SpecialEnemyCapBonus = 2 },
        };

        if (safeCount > 4)
        {
            int extraPlayers = safeCount - 4;
            baseScaling.EnemyCountMultiplier = Mathf.Min(3.5f, baseScaling.EnemyCountMultiplier + extraPlayers * 0.35f);
            baseScaling.MobHpMultiplier = Mathf.Min(2.5f, baseScaling.MobHpMultiplier + extraPlayers * 0.10f);
            baseScaling.BossHpMultiplier = Mathf.Min(4.0f, baseScaling.BossHpMultiplier + extraPlayers * 0.35f);
            baseScaling.ExpRequiredMultiplier = Mathf.Min(2.5f, baseScaling.ExpRequiredMultiplier + extraPlayers * 0.12f);
            baseScaling.SpecialEnemyCapBonus += extraPlayers;
        }

        return baseScaling;
    }

    public SurvivalPlayerCountScaling GetPlayerCountScaling(int playerCount)
    {
        if (_playerCountScalings == null || _playerCountScalings.Length == 0)
        {
            return GetDefaultPlayerCountScaling(playerCount);
        }

        int safeCount = Mathf.Max(1, playerCount);
        int idx = Mathf.Clamp(safeCount - 1, 0, _playerCountScalings.Length - 1);
        var entry = _playerCountScalings[idx];
        if (entry.EnemyCountMultiplier <= 0.01f || entry.MobHpMultiplier <= 0.01f)
        {
            return GetDefaultPlayerCountScaling(safeCount);
        }

        if (safeCount > _playerCountScalings.Length)
        {
            int extraPlayers = safeCount - _playerCountScalings.Length;
            entry.EnemyCountMultiplier = Mathf.Min(3.5f, entry.EnemyCountMultiplier + extraPlayers * 0.35f);
            entry.MobHpMultiplier = Mathf.Min(2.5f, entry.MobHpMultiplier + extraPlayers * 0.10f);
            entry.BossHpMultiplier = Mathf.Min(4.0f, entry.BossHpMultiplier + extraPlayers * 0.35f);
            entry.ExpRequiredMultiplier = Mathf.Min(2.5f, entry.ExpRequiredMultiplier + extraPlayers * 0.12f);
            entry.SpecialEnemyCapBonus += extraPlayers;
        }
        return entry;
    }
    public string StartBannerTitle => _startBannerTitle;
    public string StartBannerSubTitle => _startBannerSubTitle;
    public string TierUpBannerSubTitle => _tierUpBannerSubTitle;
    public string MiddleBossBannerTitle => _middleBossBannerTitle;
    public string BossBannerTitle => _bossBannerTitle;
    public bool EnableFinalWaveClear => _enableFinalWaveClear;
    public int FinalBossWaveNumber => Mathf.Max(5, _finalBossWaveNumber);
    public float FinalBossHpMultiplier => Mathf.Max(1f, _finalBossHpMultiplier);
    public string FinalBossBannerTitle => string.IsNullOrEmpty(_finalBossBannerTitle) ? "さいしゅうボス こうりん!" : _finalBossBannerTitle;
    public string FinalBossBannerSubTitle => string.IsNullOrEmpty(_finalBossBannerSubTitle) ? "たおせば サバイバルクリア!" : _finalBossBannerSubTitle;

    /// <summary>
    /// これまでのポップ回数（0始まり）から現在のティア設定を算出する。
    /// 例: popsPerTier=5 のとき、0〜4回は TIER 1、5〜9回は TIER 2。
    /// </summary>
    public SurvivalResolvedTier EvaluateForPopCount(int completedPopCount)
    {
        int safePops = Mathf.Max(0, completedPopCount);
        int tierIndex = safePops / PopsPerTier;
        int tierLevel = tierIndex + 1;

        if (_tiers == null || _tiers.Count == 0)
        {
            return new SurvivalResolvedTier
            {
                TierLevel = tierLevel,
                TierName = $"TIER {tierLevel}",
                PopIntervalSeconds = Mathf.Min(_maxPopIntervalSeconds, 5.0f + tierIndex * 1.0f),
                MaxEnemiesPerPop = Mathf.Min(12, 6 + tierIndex),
                MaxAliveEnemies = 35,
                SpawnRadius = Mathf.Min(12, 4 + tierIndex * 2),
                EnemyHpMultiplier = 1f + tierIndex * 0.25f,
                EnemyDamageMultiplier = 1f + tierIndex * 0.15f,
                EnemyTable = null,
            };
        }

        int clampedIndex = Mathf.Min(tierIndex, _tiers.Count - 1);
        int overflow = Mathf.Max(0, tierIndex - (_tiers.Count - 1));
        SurvivalStageTier src = _tiers[clampedIndex];

        float interval = Mathf.Min(_maxPopIntervalSeconds, Mathf.Max(1f, src.PopIntervalSeconds) + overflow * _extraTierPopIntervalAdd);
        float hpMul = Mathf.Max(0.1f, src.EnemyHpMultiplier) + overflow * _extraTierHpMultiplierAdd;
        float dmgMul = Mathf.Max(0.1f, src.EnemyDamageMultiplier) + overflow * _extraTierDamageMultiplierAdd;

        // 同一ティア内でもウェーブ（ポップ回数）が進むごとに少しずつ敵数を増やし、段階的に盛り上げる
        int stepInTier = safePops % PopsPerTier;
        int intraTierBonus = stepInTier / 3;
        int maxPerPop = Mathf.Max(1, src.MaxEnemiesPerPop + intraTierBonus + overflow * _extraTierEnemiesPerPopAdd);
        int maxAlive = Mathf.Clamp(
            src.MaxAliveEnemies + intraTierBonus * 2 + overflow * _extraTierMaxAliveAdd,
            4,
            Mathf.Max(20, _hardMaxAliveEnemies));

        return new SurvivalResolvedTier
        {
            TierLevel = tierLevel,
            TierName = overflow == 0 && !string.IsNullOrEmpty(src.TierName) ? src.TierName : $"TIER {tierLevel}",
            PopIntervalSeconds = interval,
            MaxEnemiesPerPop = maxPerPop,
            MaxAliveEnemies = maxAlive,
            SpawnRadius = Mathf.Max(2, src.SpawnRadius),
            EnemyHpMultiplier = hpMul,
            EnemyDamageMultiplier = dmgMul,
            EnemyTable = src.EnemyTable,
        };
    }

    /// <summary>
    /// 抽選テーブルから重み付きランダムで敵プレハブを 1 体選択する。
    /// getAliveCountForPrefab が渡された場合、MaxAliveCount 上限に達している敵種は候補から除外する。
    /// </summary>
    public static GameObject PickEnemyPrefab(
        IReadOnlyList<SurvivalEnemySpawnEntry> table,
        Func<GameObject, int> getAliveCountForPrefab = null,
        int specialCapBonus = 0)
    {
        if (table == null || table.Count == 0) return null;

        int safeCapBonus = Mathf.Max(0, specialCapBonus);
        int totalWeight = 0;
        for (int i = 0; i < table.Count; i++)
        {
            var entry = table[i];
            if (entry.EnemyPrefab == null || entry.Weight <= 0) continue;
            if (entry.MaxAliveCount > 0 && getAliveCountForPrefab != null &&
                getAliveCountForPrefab(entry.EnemyPrefab) >= entry.MaxAliveCount + safeCapBonus)
            {
                continue;
            }
            totalWeight += entry.Weight;
        }
        if (totalWeight <= 0) return null;

        int roll = UnityEngine.Random.Range(0, totalWeight);
        for (int i = 0; i < table.Count; i++)
        {
            var entry = table[i];
            if (entry.EnemyPrefab == null || entry.Weight <= 0) continue;
            if (entry.MaxAliveCount > 0 && getAliveCountForPrefab != null &&
                getAliveCountForPrefab(entry.EnemyPrefab) >= entry.MaxAliveCount + safeCapBonus)
            {
                continue;
            }
            if (roll < entry.Weight)
            {
                return entry.EnemyPrefab;
            }
            roll -= entry.Weight;
        }

        return null;
    }
}
