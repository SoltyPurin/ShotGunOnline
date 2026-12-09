using UnityEngine;
using UnityEngine.AI;

public class NavMesh2DAgent : Unity.Netcode.NetworkBehaviour
{
    [SerializeField, Header("移動速度")]
    private float _moveSpeed = 1.0f;

    [SerializeField, Header("どれくらい近づいたら止まるか")]
    private float _stoppingDistance = 0f;

    [SerializeField, Header("経路再計算インターバル(秒)")]
    private float _repathInterval = 0.15f;

    private EnemyMove _enemyMove = default;

    private Vector2 trace_area = Vector2.zero;
    private NavMeshPath _path;
    private int _currentCornerIndex = 0;
    private float _repathTimer = 0f;
    private Vector2 _lastTargetPos = Vector2.positiveInfinity;
    private Vector2 _lastCurrentPos = Vector2.positiveInfinity;
    private bool _hasValidNavMeshNearSelf = false;
    private Vector2 _nearestNavMeshPos = Vector2.zero;

    private const float START_SAMPLE_RADIUS = 3.0f;
    private const float TARGET_SAMPLE_RADIUS = 3.0f;
    private const float TARGET_SAMPLE_FALLBACK_RADIUS = 15.0f;
    private const float SCENE_NAVMESH_CHECK_RADIUS = 100.0f;

    /// <summary>
    /// クライアント側でもローカルに移動計算を行うか(雑魚敵のローカルシミュレーション用)
    /// </summary>
    public bool LocalSimulation { get; set; } = false;
    private bool CanSimulate => IsServer || LocalSimulation;

    public Vector2 destination
    {
        get { return trace_area; }
        set
        {
            trace_area = value;
            if (CanSimulate)
            {
                UpdateMovement(value);
            }
        }
    }

    private void Awake()
    {
        _path = new NavMeshPath();
    }

    private void Start()
    {
        _enemyMove = GetComponent<EnemyMove>();
    }

    public void Stop()
    {
        _moveSpeed = 0;
    }

    /// <summary>
    /// 保持している経路キャッシュをクリアし、次回の移動更新で必ず経路を再計算させる
    /// </summary>
    public void ResetPath()
    {
        if (_path != null)
        {
            _path.ClearCorners();
        }
        _currentCornerIndex = 0;
        _repathTimer = _repathInterval;
        _lastTargetPos = Vector2.positiveInfinity;
        _lastCurrentPos = Vector2.positiveInfinity;
    }

    public bool SetDestination(Vector2 target)
    {
        destination = target;
        return true;
    }

