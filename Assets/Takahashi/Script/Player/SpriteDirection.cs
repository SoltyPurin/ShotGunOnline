using UnityEngine;
using Unity.Netcode;

/// <summary>
/// プレイヤースプライトを、右スティックの入力によって変更する用のクラス
/// </summary>
public class SpriteDirection : Unity.Netcode.NetworkBehaviour
{
    //右向きか、左向きかを保存するenum
    private enum Direction
    {
        Right,
        Left,
    }

    //回転軸をどうするか
    private enum Shaft
    {
        X,
        Y,
    }

    [SerializeField, Header("取得系")]
    private PlayerAiming _playerAiming = default;

    [SerializeField, Header("正面")]
    private SpriteRenderer _frontSprite = default;

    [SerializeField, Header("背面")]
    private SpriteRenderer _backSprite = default;

    [SerializeField]
    private Shaft _shaft = Shaft.Y;

    private Vector3 _rotation = Vector3.zero;
    private Vector3 _rotationRe = Vector3.zero;

    private bool _isFront = true;
    public bool IsFront
    {
        get { return _isFront; }
    }

    private bool _isFacingLeft;
    public bool IsFacingLeft => _isFacingLeft;

    private bool _isDownFacingOverride;
    private bool _downFaceLeft;
    private bool _downShowBack;

    void Start()
    {
        //回転軸の変更
        switch (_shaft)
        {
            case Shaft.X:
                _rotationRe = new Vector3(180f, 0f, 0f);
                break;
            case Shaft.Y:
                _rotationRe = new Vector3(0, 180f, 0f);
                break;
        }
    }

    /// <summary>
    /// ダウン・死亡時の向き（左右・表裏）を上書き適用する。
    /// </summary>
    public void SetDownFacingOverride(bool active, bool faceLeft, bool showBack = false)
    {
        if (!active)
        {
            _isDownFacingOverride = false;
            return;
        }

        _isDownFacingOverride = true;
        _downFaceLeft = faceLeft;
        _downShowBack = showBack;
        _isFacingLeft = faceLeft;
    }

    public void ResetDownFacingOverride()
    {
        _isDownFacingOverride = false;
    }

    private void LateUpdate()
    {
        SpriteTurnThink();
    }

    private void SpriteTurnThink()
    {
        if (_frontSprite == null || _backSprite == null)
        {
            return;
        }

        if (_isDownFacingOverride)
        {
            ApplyDownFacing();
            return;
        }

        if (_playerAiming == null)
        {
            return;
        }
        //エイム方向を取得
        float direction = _playerAiming.Direction.x;
        float verticalDirection = _playerAiming.Direction.y;

        bool isFront = verticalDirection <= 0;

        if (isFront)
        {
            _isFront = true;
            TurnFront();
        }
        else
        {
            _isFront = false;
            TurnBack();
        }

        //エイム方向が現在と反対を向いた時のみスプライトを反転する。

        if (direction < 0)
        {
            _isFacingLeft = true;
            TurnFrontLeft(isFront);
        }
        else if (direction > 0)
        {
            _isFacingLeft = false;
            TurnFrontRight(isFront);
        }
    }

    private void ApplyDownFacing()
    {
        bool isFront = !_downShowBack;
        _isFront = isFront;
        if (isFront)
        {
            TurnFront();
        }
        else
        {
            TurnBack();
        }

        if (_downFaceLeft)
        {
            TurnFrontLeft(isFront);
        }
        else
        {
            TurnFrontRight(isFront);
        }
    }

    private void TurnBack()
    {
        _frontSprite.enabled = false;
        _backSprite.enabled = true;

    }

    private void TurnFront()
    {
        _frontSprite.enabled = true;
        _backSprite.enabled = false;
    }

    /// <summary>
    /// 右を向く用のメソッド
    /// </summary>
    private void TurnFrontRight(bool isFront)
    {
        if(isFront)
        {
            _frontSprite.transform.localRotation = Quaternion.Euler(_rotation);
        }
        else
        {
            _backSprite.transform.localRotation = Quaternion.Euler(_rotation);
        }
    }

    /// <summary>
    /// 左を向く用のメソッド
    /// </summary>
    private void TurnFrontLeft(bool isFront)
    {
        if(isFront)
        {
            _frontSprite.transform.localRotation = Quaternion.Euler(_rotationRe);
        }
        else
        {
            _backSprite.transform.localRotation = Quaternion.Euler(_rotationRe);
        }
    }
}
