using UnityEngine;
using Unity.Netcode;
/// <summary>
/// ウェーブ内に登場する敵に継承させるスクリプト
/// </summary>
public class WaveObj : NetworkBehaviour
{
    [SerializeField, Header("取得")]
    private EnemySpawnAnim _enemySpawnAnim;
    /// <summary>
    /// オブジェクトの生存判定用メソッド
    /// </summary>
    /// <returns>生きてるならtrue,死んでるならfalse</returns>
    public bool IsEnd()
    {       
        if (gameObject)
        {
            return this == null || gameObject == null;
        }

        return true;
    }
    public override void OnNetworkSpawn()
    {
        if (IsServer)
        {
            PopAnim();
        }
    }
    public void PopAnim()
    {
        if (_enemySpawnAnim == null)
        {
            _enemySpawnAnim = GetComponent<EnemySpawnAnim>();
        }
        if (_enemySpawnAnim == null) return;

        if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening && IsSpawned)
        {
            if (IsServer)
            {
                _enemySpawnAnim.StartAnimClientRpc();
                // Dedicated Server (IsServer && !IsClient) では ClientRpc が自身で実行されないため、
                // サーバー側のコライダー有効化・EnemyState 解除をローカルでも必ず開始する
                if (!IsClient)
                {
                    _enemySpawnAnim.StartAnimLocal();
                }
            }
        }
        else
        {
            _enemySpawnAnim.StartAnimLocal();
        }
    }

    /// <summary>
    /// 軽量同期モード用：RPCを使わずローカルでスポーンアニメーションを開始する。
    /// </summary>
    public void PopAnimLocal()
    {
        if (_enemySpawnAnim == null)
        {
            _enemySpawnAnim = GetComponent<EnemySpawnAnim>();
        }
        if (_enemySpawnAnim != null)
        {
            _enemySpawnAnim.StartAnimLocal();
        }
    }
}