    /// <summary>
    /// FixedUpdateサイクルで呼び出される移動処理
    /// </summary>
    private void UpdateMovement(Vector2 target)
    {
        if (!CanSimulate) return;
        if (_enemyMove != null && _enemyMove.IsFloating) return;

        Vector2 current = transform.position;
        if (Vector2.Distance(current, target) <= _stoppingDistance)
        {
            return;
        }

        _repathTimer += Time.fixedDeltaTime;

        bool targetMovedFar = Vector2.Distance(_lastTargetPos, target) > 1.0f;
        bool selfDisplacedFar = Vector2.Distance(_lastCurrentPos, current) > 1.0f;
        bool hasNoPath = _path.corners == null || _path.corners.Length == 0 || _path.status == NavMeshPathStatus.PathInvalid;

        // 一定時間経過、目的地/現在地が大きく変化、または経路が空のときのみNavMesh経路を再計算
        if (_repathTimer >= _repathInterval || targetMovedFar || selfDisplacedFar || hasNoPath)
        {
            _repathTimer = 0f;
            _lastTargetPos = target;
            _currentCornerIndex = 0;

            _hasValidNavMeshNearSelf = NavMesh.SamplePosition(current, out NavMeshHit startHit, START_SAMPLE_RADIUS, NavMesh.AllAreas);
            if (_hasValidNavMeshNearSelf)
            {
                _nearestNavMeshPos = startHit.position;

                bool hasTargetOnNavMesh = NavMesh.SamplePosition(target, out NavMeshHit targetHit, TARGET_SAMPLE_RADIUS, NavMesh.AllAreas);
                if (!hasTargetOnNavMesh)
                {
                    hasTargetOnNavMesh = NavMesh.SamplePosition(target, out targetHit, TARGET_SAMPLE_FALLBACK_RADIUS, NavMesh.AllAreas);
                }

                if (hasTargetOnNavMesh)
                {
                    NavMesh.CalculatePath(startHit.position, targetHit.position, NavMesh.AllAreas, _path);
                    if (_path.status == NavMeshPathStatus.PathInvalid)
                    {
                        _path.ClearCorners();
                    }
                    else if (_path.corners.Length > 1 && Vector2.Distance(current, _path.corners[0]) <= 0.2f)
                    {
                        _currentCornerIndex = 1;
                    }
                }
                else
                {
                    _path.ClearCorners();
                }
            }
            else
            {
                _path.ClearCorners();
            }
        }

        // 経路が見つからなかった場合の安全なフォールバック
        if (_path.corners == null || _path.corners.Length == 0 || _path.status == NavMeshPathStatus.PathInvalid)
        {
            if (_hasValidNavMeshNearSelf)
            {
                // NavMeshが存在するステージでは、崖や穴を無視してtargetへ直進させない。
                // ノックバック等でNavMesh外へ少し出た場合のみ、最寄りのNavMesh上へ安全に戻す。
                if (Vector2.Distance(current, _nearestNavMeshPos) > 0.15f)
                {
                    Vector2 safePos = Vector2.MoveTowards(current, _nearestNavMeshPos, _moveSpeed * Time.fixedDeltaTime);
                    transform.position = new Vector3(safePos.x, safePos.y, transform.position.z);
                    _lastCurrentPos = safePos;
                }
                else
                {
                    _lastCurrentPos = current;
                }
                return;
            }

            // シーンにNavMesh自体が一切存在しないテストシーン等のみ、従来通り直進移動を許可する
            if (!NavMesh.SamplePosition(current, out _, SCENE_NAVMESH_CHECK_RADIUS, NavMesh.AllAreas))
            {
                Vector2 directDir = (target - current).normalized;
                float effectiveSpeed = _moveSpeed * (_enemyMove != null ? _enemyMove.SlowSpeedMultiplier : 1f);
                Vector2 nextDirect = current + directDir * effectiveSpeed * Time.fixedDeltaTime;
                transform.position = new Vector3(nextDirect.x, nextDirect.y, transform.position.z);
                _lastCurrentPos = nextDirect;
            }
            else
            {
                _lastCurrentPos = current;
            }
            return;
        }

        // 現在目指している経由地点（Corner）
        if (_currentCornerIndex < _path.corners.Length)
        {
            Vector2 targetCorner = _path.corners[_currentCornerIndex];
            float distToCorner = Vector2.Distance(current, targetCorner);

            // 経由地に近づいたら次の経由地へ
            if (distToCorner <= 0.2f && _currentCornerIndex < _path.corners.Length - 1)
            {
                _currentCornerIndex++;
                targetCorner = _path.corners[_currentCornerIndex];
            }

            // FixedDeltaTime で均一に移動（Time.deltaTimeの混入によるガタつきを防止）
            float effectiveSpeed = _moveSpeed * (_enemyMove != null ? _enemyMove.SlowSpeedMultiplier : 1f);
            Vector2 nextPos = Vector2.MoveTowards(current, targetCorner, effectiveSpeed * Time.fixedDeltaTime);
            transform.position = new Vector3(nextPos.x, nextPos.y, transform.position.z);
            _lastCurrentPos = nextPos;
        }
        else
        {
            _lastCurrentPos = current;
        }
    }

    /// <summary>
    /// 速度を上げる
    /// </summary>
    /// <param name="speed"></param>
    public void SpeedUp(float speed)
    {
        _moveSpeed += speed;
    }
}
