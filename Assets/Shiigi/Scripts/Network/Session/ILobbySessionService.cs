using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using Unity.Services.Multiplayer;

/// <summary>
/// ルーム検索・作成・参加のマッチング操作インターフェース。
/// </summary>
public interface IRoomMatchmakingService
{
    UniTask<bool> CreateRoomSessionAsync(string roomName, int maxPlayers, RelayProtocol protocol = RelayProtocol.DTLS, string gameModeId = null);
    UniTask<bool> CreateDedicatedServerSessionAsync(string roomName, int maxPlayers, RelayProtocol protocol = RelayProtocol.DTLS, string gameModeId = null);
    UniTask<List<ISessionInfo>> SearchRoomSessionsAsync();
    UniTask<bool> JoinRoomSessionAsync(ISessionInfo targetRoom);
}

/// <summary>
/// 参加中ルームセッションの参照・退出・準備完了操作インターフェース。
/// </summary>
public interface IRoomSessionControl
{
    ISession CurrentSession { get; }
    bool IsConnecting { get; }
    event Action OnSessionChanged;

    UniTask LeaveRoomSessionAsync();
    UniTask SetReadyStatusAsync(bool isReady);
}

/// <summary>
/// セッション内のプレイヤー属性・ルーム状態の同期インターフェース。
/// </summary>
public interface ISessionMetadataUpdater
{
    UniTask UpdatePlayerNameAsync(string playerName);
    UniTask UpdatePlayerSkinIdAsync(int skinId);
    UniTask UpdateSessionGameStatusAsync(bool isInGame);
    UniTask UpdateSessionGameModeAsync(string gameModeId);
    UniTask UpdateSessionFriendlyFireAsync(bool enabled);
}

/// <summary>
/// ロビーセッション機能の統合インターフェース。
/// </summary>
public interface ILobbySessionService : IRoomMatchmakingService, IRoomSessionControl, ISessionMetadataUpdater
{
}
