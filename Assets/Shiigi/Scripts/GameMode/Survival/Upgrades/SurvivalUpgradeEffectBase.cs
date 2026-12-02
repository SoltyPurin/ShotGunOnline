using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// アップグレード効果の適用時に渡されるコンテキスト。
/// 各能力クラスはここから対象プレイヤーの状態・エージェント・味方全員の状態へ安全にアクセスできる。
/// </summary>
public readonly struct SurvivalUpgradeContext
{
    public ulong TargetClientId { get; }
    public SurvivalPlayerState TargetState { get; }
    public SurvivalPlayerAgent TargetAgent { get; }
    public IReadOnlyList<SurvivalPlayerState> AllPlayerStates { get; }

    private readonly Action<ulong> _notifyHealthChanged;

    public SurvivalUpgradeContext(
        ulong targetClientId,
        SurvivalPlayerState targetState,
        SurvivalPlayerAgent targetAgent,
        IReadOnlyList<SurvivalPlayerState> allPlayerStates,
        Action<ulong> notifyHealthChanged)
    {
        TargetClientId = targetClientId;
        TargetState = targetState;
        TargetAgent = targetAgent;
        AllPlayerStates = allPlayerStates;
        _notifyHealthChanged = notifyHealthChanged;
    }

    public void NotifyHealthChanged(ulong clientId)
    {
        _notifyHealthChanged?.Invoke(clientId);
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
    int Weight { get; }
    int MaxStacks { get; }
    bool Enabled { get; }

    /// <summary>
    /// プレイヤーがこのアップグレードを選択したときにサーバー側で実行される。
    /// </summary>
    void Apply(SurvivalUpgradeContext context);
}

/// <summary>
/// ScriptableObject としてアセット化できるアップグレード能力の基底クラス。
/// 新しい能力を追加したいときは本クラスを継承して Apply(SurvivalUpgradeContext) を実装するだけでよい。
/// </summary>
public abstract class SurvivalUpgradeEffectSO : ScriptableObject, ISurvivalUpgradeEffect
{
    [Header("カード表示情報")]
    [SerializeField] private string _id = "upgrade_id";
    [SerializeField] private string _title = "パワーアップ";
    [SerializeField] private string _tag = "ATK";
    [TextArea(1, 3)] [SerializeField] private string _description = "のうりょくがアップ";
    [SerializeField] private Color _accentColor = new Color(0.976f, 0.827f, 0.427f, 1f);

    [Header("抽選ルール")]
    [Min(1)] [SerializeField] private int _weight = 10;
    [Tooltip("最大取得回数（0 で無制限）")]
    [Min(0)] [SerializeField] private int _maxStacks = 0;
    [SerializeField] private bool _enabled = true;

    public string Id => _id;
    public string Title => _title;
    public string Tag => _tag;
    public string Description => _description;
    public Color AccentColor => _accentColor;
    public int Weight => _weight;
    public int MaxStacks => _maxStacks;
    public bool Enabled => _enabled;

    public abstract void Apply(SurvivalUpgradeContext context);
}
