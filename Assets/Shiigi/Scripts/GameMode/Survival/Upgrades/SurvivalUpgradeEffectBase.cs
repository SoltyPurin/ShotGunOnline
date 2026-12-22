using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// アップグレードカードの希少度。抽選重みの補正やUI枠演出の切り替えに使用する。
/// </summary>
public enum SurvivalUpgradeRarity : byte
{
    Common = 0,
    Rare = 1,
    Epic = 2,
    Legendary = 3,
}

/// <summary>
/// スキルが依存するゲームプレイ性質のフラグ。
/// 特定ビルド（例: SMG化）が噛み合わないカテゴリのスキルを自動的に競合・抽選除外するために使用する。
/// </summary>
[Flags]
public enum SurvivalUpgradeFeatureFlags
{
    None = 0,
    UsesCharge = 1 << 0,
    UsesFullCharge = 1 << 1,
    UsesOverheat = 1 << 2,
    UsesNoCharge = 1 << 3,
}

/// <summary>
/// レアリティに応じた表示ラベル・標準アクセントカラー・重み倍率を返すヘルパー。
/// </summary>
public static class SurvivalUpgradeRarityUtility
{
    public static string GetDisplayLabel(SurvivalUpgradeRarity rarity)
    {
        return rarity switch
        {
            SurvivalUpgradeRarity.Common => "COMMON",
            SurvivalUpgradeRarity.Rare => "RARE",
            SurvivalUpgradeRarity.Epic => "EPIC",
            SurvivalUpgradeRarity.Legendary => "LEGEND",
            _ => "COMMON",
        };
    }

    public static float GetDefaultWeightScale(SurvivalUpgradeRarity rarity)
    {
        return rarity switch
        {
            SurvivalUpgradeRarity.Common => 1.0f,
            SurvivalUpgradeRarity.Rare => 0.65f,
            SurvivalUpgradeRarity.Epic => 0.35f,
            SurvivalUpgradeRarity.Legendary => 0.15f,
            _ => 1.0f,
        };
    }
}

/// <summary>
/// アップグレード効果の適用・パッシブフック発火時に渡されるコンテキスト。
/// 各能力クラスはここから対象プレイヤーの状態・エージェント・味方全員の状態へ安全にアクセスできる。
/// </summary>
public readonly struct SurvivalUpgradeContext
{
    public ulong TargetClientId { get; }
    public SurvivalPlayerState TargetState { get; }
    public SurvivalPlayerAgent TargetAgent { get; }
    public IReadOnlyList<SurvivalPlayerState> AllPlayerStates { get; }

    private readonly Action<ulong> _notifyHealthChanged;
    private readonly Action _markStatesDirty;

    public SurvivalUpgradeContext(
        ulong targetClientId,
        SurvivalPlayerState targetState,
        SurvivalPlayerAgent targetAgent,
        IReadOnlyList<SurvivalPlayerState> allPlayerStates,
        Action<ulong> notifyHealthChanged,
        Action markStatesDirty = null)
    {
        TargetClientId = targetClientId;
        TargetState = targetState;
        TargetAgent = targetAgent;
        AllPlayerStates = allPlayerStates;
        _notifyHealthChanged = notifyHealthChanged;
        _markStatesDirty = markStatesDirty;
    }

    public void NotifyHealthChanged(ulong clientId)
    {
        _notifyHealthChanged?.Invoke(clientId);
    }

    public void MarkStatesDirty()
    {
        _markStatesDirty?.Invoke();
    }
}

/// <summary>
/// サバイバルモードのアップグレード能力が実装する共通インターフェース。
/// </summary>
public interface ISurvivalUpgradeEffect
{
    string Id { get; }
    string Title { get; }
    string Tag { get; }
    string Description { get; }
    Color AccentColor { get; }
    SurvivalUpgradeRarity Rarity { get; }
    int Weight { get; }
    int MaxStacks { get; }
    bool Enabled { get; }
    bool BossChestOnly { get; }
    string ExclusiveGroupId { get; }
    IReadOnlyList<SurvivalUpgradeEffectSO> IncompatibleUpgrades { get; }
    SurvivalUpgradeFeatureFlags FeatureFlags { get; }
    SurvivalUpgradeFeatureFlags BlockedFeatureFlags { get; }
    IReadOnlyList<SurvivalUpgradeEffectSO> RequiredUpgrades { get; }

