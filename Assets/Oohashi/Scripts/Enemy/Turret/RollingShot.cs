using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class RollingShot : NetworkBehaviour
{
    #region Serialize変数
    [SerializeField, Header("何秒に一回攻撃するか")]
    private float _rollingTimeing = 2f;

    [SerializeField, Header("弾のオブジェクト")]
    private GameObject _bulletObj = default;

    [SerializeField, Header("何度刻みで弾を出すか")]
    private int _carveValue = 30;

    [SerializeField, Header("サバイバルモード時は1体につき同時1発のみ発射する")]
    private bool _singleBulletInSurvival = true;
    #endregion

    #region 変数
    private float _rollingAngle = 360;
    private float _initRollingWaitTime = 0;
    private GameObject _playerObject = default;
    private GameObject _activeSurvivalBullet = default;
    private LightweightEnemyHandle _lightweightHandle;
    private bool _lightweightHandleChecked;

    private bool HasServerAuthority
    {
        get
        {
            if (!_lightweightHandleChecked)
            {
                _lightweightHandleChecked = true;
                _lightweightHandle = GetComponent<LightweightEnemyHandle>();
            }
            bool isLightweight = _lightweightHandle != null && _lightweightHandle.IsLightweightActive;
            return isLightweight ? LightweightEnemyHandle.IsServerOrOffline : IsServer;
        }
    }
    #endregion

    #region 定数
    private readonly string PLAYER_TAG = "Player";
    #endregion

    private void Awake()
    {
        _playerObject = FindNearestPlayer();
    }

    private GameObject FindNearestPlayer()
    {
        GameObject[] players = GameObject.FindGameObjectsWithTag(PLAYER_TAG);
        GameObject nearest = null;
        float minDistance = float.MaxValue;
        foreach (GameObject p in players)
        {
            if (!EnemyMove.IsTargetablePlayer(p)) continue;
            float dist = Vector2.Distance(transform.position, p.transform.position);
            if (dist < minDistance)
            {
                minDistance = dist;
                nearest = p;
            }
        }
        return nearest;
    }

    private void Update()
    {
        if (!HasServerAuthority)
        {
            return;
        }
        if (_singleBulletInSurvival && SurvivalModeManager.Instance != null)
        {
            // サバイバルモードでは1体につき同時1発のみ発射（前の弾が消えるまで次を撃たない）
            if (_activeSurvivalBullet != null)
            {
                return;
            }

            if (_initRollingWaitTime > _rollingTimeing)
            {
                _initRollingWaitTime = 0;
                _playerObject = FindNearestPlayer();
                if (_playerObject == null || _bulletObj == null) return;

                Vector2 dir = ((Vector2)(_playerObject.transform.position - transform.position)).normalized;
                if (dir.sqrMagnitude < 0.0001f)
                {
                    dir = Vector2.right;
                }

                if (EnemySyncManager.CanUseLightweightBulletSync(_bulletObj))
                {
                    _activeSurvivalBullet = EnemySyncManager.SpawnLightweightBulletServer(_bulletObj, transform.position, _playerObject, dir);
                }
                else
                {
                    GameObject obj = Instantiate(_bulletObj, transform.position, Quaternion.identity);
                    NetworkObject nBullet = obj.GetComponent<NetworkObject>();
                    if (nBullet != null)
                    {
                        nBullet.Spawn();
                    }
                    HomingBullet homing = obj.GetComponent<HomingBullet>();
                    if (homing != null)
                    {
                        homing.DirectionSetting(_playerObject, dir);
                    }
                    _activeSurvivalBullet = obj;
                }
            }
            else
            {
                _initRollingWaitTime += Time.deltaTime;
            }
            return;
        }

        if (_initRollingWaitTime > _rollingTimeing)
        {
            _initRollingWaitTime = 0;
            _playerObject = FindNearestPlayer();
            if (_bulletObj == null) return;

            bool useLightweightBullet = EnemySyncManager.CanUseLightweightBulletSync(_bulletObj);
            for (int i = 0; i < _rollingAngle; i += _carveValue)
            {
                float angleDeg = i;
                float angleRad = angleDeg * Mathf.Deg2Rad; // ラジアンに変換
                Vector2 bulletDirection = new Vector2(Mathf.Cos(angleRad), Mathf.Sin(angleRad));

                if (useLightweightBullet)
                {
                    EnemySyncManager.SpawnLightweightBulletServer(_bulletObj, transform.position, _playerObject, bulletDirection);
                }
                else
                {
                    GameObject obj = Instantiate(_bulletObj, transform.position, Quaternion.identity);
                    NetworkObject nBullet = obj.GetComponent<NetworkObject>();
                    if (nBullet != null)
                    {
                        nBullet.Spawn();
                    }
                    HomingBullet homing = obj.GetComponent<HomingBullet>();
                    if (homing != null)
                    {
                        homing.DirectionSetting(_playerObject, bulletDirection);
                    }
                }
            }
        }
        else
        {
            _initRollingWaitTime += Time.deltaTime;
        }
    }
}
