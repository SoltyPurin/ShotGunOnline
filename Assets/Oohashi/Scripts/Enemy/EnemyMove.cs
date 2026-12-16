using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public enum EnemyState
{
    move,
    fall,
    knockback,
    roadKill,
    Wait
}

public class EnemyMove : Unity.Netcode.NetworkBehaviour
{
    protected GameObject _playerObject = default;
    protected readonly string PLAYERTAGNAME = "Player";
    protected Transform _target = default;
    protected NavMesh2DAgent _agent;
    private PlayerStateManager _playerStateManager;

    [SerializeField, Header("移動速度")]
    protected float _moveSpeed = 5f;
    public float MoveSpeed => _moveSpeed;

    [SerializeField, Header("プレイヤーと保つ距離")]
    protected float _keepDistance = 0f;

    protected bool _cantMove = false;

    private LightweightEnemyHandle _lightweightHandle;
    protected LightweightEnemyHandle LightweightHandle
    {
        get
        {
            if (_lightweightHandle == null)
            {
                _lightweightHandle = GetComponent<LightweightEnemyHandle>();
            }
            return _lightweightHandle;
        }
    }

    public bool IsLightweightMode => LightweightHandle != null && LightweightHandle.IsLightweightActive;
    protected bool HasServerAuthority => IsLightweightMode ? LightweightEnemyHandle.IsServerOrOffline : IsServer;

    private EnemyState _localEnemyState = EnemyState.move;

    public EnemyState EnemyState
    {
        get => IsLightweightMode ? _localEnemyState : _enemyState.Value;
        set
        {
            if (IsLightweightMode)
            {
                if (LightweightEnemyHandle.IsServerOrOffline)
                {
                    if (_localEnemyState != value)
                    {
                        _localEnemyState = value;
                        LightweightHandle.MarkStateDirty();
                    }
                }
                else
                {
                    // クライアント側の EnemySpawnAnim 等によるローカル遷移も許容（サーバーからの状態同期で随時上書き）
                    _localEnemyState = value;
                }
                return;
            }

            if (IsServer)
            {
                _enemyState.Value = value;
            }
        }
    }

    protected NetworkVariable<EnemyState> _enemyState = new NetworkVariable<EnemyState>(
        EnemyState.move,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );

    // サバイバルスキル等によるスロウ状態（移動速度倍率 0.15〜1.0）
    private NetworkVariable<float> _slowSpeedMultiplier = new NetworkVariable<float>(
        1f,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Server
    );
    private float _localSlowSpeedMultiplier = 1f;
    private float _slowEndTime = 0f;

    public float SlowSpeedMultiplier => IsLightweightMode ? _localSlowSpeedMultiplier : (IsSpawned ? _slowSpeedMultiplier.Value : _localSlowSpeedMultiplier);

    /// <summary>
    /// サーバー側から敵にスロウ（移動速度倍率低下）を付与する
    /// </summary>
    public void ApplySlowServer(float speedMultiplier, float durationSeconds)
    {
        if (!HasServerAuthority || durationSeconds <= 0f) return;
        float clampedMul = Mathf.Clamp(speedMultiplier, 0.15f, 1f);
        if (clampedMul >= 0.999f) return;

        float currentMul = SlowSpeedMultiplier;
        float nextMul = _slowEndTime > Time.time ? Mathf.Min(currentMul, clampedMul) : clampedMul;
        _slowEndTime = Mathf.Max(_slowEndTime, Time.time + durationSeconds);
        _localSlowSpeedMultiplier = nextMul;
        if (IsLightweightMode)
        {
            LightweightHandle.MarkStateDirty();
        }
        else if (IsSpawned)
        {
            _slowSpeedMultiplier.Value = nextMul;
        }
    }

    protected void UpdateSlowStatusServer()
    {
        if (!HasServerAuthority) return;
        if (_slowEndTime > 0f && Time.time >= _slowEndTime)
        {
            _slowEndTime = 0f;
            _localSlowSpeedMultiplier = 1f;
            if (IsLightweightMode)
            {
                LightweightHandle.MarkStateDirty();
            }
            else if (IsSpawned)
            {
                _slowSpeedMultiplier.Value = 1f;
            }
        }
    }

