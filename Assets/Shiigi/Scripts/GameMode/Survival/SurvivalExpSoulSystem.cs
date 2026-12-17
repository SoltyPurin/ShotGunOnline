using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 敵の撃破位置に落ちる経験値ソウルの生成・範囲内即時回収・時間経過消滅（サーバー）と見た目管理（クライアント）を行うシステム。
/// </summary>
public class SurvivalExpSoulSystem
{
    private const int MaxGroundSouls = 64;
    private const float PickupGraceSeconds = 0.15f;
    private const float MergeRadius = 1.8f;
    private const float MergeRadiusSqr = MergeRadius * MergeRadius;

    private struct ActiveExpSoul
    {
        public int SoulId;
        public Vector3 Position;
        public int ExpValue;
        public float SpawnTime;
    }

    private struct PlayerCollectSnapshot
    {
        public ulong ClientId;
        public Vector2 Position;
        public float RadiusSqr;
    }

    private int _nextSoulId = 1;
    private readonly List<ActiveExpSoul> _serverSouls = new List<ActiveExpSoul>(64);
    private readonly List<PlayerCollectSnapshot> _playerSnapshotsScratch = new List<PlayerCollectSnapshot>(8);
    private readonly Dictionary<int, SurvivalExpSoulView> _clientViews = new Dictionary<int, SurvivalExpSoulView>(64);
    private readonly List<SurvivalExpSoulView> _absorbingViews = new List<SurvivalExpSoulView>(32);

    public void ResetServer()
    {
        _serverSouls.Clear();
    }

    public int SpawnServer(
        Vector3 position,
        int expValue,
        float lifetimeSeconds,
        Sprite customSprite,
        out int removedOldestId,
        bool allowProximityMerge = true)
    {
        removedOldestId = 0;
        int safeExp = Mathf.Max(1, expValue);

        if (allowProximityMerge)
        {
            // 1. 半径 MergeRadius 以内に既存ソウルがあれば、新規生成せず経験値を合体させる（通信0バイト・描画数削減）
            int nearestIdx = -1;
            float nearestDistSqr = float.MaxValue;
            for (int i = 0; i < _serverSouls.Count; i++)
            {
                Vector2 diff = (Vector2)_serverSouls[i].Position - (Vector2)position;
                float distSqr = diff.sqrMagnitude;
                if (distSqr < nearestDistSqr)
                {
                    nearestDistSqr = distSqr;
                    nearestIdx = i;
                }
            }

            if (nearestIdx >= 0 && (nearestDistSqr <= MergeRadiusSqr || _serverSouls.Count >= MaxGroundSouls))
            {
                var merged = _serverSouls[nearestIdx];
                merged.ExpValue += safeExp;
                // 消滅直前のソウルにマージしてすぐ消えないよう寿命を軽く延長
                merged.SpawnTime = Time.time;
                _serverSouls[nearestIdx] = merged;
                return 0;
            }
        }
        else if (_serverSouls.Count >= MaxGroundSouls)
        {
            // トレジャー敵などのばら撒き演出では近接合体せず、上限到達時のみ最古のソウルを押し出して経験値を引き継ぐ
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
        float collectRadius,
        float absorbSpeed,
        float disappearDistance,
        float lifetimeSeconds,
        IReadOnlyList<SurvivalPlayerAgent> agents,
        Func<ulong, SurvivalPlayerState> getState,
        Action<ulong, int, int> onCollected,
        Action<int> onExpired)
    {
        if (_serverSouls.Count == 0) return;

        float now = Time.time;
        float safeLifetime = Mathf.Max(2f, lifetimeSeconds);
        float baseCollectRadius = Mathf.Max(0.2f, collectRadius);

        // 内側ループでの Dictionary 検索・Transform ネイティブ呼び出しを避けるため、有効プレイヤー情報を事前展開する
        _playerSnapshotsScratch.Clear();
        for (int j = 0; j < agents.Count; j++)
        {
            var agent = agents[j];
            if (agent == null) continue;

            ulong cid = agent.OwnerClientId;
            var state = getState(cid);
            if (state == null || state.IsIncapacitated) continue;

            float radiusMul = Mathf.Max(0.2f, state.Upgrades.SoulCollectRadiusMultiplier);
            float agentRadius = baseCollectRadius * radiusMul;
            _playerSnapshotsScratch.Add(new PlayerCollectSnapshot
            {
                ClientId = cid,
                Position = agent.transform.position,
                RadiusSqr = Mathf.Max(0.0001f, agentRadius * agentRadius)
            });
        }

        int validPlayerCount = _playerSnapshotsScratch.Count;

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

            // ドロップ直後の跳ね演出が終わるまで取得判定をわずかに待つ
            if (age < PickupGraceSeconds || validPlayerCount == 0) continue;

            ulong nearestClientId = 0UL;
            bool hasNearest = false;
            float bestNormalizedDist = 1f;
            float sx = soul.Position.x;
            float sy = soul.Position.y;

            for (int j = 0; j < validPlayerCount; j++)
            {
                var p = _playerSnapshotsScratch[j];
                float dx = p.Position.x - sx;
                float dy = p.Position.y - sy;
                float distSqr = dx * dx + dy * dy;
                if (distSqr <= p.RadiusSqr)
                {
                    float normalized = distSqr / p.RadiusSqr;
                    if (!hasNearest || normalized < bestNormalizedDist)
                    {
                        bestNormalizedDist = normalized;
                        nearestClientId = p.ClientId;
                        hasNearest = true;
                    }
                }
            }

            if (hasNearest)
            {
                // 一定範囲に入ったらその場で取得確定とし、見た目はプレイヤーへ吸い寄せられるアニメーションへ移行する
                _serverSouls.RemoveAt(i);
                StartLocalAbsorbAnimation(soul.SoulId, nearestClientId, absorbSpeed, disappearDistance);
                onCollected?.Invoke(nearestClientId, soul.SoulId, soul.ExpValue);
            }
        }
    }

    public void SpawnLocalView(
        int soulId,
        Vector3 position,
        int expValue,
        float lifetimeSeconds,
        Sprite customSprite = null)
    {
        if (_clientViews.ContainsKey(soulId)) return;
        _clientViews[soulId] = SurvivalExpSoulView.Create(
            soulId,
            position,
            expValue,
            lifetimeSeconds,
            customSprite);
    }

    public void StartLocalAbsorbAnimation(
        int soulId,
        ulong collectorClientId,
        float absorbSpeed,
        float disappearDistance)
    {
        if (!_clientViews.TryGetValue(soulId, out var view)) return;
        _clientViews.Remove(soulId);

        if (view == null) return;

        view.BeginAbsorb(collectorClientId, absorbSpeed, disappearDistance);
        PruneDestroyedAbsorbingViews();
        _absorbingViews.Add(view);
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

        for (int i = 0; i < _absorbingViews.Count; i++)
        {
            if (_absorbingViews[i] != null) UnityEngine.Object.Destroy(_absorbingViews[i].gameObject);
        }
        _absorbingViews.Clear();
    }

    /// <summary>
    /// シーンアンロード時用：手動 Destroy を行わず参照のみクリアする（Unity のシーン破棄に任せる）。
    /// </summary>
    public void ClearReferencesOnly()
    {
        _clientViews.Clear();
        _absorbingViews.Clear();
        _serverSouls.Clear();
    }

    private void PruneDestroyedAbsorbingViews()
    {
        for (int i = _absorbingViews.Count - 1; i >= 0; i--)
        {
            if (_absorbingViews[i] == null)
            {
                _absorbingViews.RemoveAt(i);
            }
        }
    }
}
