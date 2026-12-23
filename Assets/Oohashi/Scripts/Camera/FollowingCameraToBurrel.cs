using System.Collections.Generic;
using System.Collections;
using Unity.Netcode;
using UnityEngine;
public class FollowingCameraToBurrel : MonoBehaviour
{

    //ゾンビモードの時は全プレイヤーを検索し、全員の中心地点にカメラを置き、視野角を広げる
    #region 変数
    [SerializeField] private GameObject _burrel = default;
    [SerializeField] private GameObject _player = default;
    private GameObject _boss = default;
    private BossStateManagement _cachedBossStateMgmt = default;
    private GameObject _midiumBoss = default;
    [SerializeField] private float _followSpeed = 2;
    [SerializeField] private float _bossFollowSpeed = 20.0f;
    [SerializeField] private float _zoomFactor = 0.5f;
    [SerializeField] private float _maxSize = 20.0f;
    [SerializeField] private float _minSize = 10.0f;
    [SerializeField] private float _movieSize = 8.0f;
    [SerializeField, Header("ゾンビモードの時の最大視野角")]
    private float _zombiModeMaxFOV = 30;
    [SerializeField, Header("ゾンビモードの時の最低視野角")]
    private float _zombiModeMinFOV =15;

    private float _zoomSpeed = 10.0f;
    private PlayerStateManager _playerState = default;

    private Camera _camera;
    private bool _isBossWave = false;
    public bool IsBossWave
    {
        set { _isBossWave = value; }
    }
    private bool _isEnd = false;
    public bool IsEnd
    {
        set { _isEnd = value; }
    }
    private bool _isMovie = false;
    public bool IsMovie
    {
        set { _isMovie = value; }
    }
    private bool _isEndMovie = false;
    public bool IsEndMovie
    {
        set { _isEndMovie = value; }
    }

    private bool _isMidiumBoss = false;
    public bool IsMidiumBoss
    {
        set { _isMidiumBoss = value; }
    }

    private List<GameObject> _playersList = new List<GameObject>();

    private bool _isZombiMode = false;

    #endregion
    private void OnEnable()
    {
        _camera = GetComponent<Camera>();
    }

    /// <summary>
    /// 自プレイヤーがスポーンした瞬間に直接カメラターゲットを登録する
    /// </summary>
    public void SetTargetPlayer(GameObject player)
    {
        if (player == null) return;

        _player = player;
        _playerState = _player.GetComponent<PlayerStateManager>();

        // 銃身（GunBurrel）を探す
        Transform burrelTransform = _player.transform.Find("Burrel/GunBurrel");
        if (burrelTransform == null)
        {
            // フォールバック：子オブジェクトから再帰的に GunBurrel または Burrel を探す
            foreach (var child in _player.GetComponentsInChildren<Transform>())
            {
                if (child.name == "GunBurrel" || child.name == "Burrel")
                {
                    burrelTransform = child;
                    break;
                }
            }
        }

        if (burrelTransform != null)
        {
            _burrel = burrelTransform.gameObject;
        }
        else
        {
            // 最悪見つからなくてもプレイヤー自身をターゲットにする
            _burrel = _player;
        }

        // カメラ位置をプレイヤーの現在位置へ即時移動（初期瞬間移動）
        Vector3 initialPos = _burrel.transform.position;
        initialPos.z = transform.position.z;
        transform.position = initialPos;

        Debug.Log($"[FollowingCameraToBurrel] 自プレイヤー ({_player.name}) をカメラターゲットに設定しました (初期位置: {initialPos})");

        if (FindAnyObjectByType<SurvivalModeManager>())
        {
            StartCoroutine(RegisterPlayer());
            _maxSize = _zombiModeMaxFOV;
            _minSize = _zombiModeMinFOV;
            //_minSize = 10;
        }

    }

    /// <summary>
    /// 一瞬遅らせてからプレイヤーのオブジェクトを登録
    /// </summary>
    /// <returns></returns>
    private IEnumerator RegisterPlayer()
    {
        yield return null;
        _playersList.AddRange(GameObject.FindGameObjectsWithTag("Player"));
        _isZombiMode = true;
    }

