using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// サバイバルモードのマップ上で、イベントオブジェクト（祭壇・宝箱等）やイベント周囲の敵一斉湧きに使える
/// 「壁・穴の上を避け、NavMesh上かつプレイヤーや他イベントと適切な距離を保った安全座標」を抽選するヘルパー。
/// </summary>
public class SurvivalArenaLocator
{
    private const float NavMeshCheckRadius = 80f;
    private const float PointNavMeshSnapRadius = 2.5f;
    private const float ObstacleCheckRadius = 0.65f;

    private readonly Collider2D[] _overlapBuffer = new Collider2D[8];

    /// <summary>
    /// 現在のアリーナ基準中心座標（稼働中スポナー位置、なければ生存プレイヤー重心）を返す。
    /// </summary>
    public Vector3 ResolveArenaCenter(IReadOnlyList<SurvivalPlayerAgent> activeAgents)
    {
        var primarySpawner = ZombiModeSummonEnemy.Primary;
        if (primarySpawner != null)
        {
            return primarySpawner.transform.position;
        }

        if (activeAgents != null && activeAgents.Count > 0)
        {
            Vector3 sum = Vector3.zero;
            int valid = 0;
            for (int i = 0; i < activeAgents.Count; i++)
            {
                if (activeAgents[i] == null) continue;
                sum += activeAgents[i].transform.position;
                valid++;
            }
            if (valid > 0)
            {
                return sum / valid;
            }
        }

        return Vector3.zero;
    }

    /// <summary>
    /// ワールドイベント（祭壇・宝箱など）を配置する安全な1点を抽選する。
    /// </summary>
    public bool TrySampleEventPosition(
        IReadOnlyList<SurvivalPlayerAgent> activeAgents,
        IReadOnlyList<Vector3> avoidPositions,
        out Vector3 result,
        float minRadiusFromCenter = 3.5f,
        float maxRadiusFromCenter = 11.0f,
        float minDistanceFromPlayers = 4.0f,
        float minDistanceFromAvoid = 6.0f,
        int maxAttempts = 24)
    {
        Vector3 center = ResolveArenaCenter(activeAgents);
        bool sceneHasNavMesh = NavMesh.SamplePosition(center, out _, NavMeshCheckRadius, NavMesh.AllAreas);

        float safeMinR = Mathf.Max(0.5f, minRadiusFromCenter);
        float safeMaxR = Mathf.Max(safeMinR + 0.5f, maxRadiusFromCenter);
        float minPlayerSqr = minDistanceFromPlayers * minDistanceFromPlayers;
        float minAvoidSqr = minDistanceFromAvoid * minDistanceFromAvoid;

        Vector3 bestFallback = center;
        float bestFallbackScore = -1f;

        int attempts = Mathf.Max(4, maxAttempts);
        for (int i = 0; i < attempts; i++)
        {
            float angle = Random.Range(0f, Mathf.PI * 2f);
            float dist = Mathf.Sqrt(Random.Range(0f, 1f)) * (safeMaxR - safeMinR) + safeMinR;
            Vector3 candidate = new Vector3(
                center.x + Mathf.Cos(angle) * dist,
                center.y + Mathf.Sin(angle) * dist,
                0f);

            if (!TrySnapAndValidateWalkable(candidate, sceneHasNavMesh, out Vector3 snapped))
            {
                continue;
            }

            float nearestPlayerSqr = ComputeNearestAgentDistanceSqr(snapped, activeAgents);
            float nearestAvoidSqr = ComputeNearestPointDistanceSqr(snapped, avoidPositions);

            if (nearestPlayerSqr >= minPlayerSqr && nearestAvoidSqr >= minAvoidSqr)
            {
                result = snapped;
                return true;
            }

            float score = Mathf.Min(nearestPlayerSqr, nearestAvoidSqr);
            if (score > bestFallbackScore)
            {
                bestFallbackScore = score;
                bestFallback = snapped;
            }
        }

        if (bestFallbackScore >= 0f)
        {
            result = bestFallback;
            return true;
        }

        result = center;
        return false;
    }

