using UnityEngine;

/// <summary>
/// ステージプレハブ（SurvivalStage.prefab 等）内に配置し、
/// サバイバルモードの敵が出現する地点とランダム出現半径を定義するコンポーネント。
/// Scene ビューで円形 Gizmo として出現範囲を確認しながら配置・調整できる。
/// </summary>
public class SurvivalEnemySpawnPoint : MonoBehaviour
{
    [Tooltip("このスポーンポイントを中心に敵がランダム出現する半径（m）")]
    [Min(0.5f)] [SerializeField] private float _spawnRadius = 3.5f;

    [Tooltip("このポイントを有効にする最小プレイヤー人数（1 = ソロから有効、2以上 = マルチ人数が多い時のみ追加有効）")]
    [Range(1, 8)] [SerializeField] private int _minPlayerCount = 1;

    [Tooltip("Scene ビューでの Gizmo 表示色")]
    [SerializeField] private Color _gizmoColor = new Color(1f, 0.38f, 0.24f, 0.85f);

    public float SpawnRadius => Mathf.Max(0.5f, _spawnRadius);
    public int MinPlayerCount => Mathf.Max(1, _minPlayerCount);
    public Vector3 WorldCenter => transform.position;

    /// <summary>
    /// 現在のプレイヤー人数に対してこのスポーンポイントを使用してよいか。
    /// </summary>
    public bool IsEligibleForPlayerCount(int playerCount)
    {
        return isActiveAndEnabled && gameObject.activeInHierarchy && Mathf.Max(1, playerCount) >= MinPlayerCount;
    }

    /// <summary>
    /// スポーンポイントの円形範囲内から安全なランダム出現座標を1点サンプリングする。
    /// </summary>
    public Vector2 SampleRandomPosition(SurvivalArenaLocator locator)
    {
        Vector3 center = transform.position;
        float radius = SpawnRadius;

        for (int attempt = 0; attempt < 8; attempt++)
        {
            Vector2 offset = Random.insideUnitCircle * radius;
            Vector3 candidate = new Vector3(center.x + offset.x, center.y + offset.y, 0f);
            if (locator == null || locator.IsSafeFloorPoint(candidate))
            {
                return new Vector2(candidate.x, candidate.y);
            }
        }

        if (locator != null)
        {
            Vector3 fallback = locator.ResolveNearestSafeFloorPoint(center, SurvivalPlayerAgent.ActiveAgents);
            return new Vector2(fallback.x, fallback.y);
        }

        return new Vector2(center.x, center.y);
    }

#if UNITY_EDITOR
    private void OnDrawGizmos()
    {
        DrawSpawnCircle(selected: false);
    }

    private void OnDrawGizmosSelected()
    {
        DrawSpawnCircle(selected: true);
    }

    private void DrawSpawnCircle(bool selected)
    {
        Color col = _gizmoColor;
        col.a = selected ? 1f : 0.45f;
        Gizmos.color = col;

        Vector3 center = transform.position;
        float r = SpawnRadius;
        const int segments = 32;
        Vector3 prev = center + new Vector3(r, 0f, 0f);
        for (int i = 1; i <= segments; i++)
        {
            float rad = (Mathf.PI * 2f * i) / segments;
            Vector3 next = center + new Vector3(Mathf.Cos(rad) * r, Mathf.Sin(rad) * r, 0f);
            Gizmos.DrawLine(prev, next);
            prev = next;
        }

        Gizmos.DrawWireSphere(center, 0.35f);
    }
#endif
}
