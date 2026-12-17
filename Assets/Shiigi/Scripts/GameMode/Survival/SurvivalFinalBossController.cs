using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// サバイバルモード最終ウェーブに出現する「覚醒・最終ボス」の見た目・オーラ・5種の専用技を制御するコンポーネント。
/// Boss.prefab にアタッチし、通常ボス時は完全に休止、最終ウェーブ時のみ ActivateFinalBossServer() で有効化する。
/// 専用技:
/// 1. 深紅ホーミング弾連射（ボス専用オーブ弾を連続発射、銃撃で破壊可能）
/// 2. 溜め周囲大爆発（周囲オーブ収束＋赤い危険範囲予告→超広範囲深紅ノヴァ）
/// 3. 広域深紅落雷（プレイヤー周囲一帯へ予告付き落雷）
/// 4. 全方位オーブリング弾幕（螺旋状にボス専用オーブ弾を一斉展開、銃撃で破壊可能）
/// 5. 溜め追尾5連落雷（ボスが溜め状態になり、プレイヤーの現在位置めがけて順番に5回落雷）
/// </summary>
public class SurvivalFinalBossController : NetworkBehaviour
{
    private enum FinalBossSkillType
    {
        HomingBarrage = 0,
        ChargeNova = 1,
        CrimsonLightning = 2,
        SpiralOrbRing = 3,
        ChargedPursuitLightning = 4
    }

    private const int SkillTypeCount = 5;
    private static readonly Collider2D[] s_overlapBuffer = new Collider2D[16];
    private static Sprite s_groundRingSprite;
    private static Sprite s_filledDiscSprite;

    [Header("最終ボス見た目アセット（ビルド同梱用）")]
    [SerializeField] private Material _finalBossAuraMaterial;
    [SerializeField] private Sprite _orbitOrbSprite;
    [Min(1f)] [SerializeField] private float _finalBossScaleMultiplier = 1.28f;

    [Header("浮遊オーブ＆オーラリング演出")]
    [Range(2, 6)] [SerializeField] private int _orbitOrbCount = 4;
    [Min(1f)] [SerializeField] private float _orbitRadius = 2.15f;
    [SerializeField] private float _orbitSpeedDeg = 115f;

    [Header("専用技クールダウン・溜め周囲爆発パラメータ")]
    [Min(2f)] [SerializeField] private float _shockwaveIntervalNormal = 5.4f;
    [Min(2f)] [SerializeField] private float _shockwaveIntervalEnraged = 3.8f;
    [Min(0.4f)] [SerializeField] private float _shockwaveTelegraphSeconds = 2.10f;
    [Min(1.5f)] [SerializeField] private float _shockwaveRadius = 5.4f;

    [Header("技1: 深紅ホーミング弾連射")]
    [Min(2)] [SerializeField] private int _homingCountNormal = 5;
    [Min(2)] [SerializeField] private int _homingCountEnraged = 8;
    [Min(0.08f)] [SerializeField] private float _homingFireInterval = 0.24f;
    [Min(2f)] [SerializeField] private float _homingSpeed = 5.6f;
    [Min(30f)] [SerializeField] private float _homingTurnRateDeg = 140f;
    [Min(1f)] [SerializeField] private float _homingLifetime = 3.8f;

    [Header("技3: 広域深紅落雷")]
    [Min(1)] [SerializeField] private int _lightningWavesNormal = 2;
    [Min(1)] [SerializeField] private int _lightningWavesEnraged = 3;
    [Min(0.4f)] [SerializeField] private float _lightningTelegraphSeconds = 1.45f;
    [Min(1f)] [SerializeField] private float _lightningRadius = 2.2f;

    [Header("技4: 全方位オーブリング弾幕")]
    [Min(6)] [SerializeField] private int _spiralCountNormal = 12;
    [Min(8)] [SerializeField] private int _spiralCountEnraged = 16;
    [Min(2f)] [SerializeField] private float _spiralSpeed = 6.0f;

    [Header("技5: 溜め追尾5連落雷")]
    [Min(0.4f)] [SerializeField] private float _pursuitChargeSeconds = 1.10f;
    [Min(3)] [SerializeField] private int _pursuitStrikeCountNormal = 5;
    [Min(3)] [SerializeField] private int _pursuitStrikeCountEnraged = 7;
    [Min(0.15f)] [SerializeField] private float _pursuitStrikeInterval = 0.42f;
    [Min(0.6f)] [SerializeField] private float _pursuitTelegraphSeconds = 1.35f;
    [Min(1f)] [SerializeField] private float _pursuitStrikeRadius = 2.15f;

