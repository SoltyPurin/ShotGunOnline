using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// ホストによるゲーム開始通知とネットワークシーン遷移を制御する。
/// </summary>
public class NetworkSceneTransitionHandler : IDisposable
{
    private const string DefaultGameSceneName = "MP_GameScene";
    private const string GameStartingMessageName = "GameStarting";
    private const int PreLoadFlushFrames = 6;

    private readonly string _defaultGameSceneName;
    private string _activeTargetSceneName;
    private readonly List<NetworkObject> _despawnBuffer = new();
    private NetworkManager _networkManager;
    private CancellationTokenSource _transitionCts;
    private bool _isTransitioning;
    private bool _hasNotifiedGameStarting;

    public event Action OnGameStarting;

    public NetworkSceneTransitionHandler(string gameSceneName = DefaultGameSceneName)
    {
        _defaultGameSceneName = string.IsNullOrWhiteSpace(gameSceneName) ? DefaultGameSceneName : gameSceneName;
        _activeTargetSceneName = _defaultGameSceneName;
    }

    public void Dispose()
    {
        CancelPendingTransition();
        UnsubscribeEvents(_networkManager);
    }

    private void CancelPendingTransition()
    {
        if (_transitionCts == null) return;
        _transitionCts.Cancel();
        _transitionCts.Dispose();
        _transitionCts = null;
    }

    public void SubscribeEvents(NetworkManager networkManager)
    {
        if (networkManager == null) return;

        _networkManager = networkManager;
        _isTransitioning = false;
        _hasNotifiedGameStarting = false;

        if (networkManager.SceneManager != null)
        {
            networkManager.SceneManager.OnSceneEvent -= HandleSceneEvent;
            networkManager.SceneManager.OnSceneEvent += HandleSceneEvent;
        }

        if (networkManager.CustomMessagingManager != null)
        {
            networkManager.CustomMessagingManager.UnregisterNamedMessageHandler(GameStartingMessageName);
            networkManager.CustomMessagingManager.RegisterNamedMessageHandler(GameStartingMessageName, OnGameStartingMessageReceived);
        }
    }

    public void UnsubscribeEvents(NetworkManager networkManager)
    {
        CancelPendingTransition();
        _isTransitioning = false;
        _hasNotifiedGameStarting = false;

        var target = networkManager != null ? networkManager : _networkManager;
        _networkManager = null;
        if (target == null) return;

        if (target.SceneManager != null)
        {
            target.SceneManager.OnSceneEvent -= HandleSceneEvent;
        }

        if (target.CustomMessagingManager != null)
        {
            target.CustomMessagingManager.UnregisterNamedMessageHandler(GameStartingMessageName);
        }
    }

    /// <summary>
    /// シーン遷移進行中・通知済みフラグをリセットする（専用サーバーのロビー復帰時など、同一セッションで再戦する際用）。
    /// </summary>
    public void ResetTransitionState()
    {
        CancelPendingTransition();
        _isTransitioning = false;
        _hasNotifiedGameStarting = false;
    }

    /// <summary>
    /// ホストがゲームを開始し、全クライアントへゲームモードIDと共に通知した上で対応するゲームシーンへ遷移する
    /// </summary>
    public void StartMultiplayGame(NetworkManager networkManager, string targetSceneName = null, string gameModeId = null)
    {
        if (networkManager != null && networkManager.IsServer && !_isTransitioning)
        {
            _isTransitioning = true;
            _activeTargetSceneName = string.IsNullOrWhiteSpace(targetSceneName) ? _defaultGameSceneName : targetSceneName.Trim();
            CancelPendingTransition();
            _transitionCts = new CancellationTokenSource();
            StartMultiplayGameAsync(networkManager, _activeTargetSceneName, gameModeId, _transitionCts.Token).Forget();
        }
    }

