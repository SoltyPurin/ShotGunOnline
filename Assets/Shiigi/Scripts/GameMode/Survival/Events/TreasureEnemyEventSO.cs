using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// 【奪い合い】トレジャー敵イベント。
/// 攻撃せずプレイヤーから逃げ回る特殊な敵（EventObjective枠）が一定時間出現し、
/// ダメージを受けるたびに経験値ソウルを周囲へばら撒き、撃破すると大量のソウルを放出する。
/// </summary>
[CreateAssetMenu(fileName = "Event_TreasureEnemy", menuName = "ShotGunOnline/Survival World Events/Treasure Enemy")]
public class TreasureEnemyEventSO : SurvivalWorldEventDefinitionSO
{
    [Header("トレジャー敵プレハブ（NetworkObject付き敵プレハブ）")]
    [SerializeField] private GameObject _treasureEnemyPrefab;

    [Header("トレジャー敵パラメータ")]
    [Min(10f)] [SerializeField] private float _durationSeconds = 30f;
    [Min(0.5f)] [SerializeField] private float _hpMultiplier = 3.2f;
    [Min(1f)] [SerializeField] private float _fleeSpeed = 4.6f;
    [Min(2f)] [SerializeField] private float _maxArenaRadius = 11.5f;
    [Min(0.8f)] [SerializeField] private float _auraRadius = 1.6f;

    [Header("ソウルドロップ報酬")]
    [Min(1)] [SerializeField] private int _soulsPerHitDrop = 3;
    [Min(0.1f)] [SerializeField] private float _hitDropCooldownSeconds = 0.45f;
    [Min(2)] [SerializeField] private int _soulsOnKillBurst = 14;
    [Min(1)] [SerializeField] private int _expPerSoul = 2;

    public GameObject TreasureEnemyPrefab => _treasureEnemyPrefab;
    public float DurationSeconds => _durationSeconds;
    public float HpMultiplier => _hpMultiplier;
    public float FleeSpeed => _fleeSpeed;
    public float MaxArenaRadius => _maxArenaRadius;
    public float AuraRadius => _auraRadius;
    public int SoulsPerHitDrop => _soulsPerHitDrop;
    public float HitDropCooldownSeconds => _hitDropCooldownSeconds;
    public int SoulsOnKillBurst => _soulsOnKillBurst;
    public int ExpPerSoul => _expPerSoul;

    public override bool CanTrigger(SurvivalEventContext context)
    {
        return _treasureEnemyPrefab != null && base.CanTrigger(context);
    }

    public override ISurvivalWorldEventRuntime CreateRuntime(int eventInstanceId, int catalogIndex)
    {
        return new TreasureEnemyEventRuntime(this, eventInstanceId, catalogIndex);
    }

    private sealed class TreasureEnemyEventRuntime : ISurvivalWorldEventRuntime
    {
        private const float SyncIntervalSeconds = 0.10f;

        private readonly TreasureEnemyEventSO _def;
        private GameObject _enemyObject;
        private ulong _enemyNetworkObjectId;
        private EnemyTakeDamage _enemyTakeDamage;
        private Rigidbody2D _enemyRb;
        private Vector3 _lastKnownPosition;
        private Vector3 _arenaCenter;
        private float _lastRecordedHp;
        private float _maxHp;
        private float _remainingSeconds;
        private float _hitDropCooldownTimer;
        private float _syncTimer;
        private float _wanderAngle;

        public int EventInstanceId { get; }
        public int CatalogIndex { get; }
        public SurvivalWorldEventDefinitionSO Definition => _def;
        public Vector3 ActivePosition => _lastKnownPosition;
        public bool IsFinished { get; private set; }

        public TreasureEnemyEventRuntime(TreasureEnemyEventSO def, int instanceId, int catalogIndex)
        {
            _def = def;
            EventInstanceId = instanceId;
            CatalogIndex = catalogIndex;
        }