    private readonly NetworkVariable<bool> _isFinalBoss = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private readonly NetworkVariable<bool> _isChargingNova = new NetworkVariable<bool>(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private BossHP _bossHP;
    private BossStateManagement _bossState;
    private EnemySpawnAnim _enemySpawnAnim;
    private bool _appliedVisuals;
    private bool _cleanedUpOnDeath;
    private Vector3 _baseScale = Vector3.one;
    private readonly List<Material> _instancedMaterials = new List<Material>(4);
    private readonly List<Transform> _orbitOrbs = new List<Transform>(6);
    private readonly Dictionary<int, SurvivalFinalBossOrb> _activeOrbs = new Dictionary<int, SurvivalFinalBossOrb>(32);
    private readonly List<GameObject> _activeTelegraphs = new List<GameObject>(16);
    private readonly HashSet<ulong> _hitClientIdsBuffer = new HashSet<ulong>();
    private int _nextOrbId = 1;
    private SpriteRenderer _groundAuraRing;
    private float _orbitAngleDeg;
    private float _nextSkillTime;
    private Coroutine _activeSkillCoroutine;
    private int _lastSkillIndex = -1;
    private float _offStageCheckTimer;
    private float _offStageDuration;

    public bool IsFinalBoss => _isFinalBoss.Value;
    public Vector3 ExpectedFinalBossScale => _baseScale * _finalBossScaleMultiplier;

    private void Awake()
    {
        _bossHP = GetComponent<BossHP>();
        _bossState = GetComponent<BossStateManagement>();
        _enemySpawnAnim = GetComponent<EnemySpawnAnim>();
        _baseScale = transform.localScale;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _isFinalBoss.OnValueChanged += OnFinalBossFlagChanged;
        if (_isFinalBoss.Value)
        {
            ApplyFinalBossVisualsLocal();
        }
    }

    public override void OnNetworkDespawn()
    {
        _isFinalBoss.OnValueChanged -= OnFinalBossFlagChanged;
        StopAllCoroutines();
        _activeSkillCoroutine = null;
        if (SceneTransitionManager.IsSceneTransitioning)
        {
            _activeOrbs.Clear();
            _activeTelegraphs.Clear();
        }
        else
        {
            CleanupActiveProjectilesAndTelegraphsLocal();
        }
        base.OnNetworkDespawn();
    }

    public override void OnDestroy()
    {
        if (SceneTransitionManager.IsSceneTransitioning)
        {
            _activeOrbs.Clear();
            _activeTelegraphs.Clear();
        }
        else
        {
            CleanupActiveProjectilesAndTelegraphsLocal();
        }
        for (int i = 0; i < _instancedMaterials.Count; i++)
        {
            if (_instancedMaterials[i] != null)
            {
                Destroy(_instancedMaterials[i]);
            }
        }
        _instancedMaterials.Clear();
        base.OnDestroy();
    }

    /// <summary>
    /// サーバー側から最終ボスとして覚醒させる。
    /// </summary>
    public void ActivateFinalBossServer(float extraHpMultiplier = 1.65f)
    {
        if (!IsServer) return;

        _isFinalBoss.Value = true;
        ApplyFinalBossVisualsLocal();

        if (_bossHP != null && extraHpMultiplier > 1.01f && SurvivalModeManager.Instance != null)
        {
            float combinedMul = SurvivalModeManager.Instance.GetEnemyHpMultiplier(isBossOrMidBoss: true) * extraHpMultiplier;
            _bossHP.ApplySurvivalWaveScaling(combinedMul);
        }

        _nextSkillTime = Time.time + 3.5f;
    }

    private void OnFinalBossFlagChanged(bool prev, bool current)
    {
        if (current)
        {
            ApplyFinalBossVisualsLocal();
        }
    }

    private void ApplyFinalBossVisualsLocal()
    {
        if (_appliedVisuals) return;
        _appliedVisuals = true;

        transform.localScale = ExpectedFinalBossScale;

        // 本体スプライトへ深紅・紫の覚醒オーラシェーダーを適用（影やUIは除外）
        if (_finalBossAuraMaterial != null)
        {
            SpriteRenderer[] renderers = GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var sr = renderers[i];
                if (sr == null) continue;
                string lower = sr.gameObject.name.ToLowerInvariant();
                if (lower.Contains("shadow") || lower.Contains("dust") || lower.Contains("hp") || lower.Contains("bar"))
                {
                    continue;
                }

                Material mat = new Material(_finalBossAuraMaterial);
                _instancedMaterials.Add(mat);
                sr.material = mat;
            }
        }

        CreateGroundAuraRing();
        CreateOrbitOrbs();
        bool shouldShowAura = _enemySpawnAnim == null || _enemySpawnAnim.IsBodyVisible;
        SetAuraAndOrbsVisible(shouldShowAura);
    }

    private void SetAuraAndOrbsVisible(bool visible)
    {
        if (_groundAuraRing != null && _groundAuraRing.enabled != visible)
        {
            _groundAuraRing.enabled = visible;
        }

        for (int i = 0; i < _orbitOrbs.Count; i++)
        {
            var orb = _orbitOrbs[i];
            if (orb != null && orb.TryGetComponent<SpriteRenderer>(out var sr) && sr.enabled != visible)
            {
                sr.enabled = visible;
            }
        }
    }

    private void CreateGroundAuraRing()
    {
        if (_groundAuraRing != null) return;
        var ringObj = new GameObject("FinalBossGroundAura");
        ringObj.transform.SetParent(transform, false);
        ringObj.transform.localPosition = new Vector3(0f, -0.35f, 0f);
        ringObj.transform.localScale = new Vector3(3.4f, 2.2f, 1f);

        _groundAuraRing = ringObj.AddComponent<SpriteRenderer>();
        _groundAuraRing.sprite = GetOrCreateRingSprite();
        _groundAuraRing.color = new Color(0.95f, 0.14f, 0.45f, 0.48f);
        _groundAuraRing.sortingOrder = -2;
    }

    private void CreateOrbitOrbs()
    {
        if (_orbitOrbs.Count > 0) return;

        Sprite orbSprite = _orbitOrbSprite != null ? _orbitOrbSprite : GetOrCreateRingSprite();
        for (int i = 0; i < _orbitOrbCount; i++)
        {
            var orbObj = new GameObject($"FinalBossOrb_{i}");
            orbObj.transform.SetParent(transform, false);
            orbObj.transform.localScale = Vector3.one * 0.95f;

            var sr = orbObj.AddComponent<SpriteRenderer>();
            sr.sprite = orbSprite;
            sr.sortingOrder = 14;
            _orbitOrbs.Add(orbObj.transform);
        }
    }

    private void Update()
    {
        if (!_isFinalBoss.Value) return;

        // 撃破された瞬間に全クライアント上の残存弾・予告リングを即時消去し、クリア演出中の事故被弾を防ぐ
        if (_bossHP != null && _bossHP.IsDead)
        {
            if (!_cleanedUpOnDeath)
            {
                _cleanedUpOnDeath = true;
                if (IsServer)
                {
                    StopAllCoroutines();
                    _activeSkillCoroutine = null;
                    _isChargingNova.Value = false;
                    if (IsSpawned)
                    {
                        ClearAllActiveBossAttacksClientRpc();
                    }
                }
                CleanupActiveProjectilesAndTelegraphsLocal();
            }
            return;
        }

        bool shouldShowAura = _enemySpawnAnim == null || _enemySpawnAnim.IsBodyVisible;
        SetAuraAndOrbsVisible(shouldShowAura);

        bool isEnraged = IsEnraged();
        if (shouldShowAura)
        {
            UpdateOrbitAndAuraVisuals(isEnraged);
        }

        if (!IsServer) return;
        if (SurvivalModeManager.Instance == null || !SurvivalModeManager.Instance.IsGameActive) return;

        // 出現演出中は専用技タイマーやステージ外復帰チェックを動かさない
        bool isSpawning = (_bossState != null && _bossState.EnemyState == EnemyState.Wait)
            || (_enemySpawnAnim != null && _enemySpawnAnim.IsSpawning);
        if (isSpawning)
        {
            _offStageDuration = 0f;
            _nextSkillTime = Mathf.Max(_nextSkillTime, Time.time + 2.5f);
            return;
        }

        if (_bossState != null && _bossState.CurrentState == BossStateManagement.BossState.Drop)
        {
            _offStageDuration = 0f;
            return;
        }

        // 最終ボスがノックバック・突進等でステージ外（暗闇）へ飛んだ場合の自動安全復帰ガード
        CheckArenaBoundsAndRecoverServer();

        if (_activeSkillCoroutine == null && Time.time >= _nextSkillTime)
        {
            FinalBossSkillType nextSkill = PickNextSkill();
            _activeSkillCoroutine = StartCoroutine(ExecuteSkillRoutine(nextSkill, isEnraged));
        }
    }