    internal void ApplyLightweightStateClient(EnemyState state, float slowMultiplier)
    {
        bool enteredFall = _localEnemyState != EnemyState.fall && state == EnemyState.fall;
        _localEnemyState = state;
        _localSlowSpeedMultiplier = Mathf.Clamp(slowMultiplier, 0.15f, 1f);
        if (enteredFall)
        {
            HandleClientEnteredFallState();
        }
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _enemyState.OnValueChanged += OnEnemyStateChanged;
        if (!HasServerAuthority && _enemyState.Value == EnemyState.fall)
        {
            HandleClientEnteredFallState();
        }
    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();
        _enemyState.OnValueChanged -= OnEnemyStateChanged;
    }

    private void OnEnemyStateChanged(EnemyState previousValue, EnemyState newValue)
    {
        if (!HasServerAuthority && newValue == EnemyState.fall && previousValue != EnemyState.fall)
        {
            HandleClientEnteredFallState();
        }
    }

    private void HandleClientEnteredFallState()
    {
        _isClientKnockbackPending = false;
        _hasKnockbackPrediction = false;
        if (_rigidBody != null)
        {
            _rigidBody.linearVelocity = Vector2.zero;
            _rigidBody.angularVelocity = 0f;
        }
        if (_agent != null)
        {
            _agent.ResetPath();
        }
        if (TryGetComponent<EnemyFallToCliff>(out var fallToCliff) && !(fallToCliff is BossFallToCliffAndHole))
        {
            fallToCliff.PlayFallVisualLocal(playSound: true);
        }
    }

    protected Vector2 _direction = default;
    public Vector2 Direction => _direction;

    private bool _isFloating = false;
    public bool IsFloating => _isFloating;

    private Rigidbody2D _rigidBody = default;
    private Vector2 _saveDirection = Vector2.zero;

    [SerializeField, Header("浮遊慣性")]
    private float _inertiaStrangth = 4f;

    // プレイヤーの再探索タイマー（定期的に最寄りプレイヤーをターゲットにする）
    protected float _findPlayerTimer = 0f;
    protected const float FIND_PLAYER_INTERVAL = 0.5f;

    [SerializeField, Header("クライアントで敵の移動をローカル計算する(雑魚敵向け)")]
    private bool _localSimulation = false;
    // ローカルシミュレーションを実際に行っているか
    protected bool _localSimulationActive = false;
    private EnemyNetworkTransform _enemyNetworkTransform = default;

    // サーバー位置とのずれがこの距離を超えたら徐々に補正する
    private const float CLIENT_CORRECT_DISTANCE = 1.5f;
    // サーバー位置とのずれがこの距離を超えたら即座に合わせる
    private const float CLIENT_SNAP_DISTANCE = 5f;
    private const float CLIENT_CORRECT_RATE = 4f;
    // サーバー制御中(ノックバック等)にサーバー位置へ追従する速さ (急峻なノックバックに追従するため高速化)
    private const float CLIENT_FOLLOW_RATE = 45f;

    // クライアント側でローカル先行でノックバック中と判定されているか
    private bool _isClientKnockbackPending = false;
    private float _clientKnockbackUntil = 0f;
    private const float CLIENT_KNOCKBACK_TIMEOUT = 0.5f;
    private const float CLIENT_PREDICTION_MAX_DURATION = 0.15f;

    // クライアント先行ノックバック移動予測（RTT中の前進食い込み・手応え遅延を解消）
    private bool _hasKnockbackPrediction = false;
    private float _predictionElapsed = 0f;
    private Vector2 _predictedKnockbackDir = Vector2.zero;
    private float _predictedKnockbackForce = 0f;
    private float _predictedKnockbackDecel = 0.5f;
    private static readonly RaycastHit2D[] _predictWallHits = new RaycastHit2D[4];

    // 直前フレームでサーバー制御中だったか（復帰スナップ用）
    private bool _wasServerControlled = false;

    public virtual void Start()
    {
        _agent = GetComponent<NavMesh2DAgent>();
        _rigidBody = GetComponent<Rigidbody2D>();
        _lightweightHandle = GetComponent<LightweightEnemyHandle>();

        _enemyNetworkTransform = GetComponent<EnemyNetworkTransform>();
        bool isLightweightClient = IsLightweightMode && !HasServerAuthority;

        // ローカルシミュレーションは、軽量クライアントまたは EnemyNetworkTransform が付いているクライアントで有効
        _localSimulationActive = isLightweightClient
            ? _localSimulation
            : (!IsServer && _localSimulation && _enemyNetworkTransform != null);

        if (_localSimulationActive)
        {
            if (_enemyNetworkTransform != null)
            {
                _enemyNetworkTransform.LocalSimulation = true;
            }
            if (_agent != null)
            {
                _agent.LocalSimulation = true;
            }
        }
        else if (!HasServerAuthority && _agent != null)
        {
            _agent.enabled = false;
        }
    }

