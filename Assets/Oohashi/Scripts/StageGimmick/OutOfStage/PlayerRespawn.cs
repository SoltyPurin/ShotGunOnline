using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

public class PlayerRespawn : NetworkBehaviour
{
    [SerializeField, Header("ウェーブごとのステージ移動・リスポーン先リスト（レガシー互換用）")]
    private List<GameObject> _respawnPoints = new List<GameObject>();

    [SerializeField, Header("カメラのオブジェクト")]
    private GameObject _camera = default;

    // 現在のリスポーンポイントのインデックス（ウェーブ進行度）
    private int _currentRespawnIndex = 0;

    public int RespawnIndex
    {
        get { return _currentRespawnIndex; }
    }

    // 新ステージシステム用：現在アクティブなステージと同一ステージ内チェックポイント番号
    private StageController _activeStage = default;
    private int _intraStageRespawnIndex = 0;

    [SerializeField, Header("プレイヤーのオブジェクト")]
    private List<GameObject> _playerObjects = new List<GameObject>();

    public void Start()
    {
        // 新ステージシステム使用時は既に生成済みのStageControllerを取得
        if (_activeStage == null && StageController.ActiveStage != null)
        {
            _activeStage = StageController.ActiveStage;
        }

        // _respawnPoints がインスペクター未設定の場合、自身の子オブジェクト（First, Second, ...）を自動登録
        if (_respawnPoints == null || _respawnPoints.Count == 0)
        {
            _respawnPoints = new List<GameObject>();
            foreach (Transform child in transform)
            {
                _respawnPoints.Add(child.gameObject);
            }
        }
    }

    /// <summary>
    /// 新ステージシステムでステージが切り替わった際に呼ばれ、リスポーン参照先を新しいステージへ更新する。
    /// </summary>
    public void SetActiveStage(StageController stage)
    {
        _activeStage = stage;
        _intraStageRespawnIndex = 0;
    }

    /// <summary>
    /// 現在のウェーブのインデックスを加算（次のステージエリアへ進む）
    /// </summary>
    public void CountUp()
    {
        _currentRespawnIndex++;
        _intraStageRespawnIndex++;
        Debug.Log($"[PlayerRespawn] CountUp 実行。現在のステージIndex: {_currentRespawnIndex} (Stage内Index: {_intraStageRespawnIndex})");
    }

    /// <summary>
    /// リストまたはアクティブなStageControllerに登録されているリスポーンポイントにリスポーン・テレポートする
    /// </summary>
    public void Respawn()
    {
        if (IsServer)
        {
            int targetStageIndex = WaveManager._instance != null ? WaveManager._instance.WaveIndex : -1;
            RespawnClientRpc(_currentRespawnIndex, targetStageIndex, _intraStageRespawnIndex);
        }
        else
        {
            DoLocalRespawn(_currentRespawnIndex);
        }
    }

    /// <summary>
    /// 全クライアント端末で各自機プレイヤーのテレポートとカメラ移動を実行する
    /// </summary>
    [ClientRpc]
    private void RespawnClientRpc(int respawnIndex, int targetStageIndex, int intraStageIndex)
    {
        // クライアント側でも対象ステージが確実にロードされてからテレポートを実行する
        if (targetStageIndex >= 0 && WaveManager._instance != null && WaveManager._instance.UsesStageSequence)
        {
            WaveManager._instance.EnsureStageLoaded(targetStageIndex);
        }

        _currentRespawnIndex = respawnIndex;
        _intraStageRespawnIndex = intraStageIndex;
        DoLocalRespawn(_currentRespawnIndex);
    }

    private void DoLocalRespawn(int respawnIndex)
    {
        // 自端末のプレイヤーオブジェクトを取得してテレポート
        GameObject[] players = GameObject.FindGameObjectsWithTag("Player");
        bool localPlayerFound = false;

        foreach (GameObject p in players)
        {
            if (p == null) continue;

            NetworkObject netObj = p.GetComponent<NetworkObject>();
            if (netObj != null && netObj.IsOwner)
            {
                localPlayerFound = true;
                Vector2 targetPos = GetRespawnPosition(netObj, respawnIndex);

                // 慣性リセット
                Rigidbody2D rb = p.GetComponent<Rigidbody2D>();
                if (rb != null)
                {
                    rb.linearVelocity = Vector2.zero;
                }

                // 自機の位置を瞬間移動（ClientNetworkTransform で全端末へ同期）
                NetworkTransform netTransform = p.GetComponent<NetworkTransform>();
                if (netTransform != null)
                {
                    netTransform.Teleport(targetPos, Quaternion.identity, p.transform.localScale);
                }
                else
                {
                    p.transform.position = targetPos;
                }

                // 自端末のカメラを即座に移動
                MoveCamera(targetPos);
                Debug.Log($"[PlayerRespawn] 自プレイヤー ({p.name}) をステージ {respawnIndex} (位置: {targetPos}) にテレポートしました。");
                break;
            }
        }

        // オフラインまたは非ネットワーク環境時のフォールバック
        if (!localPlayerFound)
        {
            Vector2 fallbackPos = GetRespawnPosition(null, respawnIndex);
            if (players.Length > 0 && players[0] != null)
            {
                players[0].transform.position = fallbackPos;
            }
            MoveCamera(fallbackPos);
        }
    }

