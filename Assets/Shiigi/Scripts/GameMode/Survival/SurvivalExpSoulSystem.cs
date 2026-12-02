using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 敵の撃破位置に落ちる経験値ソウルの生成・直接回収・時間経過消滅（サーバー）と見た目管理（クライアント）を行うシステム。
/// </summary>
public class SurvivalExpSoulSystem
{
    private const int MaxGroundSouls = 64;

    private struct ActiveExpSoul
    {
        public int SoulId;
        public Vector3 Position;
        public int ExpValue;
        public float SpawnTime;
    }

    private int _nextSoulId = 1;
    private readonly List<ActiveExpSoul> _serverSouls = new List<ActiveExpSoul>(64);
    private readonly Dictionary<int, SurvivalExpSoulView> _clientViews = new Dictionary<int, SurvivalExpSoulView>(64);

    public void ResetServer()
    {
        _serverSouls.Clear();
    }

    public int SpawnServer(Vector3 position, int expValue, float lifetimeSeconds, Sprite customSprite, out int removedOldestId)
    {
        removedOldestId = 0;
        int safeExp = Mathf.Max(1, expValue);

        if (_serverSouls.Count >= MaxGroundSouls)
        {
            var oldest = _serverSouls[0];
            removedOldestId = oldest.SoulId;
            safeExp += oldest.ExpValue;
            _serverSouls.RemoveAt(0);
            RemoveLocalView(oldest.SoulId);
        }

        int soulId = _nextSoulId++;
        _serverSouls.Add(new ActiveExpSoul
        {
            SoulId = soulId,
            Position = position,
            ExpValue = safeExp,
            SpawnTime = Time.time
        });
        SpawnLocalView(soulId, position, safeExp, lifetimeSeconds, customSprite);
        return soulId;
    }

    public void TickServer(
        float pickupRadius,
        float lifetimeSeconds,
        IReadOnlyList<SurvivalPlayerAgent> agents,
        Func<ulong, SurvivalPlayerState> getState,
        Action<ulong, int, int> onCollected,
        Action<int> onExpired)
    {
        if (_serverSouls.Count == 0) return;

        float now = Time.time;
        float safeLifetime = Mathf.Max(2f, lifetimeSeconds);
        float radiusSqr = pickupRadius * pickupRadius;

        for (int i = _serverSouls.Count - 1; i >= 0; i--)
        {
            var soul = _serverSouls[i];

            if (now - soul.SpawnTime >= safeLifetime)
            {
                _serverSouls.RemoveAt(i);
                RemoveLocalView(soul.SoulId);
                onExpired?.Invoke(soul.SoulId);
                continue;
            }

            ulong collectorId = 0;
            bool found = false;

            for (int j = 0; j < agents.Count; j++)
            {
                var agent = agents[j];
                if (agent == null) continue;

                var state = getState(agent.OwnerClientId);
                if (state == null || state.IsIncapacitated) continue;

                Vector2 diff = (Vector2)agent.transform.position - (Vector2)soul.Position;
                if (diff.sqrMagnitude <= radiusSqr)
                {
                    collectorId = agent.OwnerClientId;
                    found = true;
                    break;
                }
            }

            if (found)
            {
                _serverSouls.RemoveAt(i);
                RemoveLocalView(soul.SoulId);
                onCollected?.Invoke(collectorId, soul.SoulId, soul.ExpValue);
            }
        }
    }

    public void SpawnLocalView(int soulId, Vector3 position, int expValue, float lifetimeSeconds, Sprite customSprite = null)
    {
        if (_clientViews.ContainsKey(soulId)) return;
        _clientViews[soulId] = SurvivalExpSoulView.Create(soulId, position, expValue, lifetimeSeconds, customSprite);
    }

    public void RemoveLocalView(int soulId)
    {
        if (_clientViews.TryGetValue(soulId, out var view))
        {
            if (view != null) UnityEngine.Object.Destroy(view.gameObject);
            _clientViews.Remove(soulId);
        }
    }

    public void ClearAllLocalViews()
    {
        foreach (var kv in _clientViews)
        {
            if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value.gameObject);
        }
        _clientViews.Clear();
    }
}
