using Unity.Netcode;
using UnityEngine;

/// <summary>
/// 敵をプレイヤーのいる向きに変えるスクリプト
/// </summary>
public class EnemyLookToPlayer : MonoBehaviour
{
    private GameObject _player = default;

    private readonly string PLAYER = "Player";

    [SerializeField, Header("反転させるオブジェクト(スプライト)")]
    protected GameObject _sprite = default;
    [SerializeField]
    private BossStateManagement _stateManagement = default;
    [SerializeField]
    private BossMachPunch _machPunch = default;

    private Vector2 _leftRotation = new Vector3(0, 180f, 0);
    private bool _isBoss = false;
    private int _facingDir = 0; // -1 = Left, +1 = Right, 0 = Unset
    private float _lookTimer = 0f;
    private const float LookUpdateInterval = 0.12f;

    public virtual void Start()
    {
        _isBoss = this.gameObject.CompareTag("Boss");
        _lookTimer = Random.Range(0f, LookUpdateInterval);
        _player = EnemyMove.FindNearestTargetablePlayer(transform.position);
    }

    private void FixedUpdate()
    {
        if (_isBoss)
        {
            BossLook();
        }
        else
        {
            _lookTimer += Time.fixedDeltaTime;
            if (_lookTimer < LookUpdateInterval) return;
            _lookTimer = 0f;
            EnemyLook();
        }
    }

    public void EnemyLook()
    {
        _player = EnemyMove.FindNearestTargetablePlayer(transform.position);
        if (_player == null) return;

        float direction = (_player.transform.position.x - this.transform.position.x);
        if (direction > 0f)
        {
            if (_facingDir != 1)
            {
                _facingDir = 1;
                TurnRight();
            }
        }
        else
        {
            if (_facingDir != -1)
            {
                _facingDir = -1;
                TurnLeft();
            }
        }
    }

    private GameObject FindNearestPlayer()
    {
        return EnemyMove.FindNearestTargetablePlayer(transform.position);
    }

    public void BossLook()
    {
        if (_stateManagement == null) return;

        // サーバー側で追跡中のターゲットがあれば優先し、なければ最寄りの有効プレイヤーを向く
        _player = EnemyMove.IsTargetablePlayer(_stateManagement.Player)
            ? _stateManagement.Player
            : FindNearestPlayer();
        if (_player == null) return;

        bool jumpAttack = _stateManagement._currentState == BossStateManagement.BossState.JumpAtack;
        bool cooldown = _stateManagement._currentState == BossStateManagement.BossState.Cooldown;
        bool punch = _machPunch != null && _machPunch._lockRotate;
        bool drop = _stateManagement._currentState == BossStateManagement.BossState.Drop;

        if (!jumpAttack && !punch && !cooldown && !drop)
        {
            float bossDirection = (_player.transform.position.x - this.transform.position.x);
            if (bossDirection > 0)
            {
                TurnRight();
            }
            else
            {
                TurnLeft();
            }
        }
    }

    public virtual void TurnLeft()
    {
        if (_sprite != null)
        {
            _sprite.transform.localRotation = Quaternion.Euler(_leftRotation);
        }
    }

    public virtual void TurnRight()
    {
        if (_sprite != null)
        {
            _sprite.transform.localRotation = Quaternion.Euler(Vector2.zero);
        }
    }
}