    private async UniTaskVoid StartMultiplayGameAsync(NetworkManager networkManager, string targetSceneName, string gameModeId, CancellationToken ct)
    {
        try
        {
            string resolvedModeId = string.IsNullOrWhiteSpace(gameModeId)
                ? GameModeRuntimeContext.CurrentModeId
                : gameModeId.Trim();

            Debug.Log($"[MSM] ホストがゲームを開始: 即時通知を送信し、シーン遷移を実行します (Scene={targetSceneName}, Mode={resolvedModeId})");
            FreezeWatchdogLogger.Checkpoint("NetworkSceneTransitionHandler: ゲーム開始通知送信");

            if (networkManager.CustomMessagingManager != null)
            {
                var fixedModeId = new FixedString64Bytes(resolvedModeId);
                using var writer = new FastBufferWriter(FastBufferWriter.GetWriteSize(fixedModeId), Allocator.Temp);
                writer.WriteValueSafe(fixedModeId);

                var clientIds = networkManager.ConnectedClientsIds;
                for (int i = 0; i < clientIds.Count; i++)
                {
                    ulong clientId = clientIds[i];
                    if (networkManager.IsHost && clientId == networkManager.LocalClientId) continue;

                    networkManager.CustomMessagingManager.SendNamedMessage(
                        GameStartingMessageName,
                        clientId,
                        writer,
                        NetworkDelivery.ReliableSequenced);
                }
            }

            // シーン遷移時の SpriteRenderer::MainThreadCleanup と PersistentManager::Lock のデッドロックを防ぐため、
            // 事前に描画・演出コンポーネントを停止し、動的 NetworkObject は手動 Destroy を伴わない Despawn(false) で同期解除する
            PrepareSceneForUnload();

            if (networkManager.SpawnManager != null)
            {
                _despawnBuffer.Clear();
                foreach (var netObj in networkManager.SpawnManager.SpawnedObjectsList)
                {
                    if (netObj == null || !netObj.IsSpawned) continue;
                    if (netObj.gameObject.scene.name == "DontDestroyOnLoad") continue;
                    if (netObj.IsSceneObject == true) continue;

                    _despawnBuffer.Add(netObj);
                }

                for (int i = 0; i < _despawnBuffer.Count; i++)
                {
                    var netObj = _despawnBuffer[i];
                    if (netObj != null && netObj.IsSpawned)
                    {
                        netObj.Despawn(false);
                    }
                }
                _despawnBuffer.Clear();
            }

            // 破棄キュー・RPC キューが確実にフラッシュされるまで数フレーム待機してから LoadScene する
            for (int frame = 0; frame < PreLoadFlushFrames; frame++)
            {
                bool canceled = await UniTask.Yield(PlayerLoopTiming.Update, ct).SuppressCancellationThrow();
                if (canceled)
                {
                    // キャンセル時は新しい遷移の _isTransitioning を上書きしない
                    return;
                }
            }

            if (ct.IsCancellationRequested) return;

            if (networkManager != null && networkManager.IsServer && networkManager.SceneManager != null)
            {
                FreezeWatchdogLogger.Checkpoint($"NetworkSceneTransitionHandler: LoadScene({targetSceneName}) 実行");
                Debug.Log($"[MSM] LoadScene({targetSceneName}) を実行します");
                var status = networkManager.SceneManager.LoadScene(targetSceneName, LoadSceneMode.Single);
                if (status != SceneEventProgressStatus.Started)
                {
                    Debug.LogWarning($"[MSM] LoadScene({targetSceneName}) の開始に失敗しました: {status}");
                    _isTransitioning = false;
                }
            }
            else
            {
                _isTransitioning = false;
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"[MSM] シーン遷移処理中に例外が発生しました: {ex.Message}");
            if (!ct.IsCancellationRequested)
            {
                _isTransitioning = false;
            }
        }
    }

