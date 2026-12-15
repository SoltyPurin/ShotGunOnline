using Unity.Netcode;
using UnityEngine;

public class MiddleBossCharacterSpawner : NetworkBehaviour
{
    #region protected]
    protected GameObject _spawnBoss = default;
    public GameObject LastSpawnedBoss => _spawnBoss;
    #endregion

    [SerializeField, Header("スポーンさせるボス")]
    private GameObject _spawnBossPrefab = default;

    [SerializeField, Header("初登場後、雑魚の中に混ぜる？")]
    private bool _isSpawnWithZako = false;
    [SerializeField, Header("(雑魚の中に混ぜる場合)出現確率")]
    private int _spawnOdds = 10;

    public virtual void SpawnBoss()
    {
        if (NetworkManager.Singleton == null ||!NetworkManager.Singleton.IsServer)
        {
            return;
        }

        _spawnBoss = Instantiate(_spawnBossPrefab, this.transform.position, Quaternion.identity);
        NetworkObject nBoss = _spawnBoss.GetComponent<NetworkObject>();
        if (nBoss != null)
        {
            nBoss.Spawn(destroyWithScene: true);
            WaveObj waveObj = _spawnBoss.GetComponent<WaveObj>();
            if(waveObj != null)
            {
                waveObj.PopAnim();
            }

            if (SurvivalModeManager.Instance != null && _spawnBoss.TryGetComponent<EnemyTakeDamage>(out var takeDamage))
            {
                takeDamage.SetZombiMode();
                takeDamage.ApplySurvivalWaveScaling(SurvivalModeManager.Instance.GetEnemyHpMultiplier(isBossOrMidBoss: true));
            }
        }

        if (!_isSpawnWithZako)
        {
            return;
        }
        // SurvivalWaveConfig で敵テーブルを管理している場合はシーン全体探索を行わない
        if (SurvivalModeManager.Instance != null && SurvivalModeManager.Instance.WaveConfig != null)
        {
            return;
        }
        ZombiModeSummonEnemy[] summoner = FindObjectsByType<ZombiModeSummonEnemy>(FindObjectsSortMode.None);
        foreach (ZombiModeSummonEnemy useSummon in summoner)
        {
            useSummon.AdditionBossInList(_spawnBossPrefab, _spawnOdds);
        }
    }
}