    private void CheckArenaBoundsAndRecoverServer()
    {
        var survival = SurvivalModeManager.Instance;
        if (survival == null || survival.ArenaLocator == null) return;

        // ジャンプ攻撃中は空中移動なので除外
        if (_bossState != null && _bossState.CurrentState == BossStateManagement.BossState.JumpAtack)
        {
            _offStageDuration = 0f;
            return;
        }

        _offStageCheckTimer += Time.deltaTime;
        if (_offStageCheckTimer < 0.25f) return;
        float dt = _offStageCheckTimer;
        _offStageCheckTimer = 0f;

        Vector3 pos = transform.position;
        bool isInvalidPos = float.IsNaN(pos.x) || float.IsNaN(pos.y) || float.IsInfinity(pos.x) || float.IsInfinity(pos.y);
        bool isSafeFloor = !isInvalidPos && survival.ArenaLocator.IsSafeFloorPoint(pos);

        if (isSafeFloor)
        {
            _offStageDuration = 0f;
            return;
        }

        _offStageDuration += dt;
        // 座標異常は即復帰、通常ステージ外は1.0秒以上続いたら安全な床へ引き戻す
        if (isInvalidPos || _offStageDuration >= 1.0f)
        {
            _offStageDuration = 0f;
            Vector3 anchor = pos;
            if (isInvalidPos)
            {
                var nearest = FindNearestStandingPlayer(Vector3.zero);
                anchor = nearest != null ? nearest.transform.position : Vector3.zero;
            }
            Vector3 safePos = survival.ArenaLocator.ResolveNearestSafeFloorPoint(anchor, SurvivalPlayerAgent.ActiveAgents);
            var netTransform = GetComponent<Unity.Netcode.Components.NetworkTransform>();
            if (netTransform != null)
            {
                netTransform.Teleport(safePos, Quaternion.identity, ExpectedFinalBossScale);
            }
            else
            {
                transform.position = safePos;
            }

            if (TryGetComponent<Rigidbody2D>(out var rb))
            {
                rb.linearVelocity = Vector2.zero;
                rb.angularVelocity = 0f;
            }
            if (TryGetComponent<BossMachPunch>(out var machPunch))
            {
                machPunch.ResetPunchState();
            }
        }
    }

    private bool IsEnraged()
    {
        if (_bossHP == null || _bossHP.MaxHP.Value <= 1f) return false;
        return (_bossHP.EnemyHP.Value / _bossHP.MaxHP.Value) <= 0.5f;
    }

    private FinalBossSkillType PickNextSkill()
    {
        int picked = Random.Range(0, SkillTypeCount);
        if (picked == _lastSkillIndex)
        {
            picked = (picked + Random.Range(1, SkillTypeCount)) % SkillTypeCount;
        }
        _lastSkillIndex = picked;
        return (FinalBossSkillType)picked;
    }

    private void UpdateOrbitAndAuraVisuals(bool isEnraged)
    {
        bool charging = _isChargingNova.Value;
        float speedMul = charging ? 3.2f : (isEnraged ? 1.6f : 1.0f);
        _orbitAngleDeg = (_orbitAngleDeg + _orbitSpeedDeg * speedMul * Time.deltaTime) % 360f;
        float radiusMul = charging ? 0.52f : 1.0f;

        for (int i = 0; i < _orbitOrbs.Count; i++)
        {
            var orb = _orbitOrbs[i];
            if (orb == null) continue;
            float angleRad = (_orbitAngleDeg + (360f / _orbitOrbs.Count) * i) * Mathf.Deg2Rad;
            float rx = _orbitRadius * radiusMul;
            float ry = _orbitRadius * 0.68f * radiusMul;
            float bob = Mathf.Sin(Time.time * 4.2f + i) * 0.12f;
            orb.localPosition = new Vector3(Mathf.Cos(angleRad) * rx, Mathf.Sin(angleRad) * ry + bob, 0f);
            float pulseScale = (charging ? 1.25f : (isEnraged ? 1.08f : 0.95f)) + 0.12f * Mathf.Sin(Time.time * 8f + i);
            orb.localScale = Vector3.one * pulseScale;
        }

        if (_groundAuraRing != null)
        {
            float pulse = 0.36f + 0.24f * (0.5f + 0.5f * Mathf.Sin(Time.time * (charging ? 12f : (isEnraged ? 6.5f : 3.6f))));
            _groundAuraRing.color = (charging || isEnraged)
                ? new Color(1.0f, 0.10f, 0.36f, pulse + 0.18f)
                : new Color(0.86f, 0.16f, 0.54f, pulse);
            _groundAuraRing.transform.Rotate(0f, 0f, (charging ? -90f : (isEnraged ? -48f : -26f)) * Time.deltaTime);
        }
    }

    private bool CanContinueSkillServer()
    {
        if (!IsServer || _bossHP == null || _bossHP.IsDead) return false;
        if (SurvivalModeManager.Instance == null || !SurvivalModeManager.Instance.IsGameActive) return false;
        if (_bossState != null && _bossState.CurrentState == BossStateManagement.BossState.Drop) return false;
        return true;
    }

    private IEnumerator ExecuteSkillRoutine(FinalBossSkillType skill, bool isEnraged)
    {
        switch (skill)
        {
            case FinalBossSkillType.HomingBarrage:
                yield return ExecuteHomingBarrageServer(isEnraged);
                break;
            case FinalBossSkillType.ChargeNova:
                yield return ExecuteChargeNovaServer(isEnraged);
                break;
            case FinalBossSkillType.CrimsonLightning:
                yield return ExecuteCrimsonLightningServer(isEnraged);
                break;
            case FinalBossSkillType.SpiralOrbRing:
                yield return ExecuteSpiralOrbRingServer(isEnraged);
                break;
            case FinalBossSkillType.ChargedPursuitLightning:
                yield return ExecuteChargedPursuitLightningServer(isEnraged);
                break;
        }

        _isChargingNova.Value = false;
        _activeSkillCoroutine = null;
        _nextSkillTime = Time.time + (isEnraged ? _shockwaveIntervalEnraged : _shockwaveIntervalNormal);
    }

