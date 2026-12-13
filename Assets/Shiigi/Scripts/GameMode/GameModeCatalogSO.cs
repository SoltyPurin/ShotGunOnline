using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 1つのゲームモード定義（ロビー表示情報と遷移先シーン名の対応）。
/// ゲームモード固有の画面構成・ステージ・ルール実装は各遷移先シーン側で管理する。
/// </summary>
[Serializable]
public class GameModeEntry
{
    [Tooltip("セッション同期に使う一意のモードID（例: wave, survival）")]
    [SerializeField] private string _modeId = "wave";

    [Tooltip("ゲームモード種別")]
    [SerializeField] private GameModeKind _modeKind = GameModeKind.Wave;

    [Tooltip("ロビー・ルーム画面に表示されるモード名")]
    [SerializeField] private string _displayName = "通常モード";

    [Tooltip("ルーム画面に表示される説明文")]
    [TextArea(2, 4)]
    [SerializeField] private string _description = "次々と出現する敵ウェーブを協力して撃破し、ボス討伐を目指すモード。";

    [Tooltip("このモードでゲーム開始時に読み込むシーン名（Build Settings に登録必須）")]
    [SerializeField] private string _sceneName = "MP_GameScene";

    [Tooltip("ロビーUI上での表示アクセントカラー")]
    [SerializeField] private Color _accentColor = new Color(0.36f, 0.92f, 0.80f, 1f);

    public string ModeId => string.IsNullOrWhiteSpace(_modeId) ? "wave" : _modeId.Trim();
    public GameModeKind ModeKind => _modeKind;
    public string DisplayName => string.IsNullOrWhiteSpace(_displayName) ? ModeId : _displayName;
    public string Description => _description ?? string.Empty;
    public string SceneName => string.IsNullOrWhiteSpace(_sceneName) ? "MP_GameScene" : _sceneName.Trim();
    public Color AccentColor => _accentColor;

    public GameModeEntry()
    {
    }

    public GameModeEntry(
        string modeId,
        GameModeKind modeKind,
        string displayName,
        string description,
        string sceneName,
        Color accentColor)
    {
        _modeId = modeId;
        _modeKind = modeKind;
        _displayName = displayName;
        _description = description;
        _sceneName = sceneName;
        _accentColor = accentColor;
    }
}

/// <summary>
/// ロビーで選択可能なゲームモードと遷移先シーンの対応表を管理するカタログ。
/// Assets/Resources/GameModeCatalog.asset からロードされる。
/// </summary>
[CreateAssetMenu(fileName = "GameModeCatalog", menuName = "ShotGunOnline/GameMode/Game Mode Catalog")]
public class GameModeCatalogSO : ScriptableObject
{
    public const string ResourcePath = "GameModeCatalog";
    public const string DefaultWaveModeId = "wave";
    public const string DefaultSurvivalModeId = "survival";
    public const string DefaultWaveSceneName = "MP_GameScene";
    public const string DefaultSurvivalSceneName = "MP_SurvivalMode";

    private static GameModeCatalogSO _instance;

    [SerializeField, Header("選択可能なゲームモード一覧（上から順に表示）")]
    private List<GameModeEntry> _modes = CreateDefaultEntries();

    private readonly List<GameModeEntry> _validModesCache = new List<GameModeEntry>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        _instance = null;
    }

    public static GameModeCatalogSO Instance
    {
        get
        {
            if (_instance == null)
            {
                _instance = Resources.Load<GameModeCatalogSO>(ResourcePath);
                if (_instance == null)
                {
                    _instance = CreateInstance<GameModeCatalogSO>();
                    _instance.name = "RuntimeFallbackGameModeCatalog";
                    _instance._modes = CreateDefaultEntries();
                }
            }
            return _instance;
        }
    }

    public IReadOnlyList<GameModeEntry> Modes
    {
        get
        {
            RebuildValidCacheIfNeeded();
            return _validModesCache;
        }
    }

    public List<GameModeEntry> EditableModes => _modes;

    public GameModeEntry GetDefaultMode()
    {
        RebuildValidCacheIfNeeded();
        return _validModesCache.Count > 0 ? _validModesCache[0] : null;
    }

    public GameModeEntry GetModeById(string modeId)
    {
        RebuildValidCacheIfNeeded();

        if (!string.IsNullOrWhiteSpace(modeId))
        {
            string trimmed = modeId.Trim();
            for (int i = 0; i < _validModesCache.Count; i++)
            {
                var entry = _validModesCache[i];
                if (string.Equals(entry.ModeId, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return entry;
                }
            }
        }

        return GetDefaultMode();
    }

    public int GetIndexById(string modeId)
    {
        RebuildValidCacheIfNeeded();

        if (!string.IsNullOrWhiteSpace(modeId))
        {
            string trimmed = modeId.Trim();
            for (int i = 0; i < _validModesCache.Count; i++)
            {
                if (string.Equals(_validModesCache[i].ModeId, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return 0;
    }

    public GameModeEntry GetModeAt(int index)
    {
        RebuildValidCacheIfNeeded();
        if (_validModesCache.Count == 0) return null;
        if (index < 0 || index >= _validModesCache.Count) return _validModesCache[0];
        return _validModesCache[index];
    }

    public GameModeEntry GetNextMode(string currentModeId, int step)
    {
        RebuildValidCacheIfNeeded();
        int count = _validModesCache.Count;
        if (count == 0) return null;

        int currentIndex = GetIndexById(currentModeId);
        int nextIndex = ((currentIndex + step) % count + count) % count;
        return _validModesCache[nextIndex];
    }

    private void RebuildValidCacheIfNeeded()
    {
        _validModesCache.Clear();

        if (_modes != null)
        {
            for (int i = 0; i < _modes.Count; i++)
            {
                if (_modes[i] != null)
                {
                    _validModesCache.Add(_modes[i]);
                }
            }
        }

        if (_validModesCache.Count == 0)
        {
            _validModesCache.AddRange(CreateDefaultEntries());
        }
    }

    public static List<GameModeEntry> CreateDefaultEntries()
    {
        return new List<GameModeEntry>
        {
            new GameModeEntry(
                modeId: DefaultWaveModeId,
                modeKind: GameModeKind.Wave,
                displayName: "通常モード",
                description: "次々と出現する敵ウェーブを協力して撃破し、ボス撃破を目指すモード。",
                sceneName: DefaultWaveSceneName,
                accentColor: new Color(0.36f, 0.92f, 0.80f, 1f)),
            new GameModeEntry(
                modeId: DefaultSurvivalModeId,
                modeKind: GameModeKind.Survival,
                displayName: "サバイバルモード",
                description: "全員の体力が0になるまで迫りくる敵の群れを生き残るモード。",
                sceneName: DefaultSurvivalSceneName,
                accentColor: new Color(0.95f, 0.44f, 0.36f, 1f))
        };
    }
}
