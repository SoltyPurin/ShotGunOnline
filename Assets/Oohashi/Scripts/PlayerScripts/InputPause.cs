using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class InputPause : MonoBehaviour
{
    private readonly string PAUSE_BUTTON = "Pause";
    private bool _isPauseing = false;
    public bool IsPauseing
    {
        get { return _isPauseing; }
    }

    private bool _canChangeTimeScale = true;
    public bool CanChangeTimeScale
    {
        set { _canChangeTimeScale = value; }
    }

    /// <summary>
    /// マルチプレイ（通信中・オンラインゲームシーン）かどうかを判定する。
    /// 通信中はオフライン一時停止メニュー（Time.timeScale = 0）を無効化する。
    /// </summary>
    private static bool IsMultiplayerActive()
    {
        if (InGameMenuController.Instance != null) return true;
        if (MP_GameManager.Instance != null) return true;

        var nm = NetworkManager.Singleton;
        return nm != null && (nm.IsListening || nm.IsClient || nm.IsServer);
    }

    private void Update()
    {
        if (IsMultiplayerActive())
        {
            if (_isPauseing)
            {
                Resume();
            }
            return;
        }

        if (Input.GetButtonDown(PAUSE_BUTTON))
        {
            switch(_isPauseing)
            {
                case true:
                    Resume();
                    break;

                case false:
                    Stop();
                    break;
            }
        }
    }

    public void Resume()
    {
        _isPauseing = false;

        if(_canChangeTimeScale)
        {
            Time.timeScale = 1;
        }
    }

    private void Stop()
    {
        _isPauseing = true;

        if (_canChangeTimeScale)
        {
            Time.timeScale = 0;
        }
    }
}
