using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 【競争】ゴールデン宝箱争奪イベント。
/// マップの離れた位置に先着1名のみ開封可能なレア宝箱が出現（周囲に護衛敵が出現）。
/// 最初に接触して一定時間キープした1名だけが Epic 確定の強化選択権とボーナスソウルを獲得する。
/// </summary>
[CreateAssetMenu(fileName = "Event_GoldenChest", menuName = "ShotGunOnline/Survival World Events/Golden Chest")]
public class GoldenChestEventSO : SurvivalWorldEventDefinitionSO
{
    [Header("ゴールデン宝箱パラメータ")]
    [Min(1.0f)] [SerializeField] private float _interactRadius = 2.1f;
    [Min(0.3f)] [SerializeField] private float _openHoldSeconds = 1.5f;
    [Min(10f)] [SerializeField] private float _timeLimitSeconds = 35f;

    [Header("護衛敵スポーン")]
    [Min(0)] [SerializeField] private int _guardEnemyCount = 5;

    [Header("先着報酬")]
    [SerializeField] private SurvivalUpgradeRarity _rewardMinRarity = SurvivalUpgradeRarity.Epic;
    [Min(0)] [SerializeField] private int _bonusSoulScatterCount = 6;
    [Min(1)] [SerializeField] private int _expPerSoul = 2;

    public float InteractRadius => _interactRadius;
    public float OpenHoldSeconds => _openHoldSeconds;
    public float TimeLimitSeconds => _timeLimitSeconds;
    public int GuardEnemyCount => _guardEnemyCount;
    public SurvivalUpgradeRarity RewardMinRarity => _rewardMinRarity;
    public int BonusSoulScatterCount => _bonusSoulScatterCount;
    public int ExpPerSoul => _expPerSoul;

    public override ISurvivalWorldEventRuntime CreateRuntime(int eventInstanceId, int catalogIndex)
    {
        return new GoldenChestEventRuntime(this, eventInstanceId, catalogIndex);
    }

    /// <summary>
    /// ボス撃破位置に護衛なし・即時開封可能なボーナス宝箱を出現させるためのランタイムを生成する。
    /// </summary>
    public ISurvivalWorldEventRuntime CreateBossDropRuntime(int eventInstanceId, int catalogIndex, Vector3 fixedPosition)
    {
        return new GoldenChestEventRuntime(this, eventInstanceId, catalogIndex, fixedPosition, isBossDrop: true);
    }

    private sealed class GoldenChestEventRuntime : ISurvivalWorldEventRuntime
    {
        private const float SyncIntervalSeconds = 0.12f;

        private readonly GoldenChestEventSO _def;
        private readonly bool _useFixedPosition;
        private readonly Vector3 _fixedPosition;
        private readonly bool _isBossDrop;
        private Vector3 _position;
        private float _progress01;
        private float _remainingSeconds;
        private float _syncTimer;
        private bool _hasCapturer;
        private ulong _capturerClientId;

        public int EventInstanceId { get; }
        public int CatalogIndex { get; }
        public SurvivalWorldEventDefinitionSO Definition => _def;
        public Vector3 ActivePosition => _position;
        public bool IsFinished { get; private set; }

        public GoldenChestEventRuntime(
            GoldenChestEventSO def,
            int instanceId,
            int catalogIndex,
            Vector3? fixedPosition = null,
            bool isBossDrop = false)
        {
            _def = def;
            EventInstanceId = instanceId;
            CatalogIndex = catalogIndex;
            _useFixedPosition = fixedPosition.HasValue;
            _fixedPosition = fixedPosition ?? Vector3.zero;
            _isBossDrop = isBossDrop;
        }

        public bool TryStartServer(SurvivalEventContext context, IReadOnlyList<Vector3> otherActiveEventPositions)
        {
            if (context == null || context.ArenaLocator == null) return false;

            if (_useFixedPosition)
            {
                _position = context.ArenaLocator.ResolveNearestSafeFloorPoint(_fixedPosition, context.ActiveAgents);
            }
            else if (!context.ArenaLocator.TrySampleEventPosition(
                    context.ActiveAgents,
                    otherActiveEventPositions,
                    out _position,
                    minRadiusFromCenter: 4.5f,
                    maxRadiusFromCenter: 11.5f,
                    minDistanceFromPlayers: 6.0f,
                    minDistanceFromAvoid: 6.5f))
            {
                return false;
            }

            _progress01 = 0f;
            _remainingSeconds = _def.TimeLimitSeconds;
            _syncTimer = 0f;
            _hasCapturer = false;
            _capturerClientId = 0;
            IsFinished = false;

            if (!_isBossDrop && _def.GuardEnemyCount > 0)
            {
                context.SpawnEventEnemyBurst(
                    _position,
                    _def.GuardEnemyCount,
                    _def.InteractRadius + 1.0f,
                    _def.InteractRadius + 3.5f,
                    EventInstanceId);
            }

            string bannerTitle = _isBossDrop
                ? "ボスげきは ボーナスたからばこ!"
                : (string.IsNullOrEmpty(_def.DisplayTitle) ? "ゴールデンたからばこ しゅつげん!" : _def.DisplayTitle);
            string bannerSub = _isBossDrop
                ? "せんちゃく1めい! ボスげんていレアのうりょく!"
                : (string.IsNullOrEmpty(_def.DisplaySubTitle) ? "せんちゃく1めい! ちかづいてあけろ!" : _def.DisplaySubTitle);

            context.ShowBannerAllServer(bannerTitle, bannerSub, styleType: 1);

            Publish(context, SurvivalWorldEventPhase.Started);
            return true;
        }

