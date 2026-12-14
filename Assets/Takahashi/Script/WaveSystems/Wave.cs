using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using static UnityEngine.AdaptivePerformance.Provider.AdaptivePerformanceSubsystemDescriptor;

/// <summary>
/// 1つのウェーブに出現するオブジェクトを管理するクラスで、オブジェクトと出現タイミングを設定できる。
/// 使う際には空オブジェクトにこれをアタッチし、子オブジェクトに敵を配置、その敵をリストに追加しよう。
/// </summary>
public class Wave : MonoBehaviour
{
    #region 【Structs】

    [System.Serializable]
    public struct GimmickData
    {
        [Tooltip("ギミック出現までの時間（フレーム）")]
        public int _generateFrame;
        [Tooltip("WaveGimmickを継承したギミックを入れる場所")]
        public WaveGimmick _waveGimmick;
    }

    [System.Serializable]
    public struct ObjData
    {
        [Tooltip("敵出現までの時間（フレーム）")]
        public int _generateFrame;
        [Tooltip("WaveObjを継承した敵を入れる場所")]
        public WaveObj _waveObj;
    }
    #endregion

    #region 【Enums】

    /// <summary>
    /// ウェーブの種類
    /// </summary>
    public enum WaveEnemyType
    {
        Normal,
        Boss,
        MediumBoss,
        Survival,
    }

    /// <summary>
    /// 難易度
    /// </summary>
    public enum Difficulty
    {
        Easy = 1,
        Normal = 2,
        Hard = 3
    }

    /// <summary>
    /// ウェーブの状態遷移
    /// </summary>
    protected enum Transition
    {
        Wait,
        Gimmick,
        Enemy,
        End,
    }
    #endregion
    #region protected変数

    protected int _nowObj = 0;

    //現在のウェーブの状態
    protected Transition _nowState = Transition.Wait;

    //スタートしてから現在のフレーム数
    protected int _objFrame = 0;

    protected bool _isWaveEnd = false;

    protected float _enemySpawnInterval = 0f;
    //各ウェーブのスコアを計算するスクリプトを取得
    protected EnemyCountAndCreateTime _counter = default;

    [SerializeField, Header("ウェーブの難易度")]
    protected Difficulty _difficulty = Difficulty.Easy;
    [SerializeField, Header("敵の格納場所")]
    protected List<ObjData> _objList = new List<ObjData>();
    public List<ObjData> ObjList
    {
        get { return _objList; }
    }

    [SerializeField, Header("ギミックの格納場所")]
    protected List<GimmickData> _gimmickList = new List<GimmickData>();

    protected int _nowGimmick = 0;

    protected int _gimmickFrame = 0;


    // このWaveからネットワーク生成されたギミック（岩など）の追跡リスト（次ステージ移行時に確実に破棄する用）
    protected readonly List<GameObject> _spawnedGimmickObjects = new List<GameObject>();

    #endregion
    #region 【各種変数】

    [Header("ウェーブの属性")]
    public WaveEnemyType _waveType = WaveEnemyType.Normal;




    [SerializeField, Header("自動遷移させるかどうか")]
    private bool _autoTransition = true;
    public bool AutoTransition
    {
        get { return _autoTransition; }
    }

    [SerializeField, Header("ウェーブ開始時に表示したいテキスト"),
        Tooltip("何も書かない場合は「Wave（その時のウェーブ数）」と表示されます。")]
    private string _waveStartText = default;
    public string WaveStartText
    {
        get { return _waveStartText; }
    }



    //その他変数
    private int _prevEnemyCount = 0;
    private int _initEnemyCount = 0;
    private WaveManager _waveManager = default;


    private bool IsServerAuthority =>
        NetworkManager.Singleton == null ||
        !NetworkManager.Singleton.IsListening ||
        NetworkManager.Singleton.IsServer;

    #endregion

    #region 定数
    private readonly string WAVE_MANAGER = "WaveManager";
    // 1 FixedUpdate あたりの最大ネットワークスポーン数（一斉SpawnによるTCP送信バッファ溢れ・切断を防止）
    private const int MAX_NETWORK_SPAWNS_PER_STEP = 3;
    #endregion

    /// <summary>
    /// ステージシステムからの有効化前に、配置済みのダミー敵・ギミックを非アクティブ化して早期Awake/OnEnableを防止
    /// </summary>
    public void PrepareDummyObjectsInactive()
    {
        ObjSetFalse();
    }

