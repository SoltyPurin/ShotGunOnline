using UnityEngine;

/// <summary>
/// プレイヤーのアニメーションを管理するスクリプト
/// </summary>
public class PlayerAnimation : MonoBehaviour
{
    [SerializeField, Header("正面のアニメーター")]
    private Animator _frontAnim = default;

    [SerializeField, Header("背面のアニメーター")]
    private Animator _backAnim = default;

    [SerializeField, Header("スプライトマネージャーのアニメータ")]
    private Animator _spriteManagerAnim = default;

    [SerializeField, Header("ソウルゲット時のエフェクト")]
    private Animator _soulGetEffect = default;

    private void Start()
    {
        //アニメーションBoolの初期化
        _frontAnim.SetBool("KnockBack", false);
        _frontAnim.SetBool("Run", false);
        _frontAnim.SetBool("Wait", false);
        _frontAnim.SetBool("isDown", false);
        _frontAnim.SetBool("isKneeling", false);
        _frontAnim.SetFloat("KneelSpeed", 0f);
        _backAnim.SetBool("KnockBack", false);
        _backAnim.SetBool("Run", false);
        _backAnim.SetBool("Wait", false);
        _backAnim.SetBool("isDown", false);
        _backAnim.SetBool("isKneeling", false);
        _backAnim.SetFloat("KneelSpeed", 0f);
    }

    /// <summary>
    /// 待機状態のアニメーション遷移
    /// </summary>
    public void Wait()
    {
        _frontAnim.SetBool("Run", false);
        _frontAnim.SetBool("KnockBack", false);
        _backAnim.SetBool("Run", false);
        _backAnim.SetBool("KnockBack", false);
    }

    /// <summary>
    /// 走るアニメーションの遷移
    /// </summary>
    /// <param name="Speed">アニメーションスピードを代入０～１</param>
    public void Run(float Speed)
    {
        _frontAnim.SetBool("Run", true);
        _backAnim.SetBool("Run", true);
        _frontAnim.SetFloat("RunSpeed", Speed);
        _backAnim.SetFloat("RunSpeed", Speed);
    }

    /// <summary>
    /// ノックバック状態のアニメーション遷移
    /// </summary>
    public void KnockBack()
    {
        _frontAnim.SetBool("KnockBack", true);
        _backAnim.SetBool("KnockBack", true);
    }

    /// <summary>
    /// ソウルゲット時のアニメーション遷移
    /// </summary>
    public void SoulGet()
    {
        _soulGetEffect.SetTrigger("Get");
        _spriteManagerAnim.SetTrigger("Flash");
    }

    public void Down()
    {
        SetDown(true);
    }

    /// <summary>
    /// 完全ダウン（うつ伏せ・復活不可）状態のアニメーション遷移
    /// </summary>
    public void SetDown(bool isDown)
    {
        if (_frontAnim != null)
        {
            _frontAnim.SetBool("Run", false);
            _frontAnim.SetBool("KnockBack", false);
            if (isDown)
            {
                _frontAnim.SetBool("isKneeling", false);
                _frontAnim.SetFloat("KneelSpeed", 0f);
            }
            _frontAnim.SetBool("isDown", isDown);
        }
        if (_backAnim != null)
        {
            _backAnim.SetBool("Run", false);
            _backAnim.SetBool("KnockBack", false);
            if (isDown)
            {
                _backAnim.SetBool("isKneeling", false);
                _backAnim.SetFloat("KneelSpeed", 0f);
            }
            _backAnim.SetBool("isDown", isDown);
        }
    }

    /// <summary>
    /// 復活可能ダウン（片膝つき歩き）状態のアニメーション遷移
    /// </summary>
    public void SetKneelDown(bool isKneeling, float moveSpeed = 0f)
    {
        if (_frontAnim != null)
        {
            _frontAnim.SetBool("Run", false);
            _frontAnim.SetBool("KnockBack", false);
            if (isKneeling)
            {
                _frontAnim.SetBool("isDown", false);
            }
            _frontAnim.SetBool("isKneeling", isKneeling);
            _frontAnim.SetFloat("KneelSpeed", isKneeling ? moveSpeed : 0f);
        }
        if (_backAnim != null)
        {
            _backAnim.SetBool("Run", false);
            _backAnim.SetBool("KnockBack", false);
            if (isKneeling)
            {
                _backAnim.SetBool("isDown", false);
            }
            _backAnim.SetBool("isKneeling", isKneeling);
            _backAnim.SetFloat("KneelSpeed", isKneeling ? moveSpeed : 0f);
        }
    }

    /// <summary>
    /// 片膝歩きアニメーションの再生速度を更新（停止時 0、移動時 > 0）
    /// </summary>
    public void SetKneelMoveSpeed(float speed)
    {
        if (_frontAnim != null)
        {
            _frontAnim.SetFloat("KneelSpeed", speed);
        }
        if (_backAnim != null)
        {
            _backAnim.SetFloat("KneelSpeed", speed);
        }
    }
}