using System;
using System.Text;
using UnityEngine;

/// <summary>
/// Dedicated Server 向けのクリーンなコンソールロガー（Minecraft サーバー風の [HH:mm:ss] [LEVEL] 形式）。
/// - Dedicated Server 起動時に Unity の冗長なスタックトレース（Log / Warning）を無効化。
/// - -logFile server.log 指定時は Unity 内部ノイズをファイルへ逃がしつつ、コンソールへ必要情報のみ直接出力する。
/// </summary>
public static class ServerConsoleLog
{
    private static bool _initialized = false;
    private static bool _mirrorToStdout = false;

    public static void InitializeForDedicatedServer()
    {
        if (_initialized) return;
        _initialized = true;

        // Unity の通常ログ・警告に付く長いスタックトレースを停止（Error / Exception は調査用に維持）
        Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
        Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.None);

        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.InputEncoding = new UTF8Encoding(false);
        }
        catch
        {
            // コンソール未接続環境では無視
        }

        // Dedicated Server ビルドでは引数なし・-logFile - ともに Debug.Log 自体がコンソールへ出力されるため、
        // -logFile <ファイルパス> で Unity ログをファイルへ逃がしているときだけ Console.WriteLine へミラーする（二重表示防止）
        _mirrorToStdout = IsLogFileRedirectedToFile();
    }

    public static void Info(string message)
    {
        string formatted = $"[{DateTime.Now:HH:mm:ss}] [INFO] {message}";
        WriteLine(formatted, LogType.Log);
    }

    public static void Warn(string message)
    {
        string formatted = $"[{DateTime.Now:HH:mm:ss}] [WARN] {message}";
        WriteLine(formatted, LogType.Warning);
    }

    public static void Error(string message)
    {
        string formatted = $"[{DateTime.Now:HH:mm:ss}] [ERROR] {message}";
        WriteLine(formatted, LogType.Error);
    }

    private static void WriteLine(string formatted, LogType type)
    {
        if (_mirrorToStdout)
        {
            try
            {
                Console.WriteLine(formatted);
            }
            catch
            {
                // 無視
            }
        }

        switch (type)
        {
            case LogType.Warning:
                Debug.LogWarning(formatted);
                break;
            case LogType.Error:
                Debug.LogError(formatted);
                break;
            default:
                Debug.Log(formatted);
                break;
        }
    }

    private static bool IsLogFileRedirectedToFile()
    {
        try
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], "-logFile", StringComparison.OrdinalIgnoreCase))
                {
                    string target = args[i + 1];
                    return !string.IsNullOrWhiteSpace(target) && target != "-";
                }
            }
        }
        catch
        {
            // 無視
        }
        return false;
    }
}