    /// <summary>
    /// エディタ用：子階層に配置した敵（WaveObj）・ギミック（WaveGimmick）を既存の出現フレームを維持したまま自動登録
    /// </summary>
    [ContextMenu("子オブジェクトから敵・ギミックを自動収集")]
    public void CollectChildrenToLists()
    {
        if (_gimmickList == null) _gimmickList = new List<GimmickData>();
        if (_objList == null) _objList = new List<ObjData>();

        var existingGimmickFrames = new Dictionary<WaveGimmick, int>();
        foreach (var g in _gimmickList)
        {
            if (g._waveGimmick != null && !existingGimmickFrames.ContainsKey(g._waveGimmick))
            {
                existingGimmickFrames.Add(g._waveGimmick, g._generateFrame);
            }
        }

        var existingObjFrames = new Dictionary<WaveObj, int>();
        foreach (var o in _objList)
        {
            if (o._waveObj != null && !existingObjFrames.ContainsKey(o._waveObj))
            {
                existingObjFrames.Add(o._waveObj, o._generateFrame);
            }
        }

        _gimmickList.Clear();
        foreach (var gimmick in GetComponentsInChildren<WaveGimmick>(true))
        {
            if (gimmick == null) continue;
            int frame = existingGimmickFrames.TryGetValue(gimmick, out int saved) ? saved : 0;
            _gimmickList.Add(new GimmickData { _generateFrame = frame, _waveGimmick = gimmick });
        }

        _objList.Clear();
        foreach (var waveObj in GetComponentsInChildren<WaveObj>(true))
        {
            if (waveObj == null) continue;
            int frame = existingObjFrames.TryGetValue(waveObj, out int saved) ? saved : 0;
            _objList.Add(new ObjData { _generateFrame = frame, _waveObj = waveObj });
        }
    }

    public virtual void Start()
    {
        //各種変数の初期化
        _gimmickFrame = 0;
        _objFrame = 0;

        ObjSetFalse();

        // ウェーブスコアを取得（WaveScorerはNetworkObjectを持たないため、ホスト・クライアント双方でローカル初期化する）
        GameObject count = GameObject.FindWithTag("WaveScore");
        if (count != null)
        {
            _counter = count.GetComponent<EnemyCountAndCreateTime>();
        }

        // スコアカウンター内に敵数と難易度を送信（左上ランクUIのタイマー開始）
        if (_counter != null)
        {
            _counter.EnemyCount(_objList.Count, (int)_difficulty, _waveType, _enemySpawnInterval);
        }

        //自動スタートが有効ならウェーブの状態を変更しスタート可能に
        _nowState = Transition.Gimmick;

        _waveManager = FindAnyObjectByType<WaveManager>();
        _prevEnemyCount = EnemyCount();
        _initEnemyCount = EnemyCount();
    }

    public virtual void FixedUpdate()
    {
        if (!IsServerAuthority)
        {
            return;
        }

        //現在のウェーブの状態に応じ処理を変更する。
        switch (_nowState)
        {
            case Transition.Gimmick:
                GimmickSetTrue();
                break;

            case Transition.Enemy:
                ObjSetTrue();
                break;
        }

        _prevEnemyCount = EnemyCount();
        if (_prevEnemyCount != _initEnemyCount)
        {
            _initEnemyCount = _prevEnemyCount;
            // 【安全対策】Nullチェックを追加してクラッシュを防ぐ
            if (_waveManager != null)
            {
                _waveManager.SetChangeCountClientRpc(_prevEnemyCount);
            }
        }
    }

    /// <summary>
    /// ウェーブ生成を開始させるメソッド
    /// </summary>
    public void StartWave()
    {
        _nowState = Transition.Gimmick;
    }

    /// <summary>
    /// 全オブジェクトの無効化メソッド
    /// </summary>
    public virtual void ObjSetFalse()
    {
        if (_gimmickList != null)
        {
            //ギミックを一旦全て無効化
            for (int i = 0; i < _gimmickList.Count; i++)
            {
                if (_gimmickList[i]._waveGimmick != null)
                {
                    _gimmickList[i]._waveGimmick.gameObject.SetActive(false);
                }
            }
        }

        if (_objList != null)
        {
            //敵を一旦全て無効化
            for (int i = 0; i < _objList.Count; i++)
            {
                if (_objList[i]._waveObj != null)
                {
                    _objList[i]._waveObj.gameObject.SetActive(false);
                }
            }
        }
    }

