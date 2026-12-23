using System;
using Cysharp.Threading.Tasks;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// サバイバルモード専用リザルトシーン（SurvivalResultScene）のUI表示と遷移を制御する。
/// レイアウトや見た目はシーン上で配置し、本スクリプトは値反映とボタン遷移のみを担当する。
/// </summary>
public class SurvivalResultSceneUI : MonoBehaviour
{
    [Serializable]
    public struct PlayerResultSlot
    {
        public GameObject Root;
        public Image Background;
        public Outline BorderOutline;
        public TMP_Text NameText;
        public TMP_Text StatsText;
    }

    [Header("見出し・ウェーブ記録")]
    [SerializeField] private TMP_Text _headerTitleText;
    [SerializeField] private TMP_Text _headerSubText;
    [SerializeField] private TMP_Text _reachedWaveText;
    [SerializeField] private TMP_Text _bestRecordText;

    [Header("チーム戦績サマリー")]
    [SerializeField] private TMP_Text _totalKillsText;
    [SerializeField] private TMP_Text _elapsedTimeText;
    [SerializeField] private TMP_Text _localLevelText;

    [Header("プレイヤー別戦績スロット（最大8人・シーン上で配置）")]
    [SerializeField] private PlayerResultSlot[] _playerSlots;

    [Header("MVP 表彰")]
    [SerializeField] private TMP_Text _mvpKillText;
    [SerializeField] private TMP_Text _mvpReviveText;
    [SerializeField] private TMP_Text _mvpGuardText;

    [Header("ボタン")]
    [SerializeField] private Button _returnLobbyButton;
    [SerializeField] private Button _returnTitleButton;

    [Header("遷移先シーン名")]
    [SerializeField] private string _lobbySceneName = "MultiplayerLobbyScene";
    [SerializeField] private string _titleSceneName = "Title";

    private static readonly Color LocalSlotBgColor = new Color(0.14f, 0.21f, 0.28f, 0.94f);
    private static readonly Color NormalSlotBgColor = new Color(0.09f, 0.11f, 0.16f, 0.90f);
    private static readonly Color LocalSlotBorderColor = new Color(0.98f, 0.83f, 0.43f, 0.92f);
    private static readonly Color NormalSlotBorderColor = new Color(0.42f, 0.49f, 0.60f, 0.50f);

    private TMP_Text _returnLobbyButtonLabel;
    private bool _isTransitioning;
    private bool _isOnlineClient;

    private bool IsOnlineSessionActive =>
        NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

    private bool CanReturnLobbyTogether =>
        !IsOnlineSessionActive || (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer);

    private void Awake()
    {
        Time.timeScale = 1f;
        LobbyMovement.IsInputBlocked = false;

        if (Gamepad.current != null)
        {
            Gamepad.current.SetMotorSpeeds(0f, 0f);
        }

        _isOnlineClient = IsOnlineSessionActive && !NetworkManager.Singleton.IsServer;

        if (_returnLobbyButton != null)
        {
            _returnLobbyButtonLabel = _returnLobbyButton.GetComponentInChildren<TMP_Text>(true);
            _returnLobbyButton.onClick.AddListener(OnReturnLobbyClicked);
            UIButtonSound.ConfigureButton(_returnLobbyButton, UIButtonType.Default);

            if (_isOnlineClient)
            {
                _returnLobbyButton.interactable = false;
                if (_returnLobbyButtonLabel != null)
                {
                    _returnLobbyButtonLabel.text = "ホストの移動を待機中...";
                }
            }
        }

        if (_returnTitleButton != null)
        {
            _returnTitleButton.onClick.AddListener(OnReturnTitleClicked);
            UIButtonSound.ConfigureButton(_returnTitleButton, UIButtonType.Cancel);
        }
    }

    private void Start()
    {
        ApplyResultView();
        FocusDefaultButton();
    }

    private void Update()
    {
        if (_isTransitioning) return;

        if (EventSystem.current != null &&
            !LobbyUIInputHelper.IsCurrentSelectionValid() &&
            LobbyUIInputHelper.WasNavigationInputPressedThisFrame())
        {
            FocusDefaultButton();
        }
    }