    string GetDisplayTitle(int currentStacks);
    string GetDisplayDescription(int currentStacks);

    /// <summary>
    /// 現在のプレイヤー状態・所持スタック状況に対して、このカードを抽選候補に含めてよいかを判定する。
    /// </summary>
    bool CanOffer(
        int selfCatalogIndex,
        SurvivalPlayerState playerState,
        IReadOnlyDictionary<int, int> ownedIndexStacks,
        SurvivalUpgradeCatalogConfig catalog);

    /// <summary>
    /// プレイヤーがこのアップグレードを選択したときにサーバー側で実行される。
    /// </summary>
    void Apply(SurvivalUpgradeContext context);

    // --- トリガー型パッシブ用フック（必要なカードのみオーバーライド） ---
    void OnOwnerKilledEnemyServer(SurvivalUpgradeContext context, int stackCount, in SurvivalKillEvent ev);
    void OnOwnerShotFiredServer(SurvivalUpgradeContext context, int stackCount, in SurvivalShotEvent ev);
    void OnOwnerDamagedServer(SurvivalUpgradeContext context, int stackCount, in SurvivalDamageEvent ev);
    void OnOwnerCollectedSoulServer(SurvivalUpgradeContext context, int stackCount, in SurvivalSoulCollectEvent ev);
    void OnOwnerRevivedAllyServer(SurvivalUpgradeContext context, int stackCount, in SurvivalReviveEvent ev);
    void OnOwnerOverHeatedServer(SurvivalUpgradeContext context, int stackCount, in SurvivalOverHeatEvent ev);
}

/// <summary>
/// ScriptableObject としてアセット化できるアップグレード能力の基底クラス。
/// ・即時ステータス強化は Apply(SurvivalUpgradeContext) をオーバーライド
/// ・排他ビルドや前提進化カードは Inspector の _exclusiveGroupId / _requiredUpgrades を設定（または CanOffer をオーバーライド）
/// ・撃破時爆発などのトリガー能力は OnOwnerKilledEnemyServer 等をオーバーライドするだけで他スクリプト無修正で動作する。
/// </summary>
public abstract class SurvivalUpgradeEffectSO : ScriptableObject, ISurvivalUpgradeEffect
{
    [Header("カード表示情報")]
    [SerializeField] private string _id = "upgrade_id";
    [SerializeField] private string _title = "パワーアップ";
    [SerializeField] private string _tag = "ATK";
    [SerializeField] private Sprite _icon;
    [TextArea(1, 3)] [SerializeField] private string _description = "のうりょくがアップ";
    [SerializeField] private Color _accentColor = new Color(0.976f, 0.827f, 0.427f, 1f);

    [Header("抽選ルール・レアリティ")]
    [SerializeField] private SurvivalUpgradeRarity _rarity = SurvivalUpgradeRarity.Common;
    [Min(1)] [SerializeField] private int _weight = 10;
    [Tooltip("レアリティに応じた重み自動補正（Common=1.0, Rare=0.65, Epic=0.35, Legend=0.15）を掛けるか")]
    [SerializeField] private bool _scaleWeightByRarity = false;
    [Tooltip("最大取得回数（0 で無制限）")]
    [Min(0)] [SerializeField] private int _maxStacks = 0;
    [SerializeField] private bool _enabled = true;
    [Tooltip("true の場合、ボス撃破時のボーナス宝箱からのみ抽選される専用レアスキルになる")]
    [SerializeField] private bool _bossChestOnly = false;

