using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

public class InputChangeState : NetworkBehaviour
{
    #region Serializeの変数
    [SerializeField, Header("モードチェンジエフェクトのオブジェクト")]
    private GameObject _toNormal = default;
    [SerializeField]
    private GameObject _toUlt = default;

    [SerializeField, Header("エフェクトのアニメータ")]
    private Animator _toNormalAnim = default;
    [SerializeField]
    private Animator _toUltAnim = default;

    [SerializeField, Header("ウルト中のオーラ")]
    private GameObject _ultAura = default;

    [SerializeField, Header("ウルト可能かどうかのオーラ")]
    private GameObject _canUltAura = default;

    [SerializeField, Header("ウルトフラッシュ")]
    private Animator _flashAnimator = default;

    [Header("ウルトチャージ")]
    [SerializeField, Tooltip("チャージのエフェクト")]
    private GameObject _ultCharge = default;
    [SerializeField, Tooltip("チャージエフェクト出現のエフェクト")]
    private Animator _showUltChargeEffect = default;

    [SerializeField, Header("効果音")]
    private PlayerSEControlScript _seScript = default;

    [SerializeField, Header("コイン管理のスクリプト取得")] 
    private SoulKeep _soulKeep = default;
    [SerializeField,Header("プレイヤーのステート取得")] 
    private PlayerStateManager _stateManager = default;

    #endregion

    #region 内部変数
    //ウルトを使用可能か
    private bool _canUseUltimate = false; 
    //ウルトのボタン
    private readonly string USE_ULTIMATE_BUTTON = "Ultimate";
    //ウルトが現在アクティブかどうか
    private bool _ultimateActive = false;
    //左トリガーを押したかどうか
    private bool _isLeftTriggerPressed = false;
    public bool UltimateActive
    {
        set { _ultimateActive = value; }
    }

    private float _leftTriggerValue = default;

    private InputPause _pause = default;
    #endregion

    private void Start()
    {
        //ウルトのオーラを表示する
        if (_ultAura != null)
        {
            _ultAura.SetActive(false);
        }

        if (_canUltAura != null)
        {
            _canUltAura.SetActive(false);
        }

        var pauseObj = GameObject.Find("PauseVision");
        if (pauseObj != null) _pause = pauseObj.GetComponent<InputPause>();
        //ネットワーク版だとインスペクターから設定できないためここで取得
        if (_toNormal == null && _toUlt == null)
        {
            _toNormal = GameObject.Find("ToNormal");
            _toUlt = GameObject.Find("ToUlt");
            if (_toNormal != null) _toNormalAnim = _toNormal.GetComponentInChildren<Animator>();
            if (_toUlt != null) _toUltAnim = _toUlt.GetComponentInChildren<Animator>();
        }
    }