    /// <summary>
    /// 技1: ボス専用ホーミング弾（深紅オーブ）を連続発射
    /// </summary>
    private IEnumerator ExecuteHomingBarrageServer(bool isEnraged)
    {
        PlayTelegraphRingClientRpc(transform.position, 2.2f, 0.90f, isInwardCharge: true);
        yield return new WaitForSeconds(0.90f);
        if (!CanContinueSkillServer()) yield break;

        int shotCount = isEnraged ? _homingCountEnraged : _homingCountNormal;
        float speed = isEnraged ? _homingSpeed * 1.15f : _homingSpeed;

        for (int i = 0; i < shotCount; i++)
        {
            if (!CanContinueSkillServer()) yield break;

            SurvivalPlayerAgent target = FindNearestStandingPlayer(transform.position);
            Vector2 baseDir = target != null
                ? ((Vector2)(target.transform.position - transform.position)).normalized
                : Vector2.down;
            if (baseDir.sqrMagnitude < 0.001f) baseDir = Vector2.down;

            float spreadDeg = ((i % 2 == 0) ? 1f : -1f) * (18f + (i % 3) * 14f);
            Vector2 initDir = Rotate2D(baseDir, spreadDeg);
            Vector3 spawnPos = transform.position + (Vector3)(initDir * 1.15f);
            ulong targetClientId = target != null ? target.OwnerClientId : ulong.MaxValue;

            int orbId = _nextOrbId++;
            SpawnBossOrbProjectileClientRpc(
                orbId,
                spawnPos,
                initDir,
                speed,
                _homingTurnRateDeg,
                _homingLifetime,
                targetClientId,
                isHoming: true);

            // Dedicated Server (IsServer && !IsClient) では ClientRpc がローカル実行されないため、
            // 弾破壊同期（_activeOrbs 登録）用にサーバー側でも生成する
            if (!IsClient)
            {
                SpawnBossOrbProjectileLocal(
                    orbId,
                    spawnPos,
                    initDir,
                    speed,
                    _homingTurnRateDeg,
                    _homingLifetime,
                    targetClientId,
                    isHoming: true);
            }

            yield return new WaitForSeconds(_homingFireInterval);
        }
    }

    /// <summary>
    /// 技2: 溜めて周囲を大爆発させる（深紅チャージノヴァ）
    /// </summary>
    private IEnumerator ExecuteChargeNovaServer(bool isEnraged)
    {
        _isChargingNova.Value = true;
        Vector3 center = transform.position;
        float radius = isEnraged ? _shockwaveRadius * 1.18f : _shockwaveRadius;

        PlayTelegraphRingClientRpc(center, radius, _shockwaveTelegraphSeconds, isInwardCharge: true);
        yield return new WaitForSeconds(_shockwaveTelegraphSeconds);

        _isChargingNova.Value = false;
        if (!CanContinueSkillServer()) yield break;

        PlayCrimsonNovaDetonateClientRpc(center, radius);
        DamageStandingPlayersInRadiusServer(center, radius, knockbackPower: 2.5f, EnemyAttackType.BossAttack);
    }

    /// <summary>
    /// 技3: プレイヤーの足元＋周囲へ予告付き広域深紅落雷
    /// </summary>
    private IEnumerator ExecuteCrimsonLightningServer(bool isEnraged)
    {
        int waves = isEnraged ? _lightningWavesEnraged : _lightningWavesNormal;

        for (int w = 0; w < waves; w++)
        {
            if (!CanContinueSkillServer()) yield break;

            var strikePositions = new List<Vector3>(6);
            var agents = SurvivalPlayerAgent.ActiveAgents;
            for (int i = 0; i < agents.Count; i++)
            {
                var agent = agents[i];
                if (agent == null || !agent.gameObject.activeInHierarchy) continue;
                if (SurvivalModeManager.Instance.IsPlayerIncapacitated(agent.OwnerClientId)) continue;
                strikePositions.Add(agent.transform.position);
            }

            int extraStrikes = isEnraged ? 3 : 2;
            for (int e = 0; e < extraStrikes; e++)
            {
                Vector2 offset = Random.insideUnitCircle.normalized * Random.Range(2.5f, 6.2f);
                strikePositions.Add(transform.position + new Vector3(offset.x, offset.y, 0f));
            }

            Vector3[] strikeArray = strikePositions.ToArray();
            PlayTelegraphRingsBatchClientRpc(strikeArray, _lightningRadius, _lightningTelegraphSeconds);

            yield return new WaitForSeconds(_lightningTelegraphSeconds);
            if (!CanContinueSkillServer()) yield break;

            PlayCrimsonLightningStrikesBatchClientRpc(strikeArray, _lightningRadius);
            for (int i = 0; i < strikeArray.Length; i++)
            {
                DamageStandingPlayersInRadiusServer(strikeArray[i], _lightningRadius, knockbackPower: 2.15f, EnemyAttackType.Explosion);
            }

            if (w < waves - 1)
            {
                yield return new WaitForSeconds(0.45f);
            }
        }
    }

    /// <summary>
    /// 技4: 全方位オーブリング弾幕（螺旋状にボス専用オーブを一斉発射）
    /// </summary>
    private IEnumerator ExecuteSpiralOrbRingServer(bool isEnraged)
    {
        PlayTelegraphRingClientRpc(transform.position, 2.6f, 1.05f, isInwardCharge: false);
        yield return new WaitForSeconds(1.05f);
        if (!CanContinueSkillServer()) yield break;

        int ringWaves = isEnraged ? 2 : 1;
        int orbCount = isEnraged ? _spiralCountEnraged : _spiralCountNormal;
        float speed = isEnraged ? _spiralSpeed * 1.12f : _spiralSpeed;

        for (int w = 0; w < ringWaves; w++)
        {
            if (!CanContinueSkillServer()) yield break;
            float angleOffset = w * (180f / orbCount) + Random.Range(0f, 30f);
            Vector3 origin = transform.position;

            int startOrbId = _nextOrbId;
            _nextOrbId += orbCount;
            SpawnSpiralOrbRingClientRpc(startOrbId, origin, angleOffset, orbCount, speed, lifetime: 3.4f);

            // Dedicated Server (IsServer && !IsClient) でも _activeOrbs 追跡用にローカル生成する
            if (!IsClient)
            {
                SpawnSpiralOrbRingLocal(startOrbId, origin, angleOffset, orbCount, speed, lifetime: 3.4f);
            }

            if (w < ringWaves - 1)
            {
                yield return new WaitForSeconds(0.55f);
            }
        }
    }

