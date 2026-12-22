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
    private static readonly RaycastHit2D[] s_fallbackWallHits = new RaycastHit2D[4];
    private static readonly float[] s_fallbackMidRatios = { 0.7f, 0.4f };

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
        bool isStuckAtSingleCorner = _cornerCount == 1
            && (current - (Vector2)_cornerBuffer[0]).sqrMagnitude <= CORNER_ARRIVE_SQR
            && (current - target).sqrMagnitude > CORNER_ARRIVE_SQR;
        bool hasNoPath = _cornerCount == 0 || _path.status == NavMeshPathStatus.PathInvalid || isStuckAtSingleCorner;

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
                    if (!TryBuildValidPath(startHit.position, targetHitPos, current))
                    {
                        // ターゲットが壁際・崖際等で到達不能な点にスナップされた場合、中間点へ寄せて代替経路を探索する
                        bool recovered = false;
                        for (int r = 0; r < s_fallbackMidRatios.Length; r++)
                        {
                            Vector2 mid = Vector2.Lerp(current, target, s_fallbackMidRatios[r]);
                            if (NavMesh.SamplePosition(mid, out NavMeshHit midHit, TARGET_SAMPLE_RADIUS, NavMesh.AllAreas)
                                && TryBuildValidPath(startHit.position, midHit.position, current))
                            {
                                recovered = true;
                                break;
                            }
                        }

                        if (!recovered)
                        {
                            _path.ClearCorners();
                            _cornerCount = 0;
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
        bool isInvalidOrStuck = _cornerCount == 0
            || _path.status == NavMeshPathStatus.PathInvalid
            || (_cornerCount == 1
                && (current - (Vector2)_cornerBuffer[0]).sqrMagnitude <= CORNER_ARRIVE_SQR
                && (current - target).sqrMagnitude > CORNER_ARRIVE_SQR);
        if (isInvalidOrStuck)
        {
            float effectiveSpeed = _moveSpeed * (_enemyMove != null ? _enemyMove.SlowSpeedMultiplier : 1f);

            if (_hasValidNavMeshNearSelf)
            {
                // ノックバック等でNavMesh外へ少し出た場合は最寄りのNavMesh上へ安全に戻す
                if ((current - _nearestNavMeshPos).sqrMagnitude > 0.15f * 0.15f)
                {
                    Vector2 safePos = Vector2.MoveTowards(current, _nearestNavMeshPos, effectiveSpeed * Time.fixedDeltaTime);
                    transform.position = new Vector3(safePos.x, safePos.y, transform.position.z);
                    _lastCurrentPos = safePos;
                    return;
                }

                // NavMesh上かつターゲット方向の一歩先に安全な床とNavMeshがあり壁に塞がれていない場合のみ前進し、全員棒立ちを防ぐ
                if (TryStepSafelyTowardTarget(current, target, effectiveSpeed * Time.fixedDeltaTime, out Vector2 safeStep))
                {
                    transform.position = new Vector3(safeStep.x, safeStep.y, transform.position.z);
                    _lastCurrentPos = safeStep;
                    return;
                }

                _lastCurrentPos = current;
                return;
            }

            // シーンにNavMesh自体が一切存在しないテストシーン等のみ、従来通り直進移動を許可する
            if (!CheckSceneHasNavMesh(current))
            {
                Vector2 directDir = (target - current).normalized;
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
    /// NavMesh.CalculatePath を実行し、実際に移動可能なコーナー列が得られた場合のみ true を返す。
    /// </summary>
    private bool TryBuildValidPath(Vector3 startPos, Vector3 endPos, Vector2 current)
    {
        NavMesh.CalculatePath(startPos, endPos, NavMesh.AllAreas, _path);
        if (_path.status == NavMeshPathStatus.PathInvalid)
        {
            _cornerCount = 0;
            return false;
        }

        _cornerCount = _path.GetCornersNonAlloc(_cornerBuffer);
        if (_cornerCount <= 0)
        {
            return false;
        }

        if (_cornerCount == 1 && (current - (Vector2)_cornerBuffer[0]).sqrMagnitude <= CORNER_ARRIVE_SQR)
        {
            return false;
        }

        _currentCornerIndex = 0;
        if (_cornerCount > 1 && (current - (Vector2)_cornerBuffer[0]).sqrMagnitude <= CORNER_ARRIVE_SQR)
        {
            _currentCornerIndex = 1;
        }

        return true;
    }

    /// <summary>
    /// 経路計算失敗時に、崖や穴へ落ちず壁にもめり込まない安全な範囲でターゲット方向へ1ステップ前進できるか判定する。
    /// </summary>
    private static bool TryStepSafelyTowardTarget(Vector2 current, Vector2 target, float stepDistance, out Vector2 nextPos)
    {
        nextPos = current;
        if (stepDistance <= 0.0001f) return false;

        Vector2 toTarget = target - current;
        float distSqr = toTarget.sqrMagnitude;
        if (distSqr <= CORNER_ARRIVE_SQR) return false;

        Vector2 dir = toTarget / Mathf.Sqrt(distSqr);
        Vector2 candidate = Vector2.MoveTowards(current, target, stepDistance);

        // 崖落ち防止: 一歩先とその少し前方（0.35m先）に床があることを確認
        if (FallToCliff.HasActiveFallToCliff)
        {
            Vector2 probeAhead = current + dir * Mathf.Max(stepDistance, 0.35f);
            if (!FallToCliff.HasGroundAt(candidate, 0.45f, 0.45f) ||
                !FallToCliff.HasGroundAt(probeAhead, 0.35f, 0.35f))
            {
                return false;
            }
        }

        // NavMesh 上に留まることを確認
        if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, 0.55f, NavMesh.AllAreas))
        {
            return false;
        }
        if (((Vector2)hit.position - candidate).sqrMagnitude > 0.35f * 0.35f)
        {
            return false;
        }

        // 壁コライダーに塞がれていないことを確認
        int hitCount = Physics2D.Raycast(current, dir, ContactFilter2D.noFilter, s_fallbackWallHits, stepDistance + 0.35f);
        for (int i = 0; i < hitCount; i++)
        {
            Collider2D col = s_fallbackWallHits[i].collider;
            if (col != null && !col.isTrigger && col.CompareTag("Wall"))
            {
                return false;
            }
        }

        nextPos = candidate;
        return true;
    }

    /// <summary>
    /// 速度を上げる
    /// </summary>
    /// <param name="speed"></param>
    public float MoveSpeed => _moveSpeed;

    public void SetMoveSpeed(float speed)
    {
        _moveSpeed = Mathf.Max(0f, speed);
    }

    public void SpeedUp(float speed)
    {
        _moveSpeed += speed;
    }
}
