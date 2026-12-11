using Unity.Netcode;
using UnityEngine;

/// <summary>
/// ボスのジャンプ攻撃を管理するメソッド
/// </summary>
public class BossJumpAtack : BossColliderTriggerSW
{
    #region[変数名]
    //---GameObject,Script,Animator等---------------------------------
    [SerializeField, Header("衝撃波のオブジェクト")]
    protected GameObject _shockWave;
    [SerializeField, Header("穴あけ")]
    protected GameObject _shockHole;
    [SerializeField, Header("土煙")]
    protected GameObject _dustFromJumpAttack;
    [SerializeField]
    private GameObject _jumpAtackArea = default;
    [SerializeField]
    private BossStateManagement _stateManagement = default;
    private GameObject _mainCamera = default;
    private BossJumpAtackShake _mainCameraShake = default;

    protected float[] _shockLangeList = { 0, 45, 90, 135, 180, -45, -90, -135 };
    protected Vector2 _jumpAtackWaveDirection;

    // 追従補間パラメータ（サーバー・クライアント共通）
    private const float JUMP_TRACKING_EXP_RATE = 5.26f;
    private const float JUMP_MAX_DISTANCE = 15.0f;
    private const float CLIENT_LAND_MAX_DEVIATION = 12.0f;

    // サーバー側：現在のジャンプ攻撃のターゲット情報
    private ulong _serverJumpTargetClientId = ulong.MaxValue;
    private bool _serverHasJumpTarget = false;
    private bool _serverAcceptedClientLandPos = false;

    // クライアント側：ホストと同等の精度で回避・判定するためのローカル追従＆着地位置ロック
    private bool _isLocalJumpTracking = false;
    private bool _isTargetOwnerLocal = false;
    private bool _hasLockedLandPos = false;
    private Transform _localJumpTarget = default;
    private Vector3 _localJumpPos = default;

    #endregion

    private void Start()
    {
        _mainCamera = GameObject.FindGameObjectWithTag("MainCamera");
        if (_mainCamera != null)
        {
            _mainCameraShake = _mainCamera.GetComponent<BossJumpAtackShake>();
        }
        if (_stateManagement == null)
        {
            _stateManagement = GetComponent<BossStateManagement>();
        }
    }

    private void FixedUpdate()
    {
        // クライアント側でジャンプ追従・着地ロック中の場合、物理更新タイミングで位置を適用
        if (IsServer) return;

        if (_isLocalJumpTracking && _localJumpTarget != null)
        {
            _localJumpPos = ComputeNextJumpPosition(_localJumpPos, _localJumpTarget.position);
            transform.position = _localJumpPos;
        }
        else if (_hasLockedLandPos)
        {
            transform.position = _localJumpPos;
        }
    }

    private void LateUpdate()
    {
        // NetworkTransformによるUpdate内の補間上書きを打ち消し、見た目とコライダー位置を一致させる
        if (IsServer) return;

        if (_isLocalJumpTracking || _hasLockedLandPos)
        {
            transform.position = _localJumpPos;
        }
    }

    // 影＆着地判定（LocalPosition.y = -1.5）がプレイヤー足元を正確に追うためのY補正
    private const float SHADOW_LAND_OFFSET_Y = 1.5f;

    private Vector3 ComputeNextJumpPosition(Vector3 currentPos, Vector3 targetWorldPos)
    {
        Vector3 targetPosition = new Vector3(
            targetWorldPos.x,
            targetWorldPos.y + SHADOW_LAND_OFFSET_Y,
            currentPos.z);

        // フレームレート/fixedDeltaTimeに依存しない減衰補間
        float t = 1f - Mathf.Exp(-JUMP_TRACKING_EXP_RATE * Time.fixedDeltaTime);
        Vector3 newPos = Vector3.Lerp(currentPos, targetPosition, t);

        // プレイヤーからの距離を制限
        Vector3 offset = newPos - targetPosition;
        offset = Vector3.ClampMagnitude(offset, JUMP_MAX_DISTANCE);

        return targetPosition + offset;
    }

    public void JumpAtackToPlayer()
    {
        if (_bossCollider != null)
        {
            _bossCollider.isTrigger = true;
        }
    }