    private void ApplyResultView()
    {
        var snapshot = SurvivalResultSnapshot.Current;

        bool isClear = snapshot != null && snapshot.IsClear;
        int reachedWave = snapshot != null
            ? snapshot.ReachedWave
            : (ScoreData._scoreData != null ? Mathf.Max(1, ScoreData._scoreData.SurvivalReachedWave) : 1);
        int bestWave = snapshot != null
            ? snapshot.BestWave
            : (ScoreData._scoreData != null ? Mathf.Max(1, ScoreData._scoreData.SurvivalBestWave) : reachedWave);
        bool isNewRecord = snapshot != null && snapshot.IsNewRecord;

        if (_headerTitleText != null)
        {
            _headerTitleText.text = isClear ? "SURVIVAL CLEAR!" : "SURVIVAL RESULT";
            _headerTitleText.color = isClear
                ? new Color(1.0f, 0.86f, 0.32f, 1f)
                : new Color(0.96f, 0.94f, 0.88f, 1f);
        }

        if (_headerSubText != null)
        {
            _headerSubText.text = isClear
                ? "さいしゅうボス げきは! おめでとう!"
                : "サバイバルモード しゅうりょう";
            _headerSubText.color = isClear
                ? new Color(1.0f, 0.92f, 0.56f, 1f)
                : new Color(0.76f, 0.78f, 0.84f, 1f);
        }

        if (_reachedWaveText != null)
        {
            _reachedWaveText.text = $"WAVE {reachedWave:00}";
            _reachedWaveText.color = isClear
                ? new Color(1.0f, 0.86f, 0.32f, 1f)
                : Color.white;
        }

        if (_bestRecordText != null)
        {
            _bestRecordText.text = isNewRecord
                ? $"NEW RECORD!  BEST WAVE {bestWave:00}"
                : $"BEST RECORD : WAVE {bestWave:00}";
            _bestRecordText.color = isNewRecord
                ? new Color(0.976f, 0.827f, 0.427f, 1f)
                : new Color(0.780f, 0.686f, 0.514f, 1f);
        }

        int totalKills = snapshot != null ? snapshot.TotalTeamKills : 0;
        float elapsedSec = snapshot != null ? snapshot.ElapsedSeconds : 0f;
        int localLevel = snapshot != null ? snapshot.LocalPlayerLevel : 1;

        if (_totalKillsText != null)
        {
            _totalKillsText.text = $"チームそうげきは : {totalKills}";
        }

        if (_elapsedTimeText != null)
        {
            int totalSeconds = Mathf.Max(0, Mathf.FloorToInt(elapsedSec));
            int minutes = totalSeconds / 60;
            int seconds = totalSeconds % 60;
            string label = isClear ? "クリアタイム" : "せいぞんタイム";
            _elapsedTimeText.text = $"{label} : {minutes:00}:{seconds:00}";
        }

        if (_localLevelText != null)
        {
            int memberCount = snapshot != null ? snapshot.Players.Count : 0;
            _localLevelText.text = memberCount > 1
                ? $"さんかにんずう : {memberCount}にん"
                : $"とうたつレベル : Lv.{localLevel}";
        }

        ApplyPlayerSlots(snapshot);

        if (_mvpKillText != null)
        {
            _mvpKillText.text = snapshot != null && !string.IsNullOrEmpty(snapshot.MvpKillName)
                ? $"KILLS MVP : {snapshot.MvpKillName} ({snapshot.MvpKillCount})"
                : "KILLS MVP : -";
        }

        if (_mvpReviveText != null)
        {
            _mvpReviveText.text = snapshot != null && !string.IsNullOrEmpty(snapshot.MvpReviveName) && snapshot.MvpReviveCount > 0
                ? $"RESCUE MVP : {snapshot.MvpReviveName} ({snapshot.MvpReviveCount})"
                : "RESCUE MVP : -";
        }

        if (_mvpGuardText != null)
        {
            _mvpGuardText.text = snapshot != null && !string.IsNullOrEmpty(snapshot.MvpGuardName)
                ? $"GUARD MVP : {snapshot.MvpGuardName} (DMG {snapshot.MvpGuardDamage})"
                : "GUARD MVP : -";
        }
    }

