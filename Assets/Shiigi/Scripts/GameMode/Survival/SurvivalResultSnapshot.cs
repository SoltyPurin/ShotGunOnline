using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// サバイバルモード終了時の集計結果を保持し、SurvivalResultScene へ引き継ぐ静的スナップショット。
/// マルチプレイ時は参加メンバー全員の戦績を保持する。
/// </summary>
public sealed class SurvivalResultSnapshot
{
    public readonly struct PlayerResultEntry
    {
        public readonly ulong ClientId;
        public readonly string DisplayName;
        public readonly int Level;
        public readonly int Kills;
        public readonly int Revives;
        public readonly int DamageTaken;
        public readonly bool IsLocalPlayer;

        public PlayerResultEntry(
            ulong clientId,
            string displayName,
            int level,
            int kills,
            int revives,
            int damageTaken,
            bool isLocalPlayer)
        {
            ClientId = clientId;
            DisplayName = string.IsNullOrEmpty(displayName) ? $"Player {clientId}" : displayName;
            Level = Mathf.Max(1, level);
            Kills = Mathf.Max(0, kills);
            Revives = Mathf.Max(0, revives);
            DamageTaken = Mathf.Max(0, damageTaken);
            IsLocalPlayer = isLocalPlayer;
        }
    }

    public static SurvivalResultSnapshot Current { get; private set; }

    public bool IsClear { get; private set; }
    public int ReachedWave { get; private set; }
    public int BestWave { get; private set; }
    public bool IsNewRecord { get; private set; }
    public float ElapsedSeconds { get; private set; }
    public int TotalTeamKills { get; private set; }
    public int LocalPlayerLevel { get; private set; }
    public int LocalPlayerKills { get; private set; }
    public int LocalPlayerRevives { get; private set; }
    public int LocalPlayerDamageTaken { get; private set; }

    public string MvpKillName { get; private set; }
    public int MvpKillCount { get; private set; }
    public string MvpReviveName { get; private set; }
    public int MvpReviveCount { get; private set; }
    public string MvpGuardName { get; private set; }
    public int MvpGuardDamage { get; private set; }

    private readonly List<PlayerResultEntry> _players = new List<PlayerResultEntry>(8);
    public IReadOnlyList<PlayerResultEntry> Players => _players;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatic()
    {
        Current = null;
    }

    public static void Clear()
    {
        Current = null;
    }

    public static void CaptureFromCurrentMatch(
        int reachedWave,
        int bestWave,
        bool isNewRecord,
        bool isClear,
        float elapsedSeconds)
    {
        var snapshot = new SurvivalResultSnapshot
        {
            IsClear = isClear,
            ReachedWave = Mathf.Max(1, reachedWave),
            BestWave = Mathf.Max(1, bestWave),
            IsNewRecord = isNewRecord,
            ElapsedSeconds = Mathf.Max(0f, elapsedSeconds),
            LocalPlayerLevel = 1,
            MvpKillCount = -1,
            MvpReviveCount = -1,
            MvpGuardDamage = int.MaxValue,
        };

        var agents = SurvivalPlayerAgent.ActiveAgents;
        var mgr = SurvivalModeManager.Instance;
        ulong localClientId = NetworkManager.Singleton != null ? NetworkManager.Singleton.LocalClientId : 0;
        var seenClientIds = new HashSet<ulong>();

        for (int i = 0; i < agents.Count; i++)
        {
            var agent = agents[i];
            if (agent == null) continue;
            if (!seenClientIds.Add(agent.OwnerClientId)) continue;

            var state = mgr != null ? mgr.GetPlayerState(agent.OwnerClientId) : null;
            if (state == null) continue;

            bool isLocal = agent.OwnerClientId == localClientId;
            var entry = new PlayerResultEntry(
                agent.OwnerClientId,
                agent.DisplayName,
                state.Level,
                state.Stats.Kills,
                state.Stats.Revives,
                state.Stats.DamageTaken,
                isLocal);
            snapshot._players.Add(entry);

            snapshot.TotalTeamKills += entry.Kills;

            if (isLocal)
            {
                snapshot.LocalPlayerLevel = entry.Level;
                snapshot.LocalPlayerKills = entry.Kills;
                snapshot.LocalPlayerRevives = entry.Revives;
                snapshot.LocalPlayerDamageTaken = entry.DamageTaken;
            }

            if (entry.Kills > snapshot.MvpKillCount)
            {
                snapshot.MvpKillCount = entry.Kills;
                snapshot.MvpKillName = entry.DisplayName;
            }
            if (entry.Revives > snapshot.MvpReviveCount)
            {
                snapshot.MvpReviveCount = entry.Revives;
                snapshot.MvpReviveName = entry.DisplayName;
            }
            if (entry.DamageTaken < snapshot.MvpGuardDamage)
            {
                snapshot.MvpGuardDamage = entry.DamageTaken;
                snapshot.MvpGuardName = entry.DisplayName;
            }
        }

        // 撃破数降順 → レベル降順 → 被ダメージ昇順で並べる
        snapshot._players.Sort((a, b) =>
        {
            int killCmp = b.Kills.CompareTo(a.Kills);
            if (killCmp != 0) return killCmp;
            int lvCmp = b.Level.CompareTo(a.Level);
            if (lvCmp != 0) return lvCmp;
            int dmgCmp = a.DamageTaken.CompareTo(b.DamageTaken);
            if (dmgCmp != 0) return dmgCmp;
            return a.ClientId.CompareTo(b.ClientId);
        });

        if (snapshot.MvpKillCount < 0) snapshot.MvpKillCount = 0;
        if (snapshot.MvpReviveCount < 0) snapshot.MvpReviveCount = 0;
        if (snapshot.MvpGuardDamage == int.MaxValue) snapshot.MvpGuardDamage = 0;

        Current = snapshot;
    }
}
