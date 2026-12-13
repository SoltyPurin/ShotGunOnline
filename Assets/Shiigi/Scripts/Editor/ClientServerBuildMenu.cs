using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Client（Windows Standalone）と Dedicated Server（Windows / Linux Headless）を
/// ビルドするための共通エンジンおよび Unity Editor メニュー。
/// 詳細な条件選択は Tools > Build > Build Manager Window... から行える。
/// </summary>
public static class ClientServerBuildMenu
{
    public const string DefaultClientOutputPath = "Build/Client/SuperShotGun.exe";
    public const string DefaultWinServerOutputPath = "Build/Server/SuperShotGunServer.exe";
    public const string DefaultLinuxServerOutputPath = "Build/LinuxServer/SuperShotGunServer.x86_64";

    public enum BuildEntryKind
    {
        WindowsClient,
        WindowsDedicatedServer,
        LinuxDedicatedServer
    }

    public struct BuildRequest
    {
        public BuildEntryKind Kind;
        public string OutputPath;
        public bool Development;
        public bool AllowDebugging;
        public bool ConnectWithProfiler;
        public bool DeepProfiling;
        public bool CleanBuild;
        public bool ScriptsOnly;
    }

    public struct BuildResultEntry
    {
        public string Label;
        public string OutputPath;
        public bool Succeeded;
        public double SizeMb;
        public double ElapsedSeconds;
        public string Message;
    }

    [MenuItem("Tools/Build/Build Manager Window...", false, 1)]
    public static void OpenBuildManagerWindow()
    {
        ClientServerBuildWindow.ShowWindow();
    }

    [MenuItem("Tools/Build/Quick/Client + Dedicated Server (Windows Dev)", false, 20)]
    public static void BuildClientAndServerWindowsDev()
    {
        BuildBatch(new[]
        {
            CreateDefaultRequest(BuildEntryKind.WindowsClient, development: true),
            CreateDefaultRequest(BuildEntryKind.WindowsDedicatedServer, development: true)
        });
    }

    [MenuItem("Tools/Build/Quick/Client + Dedicated Server (Windows Release)", false, 21)]
    public static void BuildClientAndServerWindowsRelease()
    {
        BuildBatch(new[]
        {
            CreateDefaultRequest(BuildEntryKind.WindowsClient, development: false),
            CreateDefaultRequest(BuildEntryKind.WindowsDedicatedServer, development: false)
        });
    }

    [MenuItem("Tools/Build/Quick/Client Only (Windows Dev)", false, 40)]
    public static void BuildClientOnlyWindowsDev()
    {
        BuildBatch(new[] { CreateDefaultRequest(BuildEntryKind.WindowsClient, development: true) });
    }

    [MenuItem("Tools/Build/Quick/Client Only (Windows Release)", false, 41)]
    public static void BuildClientOnlyWindowsRelease()
    {
        BuildBatch(new[] { CreateDefaultRequest(BuildEntryKind.WindowsClient, development: false) });
    }

    [MenuItem("Tools/Build/Quick/Dedicated Server Only (Windows Dev)", false, 60)]
    public static void BuildServerOnlyWindowsDev()
    {
        BuildBatch(new[] { CreateDefaultRequest(BuildEntryKind.WindowsDedicatedServer, development: true) });
    }

    [MenuItem("Tools/Build/Quick/Dedicated Server Only (Windows Release)", false, 61)]
    public static void BuildServerOnlyWindowsRelease()
    {
        BuildBatch(new[] { CreateDefaultRequest(BuildEntryKind.WindowsDedicatedServer, development: false) });
    }

    [MenuItem("Tools/Build/Quick/Dedicated Server Only (Linux Dev)", false, 80)]
    public static void BuildServerOnlyLinuxDev()
    {
        BuildBatch(new[] { CreateDefaultRequest(BuildEntryKind.LinuxDedicatedServer, development: true) });
    }