    /// <summary>
    /// ギミックの有効化用メソッド
    /// </summary>
    public virtual void GimmickSetTrue()
    {
        // ギミックが存在しないならステートを変更し早期リターン
        if (_gimmickList == null || _gimmickList.Count <= 0)
        {
            _nowState = Transition.Enemy;
            return;
        }

        // タイマーを加算
        _gimmickFrame++;

        bool isNetworked = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
        int spawnedThisStep = 0;

        // generateFrame分時間が経ったら有効化して次へ
        while (_gimmickFrame >= _gimmickList[_nowGimmick]._generateFrame)
        {
            if (isNetworked && spawnedThisStep >= MAX_NETWORK_SPAWNS_PER_STEP)
            {
                break;
            }
            WaveGimmick waveGimmickObj = _gimmickList[_nowGimmick]._waveGimmick;

            if (waveGimmickObj != null)
            {
                // 1. シーン上のダミーからプレハブ名を整形・取得
                string cleanedName = System.Text.RegularExpressions.Regex.Replace(waveGimmickObj.name, @"\s*\(\d+\)", "");
                string targetPrefabName = cleanedName.Replace("(Clone)", "").Trim();
                GameObject prefabToSpawn = null;
                int operationObjNumber = GetOperationSyncNumber(waveGimmickObj.gameObject);
                ClearFunctionInformation info = new ClearFunctionInformation();
                if (waveGimmickObj.GetComponent<ClearFunctionBaseClass>())
                {
                    info = waveGimmickObj.GetComponent<ClearFunctionBaseClass>().Information;
                }

                string actionObjPassword = GetActionObjPass(waveGimmickObj.gameObject);

                // 2. NetworkManager の登録リストから「本物のギミックプレハブ」を探す
                if (NetworkManager.Singleton != null)
                {
                    foreach (NetworkPrefabsList prefabList in NetworkManager.Singleton.NetworkConfig.Prefabs.NetworkPrefabsLists)
                    {
                        foreach (NetworkPrefab networkPrefab in prefabList.PrefabList)
                        {
                            if (networkPrefab.Prefab != null && networkPrefab.Prefab.name == targetPrefabName)
                            {
                                prefabToSpawn = networkPrefab.Prefab;
                                break;
                            }
                        }
                        if (prefabToSpawn != null) break;
                    }
                }

                // 3. プレハブが見つかったら、ダミーと同じ座標・回転で生成してスポーン
                if (prefabToSpawn != null)
                {
                    GameObject spawnedGimmick = Instantiate(
                        prefabToSpawn,
                        waveGimmickObj.transform.position,
                        waveGimmickObj.transform.rotation
                    );
                    spawnedGimmick.transform.localScale = waveGimmickObj.transform.localScale;
                    spawnedGimmick = SetSyncNumberAndReturn(spawnedGimmick, operationObjNumber);
                    SetActionObjPass(actionObjPassword,spawnedGimmick);
                    ManagersInitialize(spawnedGimmick,info);
                    _spawnedGimmickObjects.Add(spawnedGimmick);

                    // ネットワーク上に一斉スポーン（クライアント側にも自動同期生成）
                    NetworkObject netObj = spawnedGimmick.GetComponent<NetworkObject>();
                    if (netObj != null && NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
                    {
                        netObj.transform.SetParent(null); // 親子関係を解消
                        netObj.Spawn();
                        spawnedThisStep++;
                    }

                    // 4. 生成された本物のギミックの出現アニメーションを再生
                    WaveGimmick newGimmick = spawnedGimmick.GetComponent<WaveGimmick>();
                    if (newGimmick != null)
                    {
                        newGimmick.GimmickPopAnm();

                        // リスト内の参照を、新しく生まれた本物に差し替える
                        _gimmickList[_nowGimmick] = new GimmickData
                        {
                            _generateFrame = _gimmickList[_nowGimmick]._generateFrame,
                            _waveGimmick = newGimmick
                        };
                    }

                    if (!spawnedGimmick.GetComponent<ZombiModeSummonEnemy>() &&
                        !spawnedGimmick.GetComponent<MiddleBossCharacterSpawner>())
                    {
                        //ギミックにスポナーがついてたら破棄しない
                        // 5. スポナー以外のサーバー側で不要になった配置用ダミーを破棄
                        Destroy(waveGimmickObj.gameObject);
                    }

                }
                else
                {
                    Debug.LogError($"[Wave] NetworkManager にプレハブ '{targetPrefabName}' が登録されていません！");
                }
            }

            // 次のギミックへ移動
            NextGimmick();

            if (_nowState != Transition.Gimmick)
            {
                ClearFunctionBaseClass[] clearFunctions = FindObjectsByType<ClearFunctionBaseClass>();
                foreach(ClearFunctionBaseClass clearFunction in clearFunctions)
                {
                    clearFunction.Initialize();
                }
                break;
            }
        }
    }

    /// <summary>
    /// 感圧板又はキャンドルにオリジナルが持ってたパスワードを設定
    /// </summary>
    /// <param name="password"></param>
    private void SetActionObjPass(string password,GameObject copyObj)
    {
        if (copyObj.GetComponent<DetectOnPlayer>())
        {
            copyObj.GetComponent<DetectOnPlayer>().SetPassWord(password);
        }
        if (copyObj.GetComponent<CandleTakeFire>())
        {
            copyObj.GetComponent<CandleTakeFire>().SetPassWord(password);
        }
    }
    private void ManagersInitialize(GameObject spawnedGimmick,ClearFunctionInformation info)
    {
        if (spawnedGimmick.GetComponent<CandleManager>())
        {
            spawnedGimmick.GetComponent<CandleManager>().InitializeObjects();
        }
        if (spawnedGimmick.GetComponent<KanatubanManager>())
        {
            spawnedGimmick.GetComponent<KanatubanManager>().InitializeObjects();
        }
        if (spawnedGimmick.GetComponent<ClearFunctionBaseClass>())
        {
            ClearFunctionBaseClass clear = spawnedGimmick.GetComponent<ClearFunctionBaseClass>();
            clear.SetInformation(info);
            //clear.Initialize();
        }

    }
    private string GetActionObjPass(GameObject waveGimmickObj)
    {
        string returnPass = null;
        if (waveGimmickObj.GetComponent<DetectOnPlayer>())
        {
            DetectOnPlayer plate = waveGimmickObj.GetComponent<DetectOnPlayer>();
            if (!string.IsNullOrEmpty(plate.Password))
            {
                returnPass = plate.Password;
            }
        }
        if (waveGimmickObj.GetComponent <CandleTakeFire>())
        {
            CandleTakeFire candle = waveGimmickObj.GetComponent<CandleTakeFire>();
            if (!string.IsNullOrEmpty(candle.PassWord))
            {
                returnPass = candle.PassWord;
            }
        }

        return returnPass;
    }
    /// <summary>
    /// 作動オブジェクトについてる同期番号を返す
    /// </summary>
    /// <param name="waveGimmickObj"></param>
    /// <returns>もし作動オブジェクトであればそれの同期番号、そうでなければ100を返す</returns>
    private int GetOperationSyncNumber(GameObject waveGimmickObj)
    {
        //もし作動ギミックだった場合、番号を取ってクローンに同期させる
        if (waveGimmickObj.gameObject.GetComponent<CandleManager>())
        {
            CandleManager candleManager = waveGimmickObj.gameObject.GetComponent<CandleManager>();
            return candleManager.SyncNumber;
        }
        if (waveGimmickObj.gameObject.GetComponent<KanatubanManager>())
        {
            KanatubanManager kanatuManager = waveGimmickObj.gameObject.GetComponent <KanatubanManager>();
            return kanatuManager.SyncNumber;
        }
        if (waveGimmickObj.gameObject.GetComponent<DetectOnPlayer>())
        {
            DetectOnPlayer detect = waveGimmickObj.gameObject.GetComponent<DetectOnPlayer>();
            return detect.SyncNumber;
        }
        if (waveGimmickObj.gameObject.GetComponent<ClearFunctionBaseClass>())
        {
            ClearFunctionBaseClass clearFuncClass = waveGimmickObj.gameObject.GetComponent<ClearFunctionBaseClass>();
            return clearFuncClass.SyncNumber;
        }
        if (waveGimmickObj.gameObject.GetComponent<CandleTakeFire>())
        {
            CandleTakeFire candleTakeFire = waveGimmickObj.gameObject.GetComponent<CandleTakeFire>();
            return candleTakeFire.SyncNumber;
        }
        return 100;
    }

    private GameObject SetSyncNumberAndReturn(GameObject spawnedGimmick,int operationObjNumber)
    {
        if (spawnedGimmick.GetComponent<CandleManager>())
        {
            spawnedGimmick.GetComponent<CandleManager>().SetNumber(operationObjNumber);
        }
        if (spawnedGimmick.GetComponent<KanatubanManager>())
        {
            spawnedGimmick.GetComponent<KanatubanManager>().SetNumber(operationObjNumber);
        }
        if (spawnedGimmick.GetComponent<DetectOnPlayer>())
        {
            spawnedGimmick.GetComponent <DetectOnPlayer>().SetNumber(operationObjNumber);

        }
        if (spawnedGimmick.GetComponent<ClearFunctionBaseClass>()){
            spawnedGimmick.GetComponent<ClearFunctionBaseClass>().SetNumber(operationObjNumber);
        }
        if (spawnedGimmick.GetComponent<CandleTakeFire>())
        {
            spawnedGimmick.GetComponent<CandleTakeFire>().SetNumber(operationObjNumber);
        }
        return spawnedGimmick;
    }
    /// <summary>
    /// 敵の有効化用メソッド、同じ座標にネットワーク対応の敵を出現させて元の敵を削除
    /// </summary>
    private void ObjSetTrue()
    {
        // 敵が存在しないならウェーブ終了可能、ステートを変更し早期リターン
        // （サバイバル/ゾンビモードは動的スポナー管理のため _objList が空でも終了扱いにはしない）
        if (_objList == null || _objList.Count <= 0)
        {
            if (_waveType != WaveEnemyType.Survival)
            {
                _isWaveEnd = true;
            }
            _nowState = Transition.End;
            return;
        }

        // タイマーを加算
        _objFrame++;

        bool isNetworked = NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;
        int spawnedThisStep = 0;

        // generateFrame以上の時間が経ったらオブジェクトを有効化
        while (_objFrame >= _objList[_nowObj]._generateFrame)
        {
            if (isNetworked && spawnedThisStep >= MAX_NETWORK_SPAWNS_PER_STEP)
            {
                break;
            }
            WaveObj waveChildEnemy = _objList[_nowObj]._waveObj;

            if (waveChildEnemy != null)
            {
                // 1. 配置されている子供の敵の名前を取得
                string cleanedName = System.Text.RegularExpressions.Regex.Replace(waveChildEnemy.name, @"\s*\(\d+\)", "");
                string targetPrefabName = cleanedName.Replace("(Clone)", "").Trim();
                GameObject prefabToSpawn = null;

                // 2. ネットワークマネージャーの登録リストから「本物のプレハブ」を探す
                if (NetworkManager.Singleton != null)
                {
                    foreach (NetworkPrefabsList prefabList in NetworkManager.Singleton.NetworkConfig.Prefabs.NetworkPrefabsLists)
                    {
                        foreach (NetworkPrefab networkPrefab in prefabList.PrefabList)
                        {
                            if (networkPrefab.Prefab != null && networkPrefab.Prefab.name == targetPrefabName)
                            {
                                prefabToSpawn = networkPrefab.Prefab;
                                break;
                            }
                        }
                        if (prefabToSpawn != null) break;
                    }
                }

                // 3. 本物のプレハブが見つかったら、ダミーと同じ位置に生成してSpawn
                if (prefabToSpawn != null)
                {
                    GameObject spawnedEnemy = null;
                    bool spawnedLightweight = false;

                    if (EnemySyncManager.CanUseLightweightEnemySync(prefabToSpawn))
                    {
                        spawnedEnemy = EnemySyncManager.SpawnLightweightEnemyServer(
                            prefabToSpawn,
                            waveChildEnemy.transform.position,
                            waveChildEnemy.transform.rotation);
                        spawnedLightweight = spawnedEnemy != null;
                    }

                    if (!spawnedLightweight)
                    {
                        spawnedEnemy = Instantiate(
                            prefabToSpawn,
                            waveChildEnemy.transform.position,
                            waveChildEnemy.transform.rotation
                        );

                        // ネットワーク上にスポーン（クライアント側にも自動出現）
                        NetworkObject netObj = spawnedEnemy.GetComponent<NetworkObject>();
                        if (netObj != null && NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
                        {
                            netObj.transform.SetParent(null); // 親子関係を切る
                            netObj.Spawn();
                            spawnedThisStep++;
                        }
                    }

                    // 生成された本物の敵の出現アニメーションを再生（軽量モード時は SpawnLightweightEnemyServer 内で再生済み）
                    WaveObj newWaveObj = spawnedEnemy.GetComponent<WaveObj>();
                    if (newWaveObj != null)
                    {
                        if (!spawnedLightweight)
                        {
                            newWaveObj.PopAnim();
                        }

                        // 既存のリストの参照を、新しく生まれた本物の敵に差し替える
                        _objList[_nowObj] = new ObjData
                        {
                            _generateFrame = _objList[_nowObj]._generateFrame,
                            _waveObj = newWaveObj
                        };
                    }
                }
                else
                {
                    Debug.LogError($"[Wave] NetworkManager にプレハブ '{targetPrefabName}' が登録されていません！");
                }

                // サーバー側でのみ、用済みになったシーン上のダミーオブジェクトを即座に削除
                Destroy(waveChildEnemy.gameObject);
            }

            // 次の敵へ移動
            NextObj();

            if (_nowState != Transition.Enemy)
            {
                break;
            }
        }
    }

    /// <summary>
    /// 次有効化するギミックの位置に遷移するメソッド
    /// </summary>
    public void NextGimmick()
    {
        if (_nowGimmick < (_gimmickList.Count - 1))
        {
            //指標を変更
            _nowGimmick++;
            _gimmickFrame = 0;
        }
        else
        {
            //ギミックセット完了を通達
            _nowState = Transition.Enemy;
        }
    }

    /// <summary>
    /// 次に有効化する敵の位置に遷移するメソッド
    /// </summary>
    private void NextObj()
    {
        //次のリストの位置に移動しframeの値を初期化
        if (_nowObj < (_objList.Count - 1))
        {
            //指標を変更
            ++_nowObj;
        }
        else
        {
            //敵配置完了を通達
            _isWaveEnd = true;
            _nowState = Transition.End;
        }
    }

    /// <summary>
    /// ウェーブが終了できるかどうかの判定をするメソッド
    /// </summary>
    /// <returns>全ての敵が有効なら終了</returns>
    public virtual bool IsEnd()
    {
        //for文でリスト内でまだ出現していない敵を判別
        for (int i = 0; i < _objList.Count; ++i)
        {
            if (_objList[i]._waveObj != null)
            {
                //出現完了していない敵がいたらfalseを返す。
                if (!_objList[i]._waveObj.IsEnd())
                {
                    return false;
                }
            }
        }

        //カウンターのタイマーをストップ
        if (_counter != null)
        {
            _counter.TimerStop();
            _counter.Calculator();
        }

        return _isWaveEnd;
    }

    /// <summary>
    /// 全ての敵が消えたかどうかの判定用メソッド
    /// </summary>
    /// <returns>敵がまだ存在するならfalse,しなかったらtrue</returns>
    public virtual bool IsDelete()
    {
        for (int i = 0; i < _objList.Count; i++)
        {
            if (_objList[i]._waveObj != null)
            {
                return false;
            }
        }

        return true;
    }

    private int EnemyCount()
    {
        int count = 0;
        for (int i = 0; i < _objList.Count; i++)
        {
            if (_objList[i]._waveObj != null)
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>
    /// このウェーブでスポーンした岩（WaveGimmick）などの残存オブジェクトをネットワークデスポーン・破棄します。
    /// </summary>
    public void CleanupSpawnedObjects()
    {
        if (!IsServerAuthority)
        {
            return;
        }

        for (int i = _spawnedGimmickObjects.Count - 1; i >= 0; i--)
        {
            GameObject gimmickGo = _spawnedGimmickObjects[i];
            if (gimmickGo == null) continue;

            NetworkObject netObj = gimmickGo.GetComponent<NetworkObject>();
            if (netObj != null && netObj.IsSpawned)
            {
                netObj.Despawn(true);
            }
            else
            {
                Destroy(gimmickGo);
            }
        }
        _spawnedGimmickObjects.Clear();

        if (_gimmickList != null)
        {
            for (int i = 0; i < _gimmickList.Count; i++)
            {
                WaveGimmick g = _gimmickList[i]._waveGimmick;
                if (g == null) continue;

                NetworkObject netObj = g.GetComponent<NetworkObject>();
                if (netObj != null && netObj.IsSpawned)
                {
                    netObj.Despawn(true);
                }
                else if (g.transform.parent == null)
                {
                    Destroy(g.gameObject);
                }
            }
        }
    }

    public void PrepareForSceneTransition()
    {
        _suppressCleanupOnDestroy = true;
        enabled = false;
    }

    private bool _suppressCleanupOnDestroy = false;

    private void OnDestroy()
    {
        if (_suppressCleanupOnDestroy || !gameObject.scene.isLoaded)
        {
            return;
        }
        CleanupSpawnedObjects();
    }
}