    private void GetPlayer()
    {
        // プレイヤーが見当たらなかったら探索
        GameObject[] players = GameObject.FindGameObjectsWithTag("Player");

        foreach (GameObject p in players)
        {
            NetworkObject netObj = p.GetComponent<NetworkObject>();
            // ネットワーク対応のプレイヤーが居たら代入
            if (netObj != null && netObj.IsLocalPlayer)
            {
                _player = p;
                _playerState = _player.GetComponent<PlayerStateManager>();
                break;
            }
        }
    }
    private void LateUpdate()
    {
        if (_player == null)
        {
            GetPlayer();
            return; // プレイヤーがいない時は早期リターン
        }

        if (_playerState == null)
        {
            _playerState = _player.GetComponent<PlayerStateManager>();
        }

        if (!_burrel)
        {
            Transform burrelTransform = _player.transform.Find("Burrel/GunBurrel");
            if (burrelTransform != null) _burrel = burrelTransform.gameObject;
            return;
        }
        if (_playerState.PlayerState == PlayerState.Movie && !_isMovie && !_isEndMovie)
        {
            return;
        }
        if (!_burrel)
        {
            return;
        }

        if (_isEndMovie)
        {
            if (_boss == null)
            {
                _boss = GameObject.FindGameObjectWithTag("Boss") ?? GameObject.FindGameObjectWithTag("BossSprite");
            }
            if (_boss == null)
            {
                _isEndMovie = false;
                return;
            }
            _camera.orthographicSize = Mathf.Lerp(_camera.orthographicSize, _movieSize, Time.deltaTime * _zoomSpeed);

            Vector3 targetPosition = _boss.transform.position;
            targetPosition.z = transform.position.z;

            transform.position = Vector3.Lerp(transform.position, targetPosition, _bossFollowSpeed * Time.deltaTime);
        }
        else if (_isBossWave && !_isMovie) // ボスのウェーブであればボスとプレイヤーにカメラを合わせる
        {
            if (_boss == null)
            {
                _boss = GameObject.FindGameObjectWithTag("Boss") ?? GameObject.FindGameObjectWithTag("BossSprite");
                _cachedBossStateMgmt = null;
            }

            // ボスが存在しない（既に倒されて破棄された）場合、ボス追従を解除して通常カメラに戻す
            if (_boss == null)
            {
                _isBossWave = false;
                _cachedBossStateMgmt = null;
                return;
            }

            // ボスのステートを確認（死亡ステートなら追従を解除して通常カメラに戻す）
            if (_cachedBossStateMgmt == null)
            {
                _cachedBossStateMgmt = _boss.GetComponent<BossStateManagement>() ?? _boss.GetComponentInParent<BossStateManagement>();
            }
            if (_cachedBossStateMgmt != null && _cachedBossStateMgmt.CurrentState == BossStateManagement.BossState.Death)
            {
                _isBossWave = false;
                _boss = null;
                _cachedBossStateMgmt = null;
                return;
            }

            UpdateBossSharedCameraTarget(_boss.transform.position);
        }
        else if (_isMidiumBoss)
        {
            if (_midiumBoss == null)
            {
                _midiumBoss = GameObject.FindWithTag("MediumArmor");
            }
            if (_midiumBoss == null)
            {
                // 中ボスがいないならフラグを下ろして通常カメラに戻す
                _isMidiumBoss = false;
                return;
            }
            UpdateBossSharedCameraTarget(_midiumBoss.transform.position);
        }
        else
        {
            Vector3 targetPosition = _burrel.transform.position;
            targetPosition.z = transform.position.z;
                transform.position = Vector3.Lerp(transform.position, targetPosition, _followSpeed * Time.deltaTime);
            if (_camera != null)
            {
                _camera.orthographicSize = Mathf.Lerp(_camera.orthographicSize, _minSize, Time.deltaTime * _zoomSpeed);
            }
        }
    }

