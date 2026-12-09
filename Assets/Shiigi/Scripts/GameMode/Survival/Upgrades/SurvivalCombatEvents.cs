using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 敵撃破時に発火される戦闘イベント情報（サーバー権威）。
/// </summary>
public readonly struct SurvivalKillEvent
{
    public ulong KillerClientId { get; }
    public GameObject AttackerObject { get; }
    public GameObject VictimObject { get; }
    public Vector3 Position { get; }
    public EnemyType EnemyType { get; }

    public SurvivalKillEvent(
        ulong killerClientId,
        GameObject attackerObject,
        GameObject victimObject,
        Vector3 position,
        EnemyType enemyType)
    {
        KillerClientId = killerClientId;
        AttackerObject = attackerObject;
        VictimObject = victimObject;
        Position = position;
        EnemyType = enemyType;
    }
}

/// <summary>
/// プレイヤー射撃時に発火される戦闘イベント情報（サーバー権威）。
/// </summary>
public readonly struct SurvivalShotEvent
{
    public ulong ShooterClientId { get; }
    public Vector3 Origin { get; }
    public Vector2 Direction { get; }
    public float ChargeRatio01 { get; }
    public bool IsFullCharge { get; }
    public bool IsNoCharge { get; }
    public bool HasHitEnemy { get; }
    public Vector3 FirstHitPosition { get; }

    public SurvivalShotEvent(
        ulong shooterClientId,
        Vector3 origin,
        Vector2 direction,
        float chargeRatio01,
        bool isFullCharge,
        bool isNoCharge = false,
        bool hasHitEnemy = false,
        Vector3 firstHitPosition = default)
    {
        ShooterClientId = shooterClientId;
        Origin = origin;
        Direction = direction;
        ChargeRatio01 = chargeRatio01;
        IsFullCharge = isFullCharge;
        IsNoCharge = isNoCharge;
        HasHitEnemy = hasHitEnemy;
        FirstHitPosition = firstHitPosition;
    }
}

/// <summary>
/// プレイヤーがオーバーヒート状態に入ったときに発火されるイベント情報（サーバー権威）。
/// </summary>
public readonly struct SurvivalOverHeatEvent
{
    public ulong ClientId { get; }
    public Vector3 Position { get; }

    public SurvivalOverHeatEvent(ulong clientId, Vector3 position)
    {
        ClientId = clientId;
        Position = position;
    }
}

/// <summary>
/// プレイヤー被弾時に発火される戦闘イベント情報（サーバー権威）。
/// </summary>
public readonly struct SurvivalDamageEvent
{
    public ulong VictimClientId { get; }
    public int AppliedDamage { get; }
    public int CurrentHp { get; }
    public int MaxHp { get; }

    public SurvivalDamageEvent(ulong victimClientId, int appliedDamage, int currentHp, int maxHp)
    {
        VictimClientId = victimClientId;
        AppliedDamage = appliedDamage;
        CurrentHp = currentHp;
        MaxHp = maxHp;
    }
}

/// <summary>
/// 経験値ソウル回収時に発火される戦闘イベント情報（サーバー権威）。
/// </summary>
public readonly struct SurvivalSoulCollectEvent
{
    public ulong CollectorClientId { get; }
    public int SoulId { get; }
    public int ExpValue { get; }

    public SurvivalSoulCollectEvent(ulong collectorClientId, int soulId, int expValue)
    {
        CollectorClientId = collectorClientId;
        SoulId = soulId;
        ExpValue = expValue;
    }
}

/// <summary>
/// 仲間プレイヤー蘇生完了時に発火される戦闘イベント情報（サーバー権威）。
/// </summary>
public readonly struct SurvivalReviveEvent
{
    public ulong RevivedClientId { get; }
    public Vector3 Position { get; }

    public SurvivalReviveEvent(ulong revivedClientId, Vector3 position)
    {
        RevivedClientId = revivedClientId;
        Position = position;
    }
}

/// <summary>
/// 突発ワールドイベント（キル競争バウンティ等）や外部システムが戦闘イベントを購読するためのインターフェース。
/// </summary>
public interface ISurvivalCombatListener
{
    void OnEnemyKilledServer(in SurvivalKillEvent ev);
    void OnShotFiredServer(in SurvivalShotEvent ev);
    void OnPlayerDamagedServer(in SurvivalDamageEvent ev);
    void OnSoulCollectedServer(in SurvivalSoulCollectEvent ev);
    void OnPlayerRevivedServer(in SurvivalReviveEvent ev);
}

/// <summary>
/// サバイバルモード中の戦闘イベント（撃破・射撃・被弾・ソウル取得・蘇生）を疎結合に仲介するイベントバス。
/// 1. プレイヤーが所持しているトリガー型アップグレード（SurvivalUpgradeEffectSO）への自動ディスパッチ
/// 2. 進行中のワールドイベント等（ISurvivalCombatListener / C# event）への通知
/// を一括で担い、EnemyTakeDamage 等の既存スクリプトに個別カードの分岐を書かずに済むようにする。
/// </summary>
public class SurvivalCombatEventBus
{
    private const int MaxDispatchDepth = 4;