    /// <summary>
    /// クライアント側でノックバックが開始された瞬間に呼び出し、前進移動を即座に停止してサーバー位置追従へ移行させる
    /// </summary>
    public void OnKnockBackStarted()
    {
        if (HasServerAuthority) return;
        if (EnemyState == EnemyState.fall) return;
        _isClientKnockbackPending = true;
        _clientKnockbackUntil = Time.time + CLIENT_KNOCKBACK_TIMEOUT;
        if (_rigidBody != null)
        {
            _rigidBody.linearVelocity = Vector2.zero;
        }
    }

    /// <summary>
    /// クライアント側で先行ヒット予測中（ノックバック/死亡のサーバー応答待ち）かどうか。
    /// ClientSimulate が実行されない敵（ボス等）でも自動的にタイムアウト失効する。
    /// </summary>
    public bool IsClientKnockbackPending => _isClientKnockbackPending && Time.time < _clientKnockbackUntil;

    /// <summary>
    /// ノックバック中・落下中・先行ヒット予測中など、プレイヤーへ接触ダメージを与えてはいけない状態か。
    /// </summary>
    public virtual bool IsSuppressingPlayerContactDamage =>
        IsClientKnockbackPending ||
        EnemyState == EnemyState.knockback ||
        EnemyState == EnemyState.fall;

    /// <summary>
    /// 攻撃したクライアント端末上でRTT待機なしにノックバック初速・硬直を即時予測反映する
    /// </summary>
    public void OnKnockBackPredicted(Vector2 blowDirection, float initialForce, float deceleration)
    {
        if (HasServerAuthority) return;
        if (EnemyState == EnemyState.fall) return;
        OnKnockBackStarted();
        _hasKnockbackPrediction = true;
        _predictionElapsed = 0f;
        _predictedKnockbackDir = blowDirection;
        _predictedKnockbackForce = Mathf.Max(0f, initialForce);
        _predictedKnockbackDecel = Mathf.Max(0.05f, deceleration);
    }

    public void ChangeFloat(bool value)
    {
        _isFloating = value;
    }

    public void RoadKill()
    {
        if (HasServerAuthority)
        {
            EnemyState = EnemyState.roadKill;
        }
    }

    // 前フレームで移動不可状態だったか（復帰時の経路リセット用）
    private bool _wasCantMove = false;

    /// <summary>
    /// 指定されたプレイヤーが敵の追跡・攻撃対象として有効かを判定する。
    /// 非アクティブ、サバイバルでのダウン・死亡、および落下中（PlayerState.Fall）のプレイヤーは除外する。
    /// </summary>
    public static bool IsTargetablePlayer(GameObject player)
    {
        if (player == null || !player.activeInHierarchy) return false;
        if (SurvivalPlayerAgent.IsIncapacitated(player)) return false;

        if (player.TryGetComponent<PlayerStateManager>(out var stateManager))
        {
            if (stateManager.PlayerState == PlayerState.Fall)
            {
                return false;
            }
        }

        return true;
    }

    private static readonly List<GameObject> s_cachedTargetablePlayers = new List<GameObject>(8);
    private static int s_cachedPlayersFrame = -1;

    /// <summary>
    /// 現在のフレームで追跡可能なプレイヤー一覧をキャッシュ付きで取得する（毎フレーム最大1回のみ更新・0アロケーション）。
    /// 500体の敵が一斉に FindGameObjectsWithTag を呼ぶことによる CPU スパイクと GC を防止する。
    /// </summary>
    public static IReadOnlyList<GameObject> GetCachedTargetablePlayers()
    {
        int frame = Time.frameCount;
        if (s_cachedPlayersFrame == frame)
        {
            return s_cachedTargetablePlayers;
        }

        s_cachedPlayersFrame = frame;
        s_cachedTargetablePlayers.Clear();

        var survivalAgents = SurvivalPlayerAgent.ActiveAgents;
        if (survivalAgents != null && survivalAgents.Count > 0)
        {
            for (int i = 0; i < survivalAgents.Count; i++)
            {
                var agent = survivalAgents[i];
                if (agent == null || !agent.gameObject.activeInHierarchy) continue;
                var st = agent.State;
                if (st != null && st.IsIncapacitated) continue;
                if (agent.TryGetComponent<PlayerStateManager>(out var psm) && psm.PlayerState == PlayerState.Fall) continue;
                s_cachedTargetablePlayers.Add(agent.gameObject);
            }
            return s_cachedTargetablePlayers;
        }

        GameObject[] players = GameObject.FindGameObjectsWithTag("Player");
        if (players != null)
        {
            for (int i = 0; i < players.Length; i++)
            {
                if (IsTargetablePlayer(players[i]))
                {
                    s_cachedTargetablePlayers.Add(players[i]);
                }
            }
        }
        return s_cachedTargetablePlayers;
    }

