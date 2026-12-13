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
    private readonly Vector3[] _cornerBuffer = new Vector3[32];
    private int _cornerCount = 0;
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
    private const float TARGET_MOVED_SQR = 1.0f * 1.0f;
    private const float SELF_DISPLACED_SQR = 1.0f * 1.0f;
    private const float CORNER_ARRIVE_SQR = 0.2f * 0.2f;

    // 同一フレーム内で同じターゲット座標に対する NavMesh.SamplePosition 重複呼び出しをキャッシュ
    private static int s_targetCacheFrame = -1;
    private static Vector2 s_cachedTargetQuery;
    private static bool s_cachedTargetHasHit;
    private static Vector3 s_cachedTargetHitPos;

    // シーンに NavMesh が存在するかのキャッシュ（シーン切替時に自動リセット）
    private static int s_sceneNavMeshHandle = -1;
    private static bool s_sceneHasNavMesh = true;

    /// <summary>
    /// クライアント側でもローカルに移動計算を行うか(雑魚敵のローカルシミュレーション用)
    /// </summary>
    public bool LocalSimulation { get; set; } = false;
    private bool CanSimulate => IsServer || LocalSimulation || (_enemyMove != null && _enemyMove.IsLightweightMode);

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
        // 全敵が同一フレームで経路再計算してスパイクするのを防ぐため初期タイマーを分散
        _repathTimer = Random.Range(0f, Mathf.Max(0.05f, _repathInterval));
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
        _cornerCount = 0;
        _currentCornerIndex = 0;
        _repathTimer = _repathInterval;
        _lastTargetPos = Vector2.positiveInfinity;
        _lastCurrentPos = Vector2.positiveInfinity;
    }

    private float GetAdaptiveRepathInterval()
    {
        int active = EnemySyncManager.ActiveLightweightEnemyCount;
        if (active > 300) return Mathf.Max(_repathInterval, 0.60f);
        if (active > 150) return Mathf.Max(_repathInterval, 0.45f);
        if (active > 60) return Mathf.Max(_repathInterval, 0.30f);
        return _repathInterval;
    }

    private static bool TrySampleTargetNavMeshCached(Vector2 target, out Vector3 hitPos)
    {
        int frame = Time.frameCount;
        if (s_targetCacheFrame == frame && (target - s_cachedTargetQuery).sqrMagnitude <= 0.04f)
        {
            hitPos = s_cachedTargetHitPos;
            return s_cachedTargetHasHit;
        }

        bool found = NavMesh.SamplePosition(target, out NavMeshHit targetHit, TARGET_SAMPLE_RADIUS, NavMesh.AllAreas);
        if (!found)
        {
            found = NavMesh.SamplePosition(target, out targetHit, TARGET_SAMPLE_FALLBACK_RADIUS, NavMesh.AllAreas);
        }

        s_targetCacheFrame = frame;
        s_cachedTargetQuery = target;
        s_cachedTargetHasHit = found;
        s_cachedTargetHitPos = found ? targetHit.position : Vector3.zero;
        hitPos = s_cachedTargetHitPos;
        return found;
    }

    private bool CheckSceneHasNavMesh(Vector2 current)
    {
        int handle = gameObject.scene.handle;
        if (s_sceneNavMeshHandle != handle)
        {
            s_sceneNavMeshHandle = handle;
            s_sceneHasNavMesh = NavMesh.SamplePosition(current, out _, SCENE_NAVMESH_CHECK_RADIUS, NavMesh.AllAreas);
        }
        return s_sceneHasNavMesh;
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
        if (_stoppingDistance > 0f && (current - target).sqrMagnitude <= _stoppingDistance * _stoppingDistance)
        {
            return;
        }

        _repathTimer += Time.fixedDeltaTime;

        float effectiveRepathInterval = GetAdaptiveRepathInterval();
        bool targetMovedFar = (_lastTargetPos - target).sqrMagnitude > TARGET_MOVED_SQR;
        bool selfDisplacedFar = (_lastCurrentPos - current).sqrMagnitude > SELF_DISPLACED_SQR;
        bool hasNoPath = _cornerCount == 0 || _path.status == NavMeshPathStatus.PathInvalid;

        // 一定時間経過、目的地/現在地が大きく変化、または経路が空のときのみNavMesh経路を再計算
        if (_repathTimer >= effectiveRepathInterval || targetMovedFar || selfDisplacedFar || hasNoPath)
        {
            _repathTimer = 0f;
            _lastTargetPos = target;
            _currentCornerIndex = 0;

            _hasValidNavMeshNearSelf = NavMesh.SamplePosition(current, out NavMeshHit startHit, START_SAMPLE_RADIUS, NavMesh.AllAreas);
            if (_hasValidNavMeshNearSelf)
            {
                _nearestNavMeshPos = startHit.position;

                if (TrySampleTargetNavMeshCached(target, out Vector3 targetHitPos))
                {
                    NavMesh.CalculatePath(startHit.position, targetHitPos, NavMesh.AllAreas, _path);
                    if (_path.status == NavMeshPathStatus.PathInvalid)
                    {
                        _path.ClearCorners();
                        _cornerCount = 0;
                    }
                    else
                    {
                        // GetCornersNonAlloc でヒープアロケーションを完全ゼロ化
                        _cornerCount = _path.GetCornersNonAlloc(_cornerBuffer);
                        if (_cornerCount > 1 && (current - (Vector2)_cornerBuffer[0]).sqrMagnitude <= CORNER_ARRIVE_SQR)
                        {
                            _currentCornerIndex = 1;
                        }
                    }
                }
                else
                {
                    _path.ClearCorners();
                    _cornerCount = 0;
                }
            }
            else
            {
                _path.ClearCorners();
                _cornerCount = 0;
            }
        }

        // 経路が見つからなかった場合の安全なフォールバック
        if (_cornerCount == 0 || _path.status == NavMeshPathStatus.PathInvalid)
        {
            if (_hasValidNavMeshNearSelf)
            {
                // NavMeshが存在するステージでは、崖や穴を無視してtargetへ直進させない。
                // ノックバック等でNavMesh外へ少し出た場合のみ、最寄りのNavMesh上へ安全に戻す。
                if ((current - _nearestNavMeshPos).sqrMagnitude > 0.15f * 0.15f)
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
            if (!CheckSceneHasNavMesh(current))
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
        if (_currentCornerIndex < _cornerCount)
        {
            Vector2 targetCorner = _cornerBuffer[_currentCornerIndex];
            float distSqrToCorner = (current - targetCorner).sqrMagnitude;

            // 経由地に近づいたら次の経由地へ
            if (distSqrToCorner <= CORNER_ARRIVE_SQR && _currentCornerIndex < _cornerCount - 1)
            {
                _currentCornerIndex++;
                targetCorner = _cornerBuffer[_currentCornerIndex];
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
