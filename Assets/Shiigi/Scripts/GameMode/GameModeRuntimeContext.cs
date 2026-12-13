using System;
using Unity.Services.Multiplayer;
using UnityEngine;

/// <summary>
/// 現在ルームで選択されているゲームモードを保持するランタイムコンテキスト。
/// </summary>
public static class GameModeRuntimeContext
{
    private static GameModeEntry _currentMode;

    public static event Action<GameModeEntry> OnGameModeChanged;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        _currentMode = null;
        OnGameModeChanged = null;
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

    public static GameModeEntry SyncFromSession(ISession session)
    {
        string modeId = SessionPlayerPropertyHelper.GetSessionGameModeId(session);
        return SetActiveMode(modeId);
    }

    public static void ResetToDefault()
    {
        SetActiveMode(GameModeCatalogSO.Instance.GetDefaultMode());
    }
}
