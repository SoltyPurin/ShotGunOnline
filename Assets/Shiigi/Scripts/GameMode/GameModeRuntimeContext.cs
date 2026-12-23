using System;
using Unity.Services.Multiplayer;
using UnityEngine;

/// <summary>
/// 現在ルームで選択されているゲームモードおよびルームルール（フレンドリーファイア等）を保持するランタイムコンテキスト。
/// </summary>
public static class GameModeRuntimeContext
{
    private static GameModeEntry _currentMode;
    private static bool _isFriendlyFireEnabled;

    public static event Action<GameModeEntry> OnGameModeChanged;
    public static event Action<bool> OnFriendlyFireChanged;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        _currentMode = null;
        _isFriendlyFireEnabled = false;
        OnGameModeChanged = null;
        OnFriendlyFireChanged = null;
    }

    public static GameModeEntry CurrentMode
    {
        get
        {
            if (_currentMode == null)
            {
                _currentMode = GameModeCatalogSO.Instance.GetDefaultMode();
            }
            return _currentMode;
        }
    }

    public static string CurrentModeId => CurrentMode != null ? CurrentMode.ModeId : GameModeCatalogSO.DefaultWaveModeId;
    public static GameModeKind CurrentModeKind => CurrentMode != null ? CurrentMode.ModeKind : GameModeKind.Wave;
    public static string CurrentTargetSceneName => CurrentMode != null ? CurrentMode.SceneName : GameModeCatalogSO.DefaultWaveSceneName;
    public static bool IsFriendlyFireEnabled => _isFriendlyFireEnabled;

    public static GameModeEntry SetActiveMode(string modeId)
    {
        var resolved = GameModeCatalogSO.Instance.GetModeById(modeId);
        SetActiveMode(resolved);
        return resolved;
    }

    public static void SetActiveMode(GameModeEntry mode)
    {
        var resolved = mode ?? GameModeCatalogSO.Instance.GetDefaultMode();
        if (_currentMode == resolved) return;

        _currentMode = resolved;
        Debug.Log($"[GameMode] 選択モードを更新しました: {_currentMode?.DisplayName} (Id={_currentMode?.ModeId}, Scene={_currentMode?.SceneName})");
        OnGameModeChanged?.Invoke(_currentMode);
    }

    public static void SetFriendlyFireEnabled(bool enabled)
    {
        if (_isFriendlyFireEnabled == enabled) return;

        _isFriendlyFireEnabled = enabled;
        Debug.Log($"[GameMode] フレンドリーファイア設定を更新しました: {(_isFriendlyFireEnabled ? "ON" : "OFF")}");
        OnFriendlyFireChanged?.Invoke(_isFriendlyFireEnabled);
    }

    public static GameModeEntry SyncFromSession(ISession session)
    {
        string modeId = SessionPlayerPropertyHelper.GetSessionGameModeId(session);
        SetFriendlyFireEnabled(SessionPlayerPropertyHelper.IsSessionFriendlyFireEnabled(session));
        return SetActiveMode(modeId);
    }

    public static void ResetToDefault()
    {
        SetActiveMode(GameModeCatalogSO.Instance.GetDefaultMode());
        SetFriendlyFireEnabled(false);
    }
}