        public bool TryStartServer(SurvivalEventContext context, IReadOnlyList<Vector3> otherActiveEventPositions)
        {
            if (context == null || context.ArenaLocator == null || context.EnemySpawner == null || _def.TreasureEnemyPrefab == null)
            {
                return false;
            }

            _arenaCenter = context.ArenaLocator.ResolveArenaCenter(context.ActiveAgents);
            if (!context.ArenaLocator.TrySampleEventPosition(
                    context.ActiveAgents,
                    otherActiveEventPositions,
                    out Vector3 spawnPos,
                    minRadiusFromCenter: 3.5f,
                    maxRadiusFromCenter: Mathf.Max(5f, _def.MaxArenaRadius - 1.5f),
                    minDistanceFromPlayers: 5.5f,
                    minDistanceFromAvoid: 5.0f))
            {
                return false;
            }

            _enemyObject = context.EnemySpawner.SpawnObjectiveEnemyServer(
                _def.TreasureEnemyPrefab,
                spawnPos,
                EventInstanceId,
                _def.HpMultiplier);

            if (_enemyObject == null)
            {
                return false;
            }

            ConfigureObjectiveEnemy(_enemyObject);
            _enemyNetworkObjectId = _enemyObject.TryGetComponent<NetworkObject>(out var netObj)
                ? netObj.NetworkObjectId
                : 0;
            _enemyTakeDamage = _enemyObject.GetComponent<EnemyTakeDamage>();
            _enemyRb = _enemyObject.GetComponent<Rigidbody2D>();

            _lastKnownPosition = _enemyObject.transform.position;
            _maxHp = _enemyTakeDamage != null ? Mathf.Max(1f, _enemyTakeDamage.MaxHP.Value) : 100f;
            _lastRecordedHp = _enemyTakeDamage != null ? _enemyTakeDamage.EnemyHP.Value : _maxHp;
            _remainingSeconds = _def.DurationSeconds;
            _hitDropCooldownTimer = 0f;
            _syncTimer = 0f;
            _wanderAngle = Random.Range(0f, Mathf.PI * 2f);
            IsFinished = false;

            context.ShowBannerAllServer(
                string.IsNullOrEmpty(_def.DisplayTitle) ? "トレジャーてき しゅつげん!" : _def.DisplayTitle,
                string.IsNullOrEmpty(_def.DisplaySubTitle) ? "おいかけて ソウルをうばえ!" : _def.DisplaySubTitle,
                styleType: 1);

            Publish(context, SurvivalWorldEventPhase.Started);
            return true;
        }

        public void TickServer(float dt, SurvivalEventContext context)
        {
            if (IsFinished || context == null) return;

            _remainingSeconds = Mathf.Max(0f, _remainingSeconds - dt);
            _hitDropCooldownTimer = Mathf.Max(0f, _hitDropCooldownTimer - dt);

            bool enemyDefeated = _enemyObject == null ||
                                 (_enemyTakeDamage != null && _enemyTakeDamage.EnemyHP.Value <= 0f);

            if (_enemyObject != null)
            {
                _lastKnownPosition = _enemyObject.transform.position;
            }

            if (enemyDefeated)
            {
                CompleteServer(context);
                return;
            }

            // ダメージを受けた際に周囲へ経験値ソウルをばら撒く
            if (_enemyTakeDamage != null)
            {
                float currentHp = _enemyTakeDamage.EnemyHP.Value;
                if (currentHp < _lastRecordedHp - 0.5f)
                {
                    _lastRecordedHp = currentHp;
                    if (_hitDropCooldownTimer <= 0f)
                    {
                        _hitDropCooldownTimer = _def.HitDropCooldownSeconds;
                        context.ScatterExpSoulsServer(_lastKnownPosition, _def.SoulsPerHitDrop, _def.ExpPerSoul);
                    }
                }
            }

            if (_remainingSeconds <= 0f)
            {
                EscapeServer(context);
                return;
            }

            SteerAwayFromPlayers(dt, context);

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
            context?.EnemySpawner?.DespawnEnemiesByEventIdServer(EventInstanceId, SurvivalSpawnCategory.EventObjective);
            if (context != null)
            {
                Publish(context, SurvivalWorldEventPhase.Cancelled);
            }
        }

