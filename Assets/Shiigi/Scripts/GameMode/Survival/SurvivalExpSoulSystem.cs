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

    public int SpawnServer(
        Vector3 position,
        int expValue,
        float lifetimeSeconds,
        float magnetRadius,
        float magnetSpeed,
        Sprite customSprite,
        out int removedOldestId)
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
        SpawnLocalView(soulId, position, safeExp, lifetimeSeconds, magnetRadius, magnetSpeed, simulateLocalMagnet: false, customSprite);
        return soulId;
    }

    public void TickServer(
        float dt,
        float pickupRadius,
        float magnetRadius,
        float magnetSpeed,
        float lifetimeSeconds,
        IReadOnlyList<SurvivalPlayerAgent> agents,
        Func<ulong, SurvivalPlayerState> getState,
        Action<ulong, int, int> onCollected,
        Action<int> onExpired)
    {
        if (_serverSouls.Count == 0) return;

        float now = Time.time;
        float safeLifetime = Mathf.Max(2f, lifetimeSeconds);
        float pickupRadiusSqr = pickupRadius * pickupRadius;
        float magnetRadiusSqr = Mathf.Max(pickupRadius, magnetRadius) * Mathf.Max(pickupRadius, magnetRadius);

        for (int i = _serverSouls.Count - 1; i >= 0; i--)
        {
            var soul = _serverSouls[i];
            float age = now - soul.SpawnTime;

            if (age >= safeLifetime)
            {
                _serverSouls.RemoveAt(i);
                RemoveLocalView(soul.SoulId);
                onExpired?.Invoke(soul.SoulId);
                continue;
            }

            SurvivalPlayerAgent nearest = null;
            float bestDistSqr = magnetRadiusSqr;

            for (int j = 0; j < agents.Count; j++)
            {
                var agent = agents[j];
                if (agent == null) continue;

                var state = getState(agent.OwnerClientId);
                if (state == null || state.IsIncapacitated) continue;

                Vector2 diff = (Vector2)agent.transform.position - (Vector2)soul.Position;
                float distSqr = diff.sqrMagnitude;
                if (distSqr <= bestDistSqr)
                {
                    bestDistSqr = distSqr;
                    nearest = agent;
                }
            }

            if (nearest != null)
            {
                // ドロップ直後の跳ね演出（0.15秒）が終わったらプレイヤーへ滑らかに吸い寄せる
                if (age >= 0.15f && bestDistSqr > pickupRadiusSqr)
                {
                    Vector3 targetPos = nearest.transform.position;
                    targetPos.z = soul.Position.z;
                    soul.Position = Vector3.MoveTowards(soul.Position, targetPos, magnetSpeed * dt);
                    _serverSouls[i] = soul;

                    if (_clientViews.TryGetValue(soul.SoulId, out var view) && view != null)
                    {
                        view.SetBasePosition(soul.Position);
                    }

                    Vector2 afterDiff = (Vector2)targetPos - (Vector2)soul.Position;
                    bestDistSqr = afterDiff.sqrMagnitude;
                }

                if (bestDistSqr <= pickupRadiusSqr)
                {
                    _serverSouls.RemoveAt(i);
                    RemoveLocalView(soul.SoulId);
                    onCollected?.Invoke(nearest.OwnerClientId, soul.SoulId, soul.ExpValue);
                }
            }
        }
    }

    public void SpawnLocalView(
        int soulId,
        Vector3 position,
        int expValue,
        float lifetimeSeconds,
        float magnetRadius,
        float magnetSpeed,
        bool simulateLocalMagnet,
        Sprite customSprite = null)
    {
        if (_clientViews.ContainsKey(soulId)) return;
        _clientViews[soulId] = SurvivalExpSoulView.Create(
            soulId,
            position,
            expValue,
            lifetimeSeconds,
            magnetRadius,
            magnetSpeed,
            simulateLocalMagnet,
            customSprite);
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