    [Header("ビルド構築条件（排他・競合・前提・進化）")]
    [Tooltip("同じグループIDを持つ他の強化を1つでも取得すると、同グループの別カードは出現しなくなる（例: shot_shape）")]
    [SerializeField] private string _exclusiveGroupId = string.Empty;
    [Tooltip("個別に競合・排他にするスキル（片側に設定するだけで双方向に抽選除外される）")]
    [SerializeField] private List<SurvivalUpgradeEffectSO> _incompatibleUpgrades = new List<SurvivalUpgradeEffectSO>();
    [Tooltip("このスキルが依存する性質タグ（例: フルチャージ前提・オーバーヒート前提）")]
    [SerializeField] private SurvivalUpgradeFeatureFlags _featureFlags = SurvivalUpgradeFeatureFlags.None;
    [Tooltip("このスキルを所持しているときに競合扱いで除外する性質タグ（例: SMG化は UsesCharge / UsesFullCharge / UsesOverheat をブロック）")]
    [SerializeField] private SurvivalUpgradeFeatureFlags _blockedFeatureFlags = SurvivalUpgradeFeatureFlags.None;
    [Tooltip("ここに指定した前提アップグレードをすべて所持しているときのみ抽選候補に出現する")]
    [SerializeField] private List<SurvivalUpgradeEffectSO> _requiredUpgrades = new List<SurvivalUpgradeEffectSO>();
    [Tooltip("true の場合、前提カードが最大レベル（MaxStacks）に達している時のみ出現する")]
    [SerializeField] private bool _requireMaxStacksOfRequired = false;
    [Tooltip("進化元のカード。設定するとそのカードが最大レベルに到達後に出現し、取得後は進化元スキルを置き換える")]
    [SerializeField] private SurvivalUpgradeEffectSO _evolvesFrom;

    public string Id => _id;
    public string Title => _title;
    public string Tag => _tag;
    public Sprite Icon => _icon;
    public string Description => _description;
    public Color AccentColor => _accentColor;
    public SurvivalUpgradeRarity Rarity => _rarity;

    public int Weight
    {
        get
        {
            if (!_scaleWeightByRarity) return Mathf.Max(1, _weight);
            int scaled = Mathf.RoundToInt(_weight * SurvivalUpgradeRarityUtility.GetDefaultWeightScale(_rarity));
            return Mathf.Max(1, scaled);
        }
    }

    public int MaxStacks => _maxStacks;
    public bool Enabled => _enabled;
    public bool BossChestOnly => _bossChestOnly;
    public string ExclusiveGroupId => _exclusiveGroupId;
    public IReadOnlyList<SurvivalUpgradeEffectSO> IncompatibleUpgrades => _incompatibleUpgrades;
    public SurvivalUpgradeFeatureFlags FeatureFlags => _featureFlags;
    public SurvivalUpgradeFeatureFlags BlockedFeatureFlags => _blockedFeatureFlags;
    public IReadOnlyList<SurvivalUpgradeEffectSO> RequiredUpgrades => _requiredUpgrades;
    public bool RequireMaxStacksOfRequired => _requireMaxStacksOfRequired;
    public SurvivalUpgradeEffectSO EvolvesFrom => _evolvesFrom;
    public bool IsEvolution => _evolvesFrom != null;

    /// <summary>
    /// 下部のクールダウンアイコンバーに表示するクールタイム付き能力かどうか。
    /// </summary>
    public virtual bool HasSkillCooldown => false;

    /// <summary>
    /// 下部クールダウンアイコンバーに表示する短いラベル（3〜5文字目安）。
    /// </summary>
    public virtual string CooldownShortLabel => !string.IsNullOrEmpty(_tag) ? _tag : _title;

    public virtual string GetDisplayTitle(int currentStacks)
    {
        if (IsEvolution)
        {
            if (currentStacks <= 0 || _maxStacks == 1)
            {
                return $"★しんか: {_title}";
            }
            return $"★{_title} Lv.{currentStacks + 1}";
        }
        return currentStacks > 0 ? $"{_title} Lv.{currentStacks + 1}" : _title;
    }

    public virtual string GetDisplayDescription(int currentStacks)
    {
        return _description;
    }

