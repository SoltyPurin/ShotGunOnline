using UnityEngine;
using System.Collections;
using UnityEngine.SceneManagement;
using Unity.Netcode;

public class PlayerHP : NetworkBehaviour
{
    [SerializeField, Header("ダウンしてるアニメを再生するためのアニメーター")]
    private PlayerAnimation _animationClass = default;
    [SerializeField,Header("体力")]
    private int _hpValue = 5;

    private GameObject _playerObject = default;

    private PlayerMove _playerMove = default;

    private InputPlayerShot _inputShot = default;

    private bool _isZombiMode = false;

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        _playerObject = this.gameObject;
        ZombiWave zombi = FindAnyObjectByType<ZombiWave>();
        if( zombi != null)
        {
            _isZombiMode = true;
        }
    }

    public void TakeDamage()
    {
        if (!_isZombiMode)
        {
            return;
        }
        _hpValue--;
        if (_hpValue <= 0)
        {
            _inputShot.DeathMethod();
            _playerMove.DeathMethod();
            _animationClass.Down();
        }
    }
}
