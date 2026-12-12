using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Client（Windows Standalone）と Dedicated Server（Windows / Linux Headless）を
/// 1 クリックで連続ビルドするための Unity Editor メニュー。
/// </summary>
public static class ClientServerBuildMenu
{
    private const string ClientOutputPath = "Build/Client/SuperShotGun.exe";
    private const string WinServerOutputPath = "Build/Server/SuperShotGunServer.exe";
    private const string LinuxServerOutputPath = "Build/LinuxServer/SuperShotGunServer.x86_64";

    [MenuItem("Tools/Build/Client + Dedicated Server (Windows Dev)", false, 10)]
    public static void BuildClientAndServerWindowsDev()
    {
        BuildBothWindows(development: true);
    }

    [MenuItem("Tools/Build/Client + Dedicated Server (Windows Release)", false, 11)]
    public static void BuildClientAndServerWindowsRelease()
    {
        BuildBothWindows(development: false);
    }

    [MenuItem("Tools/Build/Client Only (Windows Dev)", false, 30)]
    public static void BuildClientOnlyWindowsDev()
    {
        RunSingleBuild(
            label: "Windows Client (Dev)",
            target: BuildTarget.StandaloneWindows64,
            subtarget: StandaloneBuildSubtarget.Player,
            outputPath: ClientOutputPath,
            development: true);
    }

    [MenuItem("Tools/Build/Dedicated Server Only (Windows Dev)", false, 31)]
    public static void BuildServerOnlyWindowsDev()
    {
        RunSingleBuild(
            label: "Windows Dedicated Server (Dev)",
            target: BuildTarget.StandaloneWindows64,
            subtarget: StandaloneBuildSubtarget.Server,
            outputPath: WinServerOutputPath,
            development: true);
    }

    [MenuItem("Tools/Build/Dedicated Server Only (Linux Release)", false, 32)]
    public static void BuildServerOnlyLinuxRelease()
    {
        RunSingleBuild(
            label: "Linux Dedicated Server (Release)",
            target: BuildTarget.StandaloneLinux64,
            subtarget: StandaloneBuildSubtarget.Server,
            outputPath: LinuxServerOutputPath,
            development: false);
    }

    private static void BuildBothWindows(bool development)
    {
        string modeLabel = development ? "Dev" : "Release";
        var startTime = DateTime.Now;
        var prevSubtarget = EditorUserBuildSettings.standaloneBuildSubtarget;
        var prevTarget = EditorUserBuildSettings.activeBuildTarget;
        var prevGroup = BuildPipeline.GetBuildTargetGroup(prevTarget);

        try
        {
            Debug.Log($"[BuildMenu] === Client + Dedicated Server ({modeLabel}) 連続ビルドを開始します ===");

            bool clientOk = ExecuteBuild(
                label: $"Windows Client ({modeLabel})",
                target: BuildTarget.StandaloneWindows64,
                subtarget: StandaloneBuildSubtarget.Player,
                outputPath: ClientOutputPath,
                development: development);

            if (!clientOk)
            {
                Debug.LogError("[BuildMenu] Client ビルドが失敗したため、連続ビルドを中断しました。");
                return;
            }

            bool serverOk = ExecuteBuild(
                label: $"Windows Dedicated Server ({modeLabel})",
                target: BuildTarget.StandaloneWindows64,
                subtarget: StandaloneBuildSubtarget.Server,
                outputPath: WinServerOutputPath,
                development: development);

            var elapsed = DateTime.Now - startTime;
            if (serverOk)
            {
                Debug.Log(
                    $"[BuildMenu] === 連続ビルド完了 ({elapsed.TotalSeconds:F1}秒) ===\n" +
                    $"  Client: {Path.GetFullPath(ClientOutputPath)}\n" +
                    $"  Server: {Path.GetFullPath(WinServerOutputPath)}");
            }
            else
            {
                Debug.LogError("[BuildMenu] Dedicated Server ビルドが失敗しました。Unity Hub に 'Windows Dedicated Server Build Support' がインストールされているか確認してください。");
            }
        }
        finally
        {
            // エディタのターゲット設定をビルド前の状態へ復元
            EditorUserBuildSettings.standaloneBuildSubtarget = prevSubtarget;
            if (EditorUserBuildSettings.activeBuildTarget != prevTarget)
            {
                EditorUserBuildSettings.SwitchActiveBuildTarget(prevGroup, prevTarget);
            }
        }
    }

    private static void RunSingleBuild(
        string label,
        BuildTarget target,
        StandaloneBuildSubtarget subtarget,
        string outputPath,
        bool development)
    {
        var prevSubtarget = EditorUserBuildSettings.standaloneBuildSubtarget;
        var prevTarget = EditorUserBuildSettings.activeBuildTarget;
        var prevGroup = BuildPipeline.GetBuildTargetGroup(prevTarget);

        try
        {
            ExecuteBuild(label, target, subtarget, outputPath, development);
        }
        finally
        {
            EditorUserBuildSettings.standaloneBuildSubtarget = prevSubtarget;
            if (EditorUserBuildSettings.activeBuildTarget != prevTarget)
            {
                EditorUserBuildSettings.SwitchActiveBuildTarget(prevGroup, prevTarget);
            }
        }
    }

    private static bool ExecuteBuild(
        string label,
        BuildTarget target,
        StandaloneBuildSubtarget subtarget,
        string outputPath,
        bool development)
    {
        string[] scenes = EditorBuildSettings.scenes
            .Where(s => s.enabled && !string.IsNullOrEmpty(s.path))
            .Select(s => s.path)
            .ToArray();

        if (scenes.Length == 0)
        {
            Debug.LogError("[BuildMenu] Build Settings に有効なシーンが登録されていません。");
            return false;
        }

        BuildTargetGroup targetGroup = subtarget == StandaloneBuildSubtarget.Server
            ? BuildTargetGroup.Standalone
            : BuildPipeline.GetBuildTargetGroup(target);

        if (!BuildPipeline.IsBuildTargetSupported(targetGroup, target))
        {
            Debug.LogError($"[BuildMenu] ビルドターゲット {target} ({subtarget}) のモジュールが Unity Hub にインストールされていません。");
            return false;
        }

        string dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        EditorUserBuildSettings.standaloneBuildSubtarget = subtarget;

        BuildOptions options = development
            ? BuildOptions.Development | BuildOptions.AllowDebugging
            : BuildOptions.None;

        var buildOptions = new BuildPlayerOptions
        {
            scenes = scenes,
            locationPathName = outputPath,
            target = target,
            subtarget = (int)subtarget,
            options = options
        };

        Debug.Log($"[BuildMenu] ビルド開始: {label} -> {outputPath}");
        BuildReport report = BuildPipeline.BuildPlayer(buildOptions);
        BuildSummary summary = report.summary;

        if (summary.result == BuildResult.Succeeded)
        {
            double sizeMb = summary.totalSize / (1024.0 * 1024.0);
            Debug.Log($"[BuildMenu] ビルド成功: {label} ({sizeMb:F1} MB, {summary.totalTime.TotalSeconds:F1}秒)");
            return true;
        }

        Debug.LogError($"[BuildMenu] ビルド失敗: {label} (Result={summary.result}, Errors={summary.totalErrors})");
        return false;
    }
}
