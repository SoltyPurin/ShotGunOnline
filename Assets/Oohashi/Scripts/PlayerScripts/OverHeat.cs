using UnityEngine.UI;
using UnityEngine;

public class OverHeat : MonoBehaviour
{
    [SerializeField, Header("プレイヤーの入力ステートを変更するためのスクリプト")]
    private InputPlayerShot _playerInput = default;
    [SerializeField, Header("オーバーヒートまでの最大値")]
    private float _maxHeatValue = 9;
    public float MaxHeatValue
    {
        get { return _maxHeatValue; }
    }
    [SerializeField, Header("オバヒ減算に乗算する値")]
    private float _substructionMultiplier = 1.0f;
    [SerializeField, Header("完全オーバーヒートした時の減算に乗算する値")]
    private float _overHeatSubstructionMultiplier = 2.0f;
    [SerializeField, Header("オバヒのアニメーション")]
    private Animator _overHeatAnimator = default;
    [SerializeField,Header("効果音再生")]
    private PlayerSEControlScript _seScript = default;
    //前のオバヒ減算値を保存
    private float _tempMultiplier = 0.0f;
    //現在のオバヒの値
    private float _initHeatGage = 0;
    public float InitHeatGageValue
    {
        get { return _initHeatGage; }
    }

    private float _complementValue = 0.0f;
    public float ComplementValue
    {
        get { return _complementValue; }
    }
    //オーバーヒート中か否か
    private bool _isOverHeating = false;
    //サバイバルモード用: オーバーヒート中の冷却速度倍率（1未満で冷却時間が長くなる）
    private float _survivalOverHeatCoolSpeedMultiplier = 1.0f;

    public void SetSurvivalOverHeatCoolSpeedMultiplier(float multiplier)
    {
        _survivalOverHeatCoolSpeedMultiplier = Mathf.Clamp(multiplier, 0.25f, 3.0f);
    }

    /// <summary>
    /// オーバーヒートゲージを加算する（通常1、SMG連射時は軽量加算）
    /// </summary>
    public void ShotCountPlus(float amount = 1f)
    {
        _initHeatGage += Mathf.Max(0f, amount);
    }

    private void FixedUpdate()
    {
        _complementValue = _initHeatGage / _maxHeatValue;
        //オバヒゲージが0以上の時に減算していく
        if (_initHeatGage >= 0)
        {
            float coolScale = _isOverHeating ? _survivalOverHeatCoolSpeedMultiplier : 1.0f;
            _initHeatGage -= Time.fixedDeltaTime * _substructionMultiplier * coolScale;
        }

        //現在のオバヒゲージが最大値以上になってなおかつオバヒ中でないときに実行
        if(_initHeatGage >= _maxHeatValue && !_isOverHeating)
        {
            //オーバーヒートのフラグをON
            _isOverHeating = true;
            //ステートをオバーヒートにする
            _playerInput.ShootState = ShootState.OverHeat;
            //-----------ここから次のコメントアウトまででゲージ減算の値を入れ替える
            _tempMultiplier = _substructionMultiplier;
            _substructionMultiplier = _overHeatSubstructionMultiplier;
            _overHeatSubstructionMultiplier = _tempMultiplier;
            //-----------
            //オバヒのアニメーションを再生
            _overHeatAnimator.SetTrigger("Start");
            //オバヒの効果音を再生
            _seScript.PlayTheOverHeat();

            if (SurvivalModeManager.Instance != null && _playerInput != null && _playerInput.IsLocalControl)
            {
                SurvivalModeManager.Instance.ReportLocalOverHeat(transform.position);
            }
        }
        //オバヒのゲージが0以下になってなおかつオバヒ中で合った場合実行
        else if(_initHeatGage <= 0 && _isOverHeating)
        {
            //ステートを射撃可能に変える
            _playerInput.ShootState = ShootState.CanShoot;
            //-----------ここから次のコメントアウトまででゲージ減算の値を入れ替える
            _tempMultiplier = _substructionMultiplier;
            _substructionMultiplier = _overHeatSubstructionMultiplier;
            _overHeatSubstructionMultiplier = _tempMultiplier;
            //-----------
            //オーバーヒートのフラグをOFF
            _isOverHeating = false;
            //オバヒのアニメーションのトリガーをリセット
            _overHeatAnimator.ResetTrigger("Start");
            //オバヒのアニメーションのWaitを再生
            _overHeatAnimator.SetTrigger("Wait");
        }
    }

    /// <summary>
    /// オーバーヒートゲージを指定割合（0〜1）だけ即座に冷却する（ヒートベント等の強化用）。
    /// </summary>
    public void CoolDownByRatio(float ratio01)
    {
        float clamped = Mathf.Clamp01(ratio01);
        if (clamped <= 0f) return;
        _initHeatGage = Mathf.Max(0f, _initHeatGage - _maxHeatValue * clamped);
    }

    /// <summary>
    /// オーバーヒートゲージおよび状態を即座にリセットする（デバッグ用・外部制御用）
    /// </summary>
    public void ResetOverHeat()
    {
        _initHeatGage = 0f;
        if (_isOverHeating)
        {
            _isOverHeating = false;
            if (_playerInput != null)
            {
                _playerInput.ShootState = ShootState.CanShoot;
            }
            if (_tempMultiplier > 0f)
            {
                _substructionMultiplier = _tempMultiplier;
            }
            if (_overHeatAnimator != null)
            {
                _overHeatAnimator.ResetTrigger("Start");
                _overHeatAnimator.SetTrigger("Wait");
            }
        }
    }
}
