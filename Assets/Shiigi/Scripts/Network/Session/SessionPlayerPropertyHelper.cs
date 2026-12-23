using System;
using System.Collections.Generic;
using Unity.Services.Multiplayer;
using UnityEngine;

/// <summary>
/// 公開ルーム一覧上の参加可否ステータス種別
/// </summary>
public enum RoomAvailabilityStatus
{
    Waiting,
    Full,
    InGame,
    Locked
}

/// <summary>
/// セッション・プレイヤーのプロパティ変換および参加/開始条件判定のヘルパー。
/// </summary>
public static class SessionPlayerPropertyHelper
{
    public const string RelayProtocolPropertyKey = "RelayProtocol";
    public const string TickRatePropertyKey = "TickRate";
    public const string GameStatusPropertyKey = "GameStatus";
    public const string GameModeIdPropertyKey = "GameModeId";
    public const string FriendlyFirePropertyKey = "FriendlyFire";
    public const string AppVersionPropertyKey = "AppVersion";
    public const string DedicatedServerPropertyKey = "IsDedicatedServer";
    public const PropertyIndex AppVersionPropertyIndex = PropertyIndex.String1;
    public const FilterField AppVersionFilterField = FilterField.StringIndex1;
    public const string GameStatusWaitingValue = "Waiting";
    public const string GameStatusInGameValue = "InGame";
    public const string ReadyPropertyKey = "IsReady";
    public const string RelayConnectedPropertyKey = "IsRelayConnected";
    public const string PlayerNamePropertyKey = "PlayerName";
    public const string SkinIdPropertyKey = "SkinId";
    private const string FallbackAppVersion = "0.0.0";
    private const string TrueValue = "true";
    private const string FalseValue = "false";

    /// <summary>
    /// 現在のクライアントのアプリバージョン（マッチング識別用）を取得する
    /// </summary>
    public static string GetCurrentAppVersion()
    {
        string version = Application.version?.Trim();
        return string.IsNullOrEmpty(version) ? FallbackAppVersion : version;
    }

    /// <summary>
    /// ルーム作成時に公開するセッションプロパティ辞書を生成する
    /// </summary>
    public static Dictionary<string, SessionProperty> CreateSessionProperties(
        RelayProtocol protocol,
        bool isInGame = false,
        string gameModeId = null,
        string appVersion = null,
        bool isDedicatedServer = false,
        uint tickRate = RelayConnectionHandler.DefaultTickRate,
        bool friendlyFireEnabled = false)
    {
        var gameStatusValue = isInGame ? GameStatusInGameValue : GameStatusWaitingValue;
        var resolvedMode = GameModeCatalogSO.Instance.GetModeById(gameModeId);
        var resolvedModeId = resolvedMode != null
            ? resolvedMode.ModeId
            : GameModeCatalogSO.DefaultWaveModeId;
        var resolvedAppVersion = string.IsNullOrWhiteSpace(appVersion)
            ? GetCurrentAppVersion()
            : appVersion.Trim();
        uint safeTickRate = tickRate >= 10 && tickRate <= 120 ? tickRate : RelayConnectionHandler.DefaultTickRate;
        var friendlyFireValue = friendlyFireEnabled ? TrueValue : FalseValue;

        var properties = new Dictionary<string, SessionProperty>
        {
            { RelayProtocolPropertyKey, new SessionProperty(protocol.ToString(), VisibilityPropertyOptions.Public) },
            { TickRatePropertyKey, new SessionProperty(safeTickRate.ToString(), VisibilityPropertyOptions.Public) },
            { GameStatusPropertyKey, new SessionProperty(gameStatusValue, VisibilityPropertyOptions.Public) },
            { GameModeIdPropertyKey, new SessionProperty(resolvedModeId, VisibilityPropertyOptions.Public) },
            { FriendlyFirePropertyKey, new SessionProperty(friendlyFireValue, VisibilityPropertyOptions.Public) },
            { AppVersionPropertyKey, new SessionProperty(resolvedAppVersion, VisibilityPropertyOptions.Public, AppVersionPropertyIndex) }
        };

        if (isDedicatedServer)
        {
            properties[DedicatedServerPropertyKey] = new SessionProperty(TrueValue, VisibilityPropertyOptions.Public);
        }

        return properties;
    }

