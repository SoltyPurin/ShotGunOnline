using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// 突発ワールドイベントの種別識別子（クライアント側の見た目切り替えや統計に使用）。
/// </summary>
public enum SurvivalWorldEventType : byte
{
    None = 0,
    SoulAltar = 1,
    GoldenChest = 2,
    TreasureEnemy = 3,
    BountyCompetition = 4,
    GreedAltar = 5,
    Custom = 255,
}

/// <summary>
/// ワールドイベントの進行フェーズ。
/// </summary>
public enum SurvivalWorldEventPhase : byte
{
    Started = 1,
    Updated = 2,
    Completed = 3,
    Failed = 4,
    Cancelled = 5,
}

/// <summary>
/// 全ワールドイベント共通でサーバーからクライアントへ送信される軽量同期スナップショット。
/// 個別のイベントを増やすたびに新しいネットワークメッセージを追加せずに済む汎用フォーマット。
/// </summary>
public struct SurvivalWorldEventSnapshot
{
    public int EventInstanceId;
    public int CatalogIndex;
    public SurvivalWorldEventType EventType;
    public SurvivalWorldEventPhase Phase;
    public Vector3 Position;
    public float Radius;
    public float Progress01;
    public float RemainingSeconds;
    public ulong SubjectClientId;

    public bool IsTerminal =>
        Phase == SurvivalWorldEventPhase.Completed ||
        Phase == SurvivalWorldEventPhase.Failed ||
        Phase == SurvivalWorldEventPhase.Cancelled;

    public void WriteTo(FastBufferWriter writer)
    {
        writer.WriteValueSafe(EventInstanceId);
        writer.WriteValueSafe(CatalogIndex);
        writer.WriteValueSafe((byte)EventType);
        writer.WriteValueSafe((byte)Phase);
        writer.WriteValueSafe(Position);
        writer.WriteValueSafe(Radius);
        writer.WriteValueSafe(Progress01);
        writer.WriteValueSafe(RemainingSeconds);
        writer.WriteValueSafe(SubjectClientId);
    }

    public static SurvivalWorldEventSnapshot ReadFrom(FastBufferReader reader)
    {
        reader.ReadValueSafe(out int instanceId);
        reader.ReadValueSafe(out int catalogIndex);
        reader.ReadValueSafe(out byte typeByte);
        reader.ReadValueSafe(out byte phaseByte);
        reader.ReadValueSafe(out Vector3 position);
        reader.ReadValueSafe(out float radius);
        reader.ReadValueSafe(out float progress);
        reader.ReadValueSafe(out float remaining);
        reader.ReadValueSafe(out ulong subjectClient);

        return new SurvivalWorldEventSnapshot
        {
            EventInstanceId = instanceId,
            CatalogIndex = catalogIndex,
            EventType = (SurvivalWorldEventType)typeByte,
            Phase = (SurvivalWorldEventPhase)phaseByte,
            Position = position,
            Radius = radius,
            Progress01 = Mathf.Clamp01(progress),
            RemainingSeconds = Mathf.Max(0f, remaining),
            SubjectClientId = subjectClient,
        };
    }
}

/// <summary>
/// 各ワールドイベント実行クラス（ISurvivalWorldEventRuntime）へサーバー側から渡される操作コンテキスト。
/// イベントはこのコンテキストのAPIのみを通じて敵湧き・報酬付与・バナー通知・進捗同期を行うため、
/// 他イベントや通常ウェーブ進行と競合しない。
/// </summary>
public class SurvivalEventContext
{
    private readonly Func<int> _getWaveNumber;
    private readonly Func<int> _getTierLevel;
    private readonly Func<int> _getMaxEventEnemyCap;
    private readonly Func<ulong, SurvivalPlayerState> _getPlayerState;
    private readonly Action<ulong, int> _grantBonusExp;
    private readonly Action<Vector3, int, int> _scatterExpSouls;
    private readonly Action<ulong, SurvivalUpgradeRarity, bool> _grantUpgradeChoice;
    private readonly Action<SurvivalUpgradeRarity, bool> _grantTeamUpgradeChoice;
    private readonly Action<int, bool> _healAllPlayers;
    private readonly Action<string, string, int> _showBannerAll;
    private readonly Action<SurvivalWorldEventSnapshot> _publishSnapshot;

    public SurvivalArenaLocator ArenaLocator { get; }
    public SurvivalEnemySpawnerService EnemySpawner { get; }
    public SurvivalCombatEventBus CombatEvents { get; }