    /// <summary>
    /// 技5: ボスが溜め状態に入り、プレイヤーの現在位置めがけて順番に5回（激昂時7回）落雷を落とす
    /// </summary>
    private IEnumerator ExecuteChargedPursuitLightningServer(bool isEnraged)
    {
        _isChargingNova.Value = true;
        PlayTelegraphRingClientRpc(transform.position, 2.8f, _pursuitChargeSeconds, isInwardCharge: true);
        yield return new WaitForSeconds(_pursuitChargeSeconds);
        if (!CanContinueSkillServer())
        {
            _isChargingNova.Value = false;
            yield break;
        }

        int strikeCount = isEnraged ? _pursuitStrikeCountEnraged : _pursuitStrikeCountNormal;

        for (int s = 0; s < strikeCount; s++)
        {
            if (!CanContinueSkillServer())
            {
                _isChargingNova.Value = false;
                yield break;
            }

            var agents = SurvivalPlayerAgent.ActiveAgents;
            var targets = new List<Vector3>(4);
            for (int i = 0; i < agents.Count; i++)
            {
                var agent = agents[i];
                if (agent == null || !agent.gameObject.activeInHierarchy) continue;
                if (SurvivalModeManager.Instance.IsPlayerIncapacitated(agent.OwnerClientId)) continue;
                targets.Add(agent.transform.position);
            }

            if (targets.Count == 0)
            {
                targets.Add(transform.position);
            }

            for (int t = 0; t < targets.Count; t++)
            {
                StartCoroutine(DelayedLightningStrikeServer(targets[t], _pursuitStrikeRadius, _pursuitTelegraphSeconds));
            }

            if (s < strikeCount - 1)
            {
                yield return new WaitForSeconds(_pursuitStrikeInterval);
            }
        }

        yield return new WaitForSeconds(_pursuitTelegraphSeconds + 0.1f);
        _isChargingNova.Value = false;
    }

    private IEnumerator DelayedLightningStrikeServer(Vector3 strikePos, float radius, float telegraphSeconds)
    {
        PlayTelegraphRingClientRpc(strikePos, radius, telegraphSeconds, isInwardCharge: false);
        yield return new WaitForSeconds(telegraphSeconds);
        if (!IsSpawned || !CanContinueSkillServer()) yield break;

        PlayCrimsonLightningStrikeClientRpc(strikePos, radius);
        DamageStandingPlayersInRadiusServer(strikePos, radius, knockbackPower: 2.15f, EnemyAttackType.Explosion);
    }

    private static SurvivalPlayerAgent FindNearestStandingPlayer(Vector3 fromPos)
    {
        var agents = SurvivalPlayerAgent.ActiveAgents;
        SurvivalPlayerAgent best = null;
        float bestDistSqr = float.MaxValue;
        var survival = SurvivalModeManager.Instance;

        for (int i = 0; i < agents.Count; i++)
        {
            var agent = agents[i];
            if (agent == null || !agent.gameObject.activeInHierarchy) continue;
            if (survival != null && survival.IsPlayerIncapacitated(agent.OwnerClientId)) continue;

            float dSqr = ((Vector2)agent.transform.position - (Vector2)fromPos).sqrMagnitude;
            if (dSqr < bestDistSqr)
            {
                bestDistSqr = dSqr;
                best = agent;
            }
        }
        return best;
    }

    private void DamageStandingPlayersInRadiusServer(Vector3 center, float radius, float knockbackPower, EnemyAttackType attackType)
    {
        var survival = SurvivalModeManager.Instance;
        if (survival == null) return;

        _hitClientIdsBuffer.Clear();

        // 1. ゼロGC物理コライダー重なり判定（赤い予告円とプレイヤーのコライダーが触れていれば確実に命中）
        int overlapCount = Physics2D.OverlapCircle(center, radius, ContactFilter2D.noFilter, s_overlapBuffer);
        for (int i = 0; i < overlapCount; i++)
        {
            var col = s_overlapBuffer[i];
            if (col == null) continue;
            var agent = col.GetComponentInParent<SurvivalPlayerAgent>();
            if (agent == null || !agent.gameObject.activeInHierarchy) continue;
            ulong cid = agent.OwnerClientId;
            if (survival.IsPlayerIncapacitated(cid) || !_hitClientIdsBuffer.Add(cid)) continue;

            ApplyExistingPlayerDamageKnockback(agent, center, knockbackPower, attackType);
        }

        // 2. ActiveAgents 基準の距離判定（コライダー中心座標も考慮して取りこぼしを防止）
        float effectiveRadius = radius + 0.45f;
        float radiusSqr = effectiveRadius * effectiveRadius;
        var agents = SurvivalPlayerAgent.ActiveAgents;
        for (int i = 0; i < agents.Count; i++)
        {
            var agent = agents[i];
            if (agent == null || !agent.gameObject.activeInHierarchy) continue;
            ulong cid = agent.OwnerClientId;
            if (survival.IsPlayerIncapacitated(cid) || _hitClientIdsBuffer.Contains(cid)) continue;

            Vector3 playerPos = ResolvePlayerCenter(agent);
            Vector3 diff = playerPos - center;
            diff.z = 0f;
            if (diff.sqrMagnitude <= radiusSqr)
            {
                _hitClientIdsBuffer.Add(cid);
                ApplyExistingPlayerDamageKnockback(agent, center, knockbackPower, attackType);
            }
        }
    }

    /// <summary>
    /// 既存の PlayerDamageKnockBack.ApplyServerExplosionHit を経由して、
    /// 通常の被弾と完全に同じノックバック・無敵時間・SE・赤ビネット・SurvivalDamageTable準拠のHPダメージを適用する。
    /// </summary>
    internal static void ApplyExistingPlayerDamageKnockback(
        SurvivalPlayerAgent agent,
        Vector3 sourcePos,
        float knockbackPower,
        EnemyAttackType attackType)
    {
        if (agent == null) return;
        Vector3 playerPos = ResolvePlayerCenter(agent);
        Vector3 kbDir = playerPos - sourcePos;
        kbDir.z = 0f;
        if (kbDir.sqrMagnitude < 0.001f)
        {
            kbDir = Random.insideUnitCircle.normalized;
            if (kbDir.sqrMagnitude < 0.001f) kbDir = Vector3.down;
        }
        else
        {
            kbDir.Normalize();
        }

        if (agent.TryGetComponent<PlayerDamageKnockBack>(out var dmgKb))
        {
            dmgKb.ApplyServerExplosionHit(kbDir, knockbackPower, attackType);
        }
    }

