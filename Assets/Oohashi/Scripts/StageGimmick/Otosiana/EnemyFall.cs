using System.Collections;
using System.Collections.Generic;
using Unity.Loading;
using UnityEngine;

public class EnemyFall : MonoBehaviour
{
    private readonly string PLAYERTAGNAME = "Player";
    private readonly string ENEMYBULLETNAME = "EnemyBullet";
    [SerializeField, Header("ギミックが湧くスクリプト")]
    private WaveGimmickSpawn _waveGimmick = default;

    [SerializeField, Header("床として判定するレイヤー")]
    private LayerMask _groundLayer;

    [SerializeField, Header("足元判定の横幅")]
    private float _groundCheckWidth = 0.5f;

    [SerializeField, Header("足元判定の高さ")]
    private float _groundCheckHeight = 0.1f;

    [SerializeField, Header("足元判定の待機時間")]
    private float _fallCheckDelay = 0.1f;



    //---アニメーターのトリガー---//
    private readonly string FALLTRIGGER = "Fall";
    //---敵のタグの名前---//
    private readonly string STONETAGNAME = "Stone";
    private readonly string BOSSTAGNAME = "Boss";
    private readonly string ARMORTAGNAME = "Armor";
    private readonly string MEDIUMARMORTAGNAME = "MediumArmor";
    //---コルーチンの名前---//
    private readonly string RESPAWNFALLHOLE = "RespawnFallHole";
    private readonly string BOSSFALLCOROUTINE = "HoleFallMethod";


    private void OnCollisionEnter2D(Collision2D collision)
    {
        if (!isActiveAndEnabled || !gameObject.activeInHierarchy) return;
        if (collision == null || collision.gameObject == null) return;

        bool cantFallObject = collision.gameObject.CompareTag(ENEMYBULLETNAME) || collision.gameObject.CompareTag(PLAYERTAGNAME);
        if (!cantFallObject)
        {
            if (!LightweightEnemyHandle.IsServerOrOffline) return;
            Collider2D col = collision.gameObject.GetComponent<Collider2D>();
            if (col != null)
            {
                // 0.1秒の待機中に突進終了・ノックバック終了しても取りこぼさないよう接触瞬間の状態を記録
                ArmorMove armorAtContact = collision.gameObject.GetComponent<ArmorMove>();
                EnemyKnockBack kbAtContact = collision.gameObject.GetComponent<EnemyKnockBack>();
                bool wasRushingAtContact = armorAtContact != null && armorAtContact.InitState == ArmorState.Rush;
                bool wasKnockedBackAtContact = (kbAtContact != null && kbAtContact.CanKnockBack)
                    || (armorAtContact != null && armorAtContact.EnemyState == EnemyState.knockback);
                StartCoroutine(FallCheckAndDoMethod(col, wasRushingAtContact, wasKnockedBackAtContact));
            }
        }
    }

