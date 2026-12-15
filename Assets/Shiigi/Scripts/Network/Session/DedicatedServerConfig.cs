using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Dedicated Server 用の外部設定ファイル（server.cfg）の読み込みと自動生成を担う。
/// 実行ファイル（.exe）と同じディレクトリに server.cfg を配置・編集することで、
/// コマンドライン引数なしでポート・プロトコル・ゲームモード・開始条件などを設定できる。
/// </summary>
public sealed class DedicatedServerConfig
{
    public const string DefaultFileName = "server.cfg";

    public string ServerName = "SuperShotGun Server";
    public string BindAddress = DirectConnectionHandler.DefaultListenAddress;
    public ushort Port = DirectConnectionHandler.DefaultPort;
    /// <summary>-1: 自動 (Port + 1), 0: 無効, 1..65535: 明示ポート</summary>
    public int QueryPort = -1;
    public bool UseWebSockets = false;
    public string GameModeId = GameModeCatalogSO.DefaultWaveModeId;
    public string TargetSceneName = string.Empty;
    public string LobbySceneName = "MultiplayerLobbyScene";
    public int MaxPlayers = 8;
    public int MinPlayersToStart = 1;
    public float ReadyCountdownSeconds = 3.0f;
    public bool AutoStartOnConnect = false;
    public int TargetFps = 60;
    public bool PublishToLobby = false;

    /// <summary>
    /// 実行ファイルと同じディレクトリ（Editor 実行時はプロジェクトルート）の server.cfg パスを返す。
    /// </summary>
    public static string ResolveDefaultPath()
    {
        string baseDir = null;
        try
        {
            if (!string.IsNullOrEmpty(Application.dataPath))
            {
                baseDir = Path.GetDirectoryName(Application.dataPath);
            }
        }
        catch
        {
            baseDir = null;
        }

        if (string.IsNullOrEmpty(baseDir))
        {
            baseDir = Directory.GetCurrentDirectory();
        }

        return Path.Combine(baseDir, DefaultFileName);
    }

