using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// サバイバルモードのデバッグメニュー（Editor / Development Build 専用）。
/// F1 または F9 キーで開閉でき、スキル取得・削除・MAX化、レベル変更、ウェーブ変更、
/// ワールドイベント強制発生、敵全滅、全回復をワンクリックでテストできる。
/// </summary>
public class SurvivalDebugMenu : MonoBehaviour
{
    private static readonly Rect ToggleButtonRect = new Rect(14f, 10f, 155f, 26f);

    /// <summary>
    /// マウスカーソルがデバッグGUI上にある、またはデバッグGUIを操作中なら true（プレイヤー射撃暴発防止用）。
    /// </summary>
    public static bool IsPointerOverDebugGui
    {
        get
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (s_instance == null || !s_instance.isActiveAndEnabled) return false;
            return s_instance.EvaluatePointerOverDebugGui();
#else
            return false;
#endif
        }
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    private static SurvivalDebugMenu s_instance;

    [SerializeField] private bool _startOpen = false;

    private bool _isOpen;
    private Vector2 _scrollPos;
    private string _waveInputText = "60";
    private string _levelInputText = "10";
    private string _stressCountText = "60";
    private Rect _windowRect = new Rect(16f, 96f, 440f, 640f);

    private void Awake()
    {
        s_instance = this;
        _isOpen = _startOpen;
    }

    private void OnDestroy()
    {
        if (s_instance == this)
        {
            s_instance = null;
        }
    }

    private bool IsDebugMenuVisible()
    {
        var manager = SurvivalModeManager.Instance;
        if (manager == null || !manager.IsGameActive) return false;
        bool isServer = NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening || NetworkManager.Singleton.IsServer;
        return isServer;
    }

    private bool EvaluatePointerOverDebugGui()
    {
        if (!IsDebugMenuVisible()) return false;
        if (GUIUtility.hotControl != 0) return true;

        Vector2 screenPos = Mouse.current != null
            ? Mouse.current.position.ReadValue()
            : (Vector2)Input.mousePosition;
        Vector2 guiPos = new Vector2(screenPos.x, Screen.height - screenPos.y);

        if (!_isOpen)
        {
            return ToggleButtonRect.Contains(guiPos);
        }

        Rect padded = new Rect(_windowRect.x - 6f, _windowRect.y - 6f, _windowRect.width + 12f, _windowRect.height + 12f);
        return padded.Contains(guiPos);
    }

    private void Update()
    {
        if (Keyboard.current == null) return;
        if (Keyboard.current.f1Key.wasPressedThisFrame || Keyboard.current.f9Key.wasPressedThisFrame)
        {
            _isOpen = !_isOpen;
        }
    }

    private void OnGUI()
    {
        if (!IsDebugMenuVisible()) return;

        if (!_isOpen)
        {
            if (GUI.Button(ToggleButtonRect, "[F1] Debug Menu"))
            {
                _isOpen = true;
            }
            return;
        }

        _windowRect.height = Mathf.Min(720f, Screen.height - 110f);
        _windowRect = GUI.Window(884210, _windowRect, DrawDebugWindow, "Survival Debug Menu  [F1 / F9]");
    }

