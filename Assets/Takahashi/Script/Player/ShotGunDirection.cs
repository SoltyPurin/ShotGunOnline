using UnityEngine;

public class ShotGunDirection : MonoBehaviour
{
    [SerializeField, Header("ショットガンのスプライト")]
    private GameObject _shotGun = default;

    [SerializeField, Header("取得系")]
    private PlayerAiming _playerAiming = default;

    private SpriteRenderer _shotgunMesh = default;

    [SerializeField, Header("プレイヤーのスプライト")]
    private SpriteRenderer _playerSprite = default;

    [SerializeField, Header("マズル・チャージエフェクトの基準(GunBurrel)")]
    private Transform _gunBarrel = default;

    private int _playerSpriteOrderInLayer = default;
    private Vector3 _baseShotgunScale = Vector3.one;
    private Vector3 _baseShotgunLocalPos = Vector3.zero;
    private Vector3 _baseGunBarrelLocalPos = Vector3.zero;
    private bool _hasCachedBaseScale = false;
    private bool _hasCachedGunBarrel = false;
    private float _survivalGunScaleMultiplier = 1f;

    private void Awake()
    {
        CacheBaseScale();
    }

    private void Start()
    {
        CacheBaseScale();
        CacheShotgunRenderer();
        if (_playerSprite != null)
        {
            _playerSpriteOrderInLayer = _playerSprite.sortingOrder;
        }
        ApplyGunScale();
    }

    private void CacheBaseScale()
    {
        if (!_hasCachedBaseScale && _shotGun != null)
        {
            _baseShotgunScale = _shotGun.transform.localScale;
            _baseShotgunLocalPos = _shotGun.transform.localPosition;
            _hasCachedBaseScale = true;
        }

        if (!_hasCachedGunBarrel)
        {
            if (_gunBarrel == null)
            {
                _gunBarrel = transform.Find("GunBurrel");
                if (_gunBarrel == null && _shotGun != null && _shotGun.transform.parent != null)
                {
                    _gunBarrel = _shotGun.transform.parent.Find("GunBurrel");
                }
            }

            if (_gunBarrel != null)
            {
                _baseGunBarrelLocalPos = _gunBarrel.localPosition;
                _hasCachedGunBarrel = true;
            }
        }
    }

    /// <summary>
    /// サバイバルモードの銃巨大化スキルに応じてショットガンの見た目の大きさを変更する。
    /// </summary>
    public void SetSurvivalGunScale(float scaleMultiplier)
    {
        CacheBaseScale();
        _survivalGunScaleMultiplier = Mathf.Clamp(scaleMultiplier, 0.5f, 3.0f);
        ApplyGunScale();
    }

    private void ApplyGunScale()
    {
        if (_shotGun != null && _hasCachedBaseScale)
        {
            _shotGun.transform.localScale = _baseShotgunScale * _survivalGunScaleMultiplier;
        }

        if (_gunBarrel != null && _hasCachedGunBarrel && _hasCachedBaseScale)
        {
            Vector3 offsetFromGunPivot = _baseGunBarrelLocalPos - _baseShotgunLocalPos;
            _gunBarrel.localPosition = _baseShotgunLocalPos + offsetFromGunPivot * _survivalGunScaleMultiplier;
        }
    }

    private void CacheShotgunRenderer()
    {
        if (_shotgunMesh == null && _shotGun != null)
        {
            _shotgunMesh = _shotGun.GetComponent<SpriteRenderer>();
        }
    }

    /// <summary>
    /// ダウン中や死亡中にショットガンの表示を切り替える。
    /// </summary>
    public void SetShotGunVisible(bool visible)
    {
        CacheShotgunRenderer();
        if (_shotgunMesh != null)
        {
            _shotgunMesh.enabled = visible;
        }
    }

    private void FixedUpdate()
    {
        float horizontalDirection = _playerAiming.Direction.x;
        float verticalDirection = _playerAiming.Direction.y;

        if (verticalDirection > 0)
        {
            //上向き
            _shotgunMesh.sortingOrder = _playerSpriteOrderInLayer - 1;
        }
        else
        {
            //下向き
            _shotgunMesh.sortingOrder = _playerSpriteOrderInLayer + 1;
        }

        if(horizontalDirection > 0)
        {
            RotateRight();
        }
        else
        {
            RotateLeft();
        }
    }

    private void RotateRight()
    {
        float rotationY = transform.localRotation.y;
        float rotationX = 0;
        _shotGun.transform.localRotation = Quaternion.Euler(rotationX,rotationY,0);
    }

    private void RotateLeft()
    {
        float rotationY = transform.localRotation.y;
        float rotationX = 180;
        _shotGun.transform.localRotation = Quaternion.Euler(rotationX, rotationY, 0);
    }

}