    internal static Vector3 ResolvePlayerCenter(SurvivalPlayerAgent agent)
    {
        if (agent == null) return Vector3.zero;
        if (agent.TryGetComponent<Collider2D>(out var col))
        {
            return col.bounds.center;
        }
        return agent.transform.position;
    }

    internal void NotifyOrbShotByClient(int orbId)
    {
        if (IsSpawned)
        {
            RequestDestroyBossOrbServerRpc(orbId);
        }
    }

    internal void UnregisterOrb(int orbId)
    {
        _activeOrbs.Remove(orbId);
    }

    private void CleanupActiveProjectilesAndTelegraphsLocal()
    {
        if (_activeOrbs.Count > 0)
        {
            var orbsSnapshot = new List<SurvivalFinalBossOrb>(_activeOrbs.Values);
            _activeOrbs.Clear();
            for (int i = 0; i < orbsSnapshot.Count; i++)
            {
                if (orbsSnapshot[i] != null)
                {
                    Destroy(orbsSnapshot[i].gameObject);
                }
            }
        }

        for (int i = _activeTelegraphs.Count - 1; i >= 0; i--)
        {
            if (_activeTelegraphs[i] != null)
            {
                Destroy(_activeTelegraphs[i]);
            }
        }
        _activeTelegraphs.Clear();
    }

    [ClientRpc]
    private void ClearAllActiveBossAttacksClientRpc()
    {
        CleanupActiveProjectilesAndTelegraphsLocal();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestDestroyBossOrbServerRpc(int orbId)
    {
        if (!_activeOrbs.TryGetValue(orbId, out var orb) || orb == null) return;
        DestroyBossOrbClientRpc(orbId);
    }

    [ClientRpc]
    private void DestroyBossOrbClientRpc(int orbId)
    {
        if (_activeOrbs.TryGetValue(orbId, out var orb) && orb != null)
        {
            _activeOrbs.Remove(orbId);
            orb.DestroySilentWithVfx();
        }
    }

    private static Vector2 Rotate2D(Vector2 v, float degrees)
    {
        float rad = degrees * Mathf.Deg2Rad;
        float c = Mathf.Cos(rad);
        float s = Mathf.Sin(rad);
        return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c).normalized;
    }

    private void PruneNullTelegraphs()
    {
        for (int i = _activeTelegraphs.Count - 1; i >= 0; i--)
        {
            if (_activeTelegraphs[i] == null)
            {
                _activeTelegraphs.RemoveAt(i);
            }
        }
    }

    [ClientRpc]
    private void PlayTelegraphRingClientRpc(Vector3 center, float radius, float duration, bool isInwardCharge)
    {
        PruneNullTelegraphs();
        var zone = SpawnTelegraphRingLocal(center, radius, duration, isInwardCharge);
        if (zone != null)
        {
            _activeTelegraphs.Add(zone);
        }
    }

    [ClientRpc]
    private void PlayTelegraphRingsBatchClientRpc(Vector3[] centers, float radius, float duration)
    {
        if (centers == null) return;
        PruneNullTelegraphs();
        for (int i = 0; i < centers.Length; i++)
        {
            var zone = SpawnTelegraphRingLocal(centers[i], radius, duration, isInwardCharge: false);
            if (zone != null)
            {
                _activeTelegraphs.Add(zone);
            }
        }
    }

    [ClientRpc]
    private void PlayCrimsonLightningStrikesBatchClientRpc(Vector3[] positions, float radius)
    {
        if (positions == null) return;
        for (int i = 0; i < positions.Length; i++)
        {
            SurvivalLightningVfx.SpawnVioletThunderPillar(positions[i], radius);
            SurvivalExplosionRingVfx.Spawn(positions[i], radius, new Color(1.0f, 0.14f, 0.42f, 0.96f));
        }
    }

    [ClientRpc]
    private void SpawnSpiralOrbRingClientRpc(int startOrbId, Vector3 origin, float angleOffset, int orbCount, float speed, float lifetime)
    {
        SpawnSpiralOrbRingLocal(startOrbId, origin, angleOffset, orbCount, speed, lifetime);
    }

    private void SpawnSpiralOrbRingLocal(int startOrbId, Vector3 origin, float angleOffset, int orbCount, float speed, float lifetime)
    {
        int safeCount = Mathf.Clamp(orbCount, 1, 32);
        for (int i = 0; i < safeCount; i++)
        {
            float rad = (angleOffset + (360f / safeCount) * i) * Mathf.Deg2Rad;
            Vector2 dir = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
            SpawnBossOrbProjectileLocal(
                startOrbId + i,
                origin + (Vector3)(dir * 0.9f),
                dir,
                speed,
                turnRateDeg: 0f,
                lifetime: lifetime,
                targetClientId: ulong.MaxValue,
                isHoming: false);
        }
    }

    [ClientRpc]
    private void PlayCrimsonNovaDetonateClientRpc(Vector3 center, float radius)
    {
        SurvivalLightningVfx.SpawnCrimsonNovaBurst(center, radius);
        SurvivalExplosionRingVfx.Spawn(center, radius * 1.08f, new Color(1.0f, 0.20f, 0.55f, 0.96f));
    }

    [ClientRpc]
    private void PlayCrimsonLightningStrikeClientRpc(Vector3 impactPos, float radius)
    {
        SurvivalLightningVfx.SpawnVioletThunderPillar(impactPos, radius);
        SurvivalExplosionRingVfx.Spawn(impactPos, radius, new Color(1.0f, 0.14f, 0.42f, 0.96f));
    }

    [ClientRpc]
    private void SpawnBossOrbProjectileClientRpc(
        int orbId,
        Vector3 spawnPos,
        Vector2 initialDir,
        float speed,
        float turnRateDeg,
        float lifetime,
        ulong targetClientId,
        bool isHoming)
    {
        SpawnBossOrbProjectileLocal(orbId, spawnPos, initialDir, speed, turnRateDeg, lifetime, targetClientId, isHoming);
    }

