using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

public enum MoveState
{
    Approach,  // 移動
    Stop,      // 停止
    Leave      // 離脱
}
public class KeepDistanceMove : EnemyMove
{
    //ロックオンのステート
    private MoveState _initState = MoveState.Approach;
    public MoveState InitState
    {
        get { return _initState; }
    }

    [Header("どれくらい離れたら再移動するか")]
    [SerializeField] private float _reStartDistance = 7;

    [Header("どれくらい近づいたら離れるか")]
    [SerializeField] private float _leaveDistance = 3;

    [Header("どれくらい離れたら離脱を止めるか")]
    [SerializeField] private float _leaveStopDistance = 5;


    private float _stoppingTime = 0.0f; //停止してる時間
    //次に撃つまでの時間
    private float _timeUntilNextShot = 2.0f;

    [Header("銃弾のオブジェクト")]
    [SerializeField] private GameObject _bulletObject = default;

    private SEManager _seManager = default;

    public override void Start()
    {
        base.Start();
        if (_playerObject == null)
        {
            FindPlayer();
        }
        if (_playerObject != null)
        {
            _direction = (_playerObject.transform.position - transform.position).normalized;
        }

        GameObject seManagerObject = GameObject.FindWithTag("SEManager");
        if (seManagerObject != null)
        {
            _seManager = seManagerObject.GetComponent<SEManager>();
        }
        _timeUntilNextShot = JsonSaver.Instance.EnemyJson.TimeUntilNextShot;
    } 
    public override void Moving()
    {
        if (!IsTargetablePlayer(_playerObject))
        {
            FindPlayer();
            if (_playerObject == null) return;
        }

        if (_target == null)
        {
            _target = _playerObject.transform;
            return;
        }
        float distance = Vector2.Distance(_playerObject.transform.position, this.transform.position);
        switch (_initState)
        {
            case MoveState.Approach:

                if (_target == null)
                {
                    return;
                }
                if (_agent != null && _agent.isActiveAndEnabled)
                {
                    _agent.destination = _target.position; //agentの目的地をtargetの座標にする
                }

                if (distance <= _keepDistance) //一定距離まで近づいたら停止
                {
                    _initState = MoveState.Stop;
                }
                break;

            case MoveState.Stop:

                //止まってる時間を加算
                _stoppingTime += Time.fixedDeltaTime;
                //停止時間が射撃時間を上回ったら射撃
                if (_stoppingTime >= _timeUntilNextShot)
                {
                    _stoppingTime = 0.0f;

                    // ネットワークマルチプレイ時はサーバーのみが弾を生成・スポーンする（クライアント側では生成しない）
                    if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening && !HasServerAuthority)
                    {
                        break;
                    }

                    if (!IsTargetablePlayer(_playerObject))
                    {
                        FindPlayer();
                    }
                    if (_playerObject == null || _bulletObject == null) break;

                    //方向を計算
                    _direction = (_playerObject.transform.position - transform.position).normalized;

                    if (EnemySyncManager.CanUseLightweightBulletSync(_bulletObject))
                    {
                        EnemySyncManager.SpawnLightweightBulletServer(_bulletObject, transform.position, _playerObject, _direction);
                    }
                    else
                    {
                        //銃弾を生成
                        GameObject bullet = Instantiate(_bulletObject, transform.position, Quaternion.identity);
                        //GameObjectからスクリプトを取得
                        EnemyShotBullet scriptOfBullet = bullet.GetComponent<EnemyShotBullet>();
                        //銃弾に方向を渡す（ターゲットとなるプレイヤーを渡す）
                        if (scriptOfBullet != null)
                        {
                            scriptOfBullet.DirectionSetting(_playerObject, _direction);
                        }
                        //ネットワークのコンポーネントを取得
                        NetworkObject nBullet = bullet.GetComponent<NetworkObject>();
                        //ネットワーク上にスポーンさせる
                        if (nBullet != null)
                        {
                            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
                            {
                                if (HasServerAuthority)
                                {
                                    nBullet.Spawn();
                                }
                            }
                        }
                    }

                    //音を再生（軽量モード時はホストローカル再生のみ、NGOモード時は全クライアントへ同期）
                    if (!IsLightweightMode && NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening && IsServer)
                    {
                        PlayShotSoundClientRpc();
                    }
                    else if (_seManager != null)
                    {
                        _seManager.PlayEnemyShotSound();
                    }
                }

                //距離が再起動距離を上回ったら移動
                if (distance > _reStartDistance)
                {
                    _initState = MoveState.Approach;
                }

                //プレイヤーが近づいてきたら移動
                if (distance <= _leaveDistance)
                {
                    _initState = MoveState.Leave;
                }
                break;

            case MoveState.Leave:

                _direction = (_playerObject.transform.position - transform.position).normalized * -1;
                Vector2 nextLeavePos = (Vector2)transform.position + _direction * _moveSpeed * 3 * Time.fixedDeltaTime;

                // 崖や落とし穴に自ら後退して落ちないよう、移動先がNavMesh上にある場合のみ後退する
                if (NavMesh.SamplePosition(nextLeavePos, out NavMeshHit leaveHit, 0.5f, NavMesh.AllAreas))
                {
                    transform.position = new Vector3(leaveHit.position.x, leaveHit.position.y, transform.position.z);
                }
                else
                {
                    // 背後に足場がない場合は無理に後退せず停止状態へ戻す
                    _initState = MoveState.Stop;
                    break;
                }

                if (distance > _leaveStopDistance)
                {
                    _initState = MoveState.Stop;
                }

                break;
        }
    }

    [ClientRpc]
    private void PlayShotSoundClientRpc()
    {
        if (_seManager == null)
        {
            GameObject seManagerObject = GameObject.FindWithTag("SEManager");
            if (seManagerObject != null)
            {
                _seManager = seManagerObject.GetComponent<SEManager>();
            }
        }
        if (_seManager != null)
        {
            _seManager.PlayEnemyShotSound();
        }
    }
}