    /// <summary>
    /// 指定した中心点（イベント座標など）の周囲リング上に、敵を一斉スポーンさせるための安全な複数座標を生成する。
    /// </summary>
    public void SampleBurstPositionsAround(
        Vector3 center,
        int desiredCount,
        float minRadius,
        float maxRadius,
        List<Vector3> outputBuffer)
    {
        if (outputBuffer == null) return;
        outputBuffer.Clear();
        if (desiredCount <= 0) return;

        bool sceneHasNavMesh = NavMesh.SamplePosition(center, out _, NavMeshCheckRadius, NavMesh.AllAreas);
        float safeMinR = Mathf.Max(1.0f, minRadius);
        float safeMaxR = Mathf.Max(safeMinR + 0.5f, maxRadius);
        float baseAngleOffset = Random.Range(0f, Mathf.PI * 2f);
        float angleStep = (Mathf.PI * 2f) / desiredCount;
        const float minSeparationSqr = 1.1f * 1.1f;
        Vector3 arenaCenter = ResolveArenaCenter(SurvivalPlayerAgent.ActiveAgents);

        for (int i = 0; i < desiredCount; i++)
        {
            Vector3 chosen = center;
            bool found = false;

            for (int retry = 0; retry < 8; retry++)
            {
                float jitterAngle = Random.Range(-0.35f, 0.35f) * angleStep;
                float angle = baseAngleOffset + angleStep * i + jitterAngle + retry * 0.6f;
                float radius = Random.Range(safeMinR, safeMaxR);
                Vector3 candidate = new Vector3(
                    center.x + Mathf.Cos(angle) * radius,
                    center.y + Mathf.Sin(angle) * radius,
                    0f);

                if (TrySnapAndValidateWalkable(candidate, sceneHasNavMesh, out Vector3 snapped)
                    && !IsTooCloseToAny(snapped, outputBuffer, minSeparationSqr))
                {
                    chosen = snapped;
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                // 中心(0,0,0)の1点へ複数体が固まらないよう、アリーナ中心周囲の安全なリングから分散再探索する
                for (int fallbackRetry = 0; fallbackRetry < 12; fallbackRetry++)
                {
                    float angle = baseAngleOffset + angleStep * i + fallbackRetry * 0.73f;
                    float radius = Random.Range(2.0f, Mathf.Max(4.5f, safeMaxR * 0.85f));
                    Vector3 candidate = new Vector3(
                        arenaCenter.x + Mathf.Cos(angle) * radius,
                        arenaCenter.y + Mathf.Sin(angle) * radius,
                        0f);

                    if (TrySnapAndValidateWalkable(candidate, sceneHasNavMesh, out Vector3 snapped)
                        && !IsTooCloseToAny(snapped, outputBuffer, minSeparationSqr))
                    {
                        chosen = snapped;
                        found = true;
                        break;
                    }
                }
            }

            if (!found)
            {
                // 最終フォールバックでも同一座標(0,0,0)に重ねず、わずかに散らした安全床を探す
                float fallbackAngle = baseAngleOffset + angleStep * i;
                Vector3 fallbackCandidate = new Vector3(
                    arenaCenter.x + Mathf.Cos(fallbackAngle) * Mathf.Max(1.8f, safeMinR * 0.6f),
                    arenaCenter.y + Mathf.Sin(fallbackAngle) * Mathf.Max(1.8f, safeMinR * 0.6f),
                    0f);
                Vector3 resolved = ResolveNearestSafeFloorPoint(fallbackCandidate, SurvivalPlayerAgent.ActiveAgents);
                if (!IsTooCloseToAny(resolved, outputBuffer, 0.45f * 0.45f))
                {
                    chosen = resolved;
                    found = true;
                }
                else if (outputBuffer.Count > 0)
                {
                    // 既に他の安全なスポーン地点が確保できている場合は、同一座標への重複追加を避けてスキップ
                    continue;
                }
                else
                {
                    chosen = resolved;
                    found = true;
                }
            }

            if (found)
            {
                outputBuffer.Add(chosen);
            }
        }
    }

    private static bool IsTooCloseToAny(Vector3 point, List<Vector3> existing, float minDistSqr)
    {
        for (int i = 0; i < existing.Count; i++)
        {
            Vector2 diff = (Vector2)existing[i] - (Vector2)point;
            if (diff.sqrMagnitude < minDistSqr)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 指定座標が落とし穴・崖・壁にかかっておらず、NavMesh上の安全な床であるかを判定する。
    /// </summary>
    public bool IsSafeFloorPoint(Vector3 point)
    {
        if (HasBlockingColliderOrHazard(point))
        {
            return false;
        }

        if (!HasSafeGroundMargin(point))
        {
            return false;
        }

        if (NavMesh.SamplePosition(point, out NavMeshHit hit, 0.55f, NavMesh.AllAreas))
        {
            Vector2 delta = (Vector2)hit.position - (Vector2)point;
            return delta.sqrMagnitude <= 0.30f;
        }

        return false;
    }

    /// <summary>
    /// 落下死地点（崖外・落とし穴など）から最寄りの安全な床座標へスナップして返す。
    /// すでに安全な床の上であればそのまま返す。
    /// </summary>
    public Vector3 ResolveNearestSafeFloorPoint(Vector3 position, IReadOnlyList<SurvivalPlayerAgent> activeAgents)
    {
        Vector3 flatPos = new Vector3(position.x, position.y, 0f);
        if (IsSafeFloorPoint(flatPos))
        {
            return flatPos;
        }

        Vector3 arenaCenter = ResolveArenaCenter(activeAgents);
        Vector3 snapped = flatPos;
        bool hasNavHit = NavMesh.SamplePosition(flatPos, out NavMeshHit navHit, 14f, NavMesh.AllAreas);
        if (hasNavHit)
        {
            snapped = new Vector3(navHit.position.x, navHit.position.y, 0f);
            if (!HasBlockingColliderOrHazard(snapped) && HasSafeGroundMargin(snapped))
            {
                return snapped;
            }
        }

        // 崖際や落とし穴の縁にある場合、アリーナ中心方向へ少しずつ引き寄せて安全な床を見つける
        Vector3 toCenter = arenaCenter - snapped;
        toCenter.z = 0f;
        Vector3 dir = toCenter.sqrMagnitude > 0.001f ? toCenter.normalized : Vector3.zero;
        for (int step = 1; step <= 8; step++)
        {
            Vector3 probe = snapped + dir * (step * 0.65f);
            if (NavMesh.SamplePosition(probe, out NavMeshHit stepHit, 1.8f, NavMesh.AllAreas))
            {
                Vector3 candidate = new Vector3(stepHit.position.x, stepHit.position.y, 0f);
                if (!HasBlockingColliderOrHazard(candidate) && HasSafeGroundMargin(candidate))
                {
                    return candidate;
                }
            }
        }

        return HasSafeGroundMargin(arenaCenter) ? arenaCenter : (hasNavHit ? snapped : arenaCenter);
    }

    private bool TrySnapAndValidateWalkable(Vector3 candidate, bool sceneHasNavMesh, out Vector3 validated)
    {
        validated = candidate;
        if (sceneHasNavMesh)
        {
            if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, PointNavMeshSnapRadius, NavMesh.AllAreas))
            {
                return false;
            }
            validated = new Vector3(hit.position.x, hit.position.y, 0f);
        }

        if (HasBlockingColliderOrHazard(validated))
        {
            return false;
        }

        if (!HasSafeGroundMargin(validated))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// FallToCliff が有効なステージにおいて、敵の足元および崖際マージン内に確実に床コライダーが存在するかを検証する。
    /// </summary>
    private static bool HasSafeGroundMargin(Vector2 point)
    {
        if (!FallToCliff.HasActiveFallToCliff)
        {
            return true;
        }

        if (!FallToCliff.HasGroundAt(point, 0.5f, 0.5f))
        {
            return false;
        }

        const float margin = 0.35f;
        return FallToCliff.HasGroundAt(new Vector2(point.x + margin, point.y), 0.2f, 0.2f)
            && FallToCliff.HasGroundAt(new Vector2(point.x - margin, point.y), 0.2f, 0.2f)
            && FallToCliff.HasGroundAt(new Vector2(point.x, point.y + margin), 0.2f, 0.2f)
            && FallToCliff.HasGroundAt(new Vector2(point.x, point.y - margin), 0.2f, 0.2f);
    }

    private bool HasBlockingColliderOrHazard(Vector2 point)
    {
        var filter = new ContactFilter2D
        {
            useTriggers = true,
            useLayerMask = false,
        };
        int hitCount = Physics2D.OverlapCircle(point, ObstacleCheckRadius, filter, _overlapBuffer);
        for (int i = 0; i < hitCount; i++)
        {
            Collider2D col = _overlapBuffer[i];
            if (col == null) continue;

            // 落とし穴・崖ギミックの上には配置しない
            if (col.GetComponent<PlayerHoleFall>() != null ||
                col.GetComponentInParent<PlayerHoleFall>() != null ||
                col.GetComponent<EnemyFall>() != null ||
                col.CompareTag("Hole") ||
                col.CompareTag("Cliff"))
            {
                return true;
            }

            // プレイヤーや敵以外の非トリガー静的コライダー（壁・岩など）と重なる地点は除外
            if (!col.isTrigger && col.attachedRigidbody == null)
            {
                return true;
            }
        }
        return false;
    }

    private static float ComputeNearestAgentDistanceSqr(Vector3 pos, IReadOnlyList<SurvivalPlayerAgent> agents)
    {
        if (agents == null || agents.Count == 0) return float.MaxValue;
        float minSqr = float.MaxValue;
        for (int i = 0; i < agents.Count; i++)
        {
            var agent = agents[i];
            if (agent == null) continue;
            var st = agent.State;
            if (st != null && st.IsIncapacitated) continue;

            Vector2 diff = (Vector2)agent.transform.position - (Vector2)pos;
            if (diff.sqrMagnitude < minSqr)
            {
                minSqr = diff.sqrMagnitude;
            }
        }
        return minSqr;
    }

    private static float ComputeNearestPointDistanceSqr(Vector3 pos, IReadOnlyList<Vector3> points)
    {
        if (points == null || points.Count == 0) return float.MaxValue;
        float minSqr = float.MaxValue;
        for (int i = 0; i < points.Count; i++)
        {
            Vector2 diff = (Vector2)points[i] - (Vector2)pos;
            if (diff.sqrMagnitude < minSqr)
            {
                minSqr = diff.sqrMagnitude;
            }
        }
        return minSqr;
    }
}