    private void OnGameStartingMessageReceived(ulong senderClientId, FastBufferReader reader)
    {
        var nm = _networkManager != null ? _networkManager : NetworkManager.Singleton;
        if (nm != null && nm.IsServer) return;

        if (senderClientId != NetworkManager.ServerClientId)
        {
            Debug.LogWarning($"[MSM] ホスト以外からのゲーム開始通知を破棄しました (Sender: {senderClientId})");
            return;
        }

        if (reader.Length > 0)
        {
            try
            {
                reader.ReadValueSafe(out FixedString64Bytes fixedModeId);
                string receivedModeId = fixedModeId.ToString();
                if (!string.IsNullOrWhiteSpace(receivedModeId))
                {
                    var mode = GameModeRuntimeContext.SetActiveMode(receivedModeId);
                    if (mode != null)
                    {
                        _activeTargetSceneName = mode.SceneName;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[MSM] ゲーム開始通知のモードID読み取りに失敗しました: {ex.Message}");
            }
        }

        Debug.Log($"[MSM] ホストからのゲーム開始通知を受信しました (Sender: {senderClientId}, Mode: {GameModeRuntimeContext.CurrentModeId})");
        PrepareSceneForUnload();
        NotifyGameStartingOnce();
    }

    private static void PrepareSceneForUnload()
    {
        var mainCam = Camera.main;
        if (mainCam != null && mainCam.TryGetComponent<LobbyCameraFollow>(out var camFollow))
        {
            camFollow.SetTarget(null);
        }

        // 待機フレーム中に Animator やプレイヤー制御が SpriteRenderer を再有効化するのを防ぐ
        DisableSceneBehaviours<PlayerMove>();
        DisableSceneBehaviours<PlayerAiming>();
        DisableSceneBehaviours<InputPlayerShot>();

        var animators = UnityEngine.Object.FindObjectsByType<Animator>(FindObjectsInactive.Include);
        for (int i = 0; i < animators.Length; i++)
        {
            var anim = animators[i];
            if (anim == null || anim.gameObject.scene.name == "DontDestroyOnLoad") continue;
            anim.enabled = false;
        }

        var particles = UnityEngine.Object.FindObjectsByType<ParticleSystem>(FindObjectsInactive.Include);
        for (int i = 0; i < particles.Length; i++)
        {
            var ps = particles[i];
            if (ps == null || ps.gameObject.scene.name == "DontDestroyOnLoad") continue;
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        var spriteRenderers = UnityEngine.Object.FindObjectsByType<SpriteRenderer>(FindObjectsInactive.Include);
        for (int i = 0; i < spriteRenderers.Length; i++)
        {
            var sr = spriteRenderers[i];
            if (sr == null || sr.gameObject.scene.name == "DontDestroyOnLoad") continue;
            sr.enabled = false;
        }

        var lineRenderers = UnityEngine.Object.FindObjectsByType<LineRenderer>(FindObjectsInactive.Include);
        for (int i = 0; i < lineRenderers.Length; i++)
        {
            var lr = lineRenderers[i];
            if (lr == null || lr.gameObject.scene.name == "DontDestroyOnLoad") continue;
            lr.enabled = false;
        }

        var trailRenderers = UnityEngine.Object.FindObjectsByType<TrailRenderer>(FindObjectsInactive.Include);
        for (int i = 0; i < trailRenderers.Length; i++)
        {
            var tr = trailRenderers[i];
            if (tr == null || tr.gameObject.scene.name == "DontDestroyOnLoad") continue;
            tr.enabled = false;
        }
    }

    private static void DisableSceneBehaviours<T>() where T : MonoBehaviour
    {
        var behaviours = UnityEngine.Object.FindObjectsByType<T>(FindObjectsInactive.Include);
        for (int i = 0; i < behaviours.Length; i++)
        {
            var b = behaviours[i];
            if (b == null || b.gameObject.scene.name == "DontDestroyOnLoad") continue;
            b.StopAllCoroutines();
            b.enabled = false;
        }
    }

    private void HandleSceneEvent(SceneEvent sceneEvent)
    {
        bool isTargetScene = string.Equals(sceneEvent.SceneName, _activeTargetSceneName, StringComparison.Ordinal) ||
                             string.Equals(sceneEvent.SceneName, _defaultGameSceneName, StringComparison.Ordinal);

        if (sceneEvent.SceneEventType == SceneEventType.LoadEventCompleted && isTargetScene)
        {
            _isTransitioning = false;
        }

        // ロビーなどゲームシーン以外へ戻った場合（専用サーバーの次戦待機など）は、次回の開始遷移・通知が機能するよう状態をリセットする
        if (!isTargetScene &&
            (sceneEvent.SceneEventType == SceneEventType.Load || sceneEvent.SceneEventType == SceneEventType.LoadEventCompleted))
        {
            _isTransitioning = false;
            _hasNotifiedGameStarting = false;
        }

        if (sceneEvent.SceneEventType == SceneEventType.Load && isTargetScene)
        {
            var nm = _networkManager != null ? _networkManager : NetworkManager.Singleton;
            if (nm != null && nm.IsServer) return;

            Debug.Log($"[MSM] ゲームシーン読み込み開始を検知しました: {sceneEvent.SceneName}");
            NotifyGameStartingOnce();
        }
    }

    private void NotifyGameStartingOnce()
    {
        if (_hasNotifiedGameStarting) return;
        _hasNotifiedGameStarting = true;
        OnGameStarting?.Invoke();
    }
}
