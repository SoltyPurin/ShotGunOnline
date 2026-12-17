using System.Collections;
using Unity.Netcode;
using UnityEngine;

public enum ArmorState
{
    Stop,
    Rush,
    Rotate,
    Back,
    Reservoir,
    Fall,
    Dead
}
public class ArmorMove : EnemyMove
{
    [SerializeField, Header("方向変換するスクリプト")]
    private ArmorRotation _armorRotation = default;
    //盾持ちの現在のステート
    private ArmorState _initState = ArmorState.Stop;
    public ArmorState InitState
    {
        get { return IsSpawned ? _syncedArmorState.Value : _initState; }
    }

    private NetworkVariable<ArmorState> _syncedArmorState = new NetworkVariable<ArmorState>(
        ArmorState.Stop,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    private NetworkVariable<Vector2> _syncedDirection = new NetworkVariable<Vector2>(
        Vector2.down,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    // 回転中の方向同期の間引き設定（毎FixedUpdate送信を防止）
    private const float DIRECTION_SYNC_DOT_THRESHOLD = 0.998f; // 約3.6度以上の変化時のみ同期
    private const float DIRECTION_SYNC_INTERVAL = 0.08f;       // 最大でも約12.5Hzで同期
    private float _nextDirectionSyncTime = 0f;

    private ArmorState _clientPrevState = ArmorState.Stop;
    [SerializeField, Header("突進後の後隙")] 
    private float _recoveryTime = 5;
    public float RecoveryTime
    {
        get { return _recoveryTime; }
    }
    [SerializeField, Header("突進する時間")]
    private float _rushTime = 2;
    public float RushTime
    {
        get { return _rushTime; }
    }
    [SerializeField, Header("突撃するまでの待機時間")]
    private float _waitLimitTime = 5;
    public float WaitLimitTime
    {
        get { return _waitLimitTime; }
    }
    //突撃の経過時間
    private float _initRushTime = 0;
    //回転の経過時間
    private float _initWaitTime = 0;
    public float InitWaitTime
    {
        get { return _initWaitTime; }
    }
    //後隙の経過時間
    private float _initStopTime = 0;
    public float StopTime
    {
        get { return _initStopTime; }
    }

    [SerializeField, Header("後退する速度")]
    private float _backSpeed = 100;

    //後退速度を保存する変数
    private float _originBackSpeed = 0;

    [SerializeField, Header("後退の減算値")]
    private float _decSpeed = 20;

    [SerializeField, Header("後退する秒数")]
    private float _backTime = 0.5f;

    [SerializeField, Header("後退後の溜め")]
    private float _reservoirTime = 0.5f;

    [SerializeField, Header("プレイヤーを吹き飛ばす威力")]
    private float _playerKnockBackValue = 3;
    public float PlayerKnockBackValue
    {
        get { return _playerKnockBackValue; }
    }

    private SEManager _seManager = default;



    //後退開始してどれくらい経過したか
    private float _initBackTime = 0;

    // 溜めコルーチン参照（落下・死亡・中断時に確実に停止するため）
    private Coroutine _reservoirCoroutine = null;
    private EnemySpawnAnim _enemySpawnAnim = null;

    public bool IsFallingOrDead => InitState == ArmorState.Fall || InitState == ArmorState.Dead;

    private void Awake()
    {
        // 標準 NetworkTransform の不要な軸（Z・回転・スケール）同期をカットし、HalfFloat + Unreliable で帯域を節約する
        if (TryGetComponent<Unity.Netcode.Components.NetworkTransform>(out var netTransform))
        {
            netTransform.UseUnreliableDeltas = true;
            netTransform.UseHalfFloatPrecision = true;
            netTransform.SyncPositionX = true;
            netTransform.SyncPositionY = true;
            netTransform.SyncPositionZ = false;
            netTransform.SyncRotAngleX = false;
            netTransform.SyncRotAngleY = false;
            netTransform.SyncRotAngleZ = false;
            netTransform.SyncScaleX = false;
            netTransform.SyncScaleY = false;
            netTransform.SyncScaleZ = false;
            netTransform.PositionThreshold = 0.03f;
        }
    }

    public override void Start()
    {
        base.Start();
        FindPlayer();
        GameObject seManagerObject = GameObject.FindWithTag("SEManager");
        if (seManagerObject != null)
        {
            _seManager = seManagerObject.GetComponent<SEManager>();
        }
        _originBackSpeed = _backSpeed;
    }

    private void CancelReservoirCoroutine()
    {
        if (_reservoirCoroutine != null)
        {
            StopCoroutine(_reservoirCoroutine);
            _reservoirCoroutine = null;
        }
    }

    private void ResetActionTimers()
    {
        _initStopTime = 0f;
        _initWaitTime = 0f;
        _initBackTime = 0f;
        _initRushTime = 0f;
        _backSpeed = _originBackSpeed;
    }

    /// <summary>
    /// すべてのステート遷移をここを通すことで、タイマー・コルーチン・同期変数の不整合を防ぐ
    /// </summary>
    private void EnterState(ArmorState nextState)
    {
        if (_initState == ArmorState.Dead && nextState != ArmorState.Dead)
        {
            return;
        }

        if (_initState == ArmorState.Reservoir && nextState != ArmorState.Reservoir)
        {
            CancelReservoirCoroutine();
        }

        _initState = nextState;
        if (IsServer && IsSpawned)
        {
            _syncedArmorState.Value = nextState;
        }

        switch (nextState)
        {
            case ArmorState.Stop:
                CancelReservoirCoroutine();
                ResetActionTimers();
                break;

            case ArmorState.Rotate:
                _initWaitTime = 0f;
                _nextDirectionSyncTime = 0f;
                break;

            case ArmorState.Back:
                _initBackTime = 0f;
                _backSpeed = _originBackSpeed;
                // 突進方向が確定する瞬間に最終方向を確実に同期する
                if (IsServer && IsSpawned && _direction.sqrMagnitude > 0.0001f)
                {
                    _syncedDirection.Value = _direction;
                }
                if (_seManager != null)
                {
                    _seManager.ShieldBackSE();
                }
                break;

            case ArmorState.Reservoir:
                CancelReservoirCoroutine();
                _initBackTime = 0f;
                _backSpeed = _originBackSpeed;
                if (gameObject.activeInHierarchy)
                {
                    _reservoirCoroutine = StartCoroutine(Reservoir());
                }
                break;

            case ArmorState.Rush:
                _initRushTime = 0f;
                break;

            case ArmorState.Fall:
                CancelReservoirCoroutine();
                ResetActionTimers();
                _cantMove = true;
                if (TryGetComponent<Rigidbody2D>(out var fallRb))
                {
                    fallRb.linearVelocity = Vector2.zero;
                    fallRb.angularVelocity = 0f;
                }
                if (TryGetComponent<EnemyKnockBack>(out var fallKb))
                {
                    fallKb.Fall();
                }
                if (LightweightEnemyHandle.IsServerOrOffline)
                {
                    _enemyState.Value = EnemyState.fall;
                }
                break;

            case ArmorState.Dead:
                CancelReservoirCoroutine();
                ResetActionTimers();
                _cantMove = true;
                if (TryGetComponent<Rigidbody2D>(out var deadRb))
                {
                    deadRb.linearVelocity = Vector2.zero;
                    deadRb.angularVelocity = 0f;
                }
                if (TryGetComponent<EnemyKnockBack>(out var deadKb))
                {
                    deadKb.Fall();
                }
                break;
        }
    }

    /// <summary>
    /// 落下開始時に呼び出し、進行中の突進・溜め・後退を即座に完全中断する
    /// </summary>
    public void EnterFallState()
    {
        if (!LightweightEnemyHandle.IsServerOrOffline) return;
        if (_initState == ArmorState.Dead) return;
        EnterState(ArmorState.Fall);
    }

    /// <summary>
    /// 落下からのステージ復帰完了時に呼び出し、必ず安全な待機(Stop)状態から再開する
    /// </summary>
    public void OnReturnFromFall()
    {
        if (!LightweightEnemyHandle.IsServerOrOffline) return;
        if (_initState == ArmorState.Dead) return;

        Rigidbody2D rb = GetComponent<Rigidbody2D>();
        if (rb != null)
        {
            rb.linearVelocity = Vector2.zero;
            rb.angularVelocity = 0f;
        }

        if (TryGetComponent<EnemyKnockBack>(out var kb))
        {
            kb.Fall();
        }

        _cantMove = false;
        _enemyState.Value = EnemyState.move;
        EnterState(ArmorState.Stop);
    }

    /// <summary>
    /// 死亡時に呼び出し、以降の行動・ステート遷移を完全に停止する
    /// </summary>
    public void EnterDeadState()
    {
        if (!LightweightEnemyHandle.IsServerOrOffline) return;
        EnterState(ArmorState.Dead);
    }

    public override void FixedUpdate()
    {
        // クライアント側：移動自体はサーバー(NetworkTransform)に任せ、同期されたステートと方向から演出・回転・タイマーを更新する
        if (!LightweightEnemyHandle.IsServerOrOffline)
        {
            UpdateClientVisualState();
            return;
        }

        // 死亡中は一切処理しない
        if (_initState == ArmorState.Dead)
        {
            return;
        }

        // 出現演出中は行動タイマー・回転・突進を進めない
        if (_enemySpawnAnim == null)
        {
            _enemySpawnAnim = GetComponent<EnemySpawnAnim>();
        }
        if (EnemyState == EnemyState.Wait || (_enemySpawnAnim != null && _enemySpawnAnim.IsSpawning))
        {
            return;
        }

        UpdateSlowStatusServer();

        // EnemyState.fall と ArmorState.Fall の同期崩れを自動補正
        if (_enemyState.Value == EnemyState.fall)
        {
            if (_initState != ArmorState.Fall)
            {
                EnterFallState();
            }
            return;
        }

        // 落下ステート中は明示的な OnReturnFromFall() まで行動しない
        if (_initState == ArmorState.Fall)
        {
            return;
        }

        _findPlayerTimer += Time.fixedDeltaTime;
        if (!IsTargetablePlayer(_playerObject) || _findPlayerTimer >= FIND_PLAYER_INTERVAL)
        {
            FindPlayer();
            _findPlayerTimer = 0;
        }

        bool isKnockedBack = _enemyState.Value == EnemyState.knockback;

        switch (_initState)
        {
            case ArmorState.Stop:
                // 現在の停止時間を測る(後隙)
                _initStopTime += Time.fixedDeltaTime;
                if (_initStopTime >= _recoveryTime)
                {
                    EnterState(ArmorState.Rotate);
                }
                break;

            case ArmorState.Rotate:
                if (_playerObject == null)
                {
                    break;
                }
                // 狙いを定めてる時間を測る(溜め)
                _initWaitTime += Time.fixedDeltaTime;
                _direction = (_playerObject.transform.position - transform.position).normalized;
                if (IsSpawned && Time.unscaledTime >= _nextDirectionSyncTime &&
                    Vector2.Dot(_syncedDirection.Value, _direction) < DIRECTION_SYNC_DOT_THRESHOLD)
                {
                    _syncedDirection.Value = _direction;
                    _nextDirectionSyncTime = Time.unscaledTime + DIRECTION_SYNC_INTERVAL;
                }
                if (_armorRotation != null)
                {
                    _armorRotation.ChangeRotate(_direction);
                }
                if (_initWaitTime >= _waitLimitTime)
                {
                    EnterState(ArmorState.Back);
                }
                break;

            case ArmorState.Back:
                if (isKnockedBack)
                {
                    break;
                }
                if (_initBackTime >= _backTime)
                {
                    EnterState(ArmorState.Reservoir);
                }
                else
                {
                    // 後退の処理、徐々に後退速度が下がる
                    transform.position -= (Vector3)_direction * (_backSpeed * SlowSpeedMultiplier) * Time.fixedDeltaTime;
                    _initBackTime += Time.fixedDeltaTime;
                    _backSpeed -= _decSpeed;
                    _backSpeed = Mathf.Clamp(_backSpeed, 0, _originBackSpeed);
                }
                break;

            case ArmorState.Reservoir:
                // コルーチンで待機中
                break;

            case ArmorState.Rush:
                _cantMove = isKnockedBack;
                if (_cantMove)
                {
                    return;
                }
                Moving();
                break;
        }
    }

    /// <summary>
    /// クライアント側でサーバーのステート・狙い方向を反映し、予告線・回転・色変化・SEを正しく動作させる
    /// </summary>
    private void UpdateClientVisualState()
    {
        ArmorState currentState = InitState;
        _initState = currentState;

        if (currentState != _clientPrevState)
        {
            if (currentState == ArmorState.Rotate)
            {
                _initWaitTime = 0f;
            }
            else if (currentState == ArmorState.Stop)
            {
                _initStopTime = 0f;
            }
            else if (currentState == ArmorState.Back && _seManager != null)
            {
                _seManager.ShieldBackSE();
            }
            else if (currentState == ArmorState.Fall || currentState == ArmorState.Dead)
            {
                _initStopTime = 0f;
                _initWaitTime = 0f;
            }
            _clientPrevState = currentState;
        }

        Vector2 syncedDir = _syncedDirection.Value;
        if (syncedDir.sqrMagnitude > 0.0001f)
        {
            _direction = syncedDir;
        }

        switch (currentState)
        {
            case ArmorState.Stop:
                _initStopTime += Time.fixedDeltaTime;
                break;

            case ArmorState.Rotate:
                _initWaitTime += Time.fixedDeltaTime;
                if (_armorRotation != null && _direction.sqrMagnitude > 0.0001f)
                {
                    _armorRotation.ChangeRotate(_direction);
                }
                break;

            case ArmorState.Rush:
                if (_seManager != null)
                {
                    _seManager.ShieldRushSE();
                }
                break;
        }
    }

    /// <summary>
    /// 後退してから少し待って突撃させるコルーチン
    /// </summary>
    /// <returns>指定時間分待機</returns>
    private IEnumerator Reservoir()
    {
        yield return new WaitForSeconds(_reservoirTime);
        _reservoirCoroutine = null;

        // 待機中に落下・死亡・他ステートへ遷移していたら突進に移行しない
        if (!LightweightEnemyHandle.IsServerOrOffline || _initState != ArmorState.Reservoir || _enemyState.Value == EnemyState.fall)
        {
            yield break;
        }

        EnterState(ArmorState.Rush);
    }

    /// <summary>
    /// 突撃のメソッド
    /// </summary>
    public override void Moving()
    {
        // 移動方向に速度と時間を掛けて移動させる
        transform.position += (Vector3)_direction * (_moveSpeed * SlowSpeedMultiplier) * Time.fixedDeltaTime;
        // 突撃時間計測
        _initRushTime += Time.fixedDeltaTime;
        // 効果音再生
        if (_seManager != null)
        {
            _seManager.ShieldRushSE();
        }
        // 指定時間分突撃したら停止
        if (_initRushTime >= _rushTime)
        {
            EnterState(ArmorState.Stop);
        }
    }

    /// <summary>
    /// 突撃してるときに岩などに触れた時のメソッド（即座に突進を終了して Stop へ遷移）
    /// </summary>
    public void ContactWithSomethingDuring()
    {
        if (!LightweightEnemyHandle.IsServerOrOffline) return;
        if (_initState == ArmorState.Fall || _initState == ArmorState.Dead) return;
        EnterState(ArmorState.Stop);
    }
}