    /// <summary>
    /// プレイヤー情報とステージIndexに応じたリスポーン位置を取得する
    /// </summary>
    public Vector2 GetRespawnPosition(NetworkObject netObj, int index)
    {
        int playerNumber = 0;
        if (netObj != null)
        {
            PlayerNumberSave numberSave = netObj.GetComponent<PlayerNumberSave>();
            if (numberSave != null)
            {
                playerNumber = numberSave.MyNumber;
            }
            else
            {
                playerNumber = (int)netObj.OwnerClientId;
            }
        }

        // 0. 新ステージシステム使用時: 現在アクティブな StageController からリスポーン位置を取得
        StageController stage = _activeStage != null ? _activeStage : StageController.ActiveStage;
        if (stage != null)
        {
            return stage.GetRespawnPosition(playerNumber, _intraStageRespawnIndex);
        }

        // 1. シーンの StageSpawnPoints からプレイヤー番号に応じたスポーン地点を取得
        StageSpawnPoints stageSpawnPoints = StageSpawnPoints.Instance != null
            ? StageSpawnPoints.Instance
            : FindAnyObjectByType<StageSpawnPoints>();
        if (stageSpawnPoints != null)
        {
            Transform spawnPoint = stageSpawnPoints.GetSpawnPoint(playerNumber);
            if (spawnPoint != null)
            {
                return spawnPoint.position;
            }
        }

        // 2. レガシー本線: ウェーブごとのステージ移動先リスト (_respawnPoints: First, Second, Third...) を使用
        if (_respawnPoints != null && _respawnPoints.Count > 0)
        {
            int clampedIndex = Mathf.Clamp(index, 0, _respawnPoints.Count - 1);
            if (_respawnPoints[clampedIndex] != null)
            {
                Vector2 basePos = _respawnPoints[clampedIndex].transform.position;
                // プレイヤー同士が重なりすぎないよう、最大8人まで2列×4人でオフセット配置
                int slot = ((playerNumber % 8) + 8) % 8;
                int col = slot % 4;
                int row = slot / 4;
                float offsetX = (col % 2 == 0 ? -1f : 1f) * (col < 2 ? 0.8f : 1.8f);
                float offsetY = row == 0 ? 0.6f : -0.6f;
                return basePos + new Vector2(offsetX, offsetY);
            }
        }

        // 3. 最終フォールバック
        return transform.position;
    }

    /// <summary>
    /// 自機プレイヤーを即座に現在のリスポーン位置へテレポート・カメラ移動させる
    /// </summary>
    public Vector2 RespawnPlayerLocally(NetworkObject netObj)
    {
        Vector2 targetPos = GetRespawnPosition(netObj, _currentRespawnIndex);
        if (netObj != null)
        {
            NetworkTransform netTransform = netObj.GetComponent<NetworkTransform>();
            if (netTransform != null)
            {
                netTransform.Teleport(targetPos, Quaternion.identity, netObj.transform.localScale);
            }
            else
            {
                netObj.transform.position = targetPos;
            }

            Rigidbody2D rb = netObj.GetComponent<Rigidbody2D>();
            if (rb != null)
            {
                rb.linearVelocity = Vector2.zero;
            }
        }
        MoveCamera(targetPos);
        return targetPos;
    }

    public void MoveCamera(Vector2 pos)
    {
        if (_camera == null)
        {
            _camera = Camera.main != null ? Camera.main.gameObject : GameObject.FindWithTag("MainCamera");
        }
        if (_camera != null)
        {
            FollowingCameraToBurrel follow = _camera.GetComponent<FollowingCameraToBurrel>();
            if (follow != null)
            {
                follow.MovieMove(pos);
            }
            else
            {
                Vector3 camPos = pos;
                camPos.z = _camera.transform.position.z;
                _camera.transform.position = camPos;
            }
        }
    }

    [Rpc(SendTo.Server)]
    public void FallRespawnRpc(NetworkObjectReference fallPlayerRef)
    {
        FallRespawnClientRpc(fallPlayerRef, _currentRespawnIndex, _intraStageRespawnIndex);
    }

    [ClientRpc]
    private void FallRespawnClientRpc(NetworkObjectReference fallPlayerRef, int respawnIndex, int intraStageIndex)
    {
        _currentRespawnIndex = respawnIndex;
        _intraStageRespawnIndex = intraStageIndex;

        if (fallPlayerRef.TryGet(out NetworkObject netObj))
        {
            // 落下したプレイヤーの所有者（自機）のみが自身のテレポートとカメラ移動を実行する
            if (netObj.IsOwner)
            {
                // 現在のウェーブのステージ位置を取得
                Vector2 respawnPoint = GetRespawnPosition(netObj, _currentRespawnIndex);

                NetworkTransform netPlayer = netObj.GetComponent<NetworkTransform>();
                if (netPlayer != null)
                {
                    netPlayer.Teleport(respawnPoint, Quaternion.identity, netObj.transform.localScale);
                }
                else
                {
                    netObj.transform.position = respawnPoint;
                }

                Rigidbody2D rb = netObj.GetComponent<Rigidbody2D>();
                if (rb != null)
                {
                    rb.linearVelocity = Vector2.zero;
                }

                MoveCamera(respawnPoint);
            }
        }
    }
}
