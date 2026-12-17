using Unity.Netcode;
using UnityEngine;

/// <summary>
/// 敵の出現アニメーションを管理するクラス
/// 【作成者：髙橋英士】
/// </summary>
public class EnemySpawnAnim : NetworkBehaviour
{
    //アニメーションのステータス
    public enum AnimState
    {
        Wait,
        SpawnNotice,
        EnemySpawn,
    }

    [SerializeField, Header("アニメーターの取得")]
    private Animator _enemySprite = default;
    [SerializeField]
    private Animator _spawnPoint = default;

    [SerializeField, Header("コライダーの取得")]
    private Collider2D _enemyCollider = default;

    [SerializeField, Header("敵スプライトの取得")]
    private SpriteRenderer[] _spriteRenderers = default;

    [SerializeField, Header("キャンバス取得")]
    private Canvas _spriteCanvas = default;

    [SerializeField, Header("スクリプト取得")]
    private EnemyMove _enemyMove = default;

    [SerializeField, Header("敵出現までの時間")]
    private float _spawnTime = 2.0f;
    [SerializeField, Header("敵の判定出現までの時間")]
    private float _enableColliderTime = 1.0f;

    [HideInInspector]
    public AnimState _state = AnimState.Wait;

    private float _timer = 0.0f;
    private bool _hasHiddenInitialVisuals = false;
    private bool _isBodyVisible = false;
    private bool _hasCompletedSpawn = false;

    /// <summary>出現予告〜出現完了までの演出中かどうか</summary>
    public bool IsSpawning => _state != AnimState.Wait || (!_hasCompletedSpawn && !_isBodyVisible);

    /// <summary>敵本体のスプライトが表示済みかどうか</summary>
    public bool IsBodyVisible => _isBodyVisible;

    private void Awake()
    {
        // Instantiate 直後の1フレーム目から本体や当たり判定が先に見えないよう、Awake で即座に非表示化する
        PrepareHiddenVisualsIfNeeded();
    }

    private void Start()
    {
        if (_enemyCollider == null)
        {
            return;
        }

        // すでに StartAnimLocal() が開始済み・完了済みの場合はタイマーや表示状態を上書きしない
        if (!_hasCompletedSpawn && !_isBodyVisible)
        {
            PrepareHiddenVisualsIfNeeded();
        }

        if (!_hasCompletedSpawn && _enemyMove != null && _enemyMove.EnemyState != EnemyState.fall)
        {
            _enemyMove.EnemyState = EnemyState.Wait;
        }
    }

    /// <summary>
    /// 出現前に敵本体・当たり判定・HPバーを確実に非表示・無効化する
    /// </summary>
    private void PrepareHiddenVisualsIfNeeded()
    {
        if (_hasHiddenInitialVisuals) return;
        _hasHiddenInitialVisuals = true;
        _isBodyVisible = false;

        if (_enemyCollider != null)
        {
            _enemyCollider.enabled = false;
        }

        if (_spriteCanvas != null)
        {
            _spriteCanvas.enabled = false;
        }

        if (_spriteRenderers != null)
        {
            foreach (SpriteRenderer sr in _spriteRenderers)
            {
                if (sr != null)
                {
                    sr.enabled = false;
                }
            }
        }
    }

    private void FixedUpdate()
    {
        //switchを使い、stateによってアニメーションの遷移を管理
        switch (_state)
        {
            case AnimState.Wait:
                break;
            case AnimState.SpawnNotice:
                NoticeTimer();
                break;
            case AnimState.EnemySpawn:
                SpawnTimer();
                break;
        }
    }

    /// <summary>
    /// 出現地点を予告するアニメーションを管理するメソッド。
    /// _spawnTimeによって出てくるまでの時間を変えられる。
    /// </summary>
    private void NoticeTimer()
    {
        //タイマーの値が_spawnTime以上になったら敵出現アニメーションの方に遷移
        if (_timer >= _spawnTime)
        {
            //_spriteRenderers内にあるスプライト全てを見えるようにする。
            if (_spriteRenderers != null)
            {
                foreach (SpriteRenderer sr in _spriteRenderers)
                {
                    if (sr != null)
                    {
                        sr.enabled = true;
                    }
                }
            }
            _isBodyVisible = true;
            PopAnim();
            _timer = 0.0f;
            _state = AnimState.EnemySpawn;
            return;
        }

        _timer += Time.fixedDeltaTime;
    }

    /// <summary>
    /// 敵がポップしてから判定やHPバーが表示されるまでを管理するメソッド。
    /// _enableColliderTimeによって出てくるまでの時間を変えられます。
    /// </summary>
    //[ClientRpc]
    private void SpawnTimer()
    {
        //タイマーの値が_enableColliderTime以上になったら敵出現アニメーションの方に遷移
        if (_timer >= _enableColliderTime)
        {
            bool isAlreadyDeadOrFalling = (_enemyMove != null && _enemyMove.EnemyState == EnemyState.fall)
                || (TryGetComponent<EnemyTakeDamage>(out var td) && td.IsDead);
            if (!isAlreadyDeadOrFalling)
            {
                if (_enemyCollider != null)
                {
                    _enemyCollider.enabled = true;
                }
                if (_enemyMove != null)
                {
                    _enemyMove.EnemyState = EnemyState.move;
                }
                if (_spriteCanvas != null)
                {
                    _spriteCanvas.enabled = true;
                }
            }
            _hasCompletedSpawn = true;
            _timer = 0.0f;
            _state = AnimState.Wait;
            return;
        }

        _timer += Time.fixedDeltaTime;
    }

    /// <summary>
    /// スポーンを開始させるメソッド（ローカル実行）
    /// </summary>
    public void StartAnimLocal()
    {
        // すでにスポーン演出が進行中または完了済みなら二重起動しない
        if (_state != AnimState.Wait || _hasCompletedSpawn)
        {
            return;
        }

        PrepareHiddenVisualsIfNeeded();
        if (_enemyMove != null && _enemyMove.EnemyState != EnemyState.fall)
        {
            _enemyMove.EnemyState = EnemyState.Wait;
        }

        if (_spawnPoint != null)
        {
            _spawnPoint.SetTrigger("Spawn");
        }
        _timer = 0.0f;
        _state = AnimState.SpawnNotice;
    }

    /// <summary>
    /// スポーンを開始させるメソッド
    /// </summary>
    [ClientRpc]
    public void StartAnimClientRpc()
    {
        StartAnimLocal();
    }

    /// <summary>
    /// 予告ゾーンを消し、敵がポップするアニメーションを再生させるためのメソッド
    /// </summary>
    private void PopAnim()
    {
        if (_spawnPoint != null)
        {
            _spawnPoint.SetTrigger("Wait");
        }
        if (_enemySprite != null)
        {
            _enemySprite.SetTrigger("Spawn");
        }
    }
}
