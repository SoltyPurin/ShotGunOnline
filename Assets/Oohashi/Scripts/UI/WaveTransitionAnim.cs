using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class WaveTransitionAnim : NetworkBehaviour
{
    #region 【変数】
    [SerializeField, Header("ウェーブの数を取得するためのスクリプト")]
    private WaveManager _waveManager = default;

    [SerializeField, Header("ウェーブ遷移のステートを監視するスクリプト")]
    private WaveTransition _waveTransition = default;

    [SerializeField, Header("アニメーター")]
    private Animator _animator = default;

    [SerializeField, Header("マップのオブジェクト")]
    private GameObject _mapObj = default;

    [SerializeField, Header("垂れ幕")]
    private GameObject _blackLine = default;

    [SerializeField, Header("暗闇のイメージ")]
    private GameObject _blackImage = default;

    [SerializeField,Header("プレイヤーのステート管理")]
    private List<PlayerStateManager> _stateManager = new List<PlayerStateManager>();
    [SerializeField]
    private InputChangeState _inputChangeState = default;

    //一回のウェーブ遷移で一回だけコルーチンを走らせる
    private bool _isTransitionRunning = false;

    // 立ち上がり検出用
    private bool _wasWaveChangeMoment = default;

    private Coroutine _runningRoutine;    // 実行中ハンドル

    private bool _checkOnce = false;

    #endregion

    #region【定数】
    private readonly string FIRST = "First";

    private readonly string SECOND = "Second";

    private readonly string THIRD = "Third";

    private readonly string FOURTH = "Fourth";

    private readonly string FIFTH = "Fifth";

    private readonly string SIXTH = "Sixth";
    #endregion

    private void FixedUpdate()
    {
        if (!IsServer) return;
        //this.transform.position = Vector2.zero;
        bool now = _waveTransition.IsWaveChangeMoment;
        if (!_wasWaveChangeMoment && now)
        {
            int idx = _waveManager.WaveIndex;
            TransitionAnim(idx);
        }

        if (_waveTransition.EndTransition() && !_checkOnce)
        {
            _checkOnce = true;
            DeActiveBallsClientRpc();
        }

            _wasWaveChangeMoment = now;
    }

    /// <summary>
    /// 白玉達を非表示にする
    /// </summary>
    [ClientRpc]
    private void DeActiveBallsClientRpc()
    {
        if (_blackImage != null) _blackImage.SetActive(false);
        if (_mapObj != null) _mapObj.SetActive(false);
        if (_blackLine != null) _blackLine.SetActive(false);
    }

    private void TransitionAnim(int newIndex)
    {
        if (_isTransitionRunning)
        {
            return;
        }
        SetPlayersMovieStateClientRpc();

        _runningRoutine = StartCoroutine(TriggerReset(newIndex));

        }

    /// <summary>
    /// 全クライアント端末で各自機プレイヤーを MovieState に変更する RPC
    /// </summary>
    [ClientRpc]
    private void SetPlayersMovieStateClientRpc()
    {
        GameObject[] players = GameObject.FindGameObjectsWithTag("Player");
        foreach (GameObject p in players)
        {
            PlayerStateManager state = p.GetComponent<PlayerStateManager>();
            if (state != null && state.IsOwner)
            {
                state.MovieState();
            }
        }
    }

    private IEnumerator TriggerReset(int curIndex)
    {
        _isTransitionRunning = true;

        yield return new WaitForSeconds(0.5f);

        // Dedicated Server (IsServer && !IsClient) では PlayAnimationClientRpc が自端末で実行されないため、
        // サーバー側の状態フラグをここで確実に更新しておく（未更新だと DeActiveBallsClientRpc が呼ばれず画面が真っ暗のままになる）
        if (IsServer && !IsClient)
        {
            _isTransitionRunning = false;
            _runningRoutine = null;
            _checkOnce = false;
        }

        PlayAnimationClientRpc(curIndex);

        StartCoroutine(PlayerCanMove());
    }
    [ClientRpc]
    private void PlayAnimationClientRpc(int curIndex)
    {
        _blackImage.SetActive(true);
        _mapObj.SetActive(true);
        _blackLine.SetActive(true);

        try
        {
            switch (curIndex)
            {
                case 0:
                case 1:
                    _animator.SetTrigger(FIRST);
                    break;

                case 2:
                    _animator.SetTrigger(SECOND);
                    break;

                case 3:
                    _animator.SetTrigger(THIRD);
                    break;

                case 4:
                    _animator.SetTrigger(FOURTH);
                    break;

                case 5:
                    _animator.SetTrigger(FIFTH);
                    break;

                case 6:
                    _animator.SetTrigger(SIXTH);
                    break;

            }
        }
        finally
        {
            _isTransitionRunning = false;
            _runningRoutine = null;
        }

        _checkOnce = false;
    }

    private IEnumerator PlayerCanMove()
    {
        yield return new WaitForSeconds(2.5f);
        SetPlayersNormalStateClientRpc();
    }

    [ClientRpc]
    private void SetPlayersNormalStateClientRpc()
    {
        GameObject[] players = GameObject.FindGameObjectsWithTag("Player");
        foreach (GameObject p in players)
        {
            if (p == null) continue;

            PlayerStateManager state = p.GetComponent<PlayerStateManager>();
            InputChangeState inputState = p.GetComponent<InputChangeState>();

            if (state != null && state.IsOwner)
            {
                state.NormalState();
            }
            if (inputState != null && inputState.IsOwner)
            {
                inputState.ToNormalAnimation();
            }
        }
        ////オンライン版
        //if (_stateManager == null || _inputChangeState == null)
        //{
        //    InputChangeState[] inputStates = FindObjectsByType<InputChangeState>();
        //    foreach (PlayerStateManager state in _stateManager)
        //    {
        //        if (state == null)
        //        {
        //            continue;
        //        }
        //        if (state.TryGetComponent<Unity.Netcode.NetworkObject>(out NetworkObject netObj))
        //        {
        //            if (netObj.IsLocalPlayer)
        //            {
        //                state.NormalState();
        //                break;
        //            }
        //        }
        //    }
        //    foreach (InputChangeState state in inputStates)
        //    {
        //        if (state == null)
        //        {
        //            continue;
        //        }
        //        if (state.TryGetComponent<Unity.Netcode.NetworkObject>(out NetworkObject netObj))
        //        {
        //            if (netObj.IsLocalPlayer)
        //            {
        //                state.ToNormalAnimation();
        //                break;
        //            }
        //        }
        //    }
        //}
        //else //ソロプレイ版
        //{
        //    Debug.Log("ソロプレイ");
        //    _stateManager[0].NormalState();
        //    _inputChangeState.ToNormalAnimation();
        //}
    }
}