    private void DrawDebugWindow(int windowId)
    {
        var manager = SurvivalModeManager.Instance;
        if (manager == null) return;

        ulong localClientId = NetworkManager.Singleton != null ? NetworkManager.Singleton.LocalClientId : 0;
        var localState = manager.GetPlayerState(localClientId);

        _scrollPos = GUILayout.BeginScrollView(_scrollPos);

        // --- 0. ゴッドモード（無敵） ---
        GUILayout.BeginHorizontal();
        bool godMode = manager.IsDebugGodMode;
        Color prevBg = GUI.backgroundColor;
        GUI.backgroundColor = godMode ? new Color(0.25f, 0.92f, 0.45f, 1f) : new Color(0.85f, 0.85f, 0.85f, 1f);
        if (GUILayout.Button(godMode ? "GOD MODE: ON (無敵中)" : "GOD MODE: OFF", GUILayout.Height(28f)))
        {
            manager.DebugSetGodModeServer(!godMode);
        }
        GUI.backgroundColor = prevBg;
        if (GUILayout.Button("最終Waveへ", GUILayout.Width(96f), GUILayout.Height(28f)))
        {
            manager.DebugSetWaveServer(manager.FinalBossWaveNumber, true);
        }
        GUILayout.EndHorizontal();

        GUILayout.Space(6f);

        // --- 1. ウェーブ操作 ---
        GUILayout.Label($"=== ウェーブ操作 (現在: WAVE {manager.CurrentWaveNumber} / TIER {manager.CurrentTierLevel}) ===");
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("-1")) manager.DebugSetWaveServer(manager.CurrentWaveNumber - 1, false);
        if (GUILayout.Button("+1")) manager.DebugSetWaveServer(manager.CurrentWaveNumber + 1, true);
        if (GUILayout.Button("+5")) manager.DebugSetWaveServer(manager.CurrentWaveNumber + 5, true);
        _waveInputText = GUILayout.TextField(_waveInputText, GUILayout.Width(48f));
        if (GUILayout.Button("指定Waveへ") && int.TryParse(_waveInputText, out int targetWave))
        {
            manager.DebugSetWaveServer(targetWave, true);
        }
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("敵を全滅")) manager.DebugKillAllEnemiesServer();
        if (GUILayout.Button("全員全回復＆蘇生")) manager.DebugFullHealAllPlayersServer();
        GUILayout.EndHorizontal();

        // --- 1.5. 通信負荷テスト ---
        GUILayout.Space(8f);
        int spawnedNetObjCount = NetworkManager.Singleton != null && NetworkManager.Singleton.SpawnManager != null
            ? NetworkManager.Singleton.SpawnManager.SpawnedObjectsList.Count
            : 0;
        int lwEnemyCount = EnemySyncManager.ActiveLightweightEnemyCount;
        GUILayout.Label($"=== 通信負荷テスト (SpawnedObj: {spawnedNetObjCount} / LwEnemy: {lwEnemyCount} / LwSync: {(EnemySyncManager.EnableLightweightSync ? "ON" : "OFF")}) ===");
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("負荷波 30体")) manager.DebugSpawnNetworkStressWaveServer(30);
        if (GUILayout.Button("負荷波 60体")) manager.DebugSpawnNetworkStressWaveServer(60);
        if (GUILayout.Button("負荷波 80体")) manager.DebugSpawnNetworkStressWaveServer(80);
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        _stressCountText = GUILayout.TextField(_stressCountText, GUILayout.Width(48f));
        if (GUILayout.Button("指定数湧かせ") && int.TryParse(_stressCountText, out int stressCount))
        {
            manager.DebugSpawnNetworkStressWaveServer(stressCount);
        }
        if (GUILayout.Button("テスト敵のみ消去"))
        {
            manager.DebugClearNetworkStressWaveServer();
        }
        GUILayout.EndHorizontal();

        // --- 2. ワールドイベント強制発生 ---
        if (manager.EventCatalog != null && manager.EventCatalog.Events != null && manager.EventCatalog.Events.Count > 0)
        {
            GUILayout.Space(8f);
            GUILayout.Label("=== ワールドイベント発生 ===");
            GUILayout.BeginHorizontal();
            for (int i = 0; i < manager.EventCatalog.Events.Count; i++)
            {
                var evDef = manager.EventCatalog.Events[i];
                if (evDef == null) continue;
                string label = !string.IsNullOrEmpty(evDef.EventId) ? evDef.EventId : $"Event {i}";
                if (GUILayout.Button(label))
                {
                    manager.DebugTriggerWorldEventServer(i);
                }
            }
            GUILayout.EndHorizontal();
        }

        // --- 3. レベル＆強化選択 ---
        GUILayout.Space(8f);
        int curLv = localState != null ? localState.Level : 1;
        GUILayout.Label($"=== プレイヤー操作 (現在: Lv.{curLv}) ===");
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Lv -1")) manager.DebugSetPlayerLevelServer(localClientId, curLv - 1, false);
        if (GUILayout.Button("Lv +1")) manager.DebugSetPlayerLevelServer(localClientId, curLv + 1, false);
        if (GUILayout.Button("Lv +5")) manager.DebugSetPlayerLevelServer(localClientId, curLv + 5, false);
        _levelInputText = GUILayout.TextField(_levelInputText, GUILayout.Width(44f));
        if (GUILayout.Button("指定Lv") && int.TryParse(_levelInputText, out int targetLv))
        {
            manager.DebugSetPlayerLevelServer(localClientId, targetLv, false);
        }
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("3択パネルを開く")) manager.DebugGrantBonusUpgradeChoiceServer(localClientId, SurvivalUpgradeRarity.Common);
        if (GUILayout.Button("Epic確定3択")) manager.DebugGrantBonusUpgradeChoiceServer(localClientId, SurvivalUpgradeRarity.Epic);
        if (GUILayout.Button("全スキル削除")) manager.DebugClearAllUpgradesServer(localClientId);
        GUILayout.EndHorizontal();

        // --- 4. スキル取得 / 削除 / MAX ---
        GUILayout.Space(8f);
        GUILayout.Label("=== スキル取得 / 削除 ===");
        var catalog = manager.UpgradeCatalog;
        if (catalog != null && catalog.Upgrades != null && localState != null)
        {
            for (int i = 0; i < catalog.Upgrades.Count; i++)
            {
                var effect = catalog.Upgrades[i];
                if (effect == null) continue;

                int stacks = localState.GetUpgradeStack(i);
                string maxStr = effect.MaxStacks > 0 ? effect.MaxStacks.ToString() : "∞";
                string prefix = effect.IsEvolution ? "★" : "";

                GUILayout.BeginHorizontal();
                GUILayout.Label($"[{stacks}/{maxStr}] {prefix}{effect.Title}", GUILayout.Width(215f));
                if (GUILayout.Button("+1", GUILayout.Width(34f)))
                {
                    manager.DebugAddUpgradeStackServer(localClientId, i, 1);
                }
                if (GUILayout.Button("MAX", GUILayout.Width(42f)))
                {
                    int targetStacks = effect.MaxStacks > 0 ? effect.MaxStacks : stacks + 3;
                    int add = Mathf.Max(0, targetStacks - stacks);
                    if (add > 0) manager.DebugAddUpgradeStackServer(localClientId, i, add);
                }
                if (GUILayout.Button("-1", GUILayout.Width(34f)))
                {
                    manager.DebugRemoveUpgradeStackServer(localClientId, i, 1);
                }
                if (GUILayout.Button("DEL", GUILayout.Width(40f)))
                {
                    if (stacks > 0) manager.DebugRemoveUpgradeStackServer(localClientId, i, stacks);
                }
                GUILayout.EndHorizontal();
            }
        }

        GUILayout.EndScrollView();

        if (GUILayout.Button("閉じる [F1]"))
        {
            _isOpen = false;
        }

        GUI.DragWindow(new Rect(0f, 0f, 10000f, 24f));
    }
#endif
}