    public int CurrentWaveNumber => _getWaveNumber();
    public int CurrentTierLevel => _getTierLevel();
    public int MaxEventEnemyCap => _getMaxEventEnemyCap();
    public IReadOnlyList<SurvivalPlayerAgent> ActiveAgents => SurvivalPlayerAgent.ActiveAgents;

    public SurvivalEventContext(
        SurvivalArenaLocator arenaLocator,
        SurvivalEnemySpawnerService enemySpawner,
        SurvivalCombatEventBus combatEvents,
        Func<int> getWaveNumber,
        Func<int> getTierLevel,
        Func<int> getMaxEventEnemyCap,
        Func<ulong, SurvivalPlayerState> getPlayerState,
        Action<ulong, int> grantBonusExp,
        Action<Vector3, int, int> scatterExpSouls,
        Action<ulong, SurvivalUpgradeRarity, bool> grantUpgradeChoice,
        Action<SurvivalUpgradeRarity, bool> grantTeamUpgradeChoice,
        Action<int, bool> healAllPlayers,
        Action<string, string, int> showBannerAll,
        Action<SurvivalWorldEventSnapshot> publishSnapshot)
    {
        ArenaLocator = arenaLocator;
        EnemySpawner = enemySpawner;
        CombatEvents = combatEvents;
        _getWaveNumber = getWaveNumber;
        _getTierLevel = getTierLevel;
        _getMaxEventEnemyCap = getMaxEventEnemyCap;
        _getPlayerState = getPlayerState;
        _grantBonusExp = grantBonusExp;
        _scatterExpSouls = scatterExpSouls;
        _grantUpgradeChoice = grantUpgradeChoice;
        _grantTeamUpgradeChoice = grantTeamUpgradeChoice;
        _healAllPlayers = healAllPlayers;
        _showBannerAll = showBannerAll;
        _publishSnapshot = publishSnapshot;
    }

    public SurvivalPlayerState GetPlayerState(ulong clientId) => _getPlayerState?.Invoke(clientId);

    public int CountStandingPlayers()
    {
        var agents = ActiveAgents;
        int count = 0;
        for (int i = 0; i < agents.Count; i++)
        {
            var a = agents[i];
            if (a == null) continue;
            var st = GetPlayerState(a.OwnerClientId);
            if (st != null && !st.IsIncapacitated) count++;
        }
        return count;
    }

    /// <summary>指定座標の周囲リングにイベント専用枠で敵を一斉出現させる</summary>
    public int SpawnEventEnemyBurst(
        Vector3 center,
        int count,
        float minRadius,
        float maxRadius,
        int eventInstanceId,
        IReadOnlyList<SurvivalEnemySpawnEntry> customTable = null,
        float customHpScale = 1f)
    {
        return EnemySpawner.SpawnBurstAroundServer(
            center,
            count,
            minRadius,
            maxRadius,
            eventInstanceId,
            MaxEventEnemyCap,
            ArenaLocator,
            customTable,
            customHpScale);
    }

    /// <summary>特定の1プレイヤーに直接ボーナス経験値を付与する</summary>
    public void GrantBonusExpServer(ulong clientId, int expAmount) => _grantBonusExp?.Invoke(clientId, expAmount);

    /// <summary>指定座標の周囲に複数の経験値ソウルをばら撒く（奪い合いイベント用）</summary>
    public void ScatterExpSoulsServer(Vector3 center, int soulCount, int expPerSoul) => _scatterExpSouls?.Invoke(center, soulCount, expPerSoul);

    /// <summary>特定の1プレイヤーに指定レアリティ以上のボーナス強化選択を付与する（先着宝箱・競争勝者用）</summary>
    public void GrantBonusUpgradeChoiceServer(ulong clientId, SurvivalUpgradeRarity minRarity = SurvivalUpgradeRarity.Rare, bool bossChestOnly = false)
        => _grantUpgradeChoice?.Invoke(clientId, minRarity, bossChestOnly);

    /// <summary>チーム全員にボーナス強化選択を付与する（協力イベント達成報酬用）</summary>
    public void GrantTeamUpgradeChoiceServer(SurvivalUpgradeRarity minRarity = SurvivalUpgradeRarity.Rare, bool includeIncapacitated = true)
        => _grantTeamUpgradeChoice?.Invoke(minRarity, includeIncapacitated);

    /// <summary>チーム全員を回復（オプションでダウン者も蘇生）する</summary>
    public void HealAllPlayersServer(int healAmount, bool reviveIncapacitated = false)
        => _healAllPlayers?.Invoke(healAmount, reviveIncapacitated);

