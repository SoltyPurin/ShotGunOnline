using UnityEngine;

/// <summary>
/// サバイバルモードでスポーンした敵の所属区分。
/// 通常ウェーブ進行（ZombiModeSummonEnemy）と突発ワールドイベントの敵を分離管理するために使用する。
/// </summary>
public enum SurvivalSpawnCategory : byte
{
    Wave = 0,
    EventAssault = 1,
    EventObjective = 2,
}

/// <summary>
/// イベント経由でスポーンされた敵オブジェクトに付与される識別タグコンポーネント。
/// </summary>
public class SurvivalSpawnedEnemyTag : MonoBehaviour
{
    public SurvivalSpawnCategory Category { get; private set; }
    public int EventInstanceId { get; private set; }
    public float SpawnTime { get; private set; }

    public void Initialize(SurvivalSpawnCategory category, int eventInstanceId)
    {
        Category = category;
        EventInstanceId = eventInstanceId;
        SpawnTime = Time.time;
    }
}