    private readonly List<ISurvivalCombatListener> _listeners = new List<ISurvivalCombatListener>(8);
    private readonly List<ISurvivalCombatListener>[] _dispatchSnapshots = CreateSnapshotBuffers();
    private int _dispatchDepth;

    public event Action<SurvivalKillEvent> EnemyKilledServer;
    public event Action<SurvivalShotEvent> ShotFiredServer;
    public event Action<SurvivalDamageEvent> PlayerDamagedServer;
    public event Action<SurvivalSoulCollectEvent> SoulCollectedServer;
    public event Action<SurvivalReviveEvent> PlayerRevivedServer;

    private static List<ISurvivalCombatListener>[] CreateSnapshotBuffers()
    {
        var buffers = new List<ISurvivalCombatListener>[MaxDispatchDepth];
        for (int i = 0; i < MaxDispatchDepth; i++)
        {
            buffers[i] = new List<ISurvivalCombatListener>(8);
        }
        return buffers;
    }

    public void Reset()
    {
        _listeners.Clear();
        _dispatchDepth = 0;
        for (int i = 0; i < _dispatchSnapshots.Length; i++)
        {
            _dispatchSnapshots[i].Clear();
        }
    }

    public void RegisterListener(ISurvivalCombatListener listener)
    {
        if (listener == null || _listeners.Contains(listener)) return;
        _listeners.Add(listener);
    }

    public void UnregisterListener(ISurvivalCombatListener listener)
    {
        if (listener == null) return;
        _listeners.Remove(listener);
    }

    public void PublishEnemyKilledServer(
        in SurvivalKillEvent ev,
        SurvivalUpgradeCatalogConfig catalog,
        Func<ulong, SurvivalUpgradeContext?> contextFactory)
    {
        if (_dispatchDepth >= MaxDispatchDepth) return;
        int depthIndex = _dispatchDepth++;
        try
        {
            DispatchUpgradeHooksForPlayer(
                ev.KillerClientId,
                catalog,
                contextFactory,
                (effect, ctx, stacks, payload) => effect.OnOwnerKilledEnemyServer(ctx, stacks, in payload),
                in ev);

            var snapshot = CopyListenersForDispatch(depthIndex);
            for (int i = 0; i < snapshot.Count; i++)
            {
                snapshot[i]?.OnEnemyKilledServer(in ev);
            }
            EnemyKilledServer?.Invoke(ev);
        }
        finally
        {
            _dispatchSnapshots[depthIndex].Clear();
            _dispatchDepth--;
        }
    }

    public void PublishShotFiredServer(
        in SurvivalShotEvent ev,
        SurvivalUpgradeCatalogConfig catalog,
        Func<ulong, SurvivalUpgradeContext?> contextFactory)
    {
        if (_dispatchDepth >= MaxDispatchDepth) return;
        int depthIndex = _dispatchDepth++;
        try
        {
            DispatchUpgradeHooksForPlayer(
                ev.ShooterClientId,
                catalog,
                contextFactory,
                (effect, ctx, stacks, payload) => effect.OnOwnerShotFiredServer(ctx, stacks, in payload),
                in ev);

            var snapshot = CopyListenersForDispatch(depthIndex);
            for (int i = 0; i < snapshot.Count; i++)
            {
                snapshot[i]?.OnShotFiredServer(in ev);
            }
            ShotFiredServer?.Invoke(ev);
        }
        finally
        {
            _dispatchSnapshots[depthIndex].Clear();
            _dispatchDepth--;
        }
    }

    public void PublishOverHeatServer(
        in SurvivalOverHeatEvent ev,
        SurvivalUpgradeCatalogConfig catalog,
        Func<ulong, SurvivalUpgradeContext?> contextFactory)
    {
        if (_dispatchDepth >= MaxDispatchDepth) return;
        int depthIndex = _dispatchDepth++;
        try
        {
            DispatchUpgradeHooksForPlayer(
                ev.ClientId,
                catalog,
                contextFactory,
                (effect, ctx, stacks, payload) => effect.OnOwnerOverHeatedServer(ctx, stacks, in payload),
                in ev);
        }
        finally
        {
            _dispatchSnapshots[depthIndex].Clear();
            _dispatchDepth--;
        }
    }

    public void PublishPlayerDamagedServer(
        in SurvivalDamageEvent ev,
        SurvivalUpgradeCatalogConfig catalog,
        Func<ulong, SurvivalUpgradeContext?> contextFactory)
    {
        if (_dispatchDepth >= MaxDispatchDepth) return;
        int depthIndex = _dispatchDepth++;
        try
        {
            DispatchUpgradeHooksForPlayer(
                ev.VictimClientId,
                catalog,
                contextFactory,
                (effect, ctx, stacks, payload) => effect.OnOwnerDamagedServer(ctx, stacks, in payload),
                in ev);

            var snapshot = CopyListenersForDispatch(depthIndex);
            for (int i = 0; i < snapshot.Count; i++)
            {
                snapshot[i]?.OnPlayerDamagedServer(in ev);
            }
            PlayerDamagedServer?.Invoke(ev);
        }
        finally
        {
            _dispatchSnapshots[depthIndex].Clear();
            _dispatchDepth--;
        }
    }

