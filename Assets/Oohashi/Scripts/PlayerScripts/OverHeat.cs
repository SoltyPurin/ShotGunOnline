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
    //サバイバルモード用: オーバーヒート持続時間の明示上書き（0以下で通常計算）
    private float _survivalOverHeatDurationOverride = 0f;
    //サバイバルモード用(SMG): 撃ち止めてから冷却が始まるまでの残り待機時間
    private float _survivalCoolDelayRemaining = 0f;

    public void SetSurvivalOverHeatDurationOverride(float durationSeconds)
    {
        _survivalOverHeatDurationOverride = Mathf.Max(0f, durationSeconds);
    }

    /// <summary>
    /// オーバーヒートゲージを加算する（通常1）
    /// </summary>
    public void ShotCountPlus(float amount = 1f)
    {
        _initHeatGage += Mathf.Max(0f, amount);
    }

    /// <summary>
    /// SMG連射用: プレハブの最大ゲージ値に合わせて指定秒数連続発射でオーバーヒートするよう1発分の熱を加算し、
    /// 撃ち止め後の冷却開始ディレイを設定する。
    /// </summary>
    public void AddSmgShotHeat(float shotIntervalSeconds, float targetSecondsToOverheat = 4f, float coolDelaySeconds = 0.65f)
    {
        if (_isOverHeating) return;
        float safeInterval = Mathf.Max(0.02f, shotIntervalSeconds);
        float safeTargetSec = Mathf.Max(1f, targetSecondsToOverheat);
        float safeDelay = Mathf.Max(0f, coolDelaySeconds);

        // 冷却ディレイが射撃間隔以上ある場合は連射中の冷却が止まるため、純粋に目標秒数で満タンになる量だけ加算する
        float activeCoolPerSecond = safeDelay >= safeInterval ? 0f : Mathf.Max(0f, _substructionMultiplier);
        float requiredHeatPerSecond = activeCoolPerSecond + (_maxHeatValue / safeTargetSec);
        _initHeatGage += requiredHeatPerSecond * safeInterval;
        _survivalCoolDelayRemaining = Mathf.Max(_survivalCoolDelayRemaining, safeDelay);
    }

    private void FixedUpdate()
    {
        _complementValue = _initHeatGage / _maxHeatValue;
        //オバヒゲージが0以上の時に減算していく（非オバヒ時で冷却ディレイ中なら待機）
        if (_initHeatGage >= 0)
        {
            if (!_isOverHeating && _survivalCoolDelayRemaining > 0f)
            {
                _survivalCoolDelayRemaining = Mathf.Max(0f, _survivalCoolDelayRemaining - Time.fixedDeltaTime);
            }
            else
            {
                float coolPerSecond = (_isOverHeating && _survivalOverHeatDurationOverride > 0.05f)
                    ? (_maxHeatValue / _survivalOverHeatDurationOverride)
                    : _substructionMultiplier;
                _initHeatGage -= Time.fixedDeltaTime * coolPerSecond;
            }
        }

        //現在のオバヒゲージが最大値以上になってなおかつオバヒ中でないときに実行
        if(_initHeatGage >= _maxHeatValue && !_isOverHeating)
        {
            //オーバーヒートのフラグをON
            _isOverHeating = true;
            _survivalCoolDelayRemaining = 0f;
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