    // 着地時のエフェクト再生（全クライアントへ通知、確定着地座標を同期）
    [ClientRpc]
    public void JumpLandClientRpc(Vector2 landPosition)
    {
        // クライアント側では確定着地座標でロックし、NetworkTransformの補間ズレによる判定引きずりを防ぐ
        if (!IsServer)
        {
            _isLocalJumpTracking = false;
            // 自機がターゲットだった場合はローカルで確定した着地座標を維持し、ホストと同等の精度を保つ
            if (!_isTargetOwnerLocal || !_hasLockedLandPos)
            {
                _localJumpPos = new Vector3(landPosition.x, landPosition.y, transform.position.z);
            }
            _hasLockedLandPos = true;
            transform.position = _localJumpPos;
        }

        if (_mainCameraShake != null)
        {
            _mainCameraShake.Shake();
        }
        if (_jumpAtackArea != null) _jumpAtackArea.SetActive(true);
        if (_dustFromJumpAttack != null) _dustFromJumpAttack.SetActive(true);

        Vector3 shockHolePos = new Vector3(transform.position.x, transform.position.y - 2, 0);
        if (_shockHole != null)
        {
            Instantiate(_shockHole, shockHolePos, Quaternion.identity);
        }

        if (IsServer && _stateManagement != null && _stateManagement._changed)
        {
            for (int i = 0; i < _shockLangeList.Length; i++)
            {
                if (_stateManagement.Player == null) break;
                _jumpAtackWaveDirection = (_stateManagement.Player.transform.position - transform.position).normalized;
                Vector2 rotatedDir = Quaternion.AngleAxis(_shockLangeList[i], Vector3.forward) * _jumpAtackWaveDirection;
                EnemyShotBullet shotBullet = Instantiate(_shockWave, transform.position, Quaternion.identity).GetComponent<EnemyShotBullet>();
                NetworkObject nBullet = shotBullet.GetComponent<NetworkObject>();
                shotBullet.transform.localScale = new Vector3(3, 3, 1);
                nBullet.Spawn();
                shotBullet.DirectionSetting(this.gameObject, rotatedDir);
            }
        }
        // 着地衝撃フレーム中は _bossCollider を isTrigger のまま維持し、
        // 影と一致させた _jumpAtackArea のみで着地判定を行う（JumpAttackEnd で復帰する）
    }

    public void JumpAttackEnd()
    {
        if (_jumpAtackArea != null) _jumpAtackArea.SetActive(false);
        if (_bossCollider != null) _bossCollider.isTrigger = false;
        ClearLocalJumpState();

        if (_stateManagement != null && _stateManagement.IsServer)
        {
            _serverHasJumpTarget = false;
            _serverAcceptedClientLandPos = false;
            _stateManagement._currentState = BossStateManagement.BossState.Cooldown;
            if (IsSpawned)
            {
                JumpAttackEndClientRpc();
            }
        }
    }

    [ClientRpc]
    private void JumpAttackEndClientRpc()
    {
        if (IsServer) return;
        if (_jumpAtackArea != null) _jumpAtackArea.SetActive(false);
        if (_bossCollider != null) _bossCollider.isTrigger = false;
        ClearLocalJumpState();
    }

    public void ResetJumpAttackState()
    {
        if (_jumpAtackArea != null) _jumpAtackArea.SetActive(false);
        if (_bossCollider != null) _bossCollider.isTrigger = false;
        ClearLocalJumpState();

        if (IsServer)
        {
            _serverHasJumpTarget = false;
            _serverAcceptedClientLandPos = false;
            if (IsSpawned)
            {
                ResetJumpAttackClientRpc();
            }
        }
    }

    [ClientRpc]
    private void ResetJumpAttackClientRpc()
    {
        if (IsServer) return;
        if (_jumpAtackArea != null) _jumpAtackArea.SetActive(false);
        if (_bossCollider != null) _bossCollider.isTrigger = false;
        ClearLocalJumpState();
    }

    private void ClearLocalJumpState()
    {
        _isLocalJumpTracking = false;
        _isTargetOwnerLocal = false;
        _hasLockedLandPos = false;
        _localJumpTarget = null;
    }

    /// <summary>
    /// プレイヤーの位置へジャンプ移動（※サーバー側のみ実行し、クライアントはターゲット本人ならローカル追従する）
    /// </summary>
    public void MoveToJumpAtackPosition()
    {
        // クライアント側では位置を直接書き換えない（クライアントのローカル追従はFixedUpdate/LateUpdateで管理）
        if (_stateManagement != null && !_stateManagement.IsServer) return;
        if (_stateManagement == null || _stateManagement.Player == null) return;

        transform.position = ComputeNextJumpPosition(transform.position, _stateManagement.Player.transform.position);
    }

