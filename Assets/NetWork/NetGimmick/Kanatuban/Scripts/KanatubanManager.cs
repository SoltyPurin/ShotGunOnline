using UnityEngine;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using System.Linq;
//このクラスでやること
//子オブジェクトとして登録した感圧板から全てtrueが帰ってくるかを監視する
//全てのtrueが帰ってきたらクリアオブジェクトを作動させる
public class KanatubanManager : NetworkBehaviour
{
    [SerializeField, Header("管理する番号")]
    private int _manageNumber = 1;
    public int SyncNumber
    {
        get { return _manageNumber; }
    }

    //private List<ClearFunctionBaseClass> _clearFunctionObject = new List<ClearFunctionBaseClass>();
    private HashSet<ClearFunctionBaseClass> _clearFunctionObject = new HashSet<ClearFunctionBaseClass>();

    //private List<DetectOnPlayer> _pressurePlateList = new List<DetectOnPlayer>();
    private HashSet<DetectOnPlayer> _pressurePlateList = new HashSet<DetectOnPlayer>();

    private void Awake()
    {
        //_pressurePlateList.AddRange(GetComponentsInChildren<DetectOnPlayer>());
    }
    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

    }

    public override void OnNetworkDespawn()
    {
        base.OnNetworkDespawn();
        foreach (DetectOnPlayer doPlayer in _pressurePlateList)
        {
            if (doPlayer != null)
            {
                doPlayer.OnPlayerOnPlate -= CheckAllChildState;
            }
        }

    }

    public void InitializeObjects()
    {
        _pressurePlateList.UnionWith(FindObjectsByType<DetectOnPlayer>());
        foreach (DetectOnPlayer detectOnPlayer in _pressurePlateList)
        {
            if (detectOnPlayer.SyncNumber != _manageNumber)
            {
                _pressurePlateList.Remove(detectOnPlayer);
            }
        }
        //_clearFunctionObject.AddRange(GetComponentsInChildren<ClearFunctionBaseClass>());
        _clearFunctionObject.UnionWith(FindObjectsByType<ClearFunctionBaseClass>());
        foreach (ClearFunctionBaseClass clearObj in _clearFunctionObject)
        {
            if (clearObj.SyncNumber != _manageNumber)
            {
                _clearFunctionObject.Remove(clearObj);
            }
        }

        foreach (DetectOnPlayer doPlayer in _pressurePlateList)
        {
            if (doPlayer != null)
            {
                doPlayer.OnPlayerOnPlate += CheckAllChildState;
            }
        }


    }
    /// <summary>
    /// Waveでクローンされた際、オリジナルが持ってた同期番号をセットする
    /// </summary>
    /// <param name="number">同期番号</param>
    public void SetNumber(int number)
    {
        _manageNumber = number;
    }


    private void CheckAllChildState(bool newState)
    {
        if (!IsServer)
        {
            return;
        }
        //bool isAllTrue = _pressurePlateList.TrueForAll(plate => plate.IsStepped);
        bool isAllTrue = _pressurePlateList.All(plate => plate != null && plate.IsStepped);
        if (isAllTrue)
        {
            if (Unity.Netcode.NetworkManager.Singleton != null && Unity.Netcode.NetworkManager.Singleton.IsServer)
            {
                foreach (DetectOnPlayer plate in _pressurePlateList)
                {
                    if (plate != null)
                    {
                        plate.ClearJudgementConfirmed();
                    }
                }
                foreach(ClearFunctionBaseClass clFunc in _clearFunctionObject)
                {
                    if(clFunc != null)
                    {
                        clFunc.Function();
                    }
                }
            }
        }
    }

    //親オブジェクトの中に入ってる感圧板が全部trueを返したら突破ということになる
    //親オブジェクトは子オブジェクトが全部trueになってるかを確認するクラスをアタッチする?
    //こっちで監視するのは親オブジェクトがtrueを返すか否かを見る？
    //よくよく考えたら全体的な監視者いらなくね？
    //親オブジェクトの直下に感圧板とクリアした時に動かすオブジェクトの二つを登録してそれでやればよくない？
   }
