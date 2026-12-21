using Unity.Netcode;
using UnityEngine;

/// <summary>
/// ボスの行動管理用のスクリプト
/// お触り厳禁
/// </summary>
public class BossStateManagement : EnemyMove
{
    #region[変数名]
    //---GameObject,Script,Animator等---------------------------------
    /*攻撃系の処理*/
    private BossJumpAtack _jumpAtack = default;
    private BossMachPunch _machPunch = default;

    /*その他の処理*/
    private BossHP _bossHP = default;
    private BossAnimeManager _bossAtackAnimeManager = default;
    private BossJumpAtackShake _mainCameraShake = default;
    private SecondFormStart _changeSecondForm = default;
    private EnemySpawnAnim _enemySpawnAnim = default;

    /*その他の参照*/
    [SerializeField, Header("ボスの攻撃用アニメーション")]
    private Animator _bossAnimator = default;

    public GameObject Player
    {
        get { return _playerObject; }
    }

    private GameObject _mainCamera = default;


    //---int,floatなどの数値---------------------------------
    [SerializeField, Header("ボスが接近を行う距離")]
    protected float _needApproachDistance = 7;
    [SerializeField, Header("各アクション後の隙")]
    protected float _actionCoolTime = 1.0f;
    [SerializeField, Header("ボスが攻撃を行う距離")]
    protected float _attackDistance = 7;
    [SerializeField, Header("ボスがJumpAtackを行う距離")]
    protected float _jumpAttackDistance = 7;


    internal float _enemyToPlayerDistance = 0;

    protected float _actionCoolTimer = 0;


    //どの攻撃をするか決めるランダム値
    private int _randamRange = 0;
    [SerializeField, Header("ジャンプ攻撃の重み")]
    private int _jumpWeight = 3;
    [SerializeField, Header("パンチ攻撃の重み")]
    private int _punchWeight = 7;


    private int _jumpAttackCnt = 0;
    private int _punchCnt = 0;
    [SerializeField]
    private int _canAttackTimes = 0;

    [SerializeField, Header("サバイバル時のモーション速度倍率（通常形態）")]
    private float _survivalAnimSpeedNormal = 1.35f;
    [SerializeField, Header("サバイバル時のモーション速度倍率（第二形態）")]
    private float _survivalAnimSpeedSecondForm = 1.60f;
    [SerializeField, Header("サバイバル時の移動速度倍率（通常形態）")]
    private float _survivalMoveSpeedMultiplier = 1.35f;
    [SerializeField, Header("サバイバル時の攻撃後クールタイム（通常形態）")]
    private float _survivalActionCoolTimeNormal = 0.40f;
    [SerializeField, Header("サバイバル時の攻撃後クールタイム（第二形態）")]
    private float _survivalActionCoolTimeSecondForm = 0.22f;
    [SerializeField, Header("サバイバル時の攻撃開始距離")]
    private float _survivalApproachDistance = 9.5f;

    private float _baseAgentSpeed = 0f;
    private bool _appliedSurvivalSpeedBoost = false;

    // デバッグ用フィールド
    private Vector3 _prevPos;


    //---stringなどの文字---------------------------------


    //---bool------------------------------------------------
    private bool _hasTriggeredSpecialMove = false;
    private bool _hasTriggeredFall = false;
    internal bool _aimFall = true;
    internal bool _isPunch = true;
    internal bool _changed = false;
    internal bool _hasDecidedNextAction = false;

    //---enum------------------------------------------------
    public enum BossState
    {
        Stop,//次の行動を思案中
        Approach,//プレイヤーへ接近
        Punch,//近距離攻撃
        JumpAtack,//遠距離攻撃
        Cooldown,//攻撃後の後隙
        Drop, //落下
        Death,//死亡
    }
    [SerializeField]public BossState _currentState = BossState.Approach;
    public BossState CurrentState
    {
        get { return _currentState; }
    }

    /// <summary>
    /// ボスはノックバック中・クライアント先行ヒット予測中でも本体接触や攻撃判定（パンチ・ジャンプ着地）を無効化しない。
    /// 落下中または死亡中のみ接触ダメージを抑制する。
    /// </summary>
    public override bool IsSuppressingPlayerContactDamage =>
        EnemyState == EnemyState.Wait ||
        EnemyState == EnemyState.fall ||
        _currentState == BossState.Drop ||
        _currentState == BossState.Death;

    #endregion

