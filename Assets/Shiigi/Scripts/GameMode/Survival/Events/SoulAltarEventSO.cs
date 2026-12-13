using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 【協力】ソウル祭壇チャージイベント。
/// マップ上の安全座標に光の祭壇リングが出現し、周囲へイベント専用枠の敵が襲来する。
/// リング内の生存プレイヤー数が多いほど高速チャージされ、100%到達で全員にレア確定強化＋HP回復を付与する。
/// </summary>
[CreateAssetMenu(fileName = "Event_SoulAltar", menuName = "ShotGunOnline/Survival World Events/Soul Altar")]
public class SoulAltarEventSO : SurvivalWorldEventDefinitionSO
{
    [Header("ソウル祭壇パラメータ")]
    [Min(1.5f)] [SerializeField] private float _altarRadius = 3.6f;
    [Min(5f)] [SerializeField] private float _chargeDurationSoloSeconds = 12f;
    [Min(10f)] [SerializeField] private float _timeLimitSeconds = 36f;
    [SerializeField] private float _twoPlayerSpeedMultiplier = 1.75f;
    [SerializeField] private float _threePlusPlayerSpeedMultiplier = 2.4f;

    [Header("襲撃敵スポーン")]
    [Min(0)] [SerializeField] private int _initialAssaultCount = 6;
    [Min(0)] [SerializeField] private int _midwayAssaultCount = 5;
    [Range(0.2f, 0.85f)] [SerializeField] private float _midwayAssaultThreshold = 0.5f;

    [Header("達成報酬")]
    [SerializeField] private SurvivalUpgradeRarity _rewardMinRarity = SurvivalUpgradeRarity.Rare;
    [Min(0)] [SerializeField] private int _teamHealAmount = 2;
    [Min(0)] [SerializeField] private int _bonusSoulScatterCount = 8;
    [Min(1)] [SerializeField] private int _expPerSoul = 2;

    public float AltarRadius => _altarRadius;
    public float ChargeDurationSoloSeconds => _chargeDurationSoloSeconds;
    public float TimeLimitSeconds => _timeLimitSeconds;
    public float TwoPlayerSpeedMultiplier => _twoPlayerSpeedMultiplier;
    public float ThreePlusPlayerSpeedMultiplier => _threePlusPlayerSpeedMultiplier;
    public int InitialAssaultCount => _initialAssaultCount;
    public int MidwayAssaultCount => _midwayAssaultCount;
    public float MidwayAssaultThreshold => _midwayAssaultThreshold;
    public SurvivalUpgradeRarity RewardMinRarity => _rewardMinRarity;
    public int TeamHealAmount => _teamHealAmount;
    public int BonusSoulScatterCount => _bonusSoulScatterCount;
    public int ExpPerSoul => _expPerSoul;

    public override ISurvivalWorldEventRuntime CreateRuntime(int eventInstanceId, int catalogIndex)
    {
        return new SoulAltarEventRuntime(this, eventInstanceId, catalogIndex);
    }

    private sealed class SoulAltarEventRuntime : ISurvivalWorldEventRuntime
    {
        private const float SyncIntervalSeconds = 0.15f;

        private readonly SoulAltarEventSO _def;
        private Vector3 _position;
        private float _progress01;
        private float _remainingSeconds;
        private float _syncTimer;
        private bool _spawnedMidwayAssault;

        public int EventInstanceId { get; }
        public int CatalogIndex { get; }
        public SurvivalWorldEventDefinitionSO Definition => _def;
        public Vector3 ActivePosition => _position;
        public bool IsFinished { get; private set; }

        public SoulAltarEventRuntime(SoulAltarEventSO def, int instanceId, int catalogIndex)
        {
            _def = def;
            EventInstanceId = instanceId;
            CatalogIndex = catalogIndex;
        }

        public bool TryStartServer(SurvivalEventContext context, IReadOnlyList<Vector3> otherActiveEventPositions)
        {
            if (context == null || context.ArenaLocator == null) return false;

            if (!context.ArenaLocator.TrySampleEventPosition(
                    context.ActiveAgents,
                    otherActiveEventPositions,
                    out _position,
                    minRadiusFromCenter: 2.5f,
                    maxRadiusFromCenter: 9.5f,
                    minDistanceFromPlayers: 4.0f,
                    minDistanceFromAvoid: 6.5f))
            {
                return false;
            }

            _progress01 = 0f;
            _remainingSeconds = _def.TimeLimitSeconds;
            _syncTimer = 0f;
            _spawnedMidwayAssault = false;
            IsFinished = false;

            if (_def.InitialAssaultCount > 0)
            {
                context.SpawnEventEnemyBurst(
                    _position,
                    _def.InitialAssaultCount,
                    _def.AltarRadius + 1.8f,
                    _def.AltarRadius + 4.5f,
                    EventInstanceId);
            }

            context.ShowBannerAllServer(
                string.IsNullOrEmpty(_def.DisplayTitle) ? "ソウルさいだん しゅつげん!" : _def.DisplayTitle,
                string.IsNullOrEmpty(_def.DisplaySubTitle) ? "リングのなかで チャージしろ!" : _def.DisplaySubTitle,
                styleType: 0);

            Publish(context, SurvivalWorldEventPhase.Started);
            return true;
        }