    [MenuItem("Tools/Build/Quick/Dedicated Server Only (Linux Release)", false, 81)]
    public static void BuildServerOnlyLinuxRelease()
    {
        BuildBatch(new[] { CreateDefaultRequest(BuildEntryKind.LinuxDedicatedServer, development: false) });
    }

    public static BuildRequest CreateDefaultRequest(BuildEntryKind kind, bool development)
    {
        return new BuildRequest
        {
            Kind = kind,
            OutputPath = GetDefaultOutputPath(kind),
            Development = development,
            AllowDebugging = development,
            ConnectWithProfiler = false,
            DeepProfiling = false,
            CleanBuild = false,
            ScriptsOnly = false
        };
    }

    public static string GetDefaultOutputPath(BuildEntryKind kind)
    {
        switch (kind)
        {
            case BuildEntryKind.WindowsClient: return DefaultClientOutputPath;
            case BuildEntryKind.WindowsDedicatedServer: return DefaultWinServerOutputPath;
            case BuildEntryKind.LinuxDedicatedServer: return DefaultLinuxServerOutputPath;
            default: return DefaultClientOutputPath;
        }
    }

    public static void GetTargetInfo(BuildEntryKind kind, out BuildTarget target, out StandaloneBuildSubtarget subtarget, out string displayName)
    {
        switch (kind)
        {
            case BuildEntryKind.WindowsClient:
                target = BuildTarget.StandaloneWindows64;
                subtarget = StandaloneBuildSubtarget.Player;
                displayName = "Windows Client";
                break;
            case BuildEntryKind.WindowsDedicatedServer:
                target = BuildTarget.StandaloneWindows64;
                subtarget = StandaloneBuildSubtarget.Server;
                displayName = "Windows Dedicated Server";
                break;
            case BuildEntryKind.LinuxDedicatedServer:
                target = BuildTarget.StandaloneLinux64;
                subtarget = StandaloneBuildSubtarget.Server;
                displayName = "Linux Dedicated Server";
                break;
            default:
                target = BuildTarget.StandaloneWindows64;
                subtarget = StandaloneBuildSubtarget.Player;
                displayName = "Windows Client";
                break;
        }
    }

    public static bool IsTargetModuleInstalled(BuildEntryKind kind)
    {
        GetTargetInfo(kind, out var target, out var subtarget, out _);
        BuildTargetGroup group = subtarget == StandaloneBuildSubtarget.Server
            ? BuildTargetGroup.Standalone
            : BuildPipeline.GetBuildTargetGroup(target);
        return BuildPipeline.IsBuildTargetSupported(group, target);
    }

    /// <summary>
    /// 複数の BuildRequest を順番に実行し、完了後にエディタのビルドターゲット設定を復元する。
    /// </summary>
    public static List<BuildResultEntry> BuildBatch(IReadOnlyList<BuildRequest> requests, bool stopOnError = true)
    {
        var results = new List<BuildResultEntry>();
        if (requests == null || requests.Count == 0)
        {
            Debug.LogWarning("[BuildMenu] ビルド対象が選択されていません。");
            return results;
        }

        var batchStart = DateTime.Now;
        var prevSubtarget = EditorUserBuildSettings.standaloneBuildSubtarget;
        var prevTarget = EditorUserBuildSettings.activeBuildTarget;
        var prevGroup = BuildPipeline.GetBuildTargetGroup(prevTarget);

        try
        {
            Debug.Log($"[BuildMenu] === バッチビルド開始 ({requests.Count} 件) ===");

            for (int i = 0; i < requests.Count; i++)
            {
                var req = requests[i];
                var entry = ExecuteBuild(req);
                results.Add(entry);

                if (!entry.Succeeded && stopOnError)
                {
                    Debug.LogError($"[BuildMenu] '{entry.Label}' が失敗したため残りのビルドを中断しました。");
                    break;
                }
            }

            var totalElapsed = DateTime.Now - batchStart;
            int okCount = results.Count(r => r.Succeeded);
            Debug.Log($"[BuildMenu] === バッチビルド終了: 成功 {okCount}/{results.Count} 件 ({totalElapsed.TotalSeconds:F1}秒) ===");
        }
        finally
        {
            EditorUserBuildSettings.standaloneBuildSubtarget = prevSubtarget;
            if (EditorUserBuildSettings.activeBuildTarget != prevTarget)
            {
                EditorUserBuildSettings.SwitchActiveBuildTarget(prevGroup, prevTarget);
            }
        }

        return results;
    }