    /// <summary>
    /// ボス／中ボスとプレイヤーの中間点を追従する（ステージ外へ飛んでもカメラが暗闇へ外れないよう距離・異常値をクランプ）
    /// </summary>
    private void UpdateBossSharedCameraTarget(Vector3 bossPos)
    {
        if (float.IsNaN(bossPos.x) || float.IsNaN(bossPos.y) || float.IsInfinity(bossPos.x) || float.IsInfinity(bossPos.y))
        {
            bossPos = _player.transform.position;
        }

        Vector3 toBoss = bossPos - _player.transform.position;
        toBoss.z = 0f;
        float distance = toBoss.magnitude;
        Vector3 clampedHalfOffset = Vector3.ClampMagnitude(toBoss * 0.5f, 9.5f);
        Vector3 targetPosition = _player.transform.position + clampedHalfOffset;
        targetPosition.z = transform.position.z;

        transform.position = Vector3.Lerp(transform.position, targetPosition, _bossFollowSpeed * Time.deltaTime);

        if (_camera != null)
        {
            float targetSize = Mathf.Clamp(Mathf.Min(distance, 24f) * _zoomFactor, _minSize, _maxSize);
            _camera.orthographicSize = Mathf.Lerp(_camera.orthographicSize, targetSize, Time.deltaTime * _zoomSpeed);
        }
    }

    /// <summary>
    /// サバイバルモードの時のカメラ、全部のプレイヤーの中心地点にカメラを置き、視野角を広げる
    /// </summary>
    private void UpdateZombiModeCameraTarget()
    {
        //CheckAndUnlockDeathPlayer();
        //Vector3 targetPosition = ReturnAllPlayersCenter();
        //targetPosition.z = transform.position.z;
        //transform.position = Vector3.Lerp(transform.position, targetPosition, _bossFollowSpeed * Time.deltaTime);
        //Vector3 toCamera = transform.position - MostFarPlayerPos();
        //toCamera.z = 0f;
        //float distance = toCamera.magnitude;
        //if( _camera != null)
        //{
        //    float targetSize = Mathf.Clamp(distance * 1.5f, _minSize, _maxSize);
        //    _camera.orthographicSize = Mathf.Lerp(_camera.orthographicSize, targetSize, Time.deltaTime * _zoomSpeed);
        //}
    }

    /// <summary>
    /// プレイヤーの生死を確認し、もし死亡していた場合はリストから除外
    /// もしプレイヤーが一人だけになったら_isZombiModeを解除し、一人用のカメラに戻す
    /// </summary>
    private void CheckAndUnlockDeathPlayer()
    {
        _playersList.RemoveAll(player =>
            SurvivalPlayerAgent.IsPlayerDead(player));

        _isZombiMode = _playersList.Count >= 1;
    }
    /// <summary>
    /// カメラから一番遠いプレイヤーの座標を返す
    /// </summary>
    /// <returns>一番遠いプレイヤーの座標</returns>
    private Vector3 MostFarPlayerPos()
    {
        Vector3 mostFar = _player.transform.position;
        float distance = (transform.position - _player.transform.position).magnitude;
        foreach(var player in _playersList)
        {
            if(player == null)
            {
                continue;
            }

            Vector3 temp = player.transform.position;
            float tempDistance = (transform.position -  player.transform.position).magnitude;
            if(tempDistance > distance)
            {
                distance = tempDistance;
                mostFar = temp;
            }
        }

        return mostFar;
    }

    /// <summary>
    /// 全部のプレイヤーの座標が交わる地点を返す
    /// </summary>
    /// <returns>全部のプレイヤーの中心地点</returns>
    private Vector3 ReturnAllPlayersCenter()
    {
        Vector3 centerPos = Vector3.zero;
        foreach(GameObject player in _playersList)
        {
            if(player == null)
            {
                continue;
            }
            centerPos += player.transform.position;
        }

        centerPos /= _playersList.Count;

        return centerPos;
        
    }
    public void MovieMove(Vector2 pos)
    {
        Vector3 targetPosition = pos;
        targetPosition.z = transform.position.z;

        transform.position = targetPosition;
    }
}