    /// <summary>
    /// 受け取ったオブジェクトを落下させる
    /// </summary>
    /// <param name="collision">落下させるオブジェクト</param>
    private IEnumerator FallCheckAndDoMethod(Collider2D collision, bool wasRushingAtContact = false, bool wasKnockedBackAtContact = false)
    {
        // 床の出現・Colliderの更新を待つ
        yield return new WaitForSeconds(_fallCheckDelay);

        if (collision == null || !collision || !collision.enabled || !collision.gameObject.activeInHierarchy)
        {
            yield break;
        }

        // 見下ろし2Dのため、コライダー中心で床有無を判定
        Bounds bounds = collision.bounds;
        Vector2 checkPosition = bounds.center;
        Vector2 checkSize = new Vector2(
            Mathf.Min(bounds.size.x, _groundCheckWidth),
            Mathf.Min(bounds.size.y, Mathf.Max(_groundCheckHeight, _groundCheckWidth))
        );

        Collider2D ground = Physics2D.OverlapBox(
            checkPosition,
            checkSize,
            0f,
            _groundLayer
        );

        if (ground != null)
        {
            yield break;
        }

        EnemyKnockBack enKnockback = collision.gameObject.GetComponent<EnemyKnockBack>();
        EnemyTakeDamage existingTakeDamage = collision.gameObject.GetComponent<EnemyTakeDamage>();
        if (existingTakeDamage != null && existingTakeDamage.IsDead)
        {
            yield break;
        }

        // 盾持ち・中ボスの落とし穴判定（突進中または吹き飛び中のみ落下させる）
        if (collision.CompareTag(ARMORTAGNAME) || collision.CompareTag(MEDIUMARMORTAGNAME))
        {
            ArmorMove armorMove = collision.gameObject.GetComponent<ArmorMove>();
            if (armorMove != null && armorMove.IsFallingOrDead)
            {
                yield break;
            }

            bool wasRushing = wasRushingAtContact || (armorMove != null && armorMove.InitState == ArmorState.Rush);
            bool wasKnockedBack = wasKnockedBackAtContact
                || (enKnockback != null && enKnockback.CanKnockBack)
                || (armorMove != null && armorMove.EnemyState == EnemyState.knockback);

            if (wasRushing || wasKnockedBack)
            {
                if (enKnockback != null) enKnockback.Fall();
                collision.gameObject.transform.position = this.gameObject.transform.position;

                BossFallToCliffAndHole bossFall = collision.gameObject.GetComponent<BossFallToCliffAndHole>();
                if (bossFall != null)
                {
                    bossFall.Fall();
                }
                else
                {
                    EnemyFallToCliff enemyFallToCliff = collision.gameObject.GetComponent<EnemyFallToCliff>();
                    if (enemyFallToCliff != null)
                    {
                        enemyFallToCliff.Fall();
                    }
                    else if (existingTakeDamage != null)
                    {
                        existingTakeDamage.FallDamage();
                    }
                }
            }
            else if (armorMove != null)
            {
                armorMove.ContactWithSomethingDuring();
            }
            yield break;
        }

        // 吹き飛び中であれば落下させる
        if (enKnockback != null && enKnockback.CanKnockBack)
        {
            enKnockback.Fall();
            collision.gameObject.transform.position = this.gameObject.transform.position;
            if (collision.gameObject.CompareTag(STONETAGNAME))
            {
                StoneFallToCliff stoneFall = collision.gameObject.GetComponent<StoneFallToCliff>();
                if (stoneFall != null)
                {
                    stoneFall.TriggerFallServer(useSnapPosition: true, snapPosition: this.gameObject.transform.position, destroyDelaySeconds: 1.5f);
                }
                else
                {
                    Animator animator = collision.gameObject.GetComponent<Animator>();
                    if (animator != null)
                    {
                        animator.enabled = true;
                        animator.SetTrigger(FALLTRIGGER);
                    }
                    StartCoroutine(StoneDestroy(collision.gameObject));
                }
            }
            else if (collision.gameObject.CompareTag(BOSSTAGNAME))
            {
                if (_waveGimmick != null)
                {
                    _waveGimmick.StartCoroutine(RESPAWNFALLHOLE);
                }
                BossFallToCliffAndHole bossFall = collision.gameObject.GetComponent<BossFallToCliffAndHole>();
                if (bossFall != null)
                {
                    bossFall.Fall();
                }
                else if (existingTakeDamage != null)
                {
                    existingTakeDamage.FallDamage();
                }
            }
            else
            {
                EnemyFallToCliff enemyFallToCliff = collision.gameObject.GetComponent<EnemyFallToCliff>();
                if (enemyFallToCliff != null)
                {
                    enemyFallToCliff.Fall();
                }
                else if (existingTakeDamage != null)
                {
                    existingTakeDamage.FallDamage();
                }
            }
        }
    }

    /// <summary>
    /// 突撃中の盾持ちが落とし穴に触れた時のメソッド
    /// </summary>
    /// <param name="armorMove">盾持ちのステート取得</param>
    /// <param name="collision">盾持ちのゲームオブジェクト</param>
    private void RushArmorCollisionHole(ArmorMove armorMove,GameObject collision)
    {
        if(armorMove.InitState == ArmorState.Rush)
        {
            ArmorTakeDamage takeDamage = collision.gameObject.GetComponent<ArmorTakeDamage>();
            if(takeDamage != null)
            {
                takeDamage.FallDamage();
            }
        }
    }

    /// <summary>
    /// 岩の落下アニメーションを再生してから消すコルーチン
    /// </summary>
    /// <param name="hitObject">岩のゲームオブジェクト</param>
    /// <returns></returns>
    private IEnumerator StoneDestroy(GameObject hitObject)
    {
        yield return new WaitForSecondsRealtime(1);
        Destroy(hitObject.gameObject);
    }
}
