using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// サバイバルモード中に発生する突発ワールドイベント（協力・競争・奪い合い）の発生間隔・同時稼働数・抽選リストを管理するカタログSO。
/// 新しい SurvivalWorldEventDefinitionSO アセットを _events リストに追加するだけで自動抽選される。
/// </summary>
[CreateAssetMenu(fileName = "SurvivalEventCatalog", menuName = "ShotGunOnline/Survival Event Catalog")]
public class SurvivalEventCatalogConfig : ScriptableObject
{
    [Header("イベント発生ペース設定")]
    [Tooltip("ゲーム開始から最初のイベント抽選が始まるまでの待機秒数")]
    [Min(5f)] [SerializeField] private float _initialDelaySeconds = 30f;

    [Tooltip("イベント終了後、次のイベントが発生するまでのクールダウン秒数（最小〜最大）")]
    [Min(5f)] [SerializeField] private float _minCooldownSeconds = 35f;
    [Min(5f)] [SerializeField] private float _maxCooldownSeconds = 55f;

    [Tooltip("同時にフィールド上で進行できるワールドイベントの最大数")]
    [Range(1, 3)] [SerializeField] private int _maxConcurrentEvents = 1;

    [Header("抽選対象のワールドイベント定義（SurvivalWorldEventDefinitionSO）")]
    [SerializeField] private List<SurvivalWorldEventDefinitionSO> _events = new List<SurvivalWorldEventDefinitionSO>();

    public float InitialDelaySeconds => _initialDelaySeconds;
    public float MinCooldownSeconds => _minCooldownSeconds;
    public float MaxCooldownSeconds => Mathf.Max(_minCooldownSeconds, _maxCooldownSeconds);
    public int MaxConcurrentEvents => Mathf.Max(1, _maxConcurrentEvents);
    public IReadOnlyList<SurvivalWorldEventDefinitionSO> Events => _events;

    public SurvivalWorldEventDefinitionSO FindByIndex(int index)
    {
        if (_events == null || index < 0 || index >= _events.Count) return null;
        return _events[index];
    }

    public float RollNextCooldownSeconds()
    {
        return Random.Range(MinCooldownSeconds, MaxCooldownSeconds);
    }

    /// <summary>
    /// 現在の状況で発生可能なイベント定義から重み付きランダムで1つを抽選し、カタログ内インデックスを返す。
    /// 条件を満たすイベントがない場合は -1 を返す。
    /// </summary>
    public int PickEligibleEventIndex(SurvivalEventContext context, int lastTriggeredIndex = -1)
    {
        if (_events == null || _events.Count == 0 || context == null) return -1;

        var candidates = new List<int>(_events.Count);
        for (int i = 0; i < _events.Count; i++)
        {
            var def = _events[i];
            if (def == null || !def.CanTrigger(context)) continue;
            candidates.Add(i);
        }

        if (candidates.Count == 0) return -1;

        // 2種類以上候補がある場合は直前と全く同じイベントの連続発生をなるべく抑える
        if (candidates.Count > 1 && lastTriggeredIndex >= 0)
        {
            candidates.Remove(lastTriggeredIndex);
        }

        int totalWeight = 0;
        for (int i = 0; i < candidates.Count; i++)
        {
            totalWeight += _events[candidates[i]].Weight;
        }

        int roll = Random.Range(0, Mathf.Max(1, totalWeight));
        for (int i = 0; i < candidates.Count; i++)
        {
            int w = _events[candidates[i]].Weight;
            if (roll < w)
            {
                return candidates[i];
            }
            roll -= w;
        }

        return candidates[0];
    }
}