    /// <summary>全プレイヤーの画面中央へイベント告知バナーを表示する</summary>
    public void ShowBannerAllServer(string title, string subTitle, int styleType = 1)
        => _showBannerAll?.Invoke(title, subTitle, styleType);

    /// <summary>イベントの開始・進捗更新・完了・失敗スナップショットを全端末へ配信する</summary>
    public void PublishSnapshotServer(in SurvivalWorldEventSnapshot snapshot)
        => _publishSnapshot?.Invoke(snapshot);
}

/// <summary>
/// サーバー上で稼働する1回分のワールドイベント実行インスタンスが実装するインターフェース。
/// </summary>
public interface ISurvivalWorldEventRuntime
{
    int EventInstanceId { get; }
    int CatalogIndex { get; }
    SurvivalWorldEventDefinitionSO Definition { get; }
    Vector3 ActivePosition { get; }
    bool IsFinished { get; }

    /// <summary>イベント開始処理。開始できなかった場合は false を返す。</summary>
    bool TryStartServer(SurvivalEventContext context, IReadOnlyList<Vector3> otherActiveEventPositions);

    /// <summary>毎フレームのサーバー進行更新。</summary>
    void TickServer(float dt, SurvivalEventContext context);

    /// <summary>ゲーム終了やリセット時の強制中断処理。</summary>
    void CancelServer(SurvivalEventContext context);
}

/// <summary>
/// ScriptableObject としてアセット登録できる突発ワールドイベント定義の抽象基底クラス。
/// 新しい協力・競争イベントを追加したい場合は本クラスを継承して CreateRuntime(...) を実装し、
/// SurvivalEventCatalogConfig のリストへ追加するだけで自動的に抽選・実行される。
/// </summary>
public abstract class SurvivalWorldEventDefinitionSO : ScriptableObject
{
    [Header("イベント基本情報")]
    [SerializeField] private string _eventId = "world_event";
    [SerializeField] private SurvivalWorldEventType _eventType = SurvivalWorldEventType.Custom;
    [SerializeField] private string _displayTitle = "とっぱつイベント!";
    [SerializeField] private string _displaySubTitle = "チャンスをつかめ!";
    [SerializeField] private Color _themeColor = new Color(1.0f, 0.82f, 0.28f, 1f);

    [Header("クライアント表示プレハブ（任意・未指定時は標準リング描画）")]
    [Tooltip("SurvivalWorldEventView を持つワールド空間用プレハブを割り当てると見た目を自由に差し替え可能")]
    [SerializeField] private SurvivalWorldEventView _viewPrefab;

    [Header("発生条件・抽選重み")]
    [SerializeField] private bool _enabled = true;
    [Min(1)] [SerializeField] private int _weight = 10;
    [Min(1)] [SerializeField] private int _minWaveNumber = 2;
    [Min(1)] [SerializeField] private int _minStandingPlayers = 1;
    [Tooltip("0 以下の場合は人数上限なし（例: 2以上に設定すればマルチプレイ専用競争イベントにできる）")]
    [Min(0)] [SerializeField] private int _maxPlayersLimit = 0;

    public string EventId => _eventId;
    public SurvivalWorldEventType EventType => _eventType;
    public string DisplayTitle => _displayTitle;
    public string DisplaySubTitle => _displaySubTitle;
    public Color ThemeColor => _themeColor;
    public SurvivalWorldEventView ViewPrefab => _viewPrefab;
    public bool Enabled => _enabled;
    public int Weight => Mathf.Max(1, _weight);
    public int MinWaveNumber => _minWaveNumber;
    public int MinStandingPlayers => _minStandingPlayers;
    public int MaxPlayersLimit => _maxPlayersLimit;

    /// <summary>
    /// 現在のウェーブ・人数状況でこのイベントを抽選候補に含めてよいかを判定する。
    /// </summary>
    public virtual bool CanTrigger(SurvivalEventContext context)
    {
        if (!_enabled || Weight <= 0 || context == null) return false;
        if (context.CurrentWaveNumber < _minWaveNumber) return false;

        int standing = context.CountStandingPlayers();
        if (standing < _minStandingPlayers) return false;
        if (_maxPlayersLimit > 0 && context.ActiveAgents.Count > _maxPlayersLimit) return false;

        return true;
    }

    /// <summary>
    /// サーバー上で稼働させるイベント実行インスタンスを生成する。
    /// </summary>
    public abstract ISurvivalWorldEventRuntime CreateRuntime(int eventInstanceId, int catalogIndex);
}