    private static BuildResultEntry ExecuteBuild(BuildRequest req)
    {
        GetTargetInfo(req.Kind, out var target, out var subtarget, out string displayName);
        string modeLabel = req.Development ? "Dev" : "Release";
        string label = $"{displayName} ({modeLabel})";
        string outputPath = string.IsNullOrWhiteSpace(req.OutputPath) ? GetDefaultOutputPath(req.Kind) : req.OutputPath.Trim();

        string[] scenes = EditorBuildSettings.scenes
            .Where(s => s.enabled && !string.IsNullOrEmpty(s.path))
            .Select(s => s.path)
            .ToArray();

        if (scenes.Length == 0)
        {
            const string msg = "Build Settings に有効なシーンが登録されていません。";
            Debug.LogError($"[BuildMenu] {msg}");
            return new BuildResultEntry { Label = label, OutputPath = outputPath, Succeeded = false, Message = msg };
        }

        BuildTargetGroup targetGroup = subtarget == StandaloneBuildSubtarget.Server
            ? BuildTargetGroup.Standalone
            : BuildPipeline.GetBuildTargetGroup(target);

        if (!BuildPipeline.IsBuildTargetSupported(targetGroup, target))
        {
            string msg = $"ビルドモジュール未インストール: {target} ({subtarget})";
            Debug.LogError($"[BuildMenu] {msg}");
            return new BuildResultEntry { Label = label, OutputPath = outputPath, Succeeded = false, Message = msg };
        }

        string dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        EditorUserBuildSettings.standaloneBuildSubtarget = subtarget;

        BuildOptions options = BuildOptions.None;
        if (req.Development)
        {
            options |= BuildOptions.Development;
            if (req.AllowDebugging) options |= BuildOptions.AllowDebugging;
            if (req.ConnectWithProfiler) options |= BuildOptions.ConnectWithProfiler;
            if (req.DeepProfiling) options |= BuildOptions.EnableDeepProfilingSupport;
        }
        if (req.CleanBuild)
        {
            options |= BuildOptions.CleanBuildCache;
        }
        if (req.ScriptsOnly)
        {
            options |= BuildOptions.BuildScriptsOnly;
        }

        var buildPlayerOptions = new BuildPlayerOptions
        {
            scenes = scenes,
            locationPathName = outputPath,
            target = target,
            subtarget = (int)subtarget,
            options = options
        };

        Debug.Log($"[BuildMenu] ビルド開始: {label} -> {outputPath} (Options={options})");
        BuildReport report = BuildPipeline.BuildPlayer(buildPlayerOptions);
        BuildSummary summary = report.summary;

        if (summary.result == BuildResult.Succeeded)
        {
            double sizeMb = summary.totalSize / (1024.0 * 1024.0);
            Debug.Log($"[BuildMenu] ビルド成功: {label} ({sizeMb:F1} MB, {summary.totalTime.TotalSeconds:F1}秒)");
            return new BuildResultEntry
            {
                Label = label,
                OutputPath = outputPath,
                Succeeded = true,
                SizeMb = sizeMb,
                ElapsedSeconds = summary.totalTime.TotalSeconds,
                Message = $"成功 ({sizeMb:F1} MB / {summary.totalTime.TotalSeconds:F1}s)"
            };
        }

        string errMsg = $"失敗 (Result={summary.result}, Errors={summary.totalErrors})";
        Debug.LogError($"[BuildMenu] ビルド失敗: {label} ({errMsg})");
        return new BuildResultEntry
        {
            Label = label,
            OutputPath = outputPath,
            Succeeded = false,
            ElapsedSeconds = summary.totalTime.TotalSeconds,
            Message = errMsg
        };
    }
}
