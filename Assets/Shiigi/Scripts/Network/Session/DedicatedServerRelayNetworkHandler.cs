using System.Threading.Tasks;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Services.Multiplayer;
using UnityEngine;

/// <summary>
/// Unity Multiplayer Services の Relay セッションを Dedicated Server（StartServer）として起動するためのカスタム INetworkHandler。
/// 標準の GameObjectsNetcodeNetworkHandler は Relay 時に常に StartHost() してしまうため、
/// 専用サーバーがプレイヤーとして参加しないよう StartServer() を明示的に呼び出す。
/// </summary>
public sealed class DedicatedServerRelayNetworkHandler : INetworkHandler
{
    public async Task StartAsync(NetworkConfiguration configuration)
    {
        var networkManager = NetworkManager.Singleton;
        if (networkManager == null)
        {
            throw new SessionException(
                $"Cannot start dedicated server when {nameof(NetworkManager.Singleton)} is not set.",
                SessionError.NetworkManagerNotInitialized,
                null);
        }

        if (networkManager.IsListening || networkManager.IsServer || networkManager.IsClient)
        {
            networkManager.Shutdown();
            await Task.Yield();
        }

        var transport = networkManager.NetworkConfig?.NetworkTransport as UnityTransport;
        if (transport == null)
        {
            throw new SessionException(
                $"{nameof(NetworkManager)} must have a {nameof(UnityTransport)} component.",
                SessionError.TransportComponentMissing,
                null);
        }

        transport.SetRelayServerData(configuration.RelayServerData);

        if (!networkManager.StartServer())
        {
            throw new SessionException(
                "NetworkManager.StartServer() failed for Relay dedicated server.",
                SessionError.NetworkManagerStartFailed,
                null);
        }
    }

    public Task StopAsync()
    {
        var networkManager = NetworkManager.Singleton;
        if (networkManager != null && (networkManager.IsListening || networkManager.IsServer || networkManager.IsClient))
        {
            networkManager.Shutdown();
        }

        return Task.CompletedTask;
    }
}