        public void TickServer(float dt, SurvivalEventContext context)
        {
            if (IsFinished || context == null) return;

            _remainingSeconds = Mathf.Max(0f, _remainingSeconds - dt);

            bool foundInside = TryFindCapturerInside(context, out ulong candidateClientId);
            if (foundInside)
            {
                if (!_hasCapturer || _capturerClientId != candidateClientId)
                {
                    _hasCapturer = true;
                    _capturerClientId = candidateClientId;
                    _progress01 = 0f;
                }

                float holdSec = _isBossDrop ? Mathf.Min(_def.OpenHoldSeconds, 0.9f) : _def.OpenHoldSeconds;
                _progress01 = Mathf.Clamp01(_progress01 + dt / Mathf.Max(0.25f, holdSec));
                if (_progress01 >= 1f)
                {
                    CompleteServer(context, _capturerClientId);
                    return;
                }
            }
            else
            {
                _hasCapturer = false;
                _capturerClientId = 0;
                _progress01 = Mathf.Max(0f, _progress01 - dt * 1.5f);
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

        private void CompleteServer(SurvivalEventContext context, ulong winnerClientId)
        {
            IsFinished = true;
            _progress01 = 1f;
            _capturerClientId = winnerClientId;

            if (_isBossDrop)
            {
                context.GrantBonusUpgradeChoiceServer(winnerClientId, SurvivalUpgradeRarity.Legendary, bossChestOnly: true);
            }
            else
            {
                context.GrantBonusUpgradeChoiceServer(winnerClientId, _def.RewardMinRarity, bossChestOnly: false);
            }
            if (_def.BonusSoulScatterCount > 0)
            {
                context.ScatterExpSoulsServer(_position, _def.BonusSoulScatterCount, _def.ExpPerSoul);
            }

            string winnerName = $"P{winnerClientId + 1}";

            context.ShowBannerAllServer(
                _isBossDrop ? "ボスたからばこ かいふう!" : "ゴールデンたからばこ かいふう!",
                _isBossDrop ? $"{winnerName} が げんていレアのうりょくをかくとく!" : $"{winnerName} が Epicきょうかをかくとく!",
                styleType: 1);

            Publish(context, SurvivalWorldEventPhase.Completed);
        }

        private void FailServer(SurvivalEventContext context)
        {
            IsFinished = true;
            context.ShowBannerAllServer("ゴールデンたからばこ しょうめつ...", "だれもあけられなかった!", styleType: 2);
            Publish(context, SurvivalWorldEventPhase.Failed);
        }

        private void Publish(SurvivalEventContext context, SurvivalWorldEventPhase phase)
        {
            context.PublishSnapshotServer(new SurvivalWorldEventSnapshot
            {
                EventInstanceId = EventInstanceId,
                CatalogIndex = CatalogIndex,
                EventType = SurvivalWorldEventType.GoldenChest,
                Phase = phase,
                Position = _position,
                Radius = _def.InteractRadius,
                Progress01 = _progress01,
                RemainingSeconds = _remainingSeconds,
                SubjectClientId = _hasCapturer ? _capturerClientId : 0,
            });
        }

        private bool TryFindCapturerInside(SurvivalEventContext context, out ulong clientId)
        {
            clientId = 0;
            var agents = context.ActiveAgents;
            if (agents == null) return false;

            float radiusSqr = _def.InteractRadius * _def.InteractRadius;

            // 既に開封中のプレイヤーが範囲内に留まっていれば優先維持
            if (_hasCapturer)
            {
                for (int i = 0; i < agents.Count; i++)
                {
                    var a = agents[i];
                    if (a == null || a.OwnerClientId != _capturerClientId) continue;
                    var st = context.GetPlayerState(a.OwnerClientId);
                    if (st == null || st.IsIncapacitated) break;

                    Vector3 diff = a.transform.position - _position;
                    diff.z = 0f;
                    if (diff.sqrMagnitude <= radiusSqr)
                    {
                        clientId = a.OwnerClientId;
                        return true;
                    }
                    break;
                }
            }

            float bestSqr = radiusSqr;
            bool found = false;
            for (int i = 0; i < agents.Count; i++)
            {
                var a = agents[i];
                if (a == null) continue;
                var st = context.GetPlayerState(a.OwnerClientId);
                if (st == null || st.IsIncapacitated) continue;

                Vector3 diff = a.transform.position - _position;
                diff.z = 0f;
                if (diff.sqrMagnitude <= bestSqr)
                {
                    bestSqr = diff.sqrMagnitude;
                    clientId = a.OwnerClientId;
                    found = true;
                }
            }

            return found;
        }
    }
}
