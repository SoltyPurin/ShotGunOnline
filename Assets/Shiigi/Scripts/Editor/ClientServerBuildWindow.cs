using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Client / Dedicated Server（Windows・Linux）のビルド対象とビルドオプションを
/// チェックリスト形式で選択して連続ビルドできる専用 EditorWindow。
/// </summary>
public class ClientServerBuildWindow : EditorWindow
{
    private const string PrefPrefix = "ShotGunOnline_BuildWindow_";

    // ビルド対象チェック
    private bool _buildWinClient = true;
    private bool _buildWinServer = true;
    private bool _buildLinuxServer = false;

    // ビルド設定
    private bool _isDevelopment = true;
    private bool _allowDebugging = true;
    private bool _connectProfiler = false;
    private bool _deepProfiling = false;
    private bool _cleanBuild = false;
    private bool _scriptsOnly = false;
    private bool _stopOnError = true;
    private bool _revealAfterBuild = false;

    // 出力パス
    private string _winClientPath = ClientServerBuildMenu.DefaultClientOutputPath;
    private string _winServerPath = ClientServerBuildMenu.DefaultWinServerOutputPath;
    private string _linuxServerPath = ClientServerBuildMenu.DefaultLinuxServerOutputPath;

    // 結果表示
    private readonly List<ClientServerBuildMenu.BuildResultEntry> _lastResults = new List<ClientServerBuildMenu.BuildResultEntry>();
    private Vector2 _scrollPos;

    public static void ShowWindow()
    {
        var window = GetWindow<ClientServerBuildWindow>("Build Manager");
        window.minSize = new Vector2(460f, 520f);
        window.Show();
    }

    private void OnEnable()
    {
        LoadPrefs();
    }

    private void OnDisable()
    {
        SavePrefs();
    }