    public override void Start()
    {
        base.Start();

        Rigidbody2D rb = GetComponent<Rigidbody2D>();
        if (rb != null)
        {
            rb.constraints = RigidbodyConstraints2D.FreezeRotation;
        }

        _bossHP = gameObject.GetComponent<BossHP>();

        //agentにNavMeshAgent2Dを取得
        _agent = GetComponent<NavMesh2DAgent>();

        //カメラ取得
        _mainCamera = GameObject.FindGameObjectWithTag("MainCamera");
        if (_mainCamera != null)
        {
            _mainCameraShake = _mainCamera.GetComponent<BossJumpAtackShake>();
        }

        //Bossの攻撃用Animationを取得
        _bossAtackAnimeManager = GetComponent<BossAnimeManager>();

        //JumpAtack処理のスクリプトを取得
        _jumpAtack = GetComponent<BossJumpAtack>();

        //MachPunch処理のスクリプトを取得
        _machPunch = GetComponent<BossMachPunch>();

        //第二形態移行時処理のスクリプトを取得
        _changeSecondForm = GetComponent<SecondFormStart>();

        //出現アニメーション管理スクリプトを取得
        _enemySpawnAnim = GetComponent<EnemySpawnAnim>();

        ApplySurvivalBossTuningIfNeeded(isSecondForm: false);
    }

    private void ApplySurvivalBossTuningIfNeeded(bool isSecondForm)
    {
        if (SurvivalModeManager.Instance == null) return;

        float animSpeed = isSecondForm ? _survivalAnimSpeedSecondForm : _survivalAnimSpeedNormal;
        if (_bossAnimator != null)
        {
            _bossAnimator.speed = Mathf.Max(0.1f, animSpeed);
        }
        _bossAtackAnimeManager?.SetAnimationSpeed(animSpeed);

        if (!IsServer) return;

        if (!_appliedSurvivalSpeedBoost)
        {
            _appliedSurvivalSpeedBoost = true;
            _needApproachDistance = Mathf.Max(_needApproachDistance, _survivalApproachDistance);
            _attackDistance = Mathf.Max(_attackDistance, _survivalApproachDistance);
            _jumpAttackDistance = Mathf.Max(_jumpAttackDistance, _survivalApproachDistance);
            if (_agent != null)
            {
                _baseAgentSpeed = _agent.MoveSpeed;
            }
        }

        _actionCoolTime = isSecondForm ? _survivalActionCoolTimeSecondForm : _survivalActionCoolTimeNormal;
        if (_agent != null && _baseAgentSpeed > 0f)
        {
            float moveMul = isSecondForm ? _survivalMoveSpeedMultiplier * 1.15f : _survivalMoveSpeedMultiplier;
            _agent.SetMoveSpeed(_baseAgentSpeed * moveMul);
        }
    }

    public override void FixedUpdate()
    {
        if (!IsServer) return;

        // 出現演出中（SpawnNotice / EnemySpawn）は接近・攻撃を開始しない
        if (EnemyState == EnemyState.Wait || (_enemySpawnAnim != null && _enemySpawnAnim.IsSpawning))
        {
            return;
        }

        _findPlayerTimer += Time.fixedDeltaTime;
        bool canPeriodicRetarget = _currentState != BossState.Punch && _currentState != BossState.JumpAtack;
        if (!IsTargetablePlayer(_playerObject) || (canPeriodicRetarget && _findPlayerTimer >= FIND_PLAYER_INTERVAL))
        {
            _findPlayerTimer = 0f;
            FindPlayer();
            if (_playerObject == null) return;
        }

        _enemyToPlayerDistance = Vector2.Distance(_playerObject.transform.position,
           this.transform.position);

        BossStateChange();

        if (_bossHP != null && _bossHP._secondForm && !_changed)
        {
            _changed = true;
            if (_changeSecondForm != null)
            {
                CancelAttack();
                _changeSecondForm.ApplySecondFormOnDedicatedServer();
                _changeSecondForm.ToBESecondFormClientRpc();
            }
            ApplySurvivalBossTuningIfNeeded(isSecondForm: true);
            if (IsSpawned)
            {
                SyncSurvivalSecondFormSpeedClientRpc(_survivalAnimSpeedSecondForm);
            }
            _currentState = BossState.Stop;
            _hasDecidedNextAction = false;
        }

        if (_playerObject == null)
        {
            _playerObject = GameObject.FindWithTag(PLAYERTAGNAME);
        }
    }