        public void TickServer(float dt, SurvivalEventContext context)
        {
            if (IsFinished || context == null) return;

            _remainingSeconds = Mathf.Max(0f, _remainingSeconds - dt);

            int playersInside = CountStandingPlayersInside(context, _position, _def.AltarRadius);
            if (playersInside > 0)
            {
                float speedMul = playersInside >= 3
                    ? _def.ThreePlusPlayerSpeedMultiplier
                    : (playersInside == 2 ? _def.TwoPlayerSpeedMultiplier : 1f);
                _progress01 = Mathf.Clamp01(_progress01 + (dt / Mathf.Max(1f, _def.ChargeDurationSoloSeconds)) * speedMul);
            }

            if (!_spawnedMidwayAssault && _def.MidwayAssaultCount > 0 && _progress01 >= _def.MidwayAssaultThreshold)
            {
                _spawnedMidwayAssault = true;
                context.SpawnEventEnemyBurst(
                    _position,
                    _def.MidwayAssaultCount,
                    _def.AltarRadius + 2.0f,
                    _def.AltarRadius + 5.0f,
                    EventInstanceId);
            }

            if (_progress01 >= 1f)
            {
                CompleteServer(context);
                return;
            }

            if (_remainingSeconds <= 0f)
            {
                FailServer(context);
                return;
            }

            _syncTimer += dt;
            if (_syncTimer >= SyncIntervalSeconds)
            {
                _syncTimer = 0f;
                Publish(context, SurvivalWorldEventPhase.Updated);
            }
        }

        public void CancelServer(SurvivalEventContext context)
        {
            if (IsFinished) return;
            IsFinished = true;
            context?.EnemySpawner?.DespawnEnemiesByEventIdServer(EventInstanceId);
            if (context != null)
            {
                Publish(context, SurvivalWorldEventPhase.Cancelled);
            }
        }

        private void CompleteServer(SurvivalEventContext context)
        {
            IsFinished = true;
            _progress01 = 1f;

            if (_def.TeamHealAmount > 0)
            {
                context.HealAllPlayersServer(_def.TeamHealAmount, reviveIncapacitated: false);
            }
            if (_def.BonusSoulScatterCount > 0)
            {
                context.ScatterExpSoulsServer(_position, _def.BonusSoulScatterCount, _def.ExpPerSoul);
            }
            context.GrantTeamUpgradeChoiceServer(_def.RewardMinRarity, includeIncapacitated: true);

            context.ShowBannerAllServer("ソウルさいだん かいほう!", "ぜんいん レアきょうか＋HPかいふく!", styleType: 1);
            Publish(context, SurvivalWorldEventPhase.Completed);
        }

        private void FailServer(SurvivalEventContext context)
        {
            IsFinished = true;
            context.ShowBannerAllServer("ソウルさいだん しょうめつ...", "チャージじかんぎれ!", styleType: 2);
            Publish(context, SurvivalWorldEventPhase.Failed);
        }

        private void Publish(SurvivalEventContext context, SurvivalWorldEventPhase phase)
        {
            context.PublishSnapshotServer(new SurvivalWorldEventSnapshot
            {
                EventInstanceId = EventInstanceId,
                CatalogIndex = CatalogIndex,
                EventType = SurvivalWorldEventType.SoulAltar,
                Phase = phase,
                Position = _position,
                Radius = _def.AltarRadius,
                Progress01 = _progress01,
                RemainingSeconds = _remainingSeconds,
                SubjectClientId = 0,
            });
        }

        private static int CountStandingPlayersInside(SurvivalEventContext context, Vector3 center, float radius)
        {
            var agents = context.ActiveAgents;
            if (agents == null) return 0;

            float radiusSqr = radius * radius;
            int count = 0;
            for (int i = 0; i < agents.Count; i++)
            {
                var agent = agents[i];
                if (agent == null) continue;

                var state = context.GetPlayerState(agent.OwnerClientId);
                if (state == null || state.IsIncapacitated) continue;

                Vector3 diff = agent.transform.position - center;
                diff.z = 0f;
                if (diff.sqrMagnitude <= radiusSqr)
                {
                    count++;
                }
            }
            return count;
        }
    }
}
