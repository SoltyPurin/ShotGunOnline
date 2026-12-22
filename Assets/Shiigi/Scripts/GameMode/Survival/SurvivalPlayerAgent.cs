using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// サバイバルモード中に各プレイヤーオブジェクトへ動的にアタッチされ、
/// ダウン/死亡/蘇生の見た目・操作ロック、移動/チャージ強化倍率の反映を担当するコンポーネント。
/// PlayerDamageKnockBack からサバイバル固有ロジックを完全に分離するための橋渡し役。
/// </summary>
public class SurvivalPlayerAgent : MonoBehaviour
{
    private static readonly Color DownedTint = new Color(0.92f, 0.72f, 0.70f, 0.90f);
    private static readonly Color DeadTint = new Color(0.42f, 0.42f, 0.42f, 0.55f);

    private static readonly List<SurvivalPlayerAgent> s_activeAgents = new List<SurvivalPlayerAgent>();
    public static IReadOnlyList<SurvivalPlayerAgent> ActiveAgents => s_activeAgents;
    public static event Action OnActiveAgentsChanged;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        s_activeAgents.Clear();
        OnActiveAgentsChanged = null;
    }

    private NetworkObject _networkObject;
    private PlayerMove _playerMove;
    private InputPlayerShot _inputPlayerShot;
    private PlayerDamageKnockBack _knockBack;
    private PlayerAnimation _playerAnimation;
    private ShotGunDirection _shotGunDirection;
    private SpriteDirection _spriteDirection;
    private ShootShape _shootShape;
    private ShootRange _shootRange;
    private ChargeGageUI _chargeGageUI;
    private int _originalLayer;

    private bool _appliedDead;
    private bool _appliedDowned;

    private bool _downFacingLeft;
    private bool _downFacingBack;
    private Vector3 _lastWorldPos;
    private bool _hasLastWorldPos;

    public ulong OwnerClientId => _networkObject != null ? _networkObject.OwnerClientId : 0UL;
    public bool IsSpawned => _networkObject != null && _networkObject.IsSpawned;
    public bool IsLocalPlayer => _networkObject == null || !_networkObject.IsSpawned || _networkObject.IsOwner;
    public PlayerMove PlayerMove => _playerMove;

    public string DisplayName
    {
        get
        {
            if (_playerMove != null && !string.IsNullOrEmpty(_playerMove.PlayerName))
            {
                return _playerMove.PlayerName;
            }
            return $"Player {OwnerClientId + 1}";
        }
    }

    public SurvivalPlayerState State =>
        SurvivalModeManager.Instance != null
            ? SurvivalModeManager.Instance.GetPlayerState(OwnerClientId)
            : null;

    public static SurvivalPlayerAgent EnsureAttached(GameObject playerObject)
    {
        if (playerObject == null) return null;
        if (!playerObject.TryGetComponent<SurvivalPlayerAgent>(out var agent))
        {
            agent = playerObject.AddComponent<SurvivalPlayerAgent>();
        }
        return agent;
    }

    public static SurvivalPlayerAgent FindByClientId(ulong clientId)
    {
        for (int i = 0; i < s_activeAgents.Count; i++)
        {
            var agent = s_activeAgents[i];
            if (agent != null && agent.OwnerClientId == clientId)
            {
                return agent;
            }
        }
        return null;
    }

    public static SurvivalPlayerAgent FindLocalAgent()
    {
        for (int i = 0; i < s_activeAgents.Count; i++)
        {
            var agent = s_activeAgents[i];
            if (agent != null && agent.IsLocalPlayer)
            {
                return agent;
            }
        }
        return null;
    }

    /// <summary>
    /// サバイバルモードで指定プレイヤーがダウン中または死亡中（ターゲット対象外）かを返す。
    /// 通常モードでは常に false を返す。
    /// </summary>
    public static bool IsIncapacitated(GameObject playerObject)
    {
        if (SurvivalModeManager.Instance == null || playerObject == null) return false;
        if (playerObject.TryGetComponent<SurvivalPlayerAgent>(out var agent))
        {
            var state = agent.State;
            return state != null && state.IsIncapacitated;
        }
        return false;
    }

    /// <summary>
    /// プレイヤーが完全に死んだかどうかだけ返す、ダウンは返さない
    /// </summary>
    /// <param name="playerObject">死亡確認したいプレイヤー</param>
    /// <returns>死んでたらtrueが返る</returns>
    public static bool IsPlayerDead(GameObject playerObject)
    {
        if (SurvivalModeManager.Instance == null || playerObject == null) return false;
        if (playerObject.TryGetComponent<SurvivalPlayerAgent>(out var agent))
        {
            return agent._appliedDead;
        }
        return false;
    }

    private void Awake()
    {
        CacheComponents();
    }

    private void OnEnable()
    {
        CacheComponents();
        if (!s_activeAgents.Contains(this))
        {
            s_activeAgents.Add(this);
            OnActiveAgentsChanged?.Invoke();
        }
    }

    private void OnDisable()
    {
        bool transitioning = SceneTransitionManager.IsSceneTransitioning;
        if (!transitioning)
        {
            _spriteDirection?.ResetDownFacingOverride();
            _shootShape?.SetHidden(false);
            _chargeGageUI?.SetHidden(false);
        }

        if (s_activeAgents.Remove(this) && !transitioning)
        {
            OnActiveAgentsChanged?.Invoke();
        }
    }

    private void OnDestroy()
    {
        if (s_activeAgents.Remove(this) && !SceneTransitionManager.IsSceneTransitioning)
        {
            OnActiveAgentsChanged?.Invoke();
        }
    }

    private void CacheComponents()
    {
        if (_networkObject == null) _networkObject = GetComponent<NetworkObject>();
        if (_playerMove == null) _playerMove = GetComponent<PlayerMove>();
        if (_inputPlayerShot == null) _inputPlayerShot = GetComponent<InputPlayerShot>();
        if (_knockBack == null) _knockBack = GetComponent<PlayerDamageKnockBack>();
        if (_playerAnimation == null) _playerAnimation = GetComponentInChildren<PlayerAnimation>(true);
        if (_shotGunDirection == null) _shotGunDirection = GetComponentInChildren<ShotGunDirection>(true);
        if (_spriteDirection == null) _spriteDirection = GetComponentInChildren<SpriteDirection>(true);
        if (_shootShape == null) _shootShape = GetComponentInChildren<ShootShape>(true);
        if (_shootRange == null) _shootRange = GetComponentInChildren<ShootRange>(true);
        if (_chargeGageUI == null) _chargeGageUI = GetComponentInChildren<ChargeGageUI>(true);
        if (_originalLayer == 0) _originalLayer = gameObject.layer;
    }

    private void Update()
    {
        if (!_appliedDowned && !_appliedDead)
        {
            _lastWorldPos = transform.position;
            _hasLastWorldPos = true;
            return;
        }

        if (_spriteDirection == null) return;

        // 完全死亡時（復活不可）はうつ伏せダウンモーションのまま静止
        if (_appliedDead)
        {
            _spriteDirection.SetDownFacingOverride(true, _downFacingLeft, showBack: false);
            _lastWorldPos = transform.position;
            _hasLastWorldPos = true;
            return;
        }

        UpdateKneelDownMotion(Time.deltaTime);
    }

    private void UpdateKneelDownMotion(float dt)
    {
        Vector3 currentPos = transform.position;
        Vector2 worldVelocity = Vector2.zero;
        if (_hasLastWorldPos && dt > 0.0001f)
        {
            Vector3 diff = currentPos - _lastWorldPos;
            worldVelocity = new Vector2(diff.x / dt, diff.y / dt);
        }
        _lastWorldPos = currentPos;
        _hasLastWorldPos = true;

        float inputStrength = 0f;
        Vector2 moveIntent = Vector2.zero;

        if (_playerMove != null)
        {
            inputStrength = Mathf.Clamp01(_playerMove.CurrentAnimSpeed);
            if (_playerMove.IsLocalControl)
            {
                moveIntent = _playerMove.CurrentMoveDirection;
            }
        }

        if (moveIntent.sqrMagnitude <= 0.0025f && worldVelocity.sqrMagnitude > 0.0225f)
        {
            moveIntent = worldVelocity;
        }

        if (inputStrength <= 0.02f && worldVelocity.sqrMagnitude > 0.04f)
        {
            inputStrength = Mathf.Clamp01(worldVelocity.magnitude / 2.8f);
        }

        if (moveIntent.x < -0.05f)
        {
            _downFacingLeft = true;
        }
        else if (moveIntent.x > 0.05f)
        {
            _downFacingLeft = false;
        }

        if (moveIntent.y > 0.15f)
        {
            _downFacingBack = true;
        }
        else if (moveIntent.y < -0.15f)
        {
            _downFacingBack = false;
        }

        float kneelAnimSpeed = inputStrength > 0.05f
            ? Mathf.Lerp(0.75f, 1.15f, Mathf.Clamp01(inputStrength))
            : 0f;

        _playerAnimation?.SetKneelMoveSpeed(kneelAnimSpeed);
        _spriteDirection.SetDownFacingOverride(true, _downFacingLeft, showBack: _downFacingBack);
    }

    /// <summary>
    /// 最新の SurvivalPlayerState を見た目・操作制限・強化倍率へ反映する。
    /// </summary>
    public void ApplyState(SurvivalPlayerState state)
    {
        if (state == null) return;
        CacheComponents();

        _playerMove?.SetSurvivalMoveSpeedMultiplier(state.EffectiveMoveSpeedMultiplier);
        _inputPlayerShot?.SetSurvivalChargeSpeedMultiplier(state.EffectiveChargeSpeedMultiplier);
        _inputPlayerShot?.SetSurvivalShotVisualModifiers(state.Upgrades.PelletBonus, state.Upgrades.ShotSpreadMultiplier);
        _inputPlayerShot?.SetSurvivalSpecialModes(
            state.Upgrades.HasTwoStageUltCharge,
            state.Upgrades.HasSmgMode,
            state.Upgrades.HasAutoCharge);
        _shotGunDirection?.SetSurvivalGunScale(state.Upgrades.GunScaleMultiplier);
        _shootRange?.SetSurvivalShotModifiers(state.Upgrades.ShotSpreadMultiplier, state.Upgrades.ShotRangeMultiplier);

        if (state.IsDead)
        {
            ApplyDeadVisualAndLock();
        }
        else if (state.IsDowned)
        {
            ApplyDownedVisualAndLock();
        }
        else
        {
            RestoreAliveVisualAndControl();
        }
    }

    public void OnRevivedEffect(float invincibilitySeconds = 2.0f)
    {
        RestoreAliveVisualAndControl();
        _knockBack?.GrantTemporaryInvincibility(invincibilitySeconds);
    }

    private void ApplyDownedVisualAndLock()
    {
        if (_appliedDowned && !_appliedDead) return;
        _appliedDowned = true;
        _appliedDead = false;

        if (_spriteDirection != null)
        {
            _downFacingLeft = _spriteDirection.IsFacingLeft;
            _downFacingBack = !_spriteDirection.IsFront;
        }
        _lastWorldPos = transform.position;
        _hasLastWorldPos = true;

        _knockBack?.ResetKnockbackState();
        _playerMove?.SetSurvivalDowned(true);
        _inputPlayerShot?.SetSurvivalDowned(true);
        _playerAnimation?.SetKneelDown(true, 0f);
        _shotGunDirection?.SetShotGunVisible(false);
        _shootShape?.SetHidden(true);
        _chargeGageUI?.SetHidden(true);
        _spriteDirection?.SetDownFacingOverride(true, _downFacingLeft, showBack: _downFacingBack);
        _knockBack?.SetSpriteTint(DownedTint);
    }

    private void ApplyDeadVisualAndLock()
    {
        if (_appliedDead) return;
        if (!_appliedDowned && _spriteDirection != null)
        {
            _downFacingLeft = _spriteDirection.IsFacingLeft;
        }
        _appliedDead = true;
        _appliedDowned = false;
        _downFacingBack = false;

        _knockBack?.ResetKnockbackState();
        _playerMove?.SetSurvivalDowned(false);
        _playerMove?.DeathMethod();

        if (_inputPlayerShot != null)
        {
            _inputPlayerShot.SetSurvivalDowned(false);
            _inputPlayerShot.CancelCharge();
            _inputPlayerShot.DeathMethod();
        }

        _playerAnimation?.SetDown(true);
        _shotGunDirection?.SetShotGunVisible(false);
        _shootShape?.SetHidden(true);
        _chargeGageUI?.SetHidden(true);
        _spriteDirection?.SetDownFacingOverride(true, _downFacingLeft, showBack: false);
        _knockBack?.SetColliderEnabled(false);
        _knockBack?.SetSpriteTint(DeadTint);
    }

    private void RestoreAliveVisualAndControl()
    {
        if (!_appliedDead && !_appliedDowned) return;
        _appliedDead = false;
        _appliedDowned = false;
        _downFacingBack = false;

        _knockBack?.ResetKnockbackState();
        _playerMove?.SetSurvivalDowned(false);
        _playerMove?.ReviveMethod();
        _inputPlayerShot?.SetSurvivalDowned(false);
        _inputPlayerShot?.ReviveMethod();

        _spriteDirection?.ResetDownFacingOverride();
        _playerAnimation?.SetKneelDown(false, 0f);
        _playerAnimation?.SetDown(false);
        _shotGunDirection?.SetShotGunVisible(true);
        _shootShape?.SetHidden(false);
        _chargeGageUI?.SetHidden(false);
        _knockBack?.SetColliderEnabled(true);
        if (_originalLayer > 0)
        {
            gameObject.layer = _originalLayer;
        }
        _knockBack?.SetSpriteTint(Color.white);
    }
}