    /// <summary>
    /// キャッシュ済みプレイヤー一覧から最寄りの追跡可能プレイヤーを返す（Sqrt・GCなし）。
    /// </summary>
    public static GameObject FindNearestTargetablePlayer(Vector2 fromPos)
    {
        var players = GetCachedTargetablePlayers();
        int count = players.Count;
        if (count == 0) return null;
        if (count == 1) return players[0];

        GameObject nearest = null;
        float minDistSqr = float.MaxValue;
        for (int i = 0; i < count; i++)
        {
            GameObject p = players[i];
            if (p == null) continue;
            Vector2 diff = (Vector2)p.transform.position - fromPos;
            float distSqr = diff.sqrMagnitude;
            if (distSqr < minDistSqr)
            {
                minDistSqr = distSqr;
                nearest = p;
            }
        }
        return nearest;
    }

    protected void FindPlayer()
    {
        GameObject nearestPlayer = FindNearestTargetablePlayer(transform.position);
        if (nearestPlayer != null)
        {
            if (_playerObject != nearestPlayer && _agent != null)
            {
                _agent.ResetPath();
            }
            _playerObject = nearestPlayer;
            _playerStateManager = _playerObject.GetComponent<PlayerStateManager>();
            _target = _playerObject.transform;
        }
        else
        {
            // 有効なプレイヤーが一人もいない場合（全員落下中・ダウン中など）はターゲットをクリアして無駄に崖外へ移動しないようにする
            ClearTarget();
        }
    }

    protected void ClearTarget()
    {
        _playerObject = null;
        _playerStateManager = null;
        _target = null;
        if (_agent != null)
        {
            _agent.ResetPath();
        }
    }

    /// <summary>
    /// クライアント側のローカルシミュレーション。
    /// 通常移動中はローカルで移動し、サーバー位置と大きくずれたときのみ補正する。
    /// ノックバックや落下などサーバーが位置を確定する状態では、サーバー位置に追従する。
    /// </summary>
    private void ClientSimulate()
    {
        Vector2 serverPos = IsLightweightMode
            ? LightweightHandle.ServerPosition
            : (_enemyNetworkTransform != null ? _enemyNetworkTransform.ServerPosition : (Vector2)transform.position);
        Vector3 curPos = transform.position;
        EnemyState currentState = EnemyState;

        // 落下中はクライアント先行ノックバック予測を完全に破棄する
        if (currentState == EnemyState.fall)
        {
            _isClientKnockbackPending = false;
            _hasKnockbackPrediction = false;
        }

        // クライアント側の先行ノックバックタイマー更新
        if (_isClientKnockbackPending)
        {
            // サーバーから正式にknockbackステートが届いたか、タイムアウトしたら先行フラグを解除
            if (currentState == EnemyState.knockback || Time.time >= _clientKnockbackUntil)
            {
                _isClientKnockbackPending = false;
                _hasKnockbackPrediction = false;
            }
        }

        bool isKnockback = currentState == EnemyState.knockback || IsClientKnockbackPending;
        bool serverControlled = currentState != EnemyState.move || _isFloating || isKnockback;

        if (serverControlled)
        {
            _wasServerControlled = true;

            // サーバー側がノックバック処理を開始するまでのRTT（約50〜120ms）の間は、
            // 古い前進中のServerPositionに引っ張られずローカル予測速度（またはヒットストップ静止）を適用する
            if (_isClientKnockbackPending && _hasKnockbackPrediction && _predictionElapsed < CLIENT_PREDICTION_MAX_DURATION)
            {
                _predictionElapsed += Time.fixedDeltaTime;
                if (_predictedKnockbackForce > 0f)
                {
                    float stepDist = _predictedKnockbackForce * Time.fixedDeltaTime;
                    int hitCount = Physics2D.Raycast(curPos, _predictedKnockbackDir, ContactFilter2D.noFilter, _predictWallHits, stepDist + 0.4f);
                    for (int i = 0; i < hitCount; i++)
                    {
                        Collider2D col = _predictWallHits[i].collider;
                        if (col != null && !col.isTrigger && col.CompareTag("Wall"))
                        {
                            _predictedKnockbackForce *= 0.2f;
                            stepDist = Mathf.Max(0f, _predictWallHits[i].distance - 0.4f);
                            break;
                        }
                    }

                    Vector2 nextPos = (Vector2)curPos + _predictedKnockbackDir * stepDist;
                    transform.position = new Vector3(nextPos.x, nextPos.y, curPos.z);
                    _predictedKnockbackForce = Mathf.Max(0f, _predictedKnockbackForce - _predictedKnockbackDecel);
                }
                return;
            }

            // ノックバック中などは高速でサーバー位置に食らいつく
            float rate = isKnockback ? CLIENT_FOLLOW_RATE : 25f;
            float follow = 1f - Mathf.Exp(-rate * Time.fixedDeltaTime);
            Vector2 followed = Vector2.Lerp(curPos, serverPos, follow);
            transform.position = new Vector3(followed.x, followed.y, curPos.z);
            return;
        }

        // サーバー制御（ノックバック等）から通常移動に復帰した瞬間は、中途半端なズレを残さないようサーバー到達位置にスナップ
        if (_wasServerControlled)
        {
            _wasServerControlled = false;
            transform.position = new Vector3(serverPos.x, serverPos.y, curPos.z);
            curPos = transform.position;
            if (_agent != null)
            {
                _agent.ResetPath();
            }
        }

        _findPlayerTimer += Time.fixedDeltaTime;
        if (!IsTargetablePlayer(_playerObject) || _findPlayerTimer >= FIND_PLAYER_INTERVAL)
        {
            _findPlayerTimer = 0f;
            FindPlayer();
            if (_playerObject == null) return;
        }

        Moving();

        curPos = transform.position;
        float error = Vector2.Distance(curPos, serverPos);
        if (error > CLIENT_SNAP_DISTANCE)
        {
            transform.position = new Vector3(serverPos.x, serverPos.y, curPos.z);
        }
        else if (error > CLIENT_CORRECT_DISTANCE)
        {
            float correct = 1f - Mathf.Exp(-CLIENT_CORRECT_RATE * Time.fixedDeltaTime);
            Vector2 corrected = Vector2.Lerp(curPos, serverPos, correct);
            transform.position = new Vector3(corrected.x, corrected.y, curPos.z);
        }
    }

