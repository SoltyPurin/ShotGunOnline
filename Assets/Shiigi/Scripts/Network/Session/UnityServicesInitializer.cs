using Cysharp.Threading.Tasks;
using System;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Core.Environments;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Unity Gaming Services の初期化と匿名サインインを行う。
/// ビルド種別に応じて UGS 環境（development / production）を切り替える。
/// Dedicated Server 起動時は同一マシン上での複数インスタンス同時起動に対応するため、
/// プロセス固有の認証プロファイルを自動割り当てする（-profile 引数で明示指定も可）。
/// </summary>
public class UnityServicesInitializer : IUnityServicesInitializer
{
    public const string DevelopmentEnvironment = "development";
    public const string ProductEnvironment = "production";
    private const int MaxProfileLength = 30;

    // 同一プロセス内でプロファイル名が一貫するよう静的キャッシュ
    private static string s_resolvedProfile;
    private static bool s_profileResolved;

    // UniTask.Preserve() は Pending 中の同時複数 await に対応できないため、Task<bool> で進行中タスクを共有する
    private Task<bool> _initializeTask;

    public bool IsInitialized { get; private set; }

    /// <summary>
    /// 現在のプロセスで使用される UGS 認証プロファイル名（通常クライアント時は null＝既定プロファイル）。
    /// </summary>
    public static string ResolvedProfile => ResolveProfileName();

    public UniTask<bool> InitializeAsync()
    {
        if (IsInitialized) return UniTask.FromResult(true);

        if (_initializeTask != null)
        {
            return _initializeTask.AsUniTask();
        }

        var task = InitializeCoreAsync();
        if (!task.IsCompleted)
        {
            _initializeTask = task;
        }
        return task.AsUniTask();
    }

    private async Task<bool> InitializeCoreAsync()
    {
        try
        {
            var options = new InitializationOptions();

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            string env = DevelopmentEnvironment;
#else
            string env = ProductEnvironment;
#endif
            options.SetEnvironmentName(env);

            string profile = ResolveProfileName();
            if (!string.IsNullOrEmpty(profile))
            {
                options.SetProfile(profile);
            }

            string profileLog = string.IsNullOrEmpty(profile) ? "default" : profile;
            Debug.Log($"[UGS] Unity Services 初期化開始 (Environment: {env}, Profile: {profileLog})");
            await UnityServices.InitializeAsync(options);
            if (!AuthenticationService.Instance.IsSignedIn)
            {
                await AuthenticationService.Instance.SignInAnonymouslyAsync();
            }

            IsInitialized = true;
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[UGS] Unity Servicesの初期化に失敗: {ex.Message}");
            return false;
        }
        finally
        {
            _initializeTask = null;
        }
    }

    private static string ResolveProfileName()
    {
        if (s_profileResolved)
        {
            return s_resolvedProfile;
        }

        s_profileResolved = true;
        string[] args = Environment.GetCommandLineArgs();

        // 明示的な -profile / -ugs-profile 指定があれば優先
        string explicitProfile = FindArgumentValue(args, "-profile") ?? FindArgumentValue(args, "-ugs-profile");
        if (!string.IsNullOrWhiteSpace(explicitProfile))
        {
            string sanitized = SanitizeProfileName(explicitProfile);
            if (!string.IsNullOrEmpty(sanitized))
            {
                s_resolvedProfile = sanitized;
                return s_resolvedProfile;
            }
        }

        // Dedicated Server 起動時はプロセス固有のプロファイルを自動割り当てして複数同時起動時の PlayerId 競合を防ぐ
        if (IsDedicatedServerProcess(args))
        {
            int pid = 0;
            try
            {
                pid = Process.GetCurrentProcess().Id;
            }
            catch
            {
                pid = 0;
            }

            string suffix = Guid.NewGuid().ToString("N").Substring(0, 8);
            string generated = pid > 0 ? $"srv_{pid}_{suffix}" : $"srv_{suffix}";
            s_resolvedProfile = SanitizeProfileName(generated);
            return s_resolvedProfile;
        }

        s_resolvedProfile = null;
        return null;
    }

    private static bool IsDedicatedServerProcess(string[] args)
    {
        if (args != null)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "-dedicated", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(args[i], "-server", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

#if UNITY_SERVER
        return true;
#else
        return Application.isBatchMode && !Application.isEditor;
#endif
    }

    private static string FindArgumentValue(string[] args, string flag)
    {
        if (args == null) return null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    private static string SanitizeProfileName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var sb = new StringBuilder(Math.Min(raw.Length, MaxProfileLength));
        for (int i = 0; i < raw.Length && sb.Length < MaxProfileLength; i++)
        {
            char c = raw[i];
            if ((c >= 'a' && c <= 'z') ||
                (c >= 'A' && c <= 'Z') ||
                (c >= '0' && c <= '9') ||
                c == '-' ||
                c == '_')
            {
                sb.Append(c);
            }
        }

        return sb.Length > 0 ? sb.ToString() : null;
    }
}

