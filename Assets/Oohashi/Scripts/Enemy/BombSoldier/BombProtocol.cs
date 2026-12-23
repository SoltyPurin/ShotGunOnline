using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class BombProtocol : NetworkBehaviour
{
    private bool _isBlowing = false;    //吹っ飛んでるかを判断
    public bool IsBlowing
    {
        set { _isBlowing = value; } //BombKnockBackから書き換える
    }

    [Header("爆発の力")]
    [SerializeField] private float _bombPower = 5f;
    [SerializeField, Header("爆発で敵に与えるダメージ")]
    private float _bombEnemyPower = 2f;
    [SerializeField, Header("爆発で弱点に与えるダメージ")]
    private float _weekDamage = 4;
    [Header("ダメージ処理を行うスクリプト")]
    [SerializeField] private BombTakeDamage _takeDamage = default;
    [SerializeField, Header("実際に拡大させるオブジェクト")]
    private GameObject _scaleObj = default;

    //プレイヤーに触れたときに爆発するまでの猶予時間
    private float _bombWaitTime = 1f;

    private float _initTime = 0;

    private bool _isColPlayer = false;

    private GameObject _collision = default;

    private SpriteRenderer _spriteRenderer = default;

    private NavMesh2DAgent _agent = default;

    private Material _material = default;

    private PlayTheBombEffect _playTheBombEffect = default;

    private SEManager _playeTheSEManager = default;

    private readonly string PLAYERTAGNAME = "Player";

    private readonly string EFFECTTAGNAME = "EffectManager";

    private readonly string SETAGNAME = "SEManager";

    private readonly string BOMBTAGNAME = "Bomb";

    private bool _isExplosion = false;
    private readonly HashSet<GameObject> _explosionHitTargets = new HashSet<GameObject>();
    private LightweightEnemyHandle _lightweightHandle;
    private bool _lightweightHandleChecked;

    private LightweightEnemyHandle LightweightHandle
    {
        get
        {
            if (!_lightweightHandleChecked)
            {
                _lightweightHandleChecked = true;
                _lightweightHandle = GetComponent<LightweightEnemyHandle>();
            }
            return _lightweightHandle;
        }
    }

    private bool IsLightweightMode => LightweightHandle != null && LightweightHandle.IsLightweightActive;
    private bool HasServerAuthority => IsLightweightMode ? LightweightEnemyHandle.IsServerOrOffline : IsServer;

    public bool IsExplosion
    {
        get { return _isExplosion; }
    }
    private bool _isChangedBodyType = false;
    private void Start()
    {
        FindManagers();
        _spriteRenderer = GetComponentInChildren<SpriteRenderer>();
        if (_spriteRenderer != null)
        {
            _material = _spriteRenderer.material;
        }
        _agent = GetComponent<NavMesh2DAgent>();
        if (_takeDamage == null)
        {
            _takeDamage = GetComponent<BombTakeDamage>();
        }

        Rigidbody2D rb = GetComponent<Rigidbody2D>();
        if(rb.bodyType != RigidbodyType2D.Dynamic)
        {
            rb.bodyType = RigidbodyType2D.Dynamic;
            _isChangedBodyType = true;
        }
    }

    private void FindManagers()
    {
        if (_playTheBombEffect == null)
        {
            GameObject effectManager = GameObject.FindWithTag(EFFECTTAGNAME);
            if (effectManager != null)
            {
                _playTheBombEffect = effectManager.GetComponent<PlayTheBombEffect>();
            }
        }
        if (_playeTheSEManager == null)
        {
            GameObject seManager = GameObject.FindWithTag(SETAGNAME);
            if (seManager != null)
            {
                _playeTheSEManager = seManager.GetComponent<SEManager>();
            }
        }
    }

    private void Update()
    {
        if (_isColPlayer)
        {
            ColPlayerBomb();
        }

        if (_isChangedBodyType)
        {
            return;
        }

        Rigidbody2D rb = GetComponent<Rigidbody2D>();
        rb.bodyType = RigidbodyType2D.Dynamic;
        if(rb.bodyType == RigidbodyType2D.Dynamic)
        {
            _isChangedBodyType = true;
        }

   }

    private void OnCollisionEnter2D(Collision2D collision)
    {
        Debug.Log($"[Bomb] 接触相手:{collision.gameObject.name} (Tag:{collision.gameObject.tag}) / isExplosion:{_isExplosion} / isBlowing:{_isBlowing} / HasServerAuthority:{HasServerAuthority}");
        if (_isExplosion) return;
        //プレイヤーに接触したときの自爆処理
        if (collision.gameObject.CompareTag(PLAYERTAGNAME))
        {
            if (_isColPlayer) return;

            if (HasServerAuthority)
            {
                StartSelfDestruct();
            }
            else if (IsLightweightMode)
            {
                EnemySyncManager.RequestBombSelfDestructToServer(LightweightHandle.EnemyId);
            }
            else
            {
                // クライアント側で衝突を検知した場合、ServerRpcでサーバーへ自爆開始を要求
                RequestStartSelfDestructServerRpc();
            }
        }
        else
        {
            Debug.Log("爆弾吹き飛び中");
            //吹き飛び中にプレイヤー以外に接触したら爆発
            if (_isBlowing)
            {
                Debug.Log("プレイヤー以外に接触");
                if (HasServerAuthority)
                {
                    Debug.Log("サーバー");
                    _isExplosion = true;
                    BombCircleCheck();
                    if (_takeDamage != null)
                    {
                        _takeDamage.NormalDeath();
                    }
                }
            }
        }
    }

    [Rpc(SendTo.Server)]
    private void RequestStartSelfDestructServerRpc()
    {
        StartSelfDestruct();
    }

    public void StartSelfDestruct()
    {
        if (_isColPlayer) return;
        StartSelfDestructLocal();

        if (IsLightweightMode)
        {
            EnemySyncManager.ReportBombSelfDestructServer(LightweightHandle);
        }
        else
        {
            // 全クライアントに自爆カウントダウン演出の開始を通知
            StartSelfDestructClientRpc();
        }
    }

    public void StartSelfDestructLocal()
    {
        _isColPlayer = true;
        _isExplosion = true;
        if (_agent != null)
        {
            _agent.Stop();
        }
    }

    [ClientRpc]
    private void StartSelfDestructClientRpc()
    {
        StartSelfDestructLocal();
    }

    /// <summary>
    /// プレイヤーに触れた時に入れる演出、すぐに爆発はしない
    /// </summary>
    private void ColPlayerBomb()
    {
        _bombWaitTime -= Time.deltaTime;
        _initTime += Time.deltaTime;
        float speed = 1f / Mathf.Max(_bombWaitTime, 0.1f);
        ScaleChange(speed);

        if (_bombWaitTime <= 0f)
        {
            _isColPlayer = false; // 重複実行防止
            // 爆発判定・ダメージ・破棄はサーバーでのみ実行
            if (HasServerAuthority)
            {
                BombCircleCheck();
                if (_takeDamage != null)
                {
                    _takeDamage.NormalDeath();
                }
            }
        }
    }

    private void ScaleChange(float speed)
    {
        if (_scaleObj == null) return;
        float waveSpeed = 3.0f; // 高いほど速く変化する
        float t = Mathf.InverseLerp(speed, 0f, _initTime);
        float scale = 1.0f + Mathf.Sin(t * Mathf.PI * waveSpeed) * 0.5f; // 揺れ幅も調整
        _scaleObj.transform.localScale = Vector3.one * scale;
    }

    /// <summary>
    /// 爆発の判定チェックを行うメソッド（サーバーのみ実行）
    /// </summary>
    public void BombCircleCheck()
    {
        if (!HasServerAuthority) return;

        // 全クライアントに爆発エフェクトとSEの再生を通知（軽量モード時はホストローカル再生＋死亡フラグでクライアント再生）
        if (IsLightweightMode)
        {
            PlayBombEffectLocal(transform.position);
        }
        else
        {
            BombEffectClientRpc(transform.position);
        }

        //爆弾のパワーで補正値を求める
        float t = Mathf.Clamp01(_bombEnemyPower / 2f);
        //半径を求める
        float radius = Mathf.Lerp(10f, 3f, t);

        Collider2D[] hits = Physics2D.OverlapCircleAll(transform.position, radius);
        _explosionHitTargets.Clear();

        foreach (Collider2D hit in hits)
        {
            if (hit == null || hit.gameObject == this.gameObject || hit.transform.IsChildOf(this.transform)) continue;

            GameObject hitObject = LightweightEnemyHandle.ResolveRootObject(hit);
            if (hitObject == null || hitObject == this.gameObject || !_explosionHitTargets.Add(hitObject)) continue;

            if (hitObject.CompareTag(BOMBTAGNAME))
            {
                BombTakeDamage bombTakedamage = hitObject.GetComponent<BombTakeDamage>();
                if (bombTakedamage != null)
                {
                    bombTakedamage.NormalDeath();
                }
            }
            else if (hitObject.CompareTag(PLAYERTAGNAME))
            {
                Vector3 direction = (hitObject.transform.position - this.transform.position).normalized;
                PlayerDamageKnockBack knockback = hitObject.GetComponent<PlayerDamageKnockBack>();
                if (knockback != null)
                {
                    // リモートクライアントにもOwnerRpc経由で爆発ダメージ・吹き飛ばしを確実に届ける
                    knockback.ApplyServerExplosionHit(direction, _bombPower);
                }
            }
            else
            {
                EnemyKnockBack knockback = hitObject.GetComponent<EnemyKnockBack>();
                EnemyTakeDamage takeDamage = hitObject.GetComponent<EnemyTakeDamage>();
                if (takeDamage != null && knockback != null)
                {
                    knockback.SetDirectionAndForce((Vector2)transform.position, _bombEnemyPower, true, false);
                    takeDamage.SetExplosionDamgage(_bombEnemyPower);
                }
                else if (knockback != null)
                {
                    knockback.SetDirectionAndForce((Vector2)transform.position, _bombEnemyPower, true, false);
                }
            }
        }
    }

    public void PlayBombEffectLocal(Vector3 explosionPos)
    {
        FindManagers();

        if (_playTheBombEffect != null)
        {
            _playTheBombEffect.BombEffect(explosionPos);
        }

        if (_playeTheSEManager != null)
        {
            _playeTheSEManager.PlayBombSound();
        }
    }

    [ClientRpc]
    private void BombEffectClientRpc(Vector3 explosionPos)
    {
        PlayBombEffectLocal(explosionPos);
    }

    private void OnDrawGizmos()
    {
        float t = Mathf.Clamp01(_bombEnemyPower / 2f);
        float radius = Mathf.Lerp(10f, 3f, t);

        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(transform.position, radius);
    }
}
