using System;
using System.Text;
using UnityEngine;

/// <summary>
/// Dedicated Server 向けのクリーンなコンソールロガー（Minecraft サーバー風の [HH:mm:ss] [LEVEL] 形式）。
/// - Dedicated Server 起動時（SubsystemRegistration 段階）に Unity の不要な Debug.Log / Debug.LogWarning をフィルタリングし、
///   ServerConsoleLog の [INFO]/[WARN]/[ERROR] と致命的エラー・例外のみ出力する（-verbose-log 指定時は全出力）。
/// - 二重出力を防ぎつつ、-logFile /dev/null 起動時は stdout に直接 [INFO]/[WARN]/[ERROR] のみを出力する。
/// </summary>
public static class ServerConsoleLog
{
    private static bool _initialized = false;
    private static bool _mirrorToStdout = false;
    private static bool _logFileIsNullDevice = false;
    private static bool _verboseLog = false;
    private static ILogHandler _innerLogHandler;

    [ThreadStatic]
    private static bool _isWritingServerLog;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void EarlyAutoInitialize()
    {
        _initialized = false;
        _mirrorToStdout = false;
        _logFileIsNullDevice = false;
        _verboseLog = false;
        _innerLogHandler = null;

        if (IsDedicatedServerLaunch())
        {
            InitializeForDedicatedServer();
        }
    }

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

        string[] args = Environment.GetCommandLineArgs();
        _verboseLog = HasFlag(args, "-verbose-log") || HasFlag(args, "-verbose");

        string logFileTarget = GetLogFileArgument(args);
        bool redirectedToFile = !string.IsNullOrWhiteSpace(logFileTarget) && logFileTarget != "-";
        _logFileIsNullDevice = redirectedToFile &&
                               (string.Equals(logFileTarget, "/dev/null", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(logFileTarget, "NUL", StringComparison.OrdinalIgnoreCase));

        // -logFile <ファイル> で Unity ログを別ファイルへ逃がしており、かつ stdout がファイルへリダイレクトされていない場合のみミラー
        // （-logFile s1.log > s1.log のような起動で二重出力されるのを防止）
        bool isStdoutRedirected = false;
        try
        {
            isStdoutRedirected = Console.IsOutputRedirected;
        }
        catch
        {
            isStdoutRedirected = false;
        }

        _mirrorToStdout = _logFileIsNullDevice || (redirectedToFile && !isStdoutRedirected);

#if !UNITY_EDITOR
        // Unity の一般 Debug.Log / Debug.LogWarning ノイズを抑制し、ServerConsoleLog と Error/Exception のみ通す
        if (!_verboseLog && Debug.unityLogger.logHandler is not DedicatedServerLogFilterHandler)
        {
            _innerLogHandler = Debug.unityLogger.logHandler;
            Debug.unityLogger.logHandler = new DedicatedServerLogFilterHandler(_innerLogHandler);
        }
#endif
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

        // -logFile /dev/null 時は stdout 出力のみで十分（Unity ログ側への無駄な書き込みを避ける）
        if (_logFileIsNullDevice)
        {
            return;
        }

        _isWritingServerLog = true;
        try
        {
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
        finally
        {
            _isWritingServerLog = false;
        }
    }

    private static bool IsDedicatedServerLaunch()
    {
        try
        {
            string[] args = Environment.GetCommandLineArgs();
            if (HasFlag(args, "-dedicated") || HasFlag(args, "-server"))
            {
                return true;
            }
        }
        catch
        {
            // 無視
        }

#if UNITY_SERVER
        return true;
#else
        return Application.isBatchMode && !Application.isEditor;
#endif
    }

    private static bool HasFlag(string[] args, string flag)
    {
        if (args == null) return false;
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string GetLogFileArgument(string[] args)
    {
        if (args == null) return null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "-logFile", StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1]?.Trim();
            }
        }
        return null;
    }

    private sealed class DedicatedServerLogFilterHandler : ILogHandler
    {
        private readonly ILogHandler _inner;

        public DedicatedServerLogFilterHandler(ILogHandler inner)
        {
            _inner = inner;
        }

        public void LogFormat(LogType logType, UnityEngine.Object context, string format, params object[] args)
        {
            if (_isWritingServerLog || _verboseLog)
            {
                _inner?.LogFormat(logType, context, format, args);
                return;
            }

            // ServerConsoleLog 以外の一般 Debug.Log / Debug.LogWarning（FrameRateManager, NetDiag, UGS 等）は抑制し、
            // Error / Assert / Exception のみ出力する
            if (logType == LogType.Error || logType == LogType.Exception || logType == LogType.Assert)
            {
                if (_logFileIsNullDevice)
                {
                    try
                    {
                        string msg = args != null && args.Length > 0 ? string.Format(format, args) : format;
                        Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss}] [ERROR] {msg}");
                    }
                    catch
                    {
                        // 無視
                    }
                    return;
                }

                _inner?.LogFormat(logType, context, format, args);
            }
        }

        public void LogException(Exception exception, UnityEngine.Object context)
        {
            if (_logFileIsNullDevice)
            {
                try
                {
                    Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss}] [EXCEPTION] {exception}");
                }
                catch
                {
                    // 無視
                }
                return;
            }

            _inner?.LogException(exception, context);
        }
    }
}
