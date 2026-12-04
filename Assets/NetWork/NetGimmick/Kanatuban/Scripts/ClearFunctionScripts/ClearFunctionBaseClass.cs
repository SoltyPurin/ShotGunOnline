using System.Collections;
using Unity.Netcode;
using UnityEngine;
using WebSocketSharp;

[System.Serializable]
public struct ClearFunctionInformation
{
    public bool isClearedVanish;
    public string password;
}

public class ClearFunctionBaseClass : NetworkBehaviour
{

    [SerializeField, Header("同期する番号")]
    private int _syncNumber = 1;
    public int SyncNumber
    {
        get { return _syncNumber; }
    }
    [SerializeField, Header("踏まれた後何秒で消えるか")]
    private float _deactiveTime = 3;

    [SerializeField, Header("作動オブジェクトの設定")]
    private ClearFunctionInformation _information = default;
    public ClearFunctionInformation Information
    {
        get { return _information; }
    }


    private float _saveTheDeactiveTime = 0;

    private Coroutine _deactiveCoroutine;

    private NetworkVariable<bool> _isStepOn = new NetworkVariable<bool>();

    private SpriteRenderer _sprite = default;
    private BoxCollider2D _collider = default;

    private DetectOnPlayer _syncPlate = default;
    private CandleTakeFire _syncCandle = default;

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

    }

    /// <summary>
    /// 同期するオブジェクトの初期登録を行う、同期するオブジェクトが無くても呼ぶこと
    /// </summary>
    public void Initialize()
    {
        //パスワードが入力されてなければリターン
        if(string.IsNullOrEmpty(_information.password))
        {
            return;
        }
        //初期化時にパスワードが同じオブジェクトを登録する
        DetectOnPlayer[] pressurePlates = FindObjectsByType<DetectOnPlayer>();
        foreach(DetectOnPlayer detectOnPlayer in pressurePlates)
        {
            if(detectOnPlayer.Password == _information.password)
            {
                _syncPlate = detectOnPlayer;
                _syncPlate.OnPlayerOnPlate += SyncGimmickFunctionClientRpc;
                break;
            }
        }

        //キャンドルと同期させるオブジェクトの場合も同じく
        CandleTakeFire[] candles = FindObjectsByType<CandleTakeFire>();
        foreach(CandleTakeFire candle in candles)
        {
            if(candle.PassWord == _information.password)
            {
                _syncCandle = candle;
                _syncCandle.IsCandleTakeFire += SyncGimmickFunctionClientRpc;
                break;
            }
        }

        if(_syncCandle != null)
        {
            Debug.Log("初期化時に登録されたオブジェクトは" + _syncCandle.name);
        }
    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();
        //if (_information.pressurePlate != null)
        //{
        //    _information.pressurePlate.OnPlayerOnPlate -= SyncGimmickFunctionClientRpc;
        //}
        //if (_information.candle != null)
        //{
        //    _information.candle.IsCandleTakeFire -= SyncGimmickFunctionClientRpc;
        //}
        if(_syncPlate != null)
        {
            _syncPlate.OnPlayerOnPlate -= SyncGimmickFunctionClientRpc;
        }
        if( _syncCandle != null)
        {
            _syncCandle.IsCandleTakeFire -= SyncGimmickFunctionClientRpc;
        }
        StopDeactiveCoroutine();
        if (_sprite != null) _sprite.enabled = false;
        if (_collider != null) _collider.enabled = false;
    }

    /// <summary>
    /// コピー元の情報を受け取ってコピー
    /// </summary>
    /// <param name="info"></param>
    public void SetInformation(ClearFunctionInformation info)
    {
        _information = info;
    }

    private void OnDisable()
    {
        StopDeactiveCoroutine();
        if (_sprite != null) _sprite.enabled = false;
        if (_collider != null) _collider.enabled = false;
    }

    private void StopDeactiveCoroutine()
    {
        if (_deactiveCoroutine != null)
        {
            StopCoroutine(_deactiveCoroutine);
            _deactiveCoroutine = null;
        }
    }
    /// <summary>
    /// Waveでクローンされた際、オリジナルが持ってた同期番号をセットする
    /// </summary>
    /// <param name="number">同期番号</param>
    public void SetNumber(int number)
    {
        _syncNumber = number;
    }

    private void Awake()
    {
        _sprite = GetComponent<SpriteRenderer>();
        _collider = GetComponent<BoxCollider2D>();

        if (!_information.isClearedVanish)
        {
            _sprite.enabled = false;
            _collider.enabled = false;
        }

        _saveTheDeactiveTime = _deactiveTime;

    }
    /// <summary>
    /// 感圧板が全部押された時に作動するメソッド
    /// </summary>
    public virtual void Function()
    {
        Debug.Log("作動は呼んだ");
        // サーバーから全クライアント端末へ実行を呼びかける
        if (IsServer)
        {
            FunctionClientRpc(_information.isClearedVanish);
        }
    }

    /// <summary>
    /// 全端末（ホスト・クライアント）で一斉に消去/出現処理を実行する ClientRpc
    /// </summary>
    [ClientRpc]
    private void FunctionClientRpc(bool isClearedVanish)
    {
        ExecuteFunction(isClearedVanish);
    }

    private void ExecuteFunction(bool isClearedVanish)
    {
        Debug.Log("作動");
        //// クリアした時に消えるオブジェクトだったらスプライトとコライダーを無効化
        if (isClearedVanish)
        {
            _sprite.enabled = false;
            _collider.enabled = false;
        }
        //// そうでなければ出現
        else
        {
            _sprite.enabled = true;
            _collider.enabled = true;
        }
    }
    /// <summary>
    /// 特定の感圧板が押された時等に作動するメソッド
    /// </summary>
    /// <param name="isPress"></param>
    [ClientRpc]
    public virtual void SyncGimmickFunctionClientRpc(bool isPress)
    {
        if (!enabled || !IsSpawned) return;

        if (isPress)
        {
            _saveTheDeactiveTime = _deactiveTime;
            // 踏まれたら点滅処理を停止
            StopDeactiveCoroutine();

            // オブジェクトを表示
            if (!_information.isClearedVanish)
            {
                _sprite.enabled = true;
                _collider.enabled = true;
            }
            else
            {
                _sprite.enabled = false;
                _collider.enabled = false;
            }
        }
        else
        {
            // 離れたら点滅・消滅処理を開始
            if (_deactiveCoroutine != null)
            {
                StopCoroutine(_deactiveCoroutine);
            }

            _deactiveCoroutine = StartCoroutine(DeactiveProtocol());
        }
    }
    private IEnumerator DeactiveProtocol()
    {
        //経過時間
        float elapsed = 0f;
        float startInterval = 0.2f;
        float minInterval = 0.03f;
        //float intervalMinusTime = blinkInterval / _saveTheDeactiveTime;

        while (elapsed < _saveTheDeactiveTime)
        {
            if (!enabled || !IsSpawned || _sprite == null)
            {
                _deactiveCoroutine = null;
                yield break;
            }

            _sprite.enabled = !_sprite.enabled;

            // 残り時間に応じて点滅間隔を短くする
            float progress = elapsed / _saveTheDeactiveTime;

            float blinkInterval = Mathf.Lerp(
                startInterval,
                minInterval,
                progress
            );

            // 最後の待機で設定時間を超えないようにする
            float waitTime = Mathf.Min(
                blinkInterval,
                _saveTheDeactiveTime - elapsed
            );

            yield return new WaitForSeconds(waitTime);

            elapsed += waitTime;
            //_sprite.enabled = !_sprite.enabled;

            //yield return new WaitForSeconds(blinkInterval);

            //elapsed += 0.2f;
            //blinkInterval -= intervalMinusTime;
        }

        // 最後に完全に非表示にする
        if (_sprite != null) _sprite.enabled = false;
        if (_collider != null) _collider.enabled = false;

        _deactiveCoroutine = null;
    }
}
