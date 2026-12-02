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
    private static readonly Color DownedTint = new Color(0.88f, 0.45f, 0.40f, 0.78f);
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
    private int _originalLayer;

    private bool _appliedDead;
    private bool _appliedDowned;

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
        if (s_activeAgents.Remove(this))
        {
            OnActiveAgentsChanged?.Invoke();
        }
    }

    private void OnDestroy()
    {
        if (s_activeAgents.Remove(this))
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
        if (_originalLayer == 0) _originalLayer = gameObject.layer;
    }

    /// <summary>
    /// 最新の SurvivalPlayerState を見た目・操作制限・強化倍率へ反映する。
    /// </summary>
    public void ApplyState(SurvivalPlayerState state)
    {
        if (state == null) return;
        CacheComponents();

        _playerMove?.SetSurvivalMoveSpeedMultiplier(state.Upgrades.MoveSpeedMultiplier);
        _inputPlayerShot?.SetSurvivalChargeSpeedMultiplier(state.Upgrades.ChargeSpeedMultiplier);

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

        _knockBack?.ResetKnockbackState();
        _playerMove?.SetSurvivalDowned(true);
        _inputPlayerShot?.SetSurvivalDowned(true);
        _knockBack?.SetSpriteTint(DownedTint);
    }

    private void ApplyDeadVisualAndLock()
    {
        if (_appliedDead) return;
        _appliedDead = true;
        _appliedDowned = false;

        _knockBack?.ResetKnockbackState();
        _playerMove?.SetSurvivalDowned(false);
        _playerMove?.DeathMethod();

        if (_inputPlayerShot != null)
        {
            _inputPlayerShot.SetSurvivalDowned(false);
            _inputPlayerShot.CancelCharge();
            _inputPlayerShot.DeathMethod();
        }

        _knockBack?.SetColliderEnabled(false);
        _knockBack?.SetSpriteTint(DeadTint);
    }

    private void RestoreAliveVisualAndControl()
    {
        if (!_appliedDead && !_appliedDowned) return;
        _appliedDead = false;
        _appliedDowned = false;

        _knockBack?.ResetKnockbackState();
        _playerMove?.SetSurvivalDowned(false);
        _playerMove?.ReviveMethod();
        _inputPlayerShot?.SetSurvivalDowned(false);
        _inputPlayerShot?.ReviveMethod();

        _knockBack?.SetColliderEnabled(true);
        if (_originalLayer > 0)
        {
            gameObject.layer = _originalLayer;
        }
        _knockBack?.SetSpriteTint(Color.white);
    }
}