    public void AimStart()
    {
        if (_stateManagement != null && _stateManagement.IsServer)
        {
            _stateManagement._aimFall = false;
            _serverAcceptedClientLandPos = false;

            NetworkObject targetNetObj = _stateManagement.Player != null
                ? _stateManagement.Player.GetComponent<NetworkObject>()
                : null;

            if (targetNetObj != null && targetNetObj.IsSpawned)
            {
                _serverJumpTargetClientId = targetNetObj.OwnerClientId;
                _serverHasJumpTarget = true;
            }
            else
            {
                _serverHasJumpTarget = false;
            }

            if (IsSpawned)
            {
                NetworkObjectReference targetRef = targetNetObj != null && targetNetObj.IsSpawned
                    ? targetNetObj
                    : default;
                JumpAimStartClientRpc(targetRef, transform.position);
            }
        }
    }

    public void AimEnd()
    {
        if (_stateManagement != null && _stateManagement.IsServer)
        {
            _stateManagement._aimFall = true;
            if (IsSpawned)
            {
                JumpAimEndClientRpc(transform.position);
            }
        }
    }

    [ClientRpc]
    private void JumpAimStartClientRpc(NetworkObjectReference targetPlayerRef, Vector2 startBossPos)
    {
        if (IsServer) return;

        if (_bossCollider != null)
        {
            _bossCollider.isTrigger = true;
        }

        _hasLockedLandPos = false;
        _isTargetOwnerLocal = false;
        _localJumpTarget = null;
        _isLocalJumpTracking = false;

        if (targetPlayerRef.TryGet(out NetworkObject targetNetObj) && targetNetObj != null)
        {
            // 自分が狙われている場合、ホストと完全に同じ式でローカル追従を開始する
            if (targetNetObj.IsOwner)
            {
                _isTargetOwnerLocal = true;
                _isLocalJumpTracking = true;
                _localJumpTarget = targetNetObj.transform;
                _localJumpPos = new Vector3(startBossPos.x, startBossPos.y, transform.position.z);
                transform.position = _localJumpPos;
            }
        }
    }

    [ClientRpc]
    private void JumpAimEndClientRpc(Vector2 serverLandPos)
    {
        if (IsServer) return;

        _isLocalJumpTracking = false;

        if (_isTargetOwnerLocal)
        {
            // ターゲット本人の端末で確定した着地座標をロックし、サーバーへも通知して全端末の着地位置を揃える
            _hasLockedLandPos = true;
            transform.position = _localJumpPos;
            SubmitLandPositionServerRpc(_localJumpPos);
        }
        else
        {
            // ターゲット以外のクライアントはサーバーの確定着地座標でロック
            _localJumpPos = new Vector3(serverLandPos.x, serverLandPos.y, transform.position.z);
            _hasLockedLandPos = true;
            transform.position = _localJumpPos;
        }
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void SubmitLandPositionServerRpc(Vector2 clientLandPos, RpcParams rpcParams = default)
    {
        if (!IsServer || !_serverHasJumpTarget || _serverAcceptedClientLandPos) return;
        if (rpcParams.Receive.SenderClientId != _serverJumpTargetClientId) return;
        if (_stateManagement == null || _stateManagement._currentState != BossStateManagement.BossState.JumpAtack) return;

        // 極端な座標ズレを防止するため、サーバーの現在位置から一定範囲内にクランプする
        Vector2 serverPos = transform.position;
        Vector2 delta = clientLandPos - serverPos;
        if (delta.magnitude > CLIENT_LAND_MAX_DEVIATION)
        {
            clientLandPos = serverPos + delta.normalized * CLIENT_LAND_MAX_DEVIATION;
        }

        _serverAcceptedClientLandPos = true;
        transform.position = new Vector3(clientLandPos.x, clientLandPos.y, transform.position.z);

        // 他のクライアントへも確定着地座標を共有
        SyncLandPositionClientRpc(clientLandPos);
    }

    [ClientRpc]
    private void SyncLandPositionClientRpc(Vector2 confirmedLandPos)
    {
        if (IsServer || _isTargetOwnerLocal) return;

        _localJumpPos = new Vector3(confirmedLandPos.x, confirmedLandPos.y, transform.position.z);
        _hasLockedLandPos = true;
        transform.position = _localJumpPos;
    }
}