    public void PublishSoulCollectedServer(
        in SurvivalSoulCollectEvent ev,
        SurvivalUpgradeCatalogConfig catalog,
        Func<ulong, SurvivalUpgradeContext?> contextFactory)
    {
        if (_dispatchDepth >= MaxDispatchDepth) return;
        int depthIndex = _dispatchDepth++;
        try
        {
            DispatchUpgradeHooksForPlayer(
                ev.CollectorClientId,
                catalog,
                contextFactory,
                (effect, ctx, stacks, payload) => effect.OnOwnerCollectedSoulServer(ctx, stacks, in payload),
                in ev);

            var snapshot = CopyListenersForDispatch(depthIndex);
            for (int i = 0; i < snapshot.Count; i++)
            {
                snapshot[i]?.OnSoulCollectedServer(in ev);
            }
            SoulCollectedServer?.Invoke(ev);
        }
        finally
        {
            _dispatchSnapshots[depthIndex].Clear();
            _dispatchDepth--;
        }
    }

    public void PublishPlayerRevivedServer(
        in SurvivalReviveEvent ev,
        IReadOnlyList<SurvivalPlayerAgent> activeAgents,
        float reviveRadius,
        SurvivalUpgradeCatalogConfig catalog,
        Func<ulong, SurvivalUpgradeContext?> contextFactory)
    {
        if (_dispatchDepth >= MaxDispatchDepth) return;
        int depthIndex = _dispatchDepth++;
        try
        {
            // 蘇生完了範囲内にいる生存中の味方を「蘇生貢献者」としてパッシブフックを起動する
            if (activeAgents != null && catalog != null && contextFactory != null)
            {
                float radiusSqr = Mathf.Max(0.5f, reviveRadius * 1.25f);
                radiusSqr *= radiusSqr;

                for (int i = 0; i < activeAgents.Count; i++)
                {
                    var agent = activeAgents[i];
                    if (agent == null || agent.OwnerClientId == ev.RevivedClientId) continue;

                    Vector2 diff = (Vector2)agent.transform.position - (Vector2)ev.Position;
                    if (diff.sqrMagnitude > radiusSqr) continue;

                    DispatchUpgradeHooksForPlayer(
                        agent.OwnerClientId,
                        catalog,
                        contextFactory,
                        (effect, ctx, stacks, payload) => effect.OnOwnerRevivedAllyServer(ctx, stacks, in payload),
                        in ev);
                }
            }

            var snapshot = CopyListenersForDispatch(depthIndex);
            for (int i = 0; i < snapshot.Count; i++)
            {
                snapshot[i]?.OnPlayerRevivedServer(in ev);
            }
            PlayerRevivedServer?.Invoke(ev);
        }
        finally
        {
            _dispatchSnapshots[depthIndex].Clear();
            _dispatchDepth--;
        }
    }

    private delegate void UpgradeHookInvoker<TPayload>(
        ISurvivalUpgradeEffect effect,
        SurvivalUpgradeContext context,
        int stackCount,
        TPayload payload);

    private static void DispatchUpgradeHooksForPlayer<TPayload>(
        ulong clientId,
        SurvivalUpgradeCatalogConfig catalog,
        Func<ulong, SurvivalUpgradeContext?> contextFactory,
        UpgradeHookInvoker<TPayload> invoker,
        in TPayload payload)
    {
        if (clientId == ulong.MaxValue || catalog == null || contextFactory == null) return;

        SurvivalUpgradeContext? nullableCtx = contextFactory(clientId);
        if (!nullableCtx.HasValue) return;

        SurvivalUpgradeContext ctx = nullableCtx.Value;
        if (ctx.TargetState == null || ctx.TargetState.OwnedUpgradeStacks.Count == 0) return;

        foreach (var kv in ctx.TargetState.OwnedUpgradeStacks)
        {
            if (kv.Value <= 0) continue;
            ISurvivalUpgradeEffect effect = catalog.FindByIndex(kv.Key);
            if (effect == null) continue;
            if (SurvivalUpgradeEffectSO.IsSupersededByOwnedEvolution(effect, ctx.TargetState.OwnedUpgradeStacks, catalog))
            {
                continue;
            }
            invoker(effect, ctx, kv.Value, payload);
        }
    }

    private List<ISurvivalCombatListener> CopyListenersForDispatch(int depthIndex)
    {
        var snapshot = _dispatchSnapshots[depthIndex];
        snapshot.Clear();
        for (int i = 0; i < _listeners.Count; i++)
        {
            if (_listeners[i] != null)
            {
                snapshot.Add(_listeners[i]);
            }
        }
        return snapshot;
    }
}
