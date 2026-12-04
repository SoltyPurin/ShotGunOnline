using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using System.Linq;

//このクラスでやること
//感圧板のマネージャーとほぼ同じ
public class CandleManager : NetworkBehaviour
{
    [SerializeField, Header("このマネージャーが管理する同期番号")]
    private int _manageSyncNumber = 1;
    public int SyncNumber
    {
        get { return _manageSyncNumber; }
    }
    [SerializeField, Header("全部着火させたらそのままにしとく？")]
    private bool _isAllIgnited = false;

    //private List<ClearFunctionBaseClass> _clearFunctionObject = new List<ClearFunctionBaseClass>();
    private HashSet<ClearFunctionBaseClass> _clearFunctionObjects = new HashSet<ClearFunctionBaseClass>();

    //private List<CandleTakeFire> _candleList = new List<CandleTakeFire>();
    private HashSet<CandleTakeFire> _candleList = new HashSet<CandleTakeFire>();

    // 現在、全てのキャンドルが点火しているか
    private bool _wasAllIgnited = false;

    // 仕掛けがクリア済みか
    private bool _isSolved = false;

    private void Awake()
    {
        ////_clearFunctionObjects.AddRange(GetComponentsInChildren<ClearFunctionBaseClass>());
        //_clearFunctionObjects.UnionWith(GetComponents<ClearFunctionBaseClass>());
        //foreach(ClearFunctionBaseClass clearObect in _clearFunctionObjects)
        //{
        //    if(clearObect.SyncNumber != _manageSyncNumber)
        //    {
        //        _clearFunctionObjects.Remove(clearObect);
        //    }
        //}
        ////_candleList.AddRange(GetComponentsInChildren<CandleTakeFire>());
        //_candleList.UnionWith(GetComponents<CandleTakeFire>());
        //foreach(CandleTakeFire candle in _candleList)
        //{
        //    if(candle.SyncNumber != _manageSyncNumber)
        //    {
        //        _candleList.Remove(candle);
        //    }
        //}
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
    }
    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();
            foreach (CandleTakeFire candle in _candleList)
            {
                candle.IsCandleTakeFire -= CheckAllChildState;
            }

    }

    /// <summary>
    /// Waveでクローンされた際、オリジナルが持ってた同期番号をセットする
    /// </summary>
    /// <param name="number">同期番号</param>
    public void SetNumber(int number)
    {
        _manageSyncNumber = number;
    }

    public void InitializeObjects()
    {
        _clearFunctionObjects.Clear();
        _candleList.Clear();

        _clearFunctionObjects.UnionWith(FindObjectsByType<ClearFunctionBaseClass>());
        foreach (ClearFunctionBaseClass clearObect in _clearFunctionObjects)
        {
            if (clearObect.SyncNumber != _manageSyncNumber)
            {
                _clearFunctionObjects.Remove(clearObect);
            }
        }
        //_candleList.AddRange(GetComponentsInChildren<CandleTakeFire>());
        _candleList.UnionWith(FindObjectsByType<CandleTakeFire>());
        foreach (CandleTakeFire candle in _candleList)
        {
            if (candle.SyncNumber != _manageSyncNumber)
            {
                _candleList.Remove(candle);
            }
        }

        foreach (CandleTakeFire candle in _candleList)
        {
            candle.IsCandleTakeFire += CheckAllChildState;
        }

    }
    private void CheckAllChildState(bool newState)
    {
        Debug.Log("チェック");
        if (!IsServer || _isSolved)
        {
            return;
        }

        //bool isAllTrue = _candleList.TrueForAll(
        //    candle => candle != null && candle.IsFireOn
        //);

        bool isAllTrue = _candleList.All(candle => candle != null && candle.IsFireOn);
        // 全点火状態になった瞬間
        if (isAllTrue && !_wasAllIgnited)
        {
            _wasAllIgnited = true;


            if (_isAllIgnited)
            {
                // 全点火維持型
                _isSolved = true;

                foreach (CandleTakeFire candle in _candleList)
                {
                    if (candle != null)
                    {
                        candle.ClearJudgementConfirmed();
                    }
                }

                foreach (ClearFunctionBaseClass gimmick in _clearFunctionObjects)
                {
                    if (gimmick != null)
                    {
                        gimmick.Function();
                    }
                }
            }
            else
            {
                // 時間制限型
                foreach (ClearFunctionBaseClass gimmick in _clearFunctionObjects)
                {
                    if (gimmick != null)
                    {
                        gimmick.SyncGimmickFunctionClientRpc(true);
                    }
                }
            }
        }
        // 全点火状態が解除された瞬間
        else if (!isAllTrue && _wasAllIgnited)
        {
            _wasAllIgnited = false;

            Debug.Log("全点火状態が解除されました");

            if (!_isAllIgnited)
            {
                foreach (ClearFunctionBaseClass gimmick in _clearFunctionObjects)
                {
                    if (gimmick != null)
                    {
                        gimmick.SyncGimmickFunctionClientRpc(false);
                    }
                }
            }
        }
        //if (!IsServer)
        //{
        //    return;
        //}
        //bool isAllTrue = _candleList.TrueForAll(candle => candle.IsFireOn);
        //if (isAllTrue)
        //{
        //    if (Unity.Netcode.NetworkManager.Singleton != null && Unity.Netcode.NetworkManager.Singleton.IsServer)
        //    {
        //        if (_isAllIgnited)
        //        {
        //            foreach (CandleTakeFire candle in _candleList)
        //            {
        //                if (candle != null)
        //                {
        //                    candle.ClearJudgementConfirmed();
        //                }
        //            }
        //            foreach (ClearFunctionBaseClass clFunc in _clearFunctionObject)
        //            {
        //                if (clFunc != null)
        //                {
        //                    clFunc.Function();
        //                }
        //            }
        //        }
        //        else
        //        {
        //            foreach (ClearFunctionBaseClass clFunc in _clearFunctionObject)
        //            {
        //                if (clFunc != null)
        //                {
        //                    clFunc.SyncGimmickFunction(true);
        //                }
        //            }
        //        }
        //    }
        //}

    }
}