    /// <summary>
    /// ルーム情報（ISessionInfo）が専用サーバーかどうかを返す
    /// </summary>
    public static bool IsDedicatedServerSession(ISessionInfo sessionInfo)
    {
        if (sessionInfo?.Properties != null &&
            sessionInfo.Properties.TryGetValue(DedicatedServerPropertyKey, out var prop) &&
            !string.IsNullOrWhiteSpace(prop?.Value))
        {
            return string.Equals(prop.Value, TrueValue, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    /// <summary>
    /// 参加中セッション（ISession）が専用サーバーかどうかを返す
    /// </summary>
    public static bool IsDedicatedServerSession(ISession session)
    {
        if (session?.Properties != null &&
            session.Properties.TryGetValue(DedicatedServerPropertyKey, out var prop) &&
            !string.IsNullOrWhiteSpace(prop?.Value))
        {
            return string.Equals(prop.Value, TrueValue, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    /// <summary>
    /// ルーム情報（ISessionInfo）からアプリバージョンを取得する（未設定時は null）
    /// </summary>
    public static string GetSessionAppVersion(ISessionInfo sessionInfo)
    {
        if (sessionInfo?.Properties != null &&
            sessionInfo.Properties.TryGetValue(AppVersionPropertyKey, out var prop) &&
            !string.IsNullOrWhiteSpace(prop?.Value))
        {
            return prop.Value.Trim();
        }

        return null;
    }

    /// <summary>
    /// ルーム情報（ISessionInfo）のアプリバージョンが自クライアントと一致するかどうかを判定する
    /// </summary>
    public static bool IsSessionVersionCompatible(ISessionInfo sessionInfo, string expectedVersion = null)
    {
        string targetVersion = string.IsNullOrWhiteSpace(expectedVersion)
            ? GetCurrentAppVersion()
            : expectedVersion.Trim();
        string sessionVersion = GetSessionAppVersion(sessionInfo);

        return !string.IsNullOrEmpty(sessionVersion) &&
               string.Equals(sessionVersion, targetVersion, StringComparison.Ordinal);
    }

    /// <summary>
    /// ルーム情報（ISessionInfo）から選択中のゲームモードIDを取得する（未設定・不正時はデフォルトを返す）
    /// </summary>
    public static string GetSessionGameModeId(ISessionInfo sessionInfo)
    {
        if (sessionInfo?.Properties != null &&
            sessionInfo.Properties.TryGetValue(GameModeIdPropertyKey, out var prop) &&
            !string.IsNullOrWhiteSpace(prop?.Value))
        {
            var resolved = GameModeCatalogSO.Instance.GetModeById(prop.Value);
            if (resolved != null)
            {
                return resolved.ModeId;
            }
        }

        var fallback = GameModeCatalogSO.Instance.GetDefaultMode();
        return fallback != null ? fallback.ModeId : GameModeCatalogSO.DefaultWaveModeId;
    }

    /// <summary>
    /// 参加中セッション（ISession）から選択中のゲームモードIDを取得する
    /// </summary>
    public static string GetSessionGameModeId(ISession session)
    {
        if (session?.Properties != null &&
            session.Properties.TryGetValue(GameModeIdPropertyKey, out var prop) &&
            !string.IsNullOrWhiteSpace(prop?.Value))
        {
            var resolved = GameModeCatalogSO.Instance.GetModeById(prop.Value);
            if (resolved != null)
            {
                return resolved.ModeId;
            }
        }

        var fallback = GameModeCatalogSO.Instance.GetDefaultMode();
        return fallback != null ? fallback.ModeId : GameModeCatalogSO.DefaultWaveModeId;
    }

    /// <summary>
    /// ルーム情報（ISessionInfo）から選択中のゲームモード定義を取得する
    /// </summary>
    public static GameModeEntry GetSessionGameMode(ISessionInfo sessionInfo)
    {
        if (sessionInfo?.Properties != null &&
            sessionInfo.Properties.TryGetValue(GameModeIdPropertyKey, out var prop) &&
            !string.IsNullOrWhiteSpace(prop?.Value))
        {
            var resolved = GameModeCatalogSO.Instance.GetModeById(prop.Value);
            if (resolved != null) return resolved;
        }

        return GameModeCatalogSO.Instance.GetDefaultMode();
    }

    /// <summary>
    /// 参加中セッション（ISession）から選択中のゲームモード定義を取得する
    /// </summary>
    public static GameModeEntry GetSessionGameMode(ISession session)
    {
        if (session?.Properties != null &&
            session.Properties.TryGetValue(GameModeIdPropertyKey, out var prop) &&
            !string.IsNullOrWhiteSpace(prop?.Value))
        {
            var resolved = GameModeCatalogSO.Instance.GetModeById(prop.Value);
            if (resolved != null) return resolved;
        }

        return GameModeCatalogSO.Instance.GetDefaultMode();
    }

    /// <summary>
    /// ルーム情報（ISessionInfo）から表示用のゲームモード名を取得する
    /// </summary>
    public static string GetSessionGameModeDisplayName(ISessionInfo sessionInfo)
    {
        var mode = GetSessionGameMode(sessionInfo);
        return mode != null ? mode.DisplayName : "通常モード";
    }

    /// <summary>
    /// ルーム情報（ISessionInfo）のフレンドリーファイア設定を取得する（未設定時は false）
    /// </summary>
    public static bool IsSessionFriendlyFireEnabled(ISessionInfo sessionInfo)
    {
        if (sessionInfo?.Properties != null &&
            sessionInfo.Properties.TryGetValue(FriendlyFirePropertyKey, out var prop) &&
            !string.IsNullOrWhiteSpace(prop?.Value))
        {
            return string.Equals(prop.Value, TrueValue, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    /// <summary>
    /// 参加中セッション（ISession）のフレンドリーファイア設定を取得する（未設定時は false）
    /// </summary>
    public static bool IsSessionFriendlyFireEnabled(ISession session)
    {
        if (session?.Properties != null &&
            session.Properties.TryGetValue(FriendlyFirePropertyKey, out var prop) &&
            !string.IsNullOrWhiteSpace(prop?.Value))
        {
            return string.Equals(prop.Value, TrueValue, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    /// <summary>
    /// フレンドリーファイア設定用のセッションプロパティを生成する
    /// </summary>
    public static SessionProperty CreateFriendlyFireProperty(bool enabled)
    {
        return new SessionProperty(enabled ? TrueValue : FalseValue, VisibilityPropertyOptions.Public);
    }

    /// <summary>
    /// ルーム情報（ISessionInfo）の表示用最大参加人数を取得する（専用サーバーはサーバー自身の1枠を除外）
    /// </summary>
    public static int GetDisplayMaxPlayers(ISessionInfo sessionInfo)
    {
        if (sessionInfo == null) return 0;
        return IsDedicatedServerSession(sessionInfo)
            ? Math.Max(1, sessionInfo.MaxPlayers - 1)
            : Math.Max(1, sessionInfo.MaxPlayers);
    }

    /// <summary>
    /// 参加中セッション（ISession）の表示用最大参加人数を取得する（専用サーバーはサーバー自身の1枠を除外）
    /// </summary>
    public static int GetDisplayMaxPlayers(ISession session)
    {
        if (session == null) return 0;
        return IsDedicatedServerSession(session)
            ? Math.Max(1, session.MaxPlayers - 1)
            : Math.Max(1, session.MaxPlayers);
    }

    /// <summary>
    /// ルーム情報（ISessionInfo）の現在参加人数を取得する（専用サーバーはサーバー自身の1枠を除外）
    /// </summary>
    public static int GetCurrentPlayerCount(ISessionInfo sessionInfo)
    {
        if (sessionInfo == null) return 0;
        int rawCount = Math.Max(0, sessionInfo.MaxPlayers - sessionInfo.AvailableSlots);
        return IsDedicatedServerSession(sessionInfo)
            ? Math.Max(0, rawCount - 1)
            : rawCount;
    }

    /// <summary>
    /// 参加中セッション（ISession）の現在参加人数を取得する（専用サーバーはサーバー自身を除外）
    /// </summary>
    public static int GetCurrentPlayerCount(ISession session)
    {
        if (session?.Players == null) return 0;
        if (!IsDedicatedServerSession(session))
        {
            return session.Players.Count;
        }

        int count = 0;
        var players = session.Players;
        for (int i = 0; i < players.Count; i++)
        {
            if (players[i] != null && players[i].Id != session.Host)
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>
    /// ルーム情報（ISessionInfo）が試合中かどうかを返す
    /// </summary>
    public static bool IsSessionInGame(ISessionInfo sessionInfo)
    {
        if (sessionInfo?.Properties != null &&
            sessionInfo.Properties.TryGetValue(GameStatusPropertyKey, out var prop) &&
            !string.IsNullOrEmpty(prop?.Value))
        {
            return string.Equals(prop.Value, GameStatusInGameValue, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    /// <summary>
    /// ルーム情報（ISessionInfo）の空き・試合状態を判定して返す
    /// </summary>
    public static RoomAvailabilityStatus GetRoomAvailabilityStatus(ISessionInfo sessionInfo)
    {
        if (IsSessionInGame(sessionInfo)) return RoomAvailabilityStatus.InGame;
        if (sessionInfo == null) return RoomAvailabilityStatus.Full;
        if (sessionInfo.IsLocked) return RoomAvailabilityStatus.Locked;
        if (sessionInfo.AvailableSlots <= 0) return RoomAvailabilityStatus.Full;
        return RoomAvailabilityStatus.Waiting;
    }

    /// <summary>
    /// ルーム情報（ISessionInfo）に参加可能かどうかを判定する（ドメインルールの一元化）
    /// </summary>
    public static bool CanJoinSession(ISessionInfo sessionInfo)
    {
        return sessionInfo != null &&
               !string.IsNullOrEmpty(sessionInfo.Id) &&
               !sessionInfo.IsLocked &&
               sessionInfo.AvailableSlots > 0 &&
               !IsSessionInGame(sessionInfo) &&
               IsSessionVersionCompatible(sessionInfo);
    }

    /// <summary>
    /// ルーム状態に応じた表示用ラベル文字列を取得する
    /// </summary>
    public static string GetRoomStatusDisplayText(RoomAvailabilityStatus status)
    {
        return status switch
        {
            RoomAvailabilityStatus.InGame => "試合中",
            RoomAvailabilityStatus.Locked => "ロック中",
            RoomAvailabilityStatus.Full => "満員",
            _ => "待機中"
        };
    }

    /// <summary>
    /// ルーム情報（ISessionInfo）から表示用のゲーム状態文字列を取得する
    /// </summary>
    public static string GetSessionGameStatusDisplayText(ISessionInfo sessionInfo)
    {
        return IsSessionInGame(sessionInfo) ? "試合中" : "待機中";
    }

    /// <summary>
    /// ルーム情報（ISessionInfo）から設定されている通信プロトコルを取得する（未設定・不正時は既定値を返す）
    /// </summary>
    public static RelayProtocol GetSessionRelayProtocol(ISessionInfo sessionInfo, RelayProtocol defaultProtocol = RelayProtocol.DTLS)
    {
        if (sessionInfo?.Properties != null &&
            sessionInfo.Properties.TryGetValue(RelayProtocolPropertyKey, out var prop) &&
            !string.IsNullOrEmpty(prop?.Value) &&
            Enum.TryParse<RelayProtocol>(prop.Value, ignoreCase: true, out var parsed) &&
            (parsed == RelayProtocol.DTLS || parsed == RelayProtocol.UDP || parsed == RelayProtocol.WSS))
        {
            return parsed;
        }

        return defaultProtocol;
    }

    /// <summary>
    /// ルーム情報（ISessionInfo）からホスト/専用サーバーの TickRate を取得する（未設定・不正時は既定値 30Hz）。
    /// </summary>
    public static uint GetSessionTickRate(ISessionInfo sessionInfo, uint defaultTickRate = RelayConnectionHandler.DefaultTickRate)
    {
        if (sessionInfo?.Properties != null &&
            sessionInfo.Properties.TryGetValue(TickRatePropertyKey, out var prop) &&
            !string.IsNullOrWhiteSpace(prop?.Value) &&
            uint.TryParse(prop.Value, out uint parsed) &&
            parsed >= 10 &&
            parsed <= 120)
        {
            return parsed;
        }

        return defaultTickRate;
    }

    /// <summary>
    /// 指定したプレイヤーが準備完了状態かどうかを取得する
    /// </summary>
    public static bool IsPlayerReady(IReadOnlyPlayer player)
    {
        if (player?.Properties != null && player.Properties.TryGetValue(ReadyPropertyKey, out var prop))
        {
            return prop?.Value == TrueValue;
        }
        return false;
    }

    /// <summary>
    /// 準備完了状態の更新用プロパティ辞書を生成する
    /// </summary>
    public static Dictionary<string, PlayerProperty> CreateReadyProperties(bool isReady)
    {
        var value = isReady ? TrueValue : FalseValue;
        return new Dictionary<string, PlayerProperty>
        {
            { ReadyPropertyKey, new PlayerProperty(value, VisibilityPropertyOptions.Member) }
        };
    }

    /// <summary>
    /// 指定したプレイヤーのRelay接続が完了しているかどうかを取得する
    /// </summary>
    public static bool IsPlayerRelayConnected(IReadOnlyPlayer player, bool isHost = false)
    {
        if (isHost) return true;
        if (player?.Properties != null && player.Properties.TryGetValue(RelayConnectedPropertyKey, out var prop))
        {
            return prop?.Value == TrueValue;
        }
        return false;
    }

    /// <summary>
    /// プレイヤー名の更新用プロパティ辞書を生成する
    /// </summary>
    public static Dictionary<string, PlayerProperty> CreatePlayerNameProperties(string playerName)
    {
        string sanitized = PlayerProfile.SanitizePlayerName(playerName);
        return new Dictionary<string, PlayerProperty>
        {
            { PlayerNamePropertyKey, new PlayerProperty(sanitized, VisibilityPropertyOptions.Member) }
        };
    }

    /// <summary>
    /// スキンIDの更新用プロパティ辞書を生成する
    /// </summary>
    public static Dictionary<string, PlayerProperty> CreateSkinIdProperties(int skinId)
    {
        int normalized = Math.Max(0, skinId);
        return new Dictionary<string, PlayerProperty>
        {
            { SkinIdPropertyKey, new PlayerProperty(normalized.ToString(), VisibilityPropertyOptions.Member) }
        };
    }

    /// <summary>
    /// 指定したプレイヤーのスキンIDを取得する（未設定・不正時はフォールバック値を返す）
    /// </summary>
    public static int GetPlayerSkinId(IReadOnlyPlayer player, int fallbackSkinId = 0)
    {
        if (player?.Properties != null &&
            player.Properties.TryGetValue(SkinIdPropertyKey, out var prop) &&
            !string.IsNullOrWhiteSpace(prop?.Value) &&
            int.TryParse(prop.Value, out int parsed) &&
            parsed >= 0)
        {
            return parsed;
        }

        return Math.Max(0, fallbackSkinId);
    }

    /// <summary>
    /// Relay接続完了状態・プレイヤー名・スキンIDをまとめて保存する初期プロパティ辞書を生成する
    /// </summary>
    public static Dictionary<string, PlayerProperty> CreateInitialConnectedPlayerProperties(string playerName, int skinId = 0)
    {
        string sanitized = PlayerProfile.SanitizePlayerName(playerName);
        int normalizedSkinId = Math.Max(0, skinId);
        return new Dictionary<string, PlayerProperty>
        {
            { RelayConnectedPropertyKey, new PlayerProperty(TrueValue, VisibilityPropertyOptions.Member) },
            { PlayerNamePropertyKey, new PlayerProperty(sanitized, VisibilityPropertyOptions.Member) },
            { SkinIdPropertyKey, new PlayerProperty(normalizedSkinId.ToString(), VisibilityPropertyOptions.Member) }
        };
    }

    /// <summary>
    /// 指定したプレイヤーの表示名を取得する（未設定時はプレイヤーID短縮表示にフォールバック）
    /// </summary>
    public static string GetPlayerName(IReadOnlyPlayer player)
    {
        if (player?.Properties != null &&
            player.Properties.TryGetValue(PlayerNamePropertyKey, out var prop) &&
            !string.IsNullOrWhiteSpace(prop?.Value))
        {
            string sanitized = PlayerProfile.SanitizePlayerName(prop.Value);
            if (!string.IsNullOrEmpty(sanitized))
            {
                return sanitized;
            }
        }

        string fallbackId = player?.Id ?? "Unknown";
        if (fallbackId.Length > 8)
        {
            return fallbackId.Substring(0, 8) + "...";
        }
        return fallbackId;
    }

    /// <summary>
    /// ホストがゲームを開始可能かどうか（2人以上かつホスト以外の全員がRelay接続済み＆準備完了）を判定する
    /// </summary>
    public static bool CanHostStartGame(ISession session)
    {
        if (session?.Players == null || session.Players.Count <= 1)
        {
            return false;
        }

        var players = session.Players;
        for (int i = 0; i < players.Count; i++)
        {
            var player = players[i];
            if (player.Id == session.Host) continue;

            if (!IsPlayerRelayConnected(player, isHost: false) || !IsPlayerReady(player))
            {
                return false;
            }
        }

        return true;
    }
}
