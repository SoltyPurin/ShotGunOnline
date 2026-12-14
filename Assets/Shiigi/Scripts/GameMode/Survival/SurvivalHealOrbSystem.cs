using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 敵撃破時の回復オーブの生成・回収判定（サーバー）と見た目管理（クライアント）を担うシステム。
/// </summary>
public class SurvivalHealOrbSystem
{
    private struct ActiveHealOrb
    {
        public int OrbId;
        public Vector3 Position;
    }

    private int _nextOrbId = 1;
    private readonly List<ActiveHealOrb> _serverOrbs = new List<ActiveHealOrb>();
    private readonly Dictionary<int, SurvivalHealOrbView> _clientOrbViews = new Dictionary<int, SurvivalHealOrbView>();

    public void ResetServer()
    {
        _serverOrbs.Clear();
    }

    public bool TrySpawnServer(
        Vector3 position,
        EnemyType enemyType,
        float normalEnemyChance,
        out int orbId)
    {
        orbId = 0;
        float chance = enemyType == EnemyType.Normal ? normalEnemyChance : 1f;
        if (UnityEngine.Random.value > chance) return false;

        orbId = _nextOrbId++;
        _serverOrbs.Add(new ActiveHealOrb { OrbId = orbId, Position = position });
        SpawnLocalView(orbId, position);
        return true;
    }

    public void TickServer(
        float pickupRadius,
        IReadOnlyList<SurvivalPlayerAgent> agents,
        Func<ulong, SurvivalPlayerState> getState,
        Action<ulong, int> onCollected)
    {
        if (_serverOrbs.Count == 0) return;

        float radiusSqr = pickupRadius * pickupRadius;

        for (int i = _serverOrbs.Count - 1; i >= 0; i--)
        {
            var orb = _serverOrbs[i];
            ulong collectorId = 0;
            bool found = false;

            for (int j = 0; j < agents.Count; j++)
            {
                var agent = agents[j];
                if (agent == null) continue;

                var state = getState(agent.OwnerClientId);
                if (state == null || state.IsIncapacitated || state.CurrentHp >= state.MaxHp) continue;

                Vector2 diff = (Vector2)agent.transform.position - (Vector2)orb.Position;
                if (diff.sqrMagnitude <= radiusSqr)
                {
                    collectorId = agent.OwnerClientId;
                    found = true;
                    break;
                }
            }

            if (found)
            {
                _serverOrbs.RemoveAt(i);
                RemoveLocalView(orb.OrbId);
                onCollected?.Invoke(collectorId, orb.OrbId);
            }
        }
    }

    public void SpawnLocalView(int orbId, Vector3 position)
    {
        if (_clientOrbViews.ContainsKey(orbId)) return;
        _clientOrbViews[orbId] = SurvivalHealOrbView.Create(orbId, position);
    }

    public void RemoveLocalView(int orbId)
    {
        if (_clientOrbViews.TryGetValue(orbId, out var view))
        {
            if (view != null) UnityEngine.Object.Destroy(view.gameObject);
            _clientOrbViews.Remove(orbId);
        }
    }

    public void ClearAllLocalViews()
    {
        foreach (var kv in _clientOrbViews)
        {
            if (kv.Value != null) UnityEngine.Object.Destroy(kv.Value.gameObject);
        }
        _clientOrbViews.Clear();
    }

    /// <summary>
    /// シーンアンロード時用：手動 Destroy を行わず参照のみクリアする（Unity のシーン破棄に任せる）。
    /// </summary>
    public void ClearReferencesOnly()
    {
        _clientOrbViews.Clear();
        _serverOrbs.Clear();
    }
}