    private void ApplyPlayerSlots(SurvivalResultSnapshot snapshot)
    {
        if (_playerSlots == null || _playerSlots.Length == 0) return;

        int playerCount = snapshot != null ? snapshot.Players.Count : 0;
        for (int i = 0; i < _playerSlots.Length; i++)
        {
            var slot = _playerSlots[i];
            bool hasPlayer = i < playerCount;
            if (slot.Root != null)
            {
                slot.Root.SetActive(hasPlayer);
            }
            if (!hasPlayer) continue;

            var p = snapshot.Players[i];
            if (slot.Background != null)
            {
                slot.Background.color = p.IsLocalPlayer ? LocalSlotBgColor : NormalSlotBgColor;
            }
            if (slot.BorderOutline != null)
            {
                slot.BorderOutline.effectColor = p.IsLocalPlayer ? LocalSlotBorderColor : NormalSlotBorderColor;
            }
            if (slot.NameText != null)
            {
                string rankPrefix = $"#{i + 1}";
                string selfTag = p.IsLocalPlayer ? "  [YOU]" : string.Empty;
                slot.NameText.text = $"{rankPrefix}  {p.DisplayName}{selfTag}";
                slot.NameText.color = p.IsLocalPlayer
                    ? new Color(1.0f, 0.90f, 0.52f, 1f)
                    : Color.white;
            }
            if (slot.StatsText != null)
            {
                slot.StatsText.text = $"Lv.{p.Level}   KILL {p.Kills}   RESCUE {p.Revives}   DMG {p.DamageTaken}";
            }
        }
    }

    private void FocusDefaultButton()
    {
        if (EventSystem.current == null) return;
        if (_returnLobbyButton != null && _returnLobbyButton.gameObject.activeInHierarchy && _returnLobbyButton.IsInteractable())
        {
            EventSystem.current.SetSelectedGameObject(_returnLobbyButton.gameObject);
        }
        else if (_returnTitleButton != null && _returnTitleButton.gameObject.activeInHierarchy && _returnTitleButton.IsInteractable())
        {
            EventSystem.current.SetSelectedGameObject(_returnTitleButton.gameObject);
        }
    }

    private void OnReturnLobbyClicked()
    {
        if (_isTransitioning) return;

        // マルチプレイ中はホストのみ実行可能とし、切断せずに NetworkSceneManager 経由で全員同時にロビーへ戻す
        if (IsOnlineSessionActive)
        {
            var nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsServer || nm.SceneManager == null)
            {
                return;
            }

            _isTransitioning = true;
            if (_returnLobbyButton != null) _returnLobbyButton.interactable = false;
            if (_returnTitleButton != null) _returnTitleButton.interactable = false;
            Time.timeScale = 1f;
            LobbyMovement.IsInputBlocked = false;

            string lobbyScene = string.IsNullOrEmpty(_lobbySceneName) ? "MultiplayerLobbyScene" : _lobbySceneName;
            nm.SceneManager.LoadScene(lobbyScene, LoadSceneMode.Single);
            return;
        }

        TransitionToSceneAsync(_lobbySceneName).Forget();
    }

    private void OnReturnTitleClicked()
    {
        if (_isTransitioning) return;
        TransitionToSceneAsync(_titleSceneName).Forget();
    }

    private async UniTaskVoid TransitionToSceneAsync(string targetSceneName)
    {
        _isTransitioning = true;
        if (_returnLobbyButton != null) _returnLobbyButton.interactable = false;
        if (_returnTitleButton != null) _returnTitleButton.interactable = false;
        Time.timeScale = 1f;

        try
        {
            if (MultiplayerSessionManager.Instance != null)
            {
                await MultiplayerSessionManager.Instance.DisconnectAndCleanupAsync();
            }
            else if (NetworkManager.Singleton != null)
            {
                var nm = NetworkManager.Singleton;
                if (nm.IsListening || nm.IsServer || nm.IsClient)
                {
                    nm.Shutdown();
                    await UniTask.Yield(PlayerLoopTiming.Update);
                }
                if (nm != null)
                {
                    Destroy(nm.gameObject);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"[SurvivalResultSceneUI] 切断処理中にエラーが発生しました: {ex.Message}");
        }

        if (this == null) return;

        LobbyMovement.IsInputBlocked = false;
        string sceneToLoad = string.IsNullOrEmpty(targetSceneName) ? "Title" : targetSceneName;
        SceneManager.LoadScene(sceneToLoad);
    }
}
