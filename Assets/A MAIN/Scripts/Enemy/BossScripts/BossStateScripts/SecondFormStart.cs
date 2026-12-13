using Unity.Netcode;
using UnityEngine;
/// <summary>
/// ボスの第二形態変移時のステータスアップのメソッド
/// </summary>
public class SecondFormStart : NetworkBehaviour
{
    #region[変数名]
    //---GameObject,Script,Animator等---------------------------------
    [SerializeField]
    private GameObject _secondEffect = default;
    [SerializeField]
    private NavMesh2DAgent _agent = default;
    [SerializeField]
    private BossStateManagement _stateManagement = default;
    [SerializeField]
    private BossHP _bossHP = default;
    [SerializeField]
    private SpriteRenderer _bossSprite = default;
    [SerializeField]
    private BossAnimeManager _animeManager = default;

    //---int,floatなどの数値---------------------------------
    private Color _secondColor = new Color(1, 0.47f, 0.47f);
    [SerializeField,Header("第二段階になった時に加算する値")]
    private float _secondSpeed = 15.0f;

    #endregion

    private void Update()
    {
        _bossSprite.enabled = true;
    }
    /// <summary>
    /// サーバー側（Dedicated Server を含む）で第二形態の移動速度アップ等を確実に適用する。
    /// </summary>
    public void ApplySecondFormOnDedicatedServer()
    {
        if (IsServer && !IsClient)
        {
            if (_animeManager != null) _animeManager.ResetAllTriggers();
            if (_agent != null) _agent.SpeedUp(_secondSpeed);
        }
    }

    [ClientRpc]
    public void ToBESecondFormClientRpc()
    {
        if (_bossSprite != null) _bossSprite.color = _secondColor;
        //_bossHP._isInvincible = true;
        if (_animeManager != null) _animeManager.ResetAllTriggers();
        //_stateManagement.enabled = false;
        if(_secondEffect != null)
        {
            _secondEffect.SetActive(true);
        }
        if (_agent != null) _agent.SpeedUp(_secondSpeed);

    }
}
