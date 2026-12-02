using UnityEngine;

/// <summary>
/// 敵・弾・攻撃判定オブジェクトにアタッチして、サバイバルモード等でプレイヤーへ与えるダメージ量を個別設定するコンポーネント。
/// 未アタッチの既存プレハブは SurvivalDamageResolver が種別ごとのデフォルト攻撃力で自動判定する。
/// </summary>
public class EnemyAttackPower : MonoBehaviour
{
    [Header("攻撃力設定")]
    [Tooltip("この攻撃がプレイヤーに与える基本ダメージ量")]
    [Min(1)] [SerializeField] private int _damageAmount = 10;

    [Tooltip("攻撃の種別（ログ・判定補助用）")]
    [SerializeField] private EnemyAttackType _attackType = EnemyAttackType.NormalContact;

    [Tooltip("中ボスの突進中など、特殊攻撃時のダメージ上書き（0以下なら基本ダメージを使用）")]
    [SerializeField] private int _rushDamageOverride = -1;

    public int DamageAmount => Mathf.Max(1, _damageAmount);
    public EnemyAttackType AttackType => _attackType;
    public int RushDamageOverride => _rushDamageOverride;

    public int ResolveDamage(bool isRushing = false)
    {
        if (isRushing && _rushDamageOverride > 0)
        {
            return _rushDamageOverride;
        }
        return DamageAmount;
    }
}