    private void SpawnBossOrbProjectileLocal(
        int orbId,
        Vector3 spawnPos,
        Vector2 initialDir,
        float speed,
        float turnRateDeg,
        float lifetime,
        ulong targetClientId,
        bool isHoming)
    {
        var go = new GameObject(isHoming ? "FinalBossHomingOrb" : "FinalBossSpiralOrb");
        go.transform.position = spawnPos;
        go.tag = "EnemyBullet";

        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = _orbitOrbSprite != null ? _orbitOrbSprite : GetOrCreateRingSprite();
        sr.color = isHoming ? Color.white : new Color(1.0f, 0.72f, 0.92f, 1f);
        sr.sortingOrder = 16;

        // ショットガンで撃ち落とせるように Trigger コライダーを付与
        var col = go.AddComponent<CircleCollider2D>();
        col.isTrigger = true;
        col.radius = 0.55f;

        var proj = go.AddComponent<SurvivalFinalBossOrb>();
        proj.Initialize(
            this,
            orbId,
            initialDir,
            speed,
            turnRateDeg,
            lifetime,
            targetClientId,
            isHoming,
            isServerAuthority: IsServer);
        _activeOrbs[orbId] = proj;
    }

    private static GameObject SpawnTelegraphRingLocal(Vector3 center, float radius, float duration, bool isInwardCharge)
    {
        var go = new GameObject("FinalBossTelegraphZone");
        go.transform.position = center;

        var outerSr = go.AddComponent<SpriteRenderer>();
        outerSr.sprite = GetOrCreateRingSprite();
        outerSr.sortingOrder = 12;

        var anim = go.AddComponent<TelegraphRingFade>();
        anim.Init(outerSr, GetOrCreateFilledDiscSprite(), radius * 2f, duration, isInwardCharge);
        return go;
    }

    private sealed class TelegraphRingFade : MonoBehaviour
    {
        private SpriteRenderer _outerRingSr;
        private SpriteRenderer _baseFillSr;
        private Transform _progressFillTransform;
        private SpriteRenderer _progressFillSr;
        private Transform _innerChargeRing;
        private SpriteRenderer _innerChargeSr;
        private float _targetDiameter;
        private float _duration;
        private float _elapsed;
        private bool _isInwardCharge;

        public void Init(SpriteRenderer outerRingSr, Sprite filledDiscSprite, float targetDiameter, float duration, bool isInwardCharge)
        {
            _outerRingSr = outerRingSr;
            _targetDiameter = Mathf.Max(0.5f, targetDiameter);
            _duration = Mathf.Max(0.15f, duration);
            _isInwardCharge = isInwardCharge;
            transform.localScale = new Vector3(_targetDiameter, _targetDiameter, 1f);

            var baseFillObj = new GameObject("DangerZoneBaseFill");
            baseFillObj.transform.SetParent(transform, false);
            _baseFillSr = baseFillObj.AddComponent<SpriteRenderer>();
            _baseFillSr.sprite = filledDiscSprite;
            _baseFillSr.sortingOrder = 10;

            var progressObj = new GameObject("DangerZoneProgressFill");
            progressObj.transform.SetParent(transform, false);
            _progressFillTransform = progressObj.transform;
            _progressFillTransform.localScale = Vector3.zero;
            _progressFillSr = progressObj.AddComponent<SpriteRenderer>();
            _progressFillSr.sprite = filledDiscSprite;
            _progressFillSr.sortingOrder = 11;

            if (_isInwardCharge)
            {
                var innerObj = new GameObject("ChargeInnerRing");
                innerObj.transform.SetParent(transform, false);
                _innerChargeRing = innerObj.transform;
                _innerChargeSr = innerObj.AddComponent<SpriteRenderer>();
                _innerChargeSr.sprite = outerRingSr.sprite;
                _innerChargeSr.sortingOrder = 13;
            }
        }

        private void Update()
        {
            _elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(_elapsed / _duration);
            float urgentFlash = t > 0.72f ? (0.65f + 0.35f * Mathf.Sin(t * Mathf.PI * 12f)) : 1f;

            if (_baseFillSr != null)
            {
                _baseFillSr.color = new Color(0.52f, 0.04f, 0.18f, Mathf.Lerp(0.32f, 0.48f, t));
            }
            if (_progressFillTransform != null && _progressFillSr != null)
            {
                float fillScale = Mathf.Lerp(0.08f, 1.0f, t);
                _progressFillTransform.localScale = new Vector3(fillScale, fillScale, 1f);
                _progressFillSr.color = new Color(1.0f, 0.16f, 0.36f, Mathf.Lerp(0.22f, 0.56f, t) * urgentFlash);
            }
            if (_outerRingSr != null)
            {
                _outerRingSr.color = new Color(1.0f, 0.28f, 0.48f, Mathf.Lerp(0.70f, 1.0f, t) * urgentFlash);
            }
            if (_innerChargeRing != null && _innerChargeSr != null)
            {
                float scale = Mathf.Lerp(1.0f, 0.12f, t);
                _innerChargeRing.localScale = new Vector3(scale, scale, 1f);
                _innerChargeSr.color = new Color(1.0f, 0.58f, 0.88f, Mathf.Lerp(0.35f, 0.95f, t));
            }

            if (_elapsed >= _duration)
            {
                Destroy(gameObject);
            }
        }
    }

    private static Sprite GetOrCreateFilledDiscSprite()
    {
        if (s_filledDiscSprite != null) return s_filledDiscSprite;

        const int size = 64;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp,
        };
        float half = size * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f - half) / half;
                float dy = (y + 0.5f - half) / half;
                float dist = Mathf.Sqrt(dx * dx + dy * dy);
                float alpha = dist <= 0.96f ? 1f : 0f;
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
            }
        }
        tex.Apply();
        s_filledDiscSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size);
        return s_filledDiscSprite;
    }

    private static Sprite GetOrCreateRingSprite()
    {
        if (s_groundRingSprite != null) return s_groundRingSprite;

        const int size = 64;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp,
        };
        float half = size * 0.5f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f - half) / half;
                float dy = (y + 0.5f - half) / half;
                float dist = Mathf.Sqrt(dx * dx + dy * dy);
                float alpha = 0f;
                if (dist <= 1f && dist >= 0.84f)
                {
                    alpha = 0.95f;
                }
                else if (dist < 0.84f && dist >= 0.72f)
                {
                    alpha = 0.25f;
                }
                tex.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
            }
        }
        tex.Apply();
        s_groundRingSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size);
        return s_groundRingSprite;
    }
}

/// <summary>
/// 最終ボス専用のホーミング弾／螺旋オーブ弾（ゼロGC当たり判定＋既存ノックバック被弾経路＋ショットガン破壊に対応）。
/// </summary>
public class SurvivalFinalBossOrb : MonoBehaviour
{
    private static readonly Collider2D[] s_orbOverlapBuffer = new Collider2D[12];

