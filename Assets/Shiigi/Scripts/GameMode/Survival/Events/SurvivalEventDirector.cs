using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 突発ワールドイベントの発生タイマー管理・抽選・実行ライフサイクル（サーバー側）と、
/// 汎用スナップショットに基づくワールド空間ビュー管理（ホスト・クライアント共通）を統括するディレクター。
/// </summary>
public class SurvivalEventDirector
{
    private const float RetryIntervalOnNoEligibleSeconds = 6.0f;

    private int _nextEventInstanceId = 1;
    private int _lastTriggeredCatalogIndex = -1;
    private float _nextTriggerRemainingSeconds = 30f;

    private readonly List<ISurvivalWorldEventRuntime> _activeRuntimes = new List<ISurvivalWorldEventRuntime>(4);
    private readonly List<Vector3> _activePositionsBuffer = new List<Vector3>(4);
    private readonly Dictionary<int, SurvivalWorldEventView> _localViews = new Dictionary<int, SurvivalWorldEventView>(4);

    public int ActiveEventCount => _activeRuntimes.Count;

    public void ResetServer(SurvivalEventCatalogConfig catalog, SurvivalEventContext cancelContext = null)
    {
        if (cancelContext != null)
        {
            for (int i = _activeRuntimes.Count - 1; i >= 0; i--)
            {
                _activeRuntimes[i]?.CancelServer(cancelContext);
            }
        }
        _activeRuntimes.Clear();
        _activePositionsBuffer.Clear();
        _lastTriggeredCatalogIndex = -1;
        _nextTriggerRemainingSeconds = catalog != null ? catalog.InitialDelaySeconds : 30f;
    }

    public void TickServer(float dt, SurvivalEventCatalogConfig catalog, SurvivalEventContext context)
    {
        if (context == null) return;

        // 1. 稼働中イベントの更新と完了掃除
        for (int i = _activeRuntimes.Count - 1; i >= 0; i--)
        {
            var runtime = _activeRuntimes[i];
            if (runtime == null)
            {
                _activeRuntimes.RemoveAt(i);
                continue;
            }

            runtime.TickServer(dt, context);
            if (runtime.IsFinished)
            {
                _activeRuntimes.RemoveAt(i);
            }
        }

        // 2. カタログ設定がある場合のみ新規イベント発生タイマーを進める
        if (catalog == null || catalog.Events == null || catalog.Events.Count == 0) return;
        if (_activeRuntimes.Count >= catalog.MaxConcurrentEvents) return;

        _nextTriggerRemainingSeconds -= dt;
        if (_nextTriggerRemainingSeconds > 0f) return;

        if (TryTriggerRandomEventServer(catalog, context))
        {
            _nextTriggerRemainingSeconds = catalog.RollNextCooldownSeconds();
        }
        else
        {
            _nextTriggerRemainingSeconds = RetryIntervalOnNoEligibleSeconds;
        }
    }

    /// <summary>
    /// デバッグや特定ウェーブ演出などから指定インデックスのイベントを手動起動したい場合のサーバーAPI。
    /// </summary>
    public bool TryTriggerSpecificEventServer(int catalogIndex, SurvivalEventCatalogConfig catalog, SurvivalEventContext context)
    {
        if (catalog == null || context == null) return false;
        var def = catalog.FindByIndex(catalogIndex);
        if (def == null) return false;

        RefreshActivePositionsBuffer();
        int instanceId = _nextEventInstanceId++;
        ISurvivalWorldEventRuntime runtime = def.CreateRuntime(instanceId, catalogIndex);
        if (runtime == null) return false;

        if (!runtime.TryStartServer(context, _activePositionsBuffer))
        {
            return false;
        }

        _activeRuntimes.Add(runtime);
        _lastTriggeredCatalogIndex = catalogIndex;
        return true;
    }

    /// <summary>
    /// ボス撃破位置に護衛なしのボーナス宝箱（GoldenChestEventSO）を即時ドロップする。
    /// </summary>
    public bool TrySpawnBossDropChestServer(Vector3 dropPosition, SurvivalEventCatalogConfig catalog, SurvivalEventContext context)
    {
        if (catalog == null || catalog.Events == null || context == null) return false;

        int chestCatalogIndex = -1;
        GoldenChestEventSO chestDef = null;
        for (int i = 0; i < catalog.Events.Count; i++)
        {
            if (catalog.Events[i] is GoldenChestEventSO found)
            {
                chestCatalogIndex = i;
                chestDef = found;
                break;
            }
        }

        if (chestDef == null) return false;

        RefreshActivePositionsBuffer();
        int instanceId = _nextEventInstanceId++;
        ISurvivalWorldEventRuntime runtime = chestDef.CreateBossDropRuntime(instanceId, chestCatalogIndex, dropPosition);
        if (runtime == null || !runtime.TryStartServer(context, _activePositionsBuffer))
        {
            return false;
        }

        _activeRuntimes.Add(runtime);
        return true;
    }

    /// <summary>
    /// サーバーまたはクライアントで受信した汎用スナップショットをローカルのワールド空間ビューへ反映する。
    /// </summary>
    public void ApplySnapshotLocal(in SurvivalWorldEventSnapshot snapshot, SurvivalEventCatalogConfig catalog)
    {
        if (snapshot.EventType == SurvivalWorldEventType.None) return;

        // 半径0以下の非空間イベント（例：全体キル競争バウンティ等）はワールドリングを生成しない
        if (snapshot.Radius <= 0.01f && (catalog == null || catalog.FindByIndex(snapshot.CatalogIndex)?.ViewPrefab == null))
        {
            return;
        }

        if (_localViews.TryGetValue(snapshot.EventInstanceId, out var existingView) && existingView != null)
        {
            existingView.ApplySnapshot(in snapshot);
            if (snapshot.IsTerminal)
            {
                _localViews.Remove(snapshot.EventInstanceId);
            }
            return;
        }

        // 既に終了状態のスナップショットが遅れて届いた場合は新規生成しない
        if (snapshot.IsTerminal)
        {
            _localViews.Remove(snapshot.EventInstanceId);
            return;
        }

        var def = catalog != null ? catalog.FindByIndex(snapshot.CatalogIndex) : null;
        _localViews[snapshot.EventInstanceId] = SurvivalWorldEventView.SpawnOrCreateFallback(
            snapshot.EventInstanceId,
            def,
            in snapshot);
    }

    public void ClearAllLocalViews()
    {
        foreach (var kv in _localViews)
        {
            if (kv.Value != null)
            {
                Object.Destroy(kv.Value.gameObject);
            }
        }
        _localViews.Clear();
    }

    /// <summary>
    /// シーンアンロード時用：手動 Destroy を行わず参照のみクリアする（Unity のシーン破棄に任せる）。
    /// </summary>
    public void ClearReferencesOnly()
    {
        _localViews.Clear();
        _activeRuntimes.Clear();
    }

    private bool TryTriggerRandomEventServer(SurvivalEventCatalogConfig catalog, SurvivalEventContext context)
    {
        int chosenIndex = catalog.PickEligibleEventIndex(context, _lastTriggeredCatalogIndex);
        if (chosenIndex < 0) return false;
        return TryTriggerSpecificEventServer(chosenIndex, catalog, context);
    }

    private void RefreshActivePositionsBuffer()
    {
        _activePositionsBuffer.Clear();
        for (int i = 0; i < _activeRuntimes.Count; i++)
        {
            if (_activeRuntimes[i] != null && !_activeRuntimes[i].IsFinished)
            {
                _activePositionsBuffer.Add(_activeRuntimes[i].ActivePosition);
            }
        }
    }
}
