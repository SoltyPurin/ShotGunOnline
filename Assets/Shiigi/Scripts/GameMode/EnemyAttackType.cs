/// <summary>
/// 敵の攻撃種別。敵の種類・攻撃方法ごとに異なるダメージ量を割り当てるために使用する。
/// </summary>
public enum EnemyAttackType
{
    NormalContact = 0,
    EnemyBullet = 1,
    MirrorBullet = 2,
    Explosion = 3,
    MediumBossContact = 4,
    MediumBossRush = 5,
    BossAttack = 6,
    Hazard = 7,
}
