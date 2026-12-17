using System.Collections;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

public class StoneFallToCliff : EnemyFallToCliff
{
    //---アニメーターのトリガー---//
    private readonly string FALLTRIGGER = "Fall";
    private bool _hasFallen = false;

    protected override bool ShouldRunOffFloorSafetyCheck => false;

    protected override void OnEnable()
    {
        base.OnEnable();
        _hasFallen = false;
    }

    /// <summary>
    /// 崖落下時のエントリポイント（サーバーまたはオフライン）
    /// </summary>
    public override void FallMethod()
    {
        TriggerFallServer(useSnapPosition: false, snapPosition: default, destroyDelaySeconds: 2.0f);
    }

    /// <summary>
    /// サーバー／オフライン権威で岩の落下を開始し、ネットワーク稼働時は全クライアントへ落下モーションを同期する
    /// </summary>
    public void TriggerFallServer(bool useSnapPosition = false, Vector2 snapPosition = default, float destroyDelaySeconds = 2.0f)
    {
        if (!LightweightEnemyHandle.IsServerOrOffline) return;
        if (_hasFallen) return;
        _hasFallen = true;

        var nm = NetworkManager.Singleton;
        bool isNetworkedServer = nm != null && nm.IsListening && nm.IsServer;
        SetKnockBackStone knockBackStone = GetComponent<SetKnockBackStone>();

        if (isNetworkedServer && knockBackStone != null && knockBackStone.IsSpawned)
        {
            // Dedicated Server では ClientRpc が自端末で実行されないため、サーバー側もローカル停止処理を行う
            if (!nm.IsClient)
            {
                PlayFallLocal(useSnapPosition, snapPosition);
            }
            knockBackStone.TriggerStoneFallClientRpc(useSnapPosition, snapPosition);
        }
        else
        {
            PlayFallLocal(useSnapPosition, snapPosition);
        }

        if (gameObject.activeInHierarchy)
        {
            StartCoroutine(DestroyStone(destroyDelaySeconds));
        }
    }

    /// <summary>
    /// 各端末で岩の落下SE・アニメーションをローカル再生する
    /// </summary>
    public void PlayFallLocal(bool useSnapPosition = false, Vector2 snapPosition = default)
    {
        _hasFallen = true;

        if (_cachedCollider == null) _cachedCollider = GetComponent<Collider2D>();
        if (_cachedCollider != null) _cachedCollider.enabled = false;

        if (TryGetComponent<EnemyKnockBack>(out var kb))
        {
            kb.Fall();
        }

        if (TryGetComponent<Rigidbody2D>(out var rb))
        {
            rb.linearVelocity = Vector2.zero;
            rb.simulated = false;
        }

        if (useSnapPosition)
        {
            transform.position = new Vector3(snapPosition.x, snapPosition.y, transform.position.z);
        }

        // NetworkTransform のスケール/位置同期が落下アニメーションと競合しないよう停止する
        if (TryGetComponent<NetworkTransform>(out var netTransform))
        {
            netTransform.SyncPositionX = false;
            netTransform.SyncPositionY = false;
            netTransform.SyncPositionZ = false;
            netTransform.SyncRotAngleX = false;
            netTransform.SyncRotAngleY = false;
            netTransform.SyncRotAngleZ = false;
            netTransform.SyncScaleX = false;
            netTransform.SyncScaleY = false;
            netTransform.SyncScaleZ = false;
        }

        if (_seManager == null)
        {
            GameObject seObj = GameObject.FindWithTag("SEManager");
            if (seObj != null) _seManager = seObj.GetComponent<SEManager>();
        }
        if (_seManager != null)
        {
            _seManager.PlayDropSound();
        }

        if (_animator == null)
        {
            _animator = GetComponent<Animator>();
        }
        if (_animator != null)
        {
            _animator.enabled = true;
            _animator.SetTrigger(FALLTRIGGER);
        }
    }

    /// <summary>
    /// 落下アニメーション完了後に岩を安全に破棄／Despawn する
    /// </summary>
    private IEnumerator DestroyStone(float delaySeconds)
    {
        yield return new WaitForSeconds(delaySeconds);
        if (this == null || gameObject == null) yield break;

        if (TryGetComponent<NetworkObject>(out var netObj) && netObj.IsSpawned)
        {
            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
            {
                netObj.Despawn(true);
            }
        }
        else
        {
            Destroy(gameObject);
        }
    }
}