    public virtual void FixedUpdate()
    {
        if (!HasServerAuthority)
        {
            if (_localSimulationActive)
            {
                ClientSimulate();
            }
            else if (IsLightweightMode && LightweightHandle.HasServerPosition)
            {
                // ローカルシミュレーション無効の軽量敵はサーバー位置へ滑らかに追従
                Vector3 curPos = transform.position;
                float t = 1f - Mathf.Exp(-20f * Time.fixedDeltaTime);
                Vector2 next = Vector2.Lerp(curPos, LightweightHandle.ServerPosition, t);
                transform.position = new Vector3(next.x, next.y, curPos.z);
            }
            return;
        }

        UpdateSlowStatusServer();

        EnemyState curState = EnemyState;
        _cantMove = curState == EnemyState.knockback ||
                    curState == EnemyState.fall ||
                    curState == EnemyState.Wait;

        if (_cantMove)
        {
            _wasCantMove = true;
            if (curState == EnemyState.fall)
            {
                if (_rigidBody != null)
                {
                    _rigidBody.linearVelocity = Vector2.zero;
                    _rigidBody.angularVelocity = 0f;
                }
                if (_agent != null)
                {
                    _agent.ResetPath();
                }
            }
            return;
        }

        if (_wasCantMove)
        {
            _wasCantMove = false;
            if (_agent != null)
            {
                _agent.ResetPath();
            }
        }

        _findPlayerTimer += Time.fixedDeltaTime;
        if (!IsTargetablePlayer(_playerObject) || _findPlayerTimer >= FIND_PLAYER_INTERVAL)
        {
            _findPlayerTimer = 0f;
            FindPlayer();
            if (_playerObject == null) return;
        }

        Moving();
    }

    public virtual void Moving()
    {
        if (_target == null) return;

        if (_isFloating)
        {
            float t = Time.fixedDeltaTime * _inertiaStrangth;
            _rigidBody.linearVelocity = Vector2.Lerp(_rigidBody.linearVelocity, _saveDirection, t);
        }
        else
        {
            if (_agent != null && _agent.isActiveAndEnabled)
            {
                _agent.destination = _target.position;
            }
            _saveDirection = ((Vector2)_target.position - (Vector2)transform.position).normalized * (_moveSpeed * SlowSpeedMultiplier);
        }
    }
}