    protected void BossStateChange()
    {
        if(_currentState == BossState.Drop)
        {
            return;
        }

        switch (_currentState)
        {
            //初期状態
            case BossState.Stop:
                if (!_hasDecidedNextAction)
                {
                    if (_enemyToPlayerDistance > _needApproachDistance)
                    {
                        _hasDecidedNextAction = true;
                        if (_bossAtackAnimeManager != null) _bossAtackAnimeManager.PlayWalk();
                        _currentState = BossState.Approach;
                    }
                    else if (_enemyToPlayerDistance <= _needApproachDistance)
                    {
                        RandamAtackLange();

                        if (_randamRange < _jumpWeight)
                        {
                            _hasDecidedNextAction = true;
                            if (_bossAtackAnimeManager != null) _bossAtackAnimeManager.PlayJumpAtack();
                            _currentState = BossState.JumpAtack;
                        }
                        else
                        {
                            _hasDecidedNextAction = true;
                            if (_bossAtackAnimeManager != null) _bossAtackAnimeManager.PlayMachPunch();
                            _currentState = BossState.Punch;
                        }
                    }
                }
                break;

            //接近
            case BossState.Approach:
                Moving();
                if (_enemyToPlayerDistance <= _needApproachDistance)
                {
                    if (_randamRange <= _jumpWeight)
                    {
                        if (_bossAtackAnimeManager != null)
                        {
                            _bossAtackAnimeManager.StopWalk();
                            _bossAtackAnimeManager.PlayJumpAtack();
                        }
                        _currentState = BossState.JumpAtack;
                    }
                    else
                    {
                        if (_bossAtackAnimeManager != null)
                        {
                            _bossAtackAnimeManager.StopWalk();
                            _bossAtackAnimeManager.PlayMachPunch();
                        }
                        _currentState = BossState.Punch;
                    }
                }
                break;

            //近距離攻撃
            case BossState.Punch:
                _jumpWeight = 7;
                _punchWeight = 3;

                if (_isPunch && _machPunch != null)
                {
                    _machPunch.PunchToPlayer();
                }
                break;

            //遠距離攻撃
            case BossState.JumpAtack:
                _jumpWeight = 3;
                _punchWeight = 7;

                if (!_aimFall && _jumpAtack != null)
                    _jumpAtack.MoveToJumpAtackPosition();
                if (!_hasTriggeredFall && _jumpAtack != null)
                {
                    _jumpAtack.JumpAtackToPlayer();
                    _hasTriggeredFall = true;
                }
                break;

            case BossState.Cooldown:
                if (_mainCameraShake != null && _mainCameraShake._beShake != false)
                {
                    _mainCameraShake._beShake = false;
                }

                if (_hasTriggeredFall)
                {
                    _hasTriggeredFall = false;
                }

                if (_hasTriggeredSpecialMove)
                {
                    _hasTriggeredSpecialMove = false;
                }
                //アクション後の後隙時間計測
                _actionCoolTimer += Time.fixedDeltaTime;

                if (_actionCoolTimer > _actionCoolTime)
                {
                    //アクション後の後隙時間リセット
                    _actionCoolTimer = 0;
                    _hasDecidedNextAction = false;
                    transform.rotation = Quaternion.identity;
                    _currentState = BossState.Stop;
                }
                break;
        }
    }

    private void RandamAtackLange()
    {
        int total = _jumpWeight + _punchWeight;
        _randamRange = Random.Range(0, total);
    }

    /// <summary>
    /// 攻撃状態を強制終了し、突進・当たり判定・アニメーションをリセットする
    /// </summary>
    public void CancelAttack()
    {
        if (_machPunch != null)
        {
            _machPunch.ResetPunchState();
        }

        if (_jumpAtack != null)
        {
            _jumpAtack.ResetJumpAttackState();
        }

        Collider2D col = GetComponent<Collider2D>();
        if (col != null)
        {
            col.isTrigger = false;
        }

        _aimFall = true;
        _hasTriggeredFall = false;
        _hasDecidedNextAction = false;
        _actionCoolTimer = 0;

        if (_bossAtackAnimeManager != null)
        {
            _bossAtackAnimeManager.ResetToWait();
        }

        transform.rotation = Quaternion.identity;
    }

    /// <summary>
    /// 落下にステートを変える
    /// </summary>
    /// <param name="isFalling">trueで落下中、falseで落下解除</param>
    public void FallStateChange(bool isFalling)
    {
        if (isFalling)
        {
            CancelAttack();
            _currentState = BossState.Drop;
        }
        else
        {
            CancelAttack();
            transform.rotation = Quaternion.identity;
            _currentState = BossState.Cooldown;
        }
    }

    public void SetBossState(BossState state)
    {
        _currentState = state;
    }

    /// <summary>
    /// 強化値、とりあえずボスだけに実装するけど必要であれば雑魚にも実装する
    /// </summary>
    /// <param name="interval"></param>
    public void EnhanceInterval(float interval)
    {
        _actionCoolTime -= interval;
    }

    [ClientRpc]
    public void NotifyMachPunchStartedClientRpc()
    {
        if (IsServer) return;
        if (_machPunch == null) _machPunch = GetComponent<BossMachPunch>();
        if (_machPunch != null) _machPunch.ActivatePunchAreaAndVfxLocal();
    }

    [ClientRpc]
    public void NotifyMachPunchEndTargetingClientRpc()
    {
        if (IsServer) return;
        if (_machPunch == null) _machPunch = GetComponent<BossMachPunch>();
        if (_machPunch != null) _machPunch.ActivateKaisinLocal();
    }

    [ClientRpc]
    public void NotifyMachPunchResetClientRpc()
    {
        if (IsServer) return;
        if (_machPunch == null) _machPunch = GetComponent<BossMachPunch>();
        if (_machPunch != null) _machPunch.ResetPunchStateLocal();
    }

    [ClientRpc]
    private void SyncSurvivalSecondFormSpeedClientRpc(float animSpeed)
    {
        if (IsServer) return;
        if (_bossAnimator != null)
        {
            _bossAnimator.speed = Mathf.Max(0.1f, animSpeed);
        }
        _bossAtackAnimeManager?.SetAnimationSpeed(animSpeed);
    }
}
