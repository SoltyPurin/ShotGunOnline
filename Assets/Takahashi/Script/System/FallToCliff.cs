using UnityEngine;
using System.Collections;

public class FallToCliff : MonoBehaviour
{
    [SerializeField, Header("床として判定するレイヤー")]
    private LayerMask _groundLayer;

    [SerializeField, Header("足元判定の横幅")]
    private float _groundCheckWidth = 0.5f;

    [SerializeField, Header("足元判定の高さ")]
    private float _groundCheckHeight = 0.1f;

    [SerializeField, Header("足元判定の待機時間")]
    private float _fallCheckDelay = 0.1f;

    private WaveTransition _waveTransition = default;

    // シーン内で有効な FallToCliff の数と床レイヤー（オフフロア安全チェック用）
    private static int s_activeCount = 0;
    private static int s_combinedGroundLayerMask = 0;
    private static WaveTransition s_activeWaveTransition = null;
    public static bool HasActiveFallToCliff => s_activeCount > 0;
    public static bool IsWaveChanging => s_activeWaveTransition != null && s_activeWaveTransition.IsWaveChangeMoment;

    public static bool HasGroundAt(Vector2 position, float boxWidth = 0.5f, float boxHeight = 0.5f)
    {
        int mask = s_combinedGroundLayerMask;
        if (mask == 0)
        {
            int tileMapLayer = LayerMask.NameToLayer("TileMap");
            mask = tileMapLayer >= 0 ? (1 << tileMapLayer) : (1 << 3);
        }
        return Physics2D.OverlapBox(position, new Vector2(boxWidth, boxHeight), 0f, mask) != null;
    }

    private void Awake()
    {
        // インスペクター未設定（Nothing=0）の場合は TileMap レイヤー(Layer 3)を既定値として設定
        if (_groundLayer.value == 0)
        {
            int tileMapLayer = LayerMask.NameToLayer("TileMap");
            _groundLayer = tileMapLayer >= 0 ? (1 << tileMapLayer) : (1 << 3);
        }
    }

    private void OnEnable()
    {
        s_activeCount++;
        s_combinedGroundLayerMask |= _groundLayer.value;
    }

    private void OnDisable()
    {
        s_activeCount = Mathf.Max(0, s_activeCount - 1);
        if (s_activeCount == 0)
        {
            s_combinedGroundLayerMask = 0;
        }
    }

    private void Start()
    {
        GameObject waveManObj = GameObject.FindWithTag("WaveManager");
        if (waveManObj != null)
        {
            _waveTransition = waveManObj.GetComponent<WaveTransition>();
            if (_waveTransition != null)
            {
                s_activeWaveTransition = _waveTransition;
            }
        }
    }

    private void OnTriggerExit2D(Collider2D collision)
    {
        // ステージ切り替え等でこのMapオブジェクト自体が非アクティブ化された際のOnTriggerExit2Dではコルーチンを起動しない
        if (!isActiveAndEnabled || !gameObject.activeInHierarchy)
        {
            return;
        }

        if (collision == null || !collision.gameObject.scene.isLoaded)
        {
            return;
        }

        if (_waveTransition != null && _waveTransition.IsWaveChangeMoment)
        {
            return;
        }

        EntityFall entityFall = collision.GetComponent<EntityFall>();
        if (entityFall == null) return;

        // 1. プレイヤーの落下判定
        PlayerHoleFall playerFall = collision.GetComponentInParent<PlayerHoleFall>();
        if (playerFall != null)
        {
            StartCoroutine(PlayerFallCheck(collision, playerFall));
            return;
        }

        // 2. 敵（Layer 6: Enemy）の落下判定（サーバー権威またはオフライン時のみ実行し、クライアント側の誤落下アニメを防止）
        if (collision.gameObject.layer == 6)
        {
            if (LightweightEnemyHandle.IsServerOrOffline)
            {
                StartCoroutine(DeathCheck(collision, entityFall));
            }
        }
        // 3. 岩（StoneFallToCliff）の落下判定（サーバー権威またはオフライン時のみ実行し、ClientRpc で全端末へ同期）
        else if (collision.GetComponent<StoneFallToCliff>() != null)
        {
            if (LightweightEnemyHandle.IsServerOrOffline)
            {
                StartCoroutine(StoneFall(collision, entityFall));
            }
        }
    }

    private IEnumerator PlayerFallCheck(Collider2D playerCollider, PlayerHoleFall playerFall)
    {
        // 床の出現・Colliderの更新を待つ
        yield return new WaitForSeconds(_fallCheckDelay);

        if (playerCollider == null || playerFall == null || !playerCollider.gameObject.activeInHierarchy)
        {
            yield break;
        }

        if (_waveTransition != null && _waveTransition.IsWaveChangeMoment)
        {
            yield break;
        }

        // プレイヤーの現在のCollider情報を取得
        Bounds bounds = playerCollider.bounds;

        // 足元を調べるための判定範囲
        Vector2 checkPosition = new Vector2(
            bounds.center.x,
            bounds.min.y - 0.02f
        );

        Vector2 checkSize = new Vector2(
            Mathf.Min(bounds.size.x, _groundCheckWidth),
            _groundCheckHeight
        );

        // 現在の足元に床があるか確認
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

        playerFall.Fall();
    }

    private IEnumerator StoneFall(Collider2D collision, EntityFall entityFall)
    {
        yield return new WaitForSeconds(_fallCheckDelay);
        if (collision == null || !collision || !collision.enabled || !collision.gameObject.activeInHierarchy) yield break;
        if (_waveTransition != null && _waveTransition.IsWaveChangeMoment) yield break;

        // 見下ろし2Dのため、コライダー中心で足元の床有無を判定（上端抜け時の床誤検出を防止）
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


        StoneFallToCliff stoneFall = collision.GetComponent<StoneFallToCliff>();
        if (stoneFall != null)
        {
            stoneFall.Fall();
        }
        else if (entityFall != null)
        {
            entityFall.Fall();
        }
    }

    private IEnumerator DeathCheck(Collider2D collision, EntityFall entityFall)
    {
        yield return new WaitForSeconds(_fallCheckDelay);
        if (collision == null || !collision || !collision.enabled || !collision.gameObject.activeInHierarchy) yield break;
        if (entityFall == null || !LightweightEnemyHandle.IsServerOrOffline) yield break;
        if (_waveTransition != null && _waveTransition.IsWaveChangeMoment) yield break;

        // 見下ろし2Dのため、コライダー中心で足元の床有無を判定（上端抜け時に bounds.min.y - 0.02f が元の床を誤検出するのを防止）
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

        EnemyTakeDamage enemyTakeDamage = collision.GetComponent<EnemyTakeDamage>();
        if (enemyTakeDamage == null || enemyTakeDamage.IsDead)
        {
            yield break;
        }

        EnemyMove enemyMove = collision.GetComponent<EnemyMove>();
        if (enemyMove != null)
        {
            if (enemyMove.EnemyState == EnemyState.roadKill || enemyMove.EnemyState == EnemyState.fall)
            {
                yield break;
            }
            if (enemyMove is ArmorMove armorMove && armorMove.IsFallingOrDead)
            {
                yield break;
            }
        }

        BombProtocol bomb = collision.GetComponent<BombProtocol>();
        if (bomb != null && bomb.IsExplosion)
        {
            yield break;
        }
        entityFall.Fall();
    }
}