    private void OnGUI()
    {
        _scrollPos = EditorGUILayout.BeginScrollView(_scrollPos);

        EditorGUILayout.Space(6);
        EditorGUILayout.LabelField("SuperShotGun Build Manager", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox("チェックを入れたターゲットを上から順に連続ビルドします。完了後、エディタのビルドターゲットは自動で元に戻ります。", MessageType.Info);

        DrawTargetSection();
        EditorGUILayout.Space(8);
        DrawOptionsSection();
        EditorGUILayout.Space(8);
        DrawOutputPathsSection();
        EditorGUILayout.Space(12);
        DrawBuildActionSection();

        if (_lastResults.Count > 0)
        {
            EditorGUILayout.Space(10);
            DrawResultsSection();
        }

        EditorGUILayout.EndScrollView();
    }

    private void DrawTargetSection()
    {
        EditorGUILayout.LabelField("1. ビルド対象（チェックリスト）", EditorStyles.boldLabel);
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            DrawTargetToggle(
                ref _buildWinClient,
                "Windows Client (Standalone Player)",
                ClientServerBuildMenu.BuildEntryKind.WindowsClient);

            DrawTargetToggle(
                ref _buildWinServer,
                "Windows Dedicated Server (Headless)",
                ClientServerBuildMenu.BuildEntryKind.WindowsDedicatedServer);

            DrawTargetToggle(
                ref _buildLinuxServer,
                "Linux Dedicated Server (Headless)",
                ClientServerBuildMenu.BuildEntryKind.LinuxDedicatedServer);

            EditorGUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Win Client + Server"))
                {
                    _buildWinClient = true;
                    _buildWinServer = true;
                    _buildLinuxServer = false;
                    SavePrefs();
                }
                if (GUILayout.Button("Server のみ (Win+Linux)"))
                {
                    _buildWinClient = false;
                    _buildWinServer = true;
                    _buildLinuxServer = true;
                    SavePrefs();
                }
                if (GUILayout.Button("全選択"))
                {
                    _buildWinClient = true;
                    _buildWinServer = true;
                    _buildLinuxServer = true;
                    SavePrefs();
                }
                if (GUILayout.Button("全解除"))
                {
                    _buildWinClient = false;
                    _buildWinServer = false;
                    _buildLinuxServer = false;
                    SavePrefs();
                }
            }
        }
    }

    private void DrawTargetToggle(ref bool value, string label, ClientServerBuildMenu.BuildEntryKind kind)
    {
        bool supported = ClientServerBuildMenu.IsTargetModuleInstalled(kind);
        using (new EditorGUILayout.HorizontalScope())
        {
            bool next = EditorGUILayout.ToggleLeft(label, value);
            if (next != value)
            {
                value = next;
                SavePrefs();
            }

            GUIStyle statusStyle = new GUIStyle(EditorStyles.miniLabel)
            {
                alignment = TextAnchor.MiddleRight,
                normal = { textColor = supported ? new Color(0.25f, 0.78f, 0.55f) : new Color(0.95f, 0.45f, 0.35f) }
            };
            GUILayout.Label(supported ? "Module OK" : "Module 未導入", statusStyle, GUILayout.Width(96f));
        }
    }

    private void DrawOptionsSection()
    {
        EditorGUILayout.LabelField("2. ビルド構成・オプション", EditorStyles.boldLabel);
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            int modeIdx = _isDevelopment ? 0 : 1;
            int nextModeIdx = GUILayout.Toolbar(modeIdx, new[] { "Development (デバッグ)", "Release (本番・軽量)" });
            if (nextModeIdx != modeIdx)
            {
                _isDevelopment = nextModeIdx == 0;
                SavePrefs();
            }

            EditorGUILayout.Space(4);

            using (new EditorGUI.DisabledScope(!_isDevelopment))
            {
                _allowDebugging = DrawSavedToggle("Script Debugging (AllowDebugging)", _allowDebugging);
                _connectProfiler = DrawSavedToggle("Autoconnect Profiler", _connectProfiler);
                _deepProfiling = DrawSavedToggle("Deep Profiling Support", _deepProfiling);
            }

            EditorGUILayout.Space(4);
            _scriptsOnly = DrawSavedToggle("Scripts Only Build（スクリプト変更時のみ高速ビルド）", _scriptsOnly);
            _cleanBuild = DrawSavedToggle("Clean Build（キャッシュ破棄してフルビルド）", _cleanBuild);
            if (_scriptsOnly && _cleanBuild)
            {
                EditorGUILayout.HelpBox("Scripts Only と Clean Build が両方 ON です。初回や設定変更時は Clean Build、通常は Scripts Only のみ推奨です。", MessageType.Warning);
            }

            EditorGUILayout.Space(4);
            _stopOnError = DrawSavedToggle("エラー発生時に後続ビルドを中断する", _stopOnError);
            _revealAfterBuild = DrawSavedToggle("完了後に出力フォルダを開く", _revealAfterBuild);
        }
    }

    private void DrawOutputPathsSection()
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUILayout.LabelField("3. 出力パス", EditorStyles.boldLabel);
            if (GUILayout.Button("既定値に戻す", GUILayout.Width(100f)))
            {
                _winClientPath = ClientServerBuildMenu.DefaultClientOutputPath;
                _winServerPath = ClientServerBuildMenu.DefaultWinServerOutputPath;
                _linuxServerPath = ClientServerBuildMenu.DefaultLinuxServerOutputPath;
                SavePrefs();
            }
        }

        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            _winClientPath = DrawPathRow("Win Client", _winClientPath);
            _winServerPath = DrawPathRow("Win Server", _winServerPath);
            _linuxServerPath = DrawPathRow("Linux Server", _linuxServerPath);
        }
    }

    private string DrawPathRow(string label, string currentPath)
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            string next = EditorGUILayout.TextField(label, currentPath);
            if (next != currentPath)
            {
                currentPath = next;
                SavePrefs();
            }

            string fullDir = GetExistingDirectory(currentPath);
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(fullDir)))
            {
                if (GUILayout.Button("開く", GUILayout.Width(48f)))
                {
                    EditorUtility.RevealInFinder(fullDir);
                }
            }
        }
        return currentPath;
    }

    private void DrawBuildActionSection()
    {
        var requests = CollectSelectedRequests();
        using (new EditorGUI.DisabledScope(requests.Count == 0))
        {
            Color prevBg = GUI.backgroundColor;
            GUI.backgroundColor = new Color(0.28f, 0.72f, 0.58f);
            string buttonText = requests.Count == 0
                ? "ビルド対象を1つ以上選択してください"
                : $"選択した {requests.Count} 件をビルド開始 ({(_isDevelopment ? "Dev" : "Release")})";

            if (GUILayout.Button(buttonText, GUILayout.Height(36f)))
            {
                SavePrefs();
                RunSelectedBuilds(requests);
            }
            GUI.backgroundColor = prevBg;
        }
    }

    private void DrawResultsSection()
    {
        EditorGUILayout.LabelField("直近のビルド結果", EditorStyles.boldLabel);
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            for (int i = 0; i < _lastResults.Count; i++)
            {
                var r = _lastResults[i];
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUIStyle style = new GUIStyle(EditorStyles.label)
                    {
                        normal = { textColor = r.Succeeded ? new Color(0.25f, 0.8f, 0.55f) : new Color(0.95f, 0.4f, 0.35f) }
                    };
                    EditorGUILayout.LabelField($"{(r.Succeeded ? "[OK]" : "[NG]")} {r.Label}", style, GUILayout.Width(240f));
                    EditorGUILayout.LabelField(r.Message);
                }
            }
        }
    }

    private void RunSelectedBuilds(List<ClientServerBuildMenu.BuildRequest> requests)
    {
        _lastResults.Clear();
        var results = ClientServerBuildMenu.BuildBatch(requests, _stopOnError);
        _lastResults.AddRange(results);

        if (_revealAfterBuild)
        {
            for (int i = results.Count - 1; i >= 0; i--)
            {
                if (results[i].Succeeded)
                {
                    string dir = GetExistingDirectory(results[i].OutputPath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        EditorUtility.RevealInFinder(dir);
                    }
                    break;
                }
            }
        }

        Repaint();
    }

    private List<ClientServerBuildMenu.BuildRequest> CollectSelectedRequests()
    {
        var list = new List<ClientServerBuildMenu.BuildRequest>(3);
        if (_buildWinClient)
        {
            list.Add(MakeRequest(ClientServerBuildMenu.BuildEntryKind.WindowsClient, _winClientPath));
        }
        if (_buildWinServer)
        {
            list.Add(MakeRequest(ClientServerBuildMenu.BuildEntryKind.WindowsDedicatedServer, _winServerPath));
        }
        if (_buildLinuxServer)
        {
            list.Add(MakeRequest(ClientServerBuildMenu.BuildEntryKind.LinuxDedicatedServer, _linuxServerPath));
        }
        return list;
    }

    private ClientServerBuildMenu.BuildRequest MakeRequest(ClientServerBuildMenu.BuildEntryKind kind, string outputPath)
    {
        return new ClientServerBuildMenu.BuildRequest
        {
            Kind = kind,
            OutputPath = outputPath,
            Development = _isDevelopment,
            AllowDebugging = _allowDebugging,
            ConnectWithProfiler = _connectProfiler,
            DeepProfiling = _deepProfiling,
            CleanBuild = _cleanBuild,
            ScriptsOnly = _scriptsOnly
        };
    }

    private bool DrawSavedToggle(string label, bool current)
    {
        bool next = EditorGUILayout.ToggleLeft(label, current);
        if (next != current)
        {
            SavePrefs();
        }
        return next;
    }

    private static string GetExistingDirectory(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;
        string fullPath = Path.GetFullPath(filePath);
        string dir = Path.GetDirectoryName(fullPath);
        return !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? dir : null;
    }

    private void LoadPrefs()
    {
        _buildWinClient = EditorPrefs.GetBool(PrefPrefix + "WinClient", true);
        _buildWinServer = EditorPrefs.GetBool(PrefPrefix + "WinServer", true);
        _buildLinuxServer = EditorPrefs.GetBool(PrefPrefix + "LinuxServer", false);
        _isDevelopment = EditorPrefs.GetBool(PrefPrefix + "IsDev", true);
        _allowDebugging = EditorPrefs.GetBool(PrefPrefix + "AllowDebug", true);
        _connectProfiler = EditorPrefs.GetBool(PrefPrefix + "Profiler", false);
        _deepProfiling = EditorPrefs.GetBool(PrefPrefix + "DeepProf", false);
        _cleanBuild = EditorPrefs.GetBool(PrefPrefix + "Clean", false);
        _scriptsOnly = EditorPrefs.GetBool(PrefPrefix + "ScriptsOnly", false);
        _stopOnError = EditorPrefs.GetBool(PrefPrefix + "StopOnErr", true);
        _revealAfterBuild = EditorPrefs.GetBool(PrefPrefix + "Reveal", false);
        _winClientPath = EditorPrefs.GetString(PrefPrefix + "WinClientPath", ClientServerBuildMenu.DefaultClientOutputPath);
        _winServerPath = EditorPrefs.GetString(PrefPrefix + "WinServerPath", ClientServerBuildMenu.DefaultWinServerOutputPath);
        _linuxServerPath = EditorPrefs.GetString(PrefPrefix + "LinuxServerPath", ClientServerBuildMenu.DefaultLinuxServerOutputPath);
    }

    private void SavePrefs()
    {
        EditorPrefs.SetBool(PrefPrefix + "WinClient", _buildWinClient);
        EditorPrefs.SetBool(PrefPrefix + "WinServer", _buildWinServer);
        EditorPrefs.SetBool(PrefPrefix + "LinuxServer", _buildLinuxServer);
        EditorPrefs.SetBool(PrefPrefix + "IsDev", _isDevelopment);
        EditorPrefs.SetBool(PrefPrefix + "AllowDebug", _allowDebugging);
        EditorPrefs.SetBool(PrefPrefix + "Profiler", _connectProfiler);
        EditorPrefs.SetBool(PrefPrefix + "DeepProf", _deepProfiling);
        EditorPrefs.SetBool(PrefPrefix + "Clean", _cleanBuild);
        EditorPrefs.SetBool(PrefPrefix + "ScriptsOnly", _scriptsOnly);
        EditorPrefs.SetBool(PrefPrefix + "StopOnErr", _stopOnError);
        EditorPrefs.SetBool(PrefPrefix + "Reveal", _revealAfterBuild);
        EditorPrefs.SetString(PrefPrefix + "WinClientPath", _winClientPath ?? ClientServerBuildMenu.DefaultClientOutputPath);
        EditorPrefs.SetString(PrefPrefix + "WinServerPath", _winServerPath ?? ClientServerBuildMenu.DefaultWinServerOutputPath);
        EditorPrefs.SetString(PrefPrefix + "LinuxServerPath", _linuxServerPath ?? ClientServerBuildMenu.DefaultLinuxServerOutputPath);
    }
}