    /// <summary>
    /// 設定ファイルを読み込む。存在しない場合はコメント付きデフォルト設定を自動生成する。
    /// </summary>
    public static DedicatedServerConfig LoadOrCreate(string customPath, out string resolvedPath, out bool createdNew)
    {
        resolvedPath = string.IsNullOrWhiteSpace(customPath)
            ? ResolveDefaultPath()
            : Path.GetFullPath(customPath.Trim());
        createdNew = false;

        var config = new DedicatedServerConfig();

        try
        {
            if (!File.Exists(resolvedPath))
            {
                WriteDefaultFile(resolvedPath, config);
                createdNew = true;
                return config;
            }

            string[] lines = File.ReadAllLines(resolvedPath, Encoding.UTF8);
            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i];
                if (string.IsNullOrWhiteSpace(raw)) continue;

                string line = raw.Trim();
                if (line.StartsWith("#") || line.StartsWith(";")) continue;

                int sep = line.IndexOf('=');
                if (sep <= 0) continue;

                string key = line.Substring(0, sep).Trim().ToLowerInvariant();
                string value = line.Substring(sep + 1).Trim();
                ApplyKeyValue(config, key, value);
            }
        }
        catch (Exception ex)
        {
            ServerConsoleLog.Warn($"Failed to read config '{resolvedPath}': {ex.Message}. Using defaults.");
        }

        return config;
    }

    private static void ApplyKeyValue(DedicatedServerConfig config, string key, string value)
    {
        switch (key)
        {
            case "server-name":
            case "room-name":
                if (!string.IsNullOrWhiteSpace(value))
                {
                    config.ServerName = value;
                }
                break;

            case "bind-address":
            case "server-ip":
            case "ip":
                if (!string.IsNullOrWhiteSpace(value))
                {
                    config.BindAddress = value;
                }
                break;

            case "server-port":
            case "port":
                if (ushort.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort port) && port > 0)
                {
                    config.Port = port;
                }
                break;

            case "query-port":
            case "metadata-port":
                if (string.Equals(value, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    config.QueryPort = -1;
                }
                else if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int qPort))
                {
                    config.QueryPort = Mathf.Clamp(qPort, -1, ushort.MaxValue);
                }
                break;

            case "protocol":
            case "proto":
            {
                string p = value.ToLowerInvariant();
                config.UseWebSockets = p == "ws" || p == "wss" || p == "tcp" || p == "websocket";
                break;
            }

            case "game-mode":
            case "mode":
                config.GameModeId = string.IsNullOrWhiteSpace(value) ? GameModeCatalogSO.DefaultWaveModeId : value;
                break;

            case "target-scene":
            case "scene":
                config.TargetSceneName = value;
                break;

            case "lobby-scene":
                if (!string.IsNullOrWhiteSpace(value))
                {
                    config.LobbySceneName = value;
                }
                break;

            case "max-players":
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int maxP))
                {
                    config.MaxPlayers = Mathf.Clamp(maxP, 1, 16);
                }
                break;

            case "min-players":
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minP))
                {
                    config.MinPlayersToStart = Mathf.Clamp(minP, 1, 16);
                }
                break;

            case "ready-countdown":
            case "countdown":
                if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float cd))
                {
                    config.ReadyCountdownSeconds = Mathf.Clamp(cd, 0.5f, 30f);
                }
                break;

            case "auto-start-on-connect":
            case "auto-start":
                if (bool.TryParse(value, out bool autoStart))
                {
                    config.AutoStartOnConnect = autoStart;
                }
                break;

            case "target-fps":
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int fps))
                {
                    config.TargetFps = Mathf.Clamp(fps, 20, 240);
                }
                break;

            case "publish-to-lobby":
            case "publish-lobby":
                if (bool.TryParse(value, out bool publishToLobby))
                {
                    config.PublishToLobby = publishToLobby;
                }
                break;
        }
    }

    private static void WriteDefaultFile(string path, DedicatedServerConfig d)
    {
        string dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var sb = new StringBuilder();
        sb.AppendLine("# SuperShotGun Dedicated Server Config (server.cfg)");
        sb.AppendLine("# Lines starting with '#' are comments.");
        sb.AppendLine("# Command-line arguments (e.g. -port, -mode, -proto) override values in this file.");
        sb.AppendLine();
        sb.AppendLine("# Display name shown in the lobby room UI and party HUD");
        sb.AppendLine($"server-name={d.ServerName}");
        sb.AppendLine();
        sb.AppendLine("# Network settings");
        sb.AppendLine($"bind-address={d.BindAddress}");
        sb.AppendLine($"server-port={d.Port}");
        sb.AppendLine("# Metadata TCP query port for protocol auto-detection: auto (server-port+1) | 0 (disabled) | <port>");
        sb.AppendLine($"query-port={(d.QueryPort < 0 ? "auto" : d.QueryPort.ToString(CultureInfo.InvariantCulture))}");
        sb.AppendLine("# protocol: udp | ws (ws = WebSocket/TCP)");
        sb.AppendLine($"protocol={(d.UseWebSockets ? "ws" : "udp")}");
        sb.AppendLine();
        sb.AppendLine("# Game mode: wave (Normal) | survival");
        sb.AppendLine($"game-mode={d.GameModeId}");
        sb.AppendLine("# Optional explicit scene name override (leave empty for mode default)");
        sb.AppendLine($"target-scene={d.TargetSceneName}");
        sb.AppendLine($"lobby-scene={d.LobbySceneName}");
        sb.AppendLine();
        sb.AppendLine("# Lobby & match start settings");
        sb.AppendLine($"max-players={d.MaxPlayers}");
        sb.AppendLine($"min-players={d.MinPlayersToStart}");
        sb.AppendLine($"ready-countdown={d.ReadyCountdownSeconds.ToString("0.0", CultureInfo.InvariantCulture)}");
        sb.AppendLine("# true = start immediately when min-players join (skip Ready waiting)");
        sb.AppendLine($"auto-start-on-connect={(d.AutoStartOnConnect ? "true" : "false")}");
        sb.AppendLine();
        sb.AppendLine("# Server tick rate cap");
        sb.AppendLine($"target-fps={d.TargetFps}");
        sb.AppendLine();
        sb.AppendLine("# Publish server to Unity Lobby browser (automatically enables Unity Relay; no port forwarding required)");
        sb.AppendLine($"publish-to-lobby={(d.PublishToLobby ? "true" : "false")}");

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}