    public virtual bool CanOffer(
        int selfCatalogIndex,
        SurvivalPlayerState playerState,
        IReadOnlyDictionary<int, int> ownedIndexStacks,
        SurvivalUpgradeCatalogConfig catalog)
    {
        if (!_enabled || Weight <= 0) return false;

        int currentStacks = 0;
        if (ownedIndexStacks != null && selfCatalogIndex >= 0)
        {
            ownedIndexStacks.TryGetValue(selfCatalogIndex, out currentStacks);
        }

        if (_maxStacks > 0 && currentStacks >= _maxStacks)
        {
            return false;
        }

        // 排他グループ・個別競合リスト・性質タグによる競合判定（双方向）
        if (ownedIndexStacks != null && catalog != null)
        {
            foreach (var kv in ownedIndexStacks)
            {
                if (kv.Key == selfCatalogIndex || kv.Value <= 0) continue;
                ISurvivalUpgradeEffect ownedEffect = catalog.FindByIndex(kv.Key);
                if (ownedEffect == null) continue;

                // 1. 同一排他グループ
                if (!string.IsNullOrEmpty(_exclusiveGroupId) &&
                    !string.IsNullOrEmpty(ownedEffect.ExclusiveGroupId) &&
                    string.Equals(ownedEffect.ExclusiveGroupId, _exclusiveGroupId, StringComparison.Ordinal))
                {
                    return false;
                }

                // 2. 個別競合リスト（双方向チェック: どちらかのリストに相手が入っていれば排他）
                if (ContainsUpgrade(_incompatibleUpgrades, ownedEffect) ||
                    ContainsUpgrade(ownedEffect.IncompatibleUpgrades, this))
                {
                    return false;
                }

                // 3. 性質タグによるカテゴリ排他（双方向チェック）
                if ((_blockedFeatureFlags & ownedEffect.FeatureFlags) != SurvivalUpgradeFeatureFlags.None ||
                    (ownedEffect.BlockedFeatureFlags & _featureFlags) != SurvivalUpgradeFeatureFlags.None)
                {
                    return false;
                }
            }
        }

        // 進化元カードが指定されている場合、そのカードが最大レベル（MaxStacks）に到達していることを要求する
        if (_evolvesFrom != null)
        {
            if (ownedIndexStacks == null || catalog == null) return false;
            int baseIndex = catalog.IndexOf(_evolvesFrom);
            int requiredStacks = Mathf.Max(1, _evolvesFrom.MaxStacks);
            if (baseIndex < 0 || !ownedIndexStacks.TryGetValue(baseIndex, out int baseStacks) || baseStacks < requiredStacks)
            {
                return false;
            }
        }

        // 前提カード判定: 指定された前提アップグレードをすべて所持（または最大レベル）しているか
        if (_requiredUpgrades != null && _requiredUpgrades.Count > 0)
        {
            if (ownedIndexStacks == null || catalog == null) return false;

            for (int i = 0; i < _requiredUpgrades.Count; i++)
            {
                var req = _requiredUpgrades[i];
                if (req == null) continue;
                int reqIndex = catalog.IndexOf(req);
                int minReqStacks = _requireMaxStacksOfRequired ? Mathf.Max(1, req.MaxStacks) : 1;
                if (reqIndex < 0 || !ownedIndexStacks.TryGetValue(reqIndex, out int reqStacks) || reqStacks < minReqStacks)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool ContainsUpgrade(IReadOnlyList<SurvivalUpgradeEffectSO> list, ISurvivalUpgradeEffect target)
    {
        if (list == null || target == null) return false;
        for (int i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], target)) return true;
        }
        return false;
    }

    /// <summary>
    /// 指定されたカードが、すでに所持済みの進化後カードによって置き換えられているかどうかを判定する。
    /// </summary>
    public static bool IsSupersededByOwnedEvolution(
        ISurvivalUpgradeEffect candidate,
        IReadOnlyDictionary<int, int> ownedIndexStacks,
        SurvivalUpgradeCatalogConfig catalog)
    {
        if (candidate == null || ownedIndexStacks == null || catalog == null) return false;

        foreach (var kv in ownedIndexStacks)
        {
            if (kv.Value <= 0) continue;
            var owned = catalog.FindByIndex(kv.Key) as SurvivalUpgradeEffectSO;
            if (owned != null && owned.EvolvesFrom != null && ReferenceEquals(owned.EvolvesFrom, candidate))
            {
                return true;
            }
        }
        return false;
    }

    public abstract void Apply(SurvivalUpgradeContext context);

    public virtual void OnOwnerKilledEnemyServer(SurvivalUpgradeContext context, int stackCount, in SurvivalKillEvent ev) { }
    public virtual void OnOwnerShotFiredServer(SurvivalUpgradeContext context, int stackCount, in SurvivalShotEvent ev) { }
    public virtual void OnOwnerDamagedServer(SurvivalUpgradeContext context, int stackCount, in SurvivalDamageEvent ev) { }
    public virtual void OnOwnerCollectedSoulServer(SurvivalUpgradeContext context, int stackCount, in SurvivalSoulCollectEvent ev) { }
    public virtual void OnOwnerRevivedAllyServer(SurvivalUpgradeContext context, int stackCount, in SurvivalReviveEvent ev) { }
    public virtual void OnOwnerOverHeatedServer(SurvivalUpgradeContext context, int stackCount, in SurvivalOverHeatEvent ev) { }
}