        private void CompleteServer(SurvivalEventContext context)
        {
            IsFinished = true;
            context.ScatterExpSoulsServer(_lastKnownPosition, _def.SoulsOnKillBurst, _def.ExpPerSoul);
            context.ShowBannerAllServer("トレジャーてき げきは!", "たいりょうのソウルを うばいあえ!", styleType: 1);
            Publish(context, SurvivalWorldEventPhase.Completed);
        }

        private void EscapeServer(SurvivalEventContext context)
        {
            IsFinished = true;
            context.EnemySpawner.DespawnEnemiesByEventIdServer(EventInstanceId, SurvivalSpawnCategory.EventObjective);
            context.ShowBannerAllServer("トレジャーてき とうそう!", "にげられてしまった...", styleType: 2);
            Publish(context, SurvivalWorldEventPhase.Failed);
        }

        private void Publish(SurvivalEventContext context, SurvivalWorldEventPhase phase)
        {
            float hpRatio = _enemyTakeDamage != null && _maxHp > 0f
                ? Mathf.Clamp01(_enemyTakeDamage.EnemyHP.Value / _maxHp)
                : 0f;
            float progress = phase == SurvivalWorldEventPhase.Completed ? 1f : (1f - hpRatio);

            context.PublishSnapshotServer(new SurvivalWorldEventSnapshot
            {
                EventInstanceId = EventInstanceId,
                CatalogIndex = CatalogIndex,
                EventType = SurvivalWorldEventType.TreasureEnemy,
                Phase = phase,
                Position = _lastKnownPosition,
                Radius = _def.AuraRadius,
                Progress01 = progress,
                RemainingSeconds = _remainingSeconds,
                SubjectClientId = _enemyNetworkObjectId,
            });
        }

        private void ConfigureObjectiveEnemy(GameObject enemy)
        {
            // 通常AIの追跡・攻撃を止め、逃走専用にする
            // （見た目・スケールはクライアント共通の SurvivalWorldEventView 側でメタリックゴールドシェーダーを適用する）
            var moves = enemy.GetComponentsInChildren<EnemyMove>(true);
            for (int i = 0; i < moves.Length; i++)
            {
                moves[i].enabled = false;
            }
        }

        private void SteerAwayFromPlayers(float dt, SurvivalEventContext context)
        {
            if (_enemyObject == null) return;

            Vector3 pos = _enemyObject.transform.position;
            Vector2 fleeDir = Vector2.zero;

            var agents = context.ActiveAgents;
            if (agents != null)
            {
                for (int i = 0; i < agents.Count; i++)
                {
                    var a = agents[i];
                    if (a == null) continue;
                    var st = context.GetPlayerState(a.OwnerClientId);
                    if (st == null || st.IsIncapacitated) continue;

                    Vector2 away = (Vector2)(pos - a.transform.position);
                    float dist = away.magnitude;
                    if (dist > 0.01f && dist < 9.5f)
                    {
                        fleeDir += away.normalized * (1f / Mathf.Max(1.0f, dist));
                    }
                }
            }

            // アリーナ外周に寄りすぎたら中央側へカーブさせて壁ハメを防ぐ
            Vector2 fromCenter = (Vector2)(pos - _arenaCenter);
            if (fromCenter.magnitude > _def.MaxArenaRadius * 0.82f)
            {
                Vector2 tangent = new Vector2(-fromCenter.y, fromCenter.x).normalized;
                fleeDir += (-fromCenter.normalized * 1.4f + tangent * 0.8f);
            }

            if (fleeDir.sqrMagnitude < 0.001f)
            {
                _wanderAngle += dt * 1.1f;
                fleeDir = new Vector2(Mathf.Cos(_wanderAngle), Mathf.Sin(_wanderAngle));
            }
            else
            {
                fleeDir.Normalize();
            }

            if (_enemyRb != null)
            {
                _enemyRb.linearVelocity = Vector2.Lerp(_enemyRb.linearVelocity, fleeDir * _def.FleeSpeed, Mathf.Clamp01(dt * 8f));
            }
            else
            {
                _enemyObject.transform.position = pos + (Vector3)(fleeDir * (_def.FleeSpeed * dt));
            }
        }
    }
}