    private void Update()
    {
        if (!IsOwner && IsSpawned)
        {
            return;
        }
        if ((_pause != null && _pause.IsPauseing) ||
            _stateManager.PlayerState == PlayerState.Movie ||
            LobbyMovement.IsInputBlocked ||
            LobbyViewBase.TopActiveView != null)
        {
            return;
        }

        //Vストックが1個以上の時にウルト使用可能
        if (_soulKeep.VStock >= 1)
        {
            //ウルトを使用してないとき
            if (!_canUseUltimate)
            {
                if (_flashAnimator != null) _flashAnimator.SetTrigger("Flash");
                if (_seScript != null) _seScript.PlayCanUseUltSound();
            }
            _canUseUltimate = true;


            if (_canUltAura != null && !_canUltAura.activeInHierarchy && !_ultimateActive)
            {
                _canUltAura.SetActive(true);
            }
        }// ウルト使用可能状態が解除された瞬間の処理(ウルト撃った後にコインがなくなったとき)
        else if (_canUseUltimate)
        {
            _canUseUltimate = false;
            _ultimateActive = false;
            if (_canUltAura != null) _canUltAura.SetActive(false);
            ToNormalAnimation();
            _stateManager.NormalState();
        }

        bool isLeftTriggerInput = false;
        if (Gamepad.current != null)
        {
            _leftTriggerValue = Gamepad.current.leftTrigger.ReadValue();
            isLeftTriggerInput = _leftTriggerValue >= 0.9f;
        }
        else
        {
            _leftTriggerValue = 0f;
        }

        // キーボードでのアルティメット切り替えキー（Eキー）
        bool isKeyboardUltInput = false;
        if (Keyboard.current != null && Keyboard.current.eKey.wasPressedThisFrame)
        {
            isKeyboardUltInput = true;
        }

        //ウルトボタンが押されたときかつ左トリガーが入力した時点でまだ押されてない時に実行
        if (((Input.GetButtonDown(USE_ULTIMATE_BUTTON)) || isLeftTriggerInput || isKeyboardUltInput) && !_isLeftTriggerPressed)
        {
            if (_stateManager.PlayerState == PlayerState.Movie)
            {
                return;
            }

            _isLeftTriggerPressed = true;
            //ウルトがまだアクティブではなくかつウルトをまだ使ってないとき
            if (!_ultimateActive && _canUseUltimate)
            {
                _stateManager.UltimateState();
                _ultimateActive = true;
                ToUltAnimation();
            }//ウルトの判定の時に切り替えボタンを押したときの処理
            else if (_ultimateActive)
            {
                _stateManager.NormalState();
                _ultimateActive = false;
                ToNormalAnimation();
            }

        }
        //左トリガーのフラグを切り替え
        if (!isLeftTriggerInput && !isKeyboardUltInput)
        {
            _isLeftTriggerPressed = false;
        }

    }

    /// <summary>
    /// ノーマルのアニメーションに切り替え、ウルトのオーラを非アクティブにするなど
    /// </summary>
    public void ToNormalAnimation()
    {
        ApplyToNormalVisuals();
        if (IsSpawned && IsOwner)
        {
            SyncUltModeVisualsRpc(false);
        }
    }

    /// <summary>
    /// ウルトのアニメーションに切り替え、オーラバトラーにする
    /// </summary>
    public void ToUltAnimation()
    {
        ApplyToUltVisuals();
        if (IsSpawned && IsOwner)
        {
            SyncUltModeVisualsRpc(true);
        }
    }

    [Rpc(SendTo.NotOwner, InvokePermission = RpcInvokePermission.Owner)]
    private void SyncUltModeVisualsRpc(bool toUlt)
    {
        if (toUlt)
        {
            ApplyToUltVisuals();
        }
        else
        {
            ApplyToNormalVisuals();
        }
    }

    private void ApplyToNormalVisuals()
    {
        if (_toNormal != null)
        {
            _toNormal.transform.position = this.transform.position;
            if (_toNormalAnim != null)
            {
                _toNormalAnim.SetTrigger("Change");
            }
        }
        if (_ultAura != null)
        {
            _ultAura.SetActive(false);
        }

        if (_ultCharge != null && _ultCharge.activeInHierarchy)
        {
            ShowUltCharge(false);
        }
    }

    private void ApplyToUltVisuals()
    {
        if (_toUlt != null)
        {
            _toUlt.transform.position = this.transform.position;
            if (_toUltAnim != null)
            {
                _toUltAnim.SetTrigger("Change");
            }
        }
        if (_ultAura != null)
        {
            _ultAura.SetActive(true);
        }
        if (_canUltAura != null)
        {
            _canUltAura.SetActive(false);
        }

        if (_ultCharge != null && !_ultCharge.activeInHierarchy)
        {
            ShowUltCharge(true);
        }
    }

    public void ShowUltCharge(bool ultBool)
    {
        if (_ultCharge != null)
        {
            _ultCharge.SetActive(ultBool);
        }
        if (ultBool && _showUltChargeEffect != null)
        {
            _showUltChargeEffect.SetTrigger("Trigger");
        }
    }
}