    private SurvivalFinalBossController _owner;
    private int _orbId;
    private Vector2 _dir;
    private float _speed;
    private float _turnRateDeg;
    private float _lifetime;
    private float _elapsed;
    private ulong _targetClientId;
    private bool _isHoming;
    private bool _isServerAuthority;
    private Transform _targetTransform;
    private bool _destroyed;
    private const float HitRadius = 1.0f;

    public void Initialize(
        SurvivalFinalBossController owner,
        int orbId,
        Vector2 dir,
        float speed,
        float turnRateDeg,
        float lifetime,
        ulong targetClientId,
        bool isHoming,
        bool isServerAuthority)
    {
        _owner = owner;
        _orbId = orbId;
        _dir = dir.sqrMagnitude > 0.001f ? dir.normalized : Vector2.down;
        _speed = Mathf.Max(1f, speed);
        _turnRateDeg = turnRateDeg;
        _lifetime = Mathf.Max(0.4f, lifetime);
        _targetClientId = targetClientId;
        _isHoming = isHoming;
        _isServerAuthority = isServerAuthority;

        transform.localScale = Vector3.one * (_isHoming ? 1.15f : 0.92f);
        ResolveTargetTransform();
    }

    public void DestroyByPlayerShot()
    {
        if (_destroyed) return;
        _destroyed = true;
        SurvivalExplosionRingVfx.Spawn(transform.position, 0.9f, new Color(1.0f, 0.65f, 0.95f, 0.95f));
        _owner?.NotifyOrbShotByClient(_orbId);
        _owner?.UnregisterOrb(_orbId);
        Destroy(gameObject);
    }

    internal void DestroySilentWithVfx()
    {
        if (_destroyed) return;
        _destroyed = true;
        SurvivalExplosionRingVfx.Spawn(transform.position, 0.85f, new Color(1.0f, 0.55f, 0.88f, 0.9f));
        Destroy(gameObject);
    }

    private void OnDestroy()
    {
        _owner?.UnregisterOrb(_orbId);
    }

    private void ResolveTargetTransform()
    {
        if (!_isHoming || _targetClientId == ulong.MaxValue) return;
        var agents = SurvivalPlayerAgent.ActiveAgents;
        for (int i = 0; i < agents.Count; i++)
        {
            if (agents[i] != null && agents[i].OwnerClientId == _targetClientId)
            {
                _targetTransform = agents[i].transform;
                return;
            }
        }
    }

    private void Update()
    {
        if (_destroyed) return;

        float dt = Time.deltaTime;
        _elapsed += dt;
        if (_elapsed >= _lifetime)
        {
            _destroyed = true;
            Destroy(gameObject);
            return;
        }

        if (_isHoming && _elapsed < _lifetime * 0.72f)
        {
            if (_targetTransform == null) ResolveTargetTransform();
            if (_targetTransform != null)
            {
                Vector2 toTarget = (Vector2)_targetTransform.position - (Vector2)transform.position;
                if (toTarget.sqrMagnitude > 0.04f)
                {
                    float currentAngle = Mathf.Atan2(_dir.y, _dir.x) * Mathf.Rad2Deg;
                    float targetAngle = Mathf.Atan2(toTarget.y, toTarget.x) * Mathf.Rad2Deg;
                    float nextAngle = Mathf.MoveTowardsAngle(currentAngle, targetAngle, _turnRateDeg * dt);
                    float rad = nextAngle * Mathf.Deg2Rad;
                    _dir = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
                }
            }
        }

        Vector3 nextPos = transform.position + (Vector3)(_dir * (_speed * dt));
        transform.position = nextPos;
        transform.Rotate(0f, 0f, (_isHoming ? 260f : 180f) * dt);

        float pulse = (_isHoming ? 1.12f : 0.92f) + 0.12f * Mathf.Sin(_elapsed * 14f);
        transform.localScale = Vector3.one * pulse;

        // ゼロGC壁＆コライダー接触判定
        int overlapCount = Physics2D.OverlapCircle(nextPos, 0.52f, ContactFilter2D.noFilter, s_orbOverlapBuffer);
        var survival = SurvivalModeManager.Instance;
        for (int i = 0; i < overlapCount; i++)
        {
            var col = s_orbOverlapBuffer[i];
            if (col == null) continue;
            if (!col.isTrigger && col.CompareTag("Wall"))
            {
                _destroyed = true;
                SurvivalExplosionRingVfx.Spawn(nextPos, 0.75f, new Color(1.0f, 0.22f, 0.56f, 0.85f));
                Destroy(gameObject);
                return;
            }

            var hitAgent = col.GetComponentInParent<SurvivalPlayerAgent>();
            if (hitAgent != null && hitAgent.gameObject.activeInHierarchy &&
                (survival == null || !survival.IsPlayerIncapacitated(hitAgent.OwnerClientId)))
            {
                TriggerPlayerHit(hitAgent, nextPos);
                return;
            }
        }

        // 距離フォールバック判定（コライダー中心座標を使用）
        var agents = SurvivalPlayerAgent.ActiveAgents;
        const float hitRadiusSqr = HitRadius * HitRadius;
        for (int i = 0; i < agents.Count; i++)
        {
            var agent = agents[i];
            if (agent == null || !agent.gameObject.activeInHierarchy) continue;
            if (survival != null && survival.IsPlayerIncapacitated(agent.OwnerClientId)) continue;

            Vector3 diff = SurvivalFinalBossController.ResolvePlayerCenter(agent) - nextPos;
            diff.z = 0f;
            if (diff.sqrMagnitude <= hitRadiusSqr)
            {
                TriggerPlayerHit(agent, nextPos);
                return;
            }
        }
    }

    private void TriggerPlayerHit(SurvivalPlayerAgent agent, Vector3 hitPos)
    {
        if (_destroyed) return;
        _destroyed = true;

        // 各プレイヤーの Owner（ローカル端末）側で自機への命中時に被弾・ダメージ報告を適用する
        // （Dedicated Server では ClientRpc がサーバー自身で実行されないため、従来の _isServerAuthority 限定だと
        //   オーブ弾が誰にもダメージを与えられなかった問題を解消し、見た目とのズレも防ぐ）
        if (agent != null && agent.IsLocalPlayer)
        {
            Vector3 kbSource = hitPos - (Vector3)(_dir * 0.6f);
            SurvivalFinalBossController.ApplyExistingPlayerDamageKnockback(
                agent,
                kbSource,
                knockbackPower: 2.0f,
                EnemyAttackType.EnemyBullet);
        }

        SurvivalExplosionRingVfx.Spawn(hitPos, 0.95f, new Color(1.0f, 0.16f, 0.44f, 0.95f));
        Destroy(gameObject);
    }
}
