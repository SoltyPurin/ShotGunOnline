using System;
using UnityEngine;

/// <summary>
/// サバイバルモードにおける敵種別・攻撃種別ごとのデフォルト攻撃力テーブル。
/// EnemyAttackPower が未アタッチの既存プレハブに対して適用される。
/// </summary>
[Serializable]
public struct SurvivalDamageTable
{
    [Tooltip("通常の雑魚敵との接触ダメージ")]
    [Min(1)] public int NormalContactDamage;

    [Tooltip("敵の通常弾（EnemyBullet）のダメージ")]
    [Min(1)] public int EnemyBulletDamage;

    [Tooltip("ボスの反射弾（MirrorBullet）のダメージ")]
    [Min(1)] public int MirrorBulletDamage;

    [Tooltip("爆弾・爆発攻撃のダメージ")]
    [Min(1)] public int ExplosionDamage;

    [Tooltip("中ボス（MediumArmor）の通常接触ダメージ")]
    [Min(1)] public int MediumBossContactDamage;

    [Tooltip("中ボス（MediumArmor）の突進攻撃ダメージ")]
    [Min(1)] public int MediumBossRushDamage;

    [Tooltip("ボス（Boss）の攻撃・接触ダメージ")]
    [Min(1)] public int BossAttackDamage;

    [Tooltip("その他ギミック・ハザードのダメージ")]
    [Min(1)] public int HazardDamage;

    public static SurvivalDamageTable Default => new SurvivalDamageTable
    {
        NormalContactDamage = 10,
        EnemyBulletDamage = 15,
        MirrorBulletDamage = 20,
        ExplosionDamage = 25,
        MediumBossContactDamage = 20,
        MediumBossRushDamage = 30,
        BossAttackDamage = 35,
        HazardDamage = 15,
    };

    public int GetDamage(EnemyAttackType attackType)
    {
        return attackType switch
        {
            EnemyAttackType.EnemyBullet => Mathf.Max(1, EnemyBulletDamage),
            EnemyAttackType.MirrorBullet => Mathf.Max(1, MirrorBulletDamage),
            EnemyAttackType.Explosion => Mathf.Max(1, ExplosionDamage),
            EnemyAttackType.MediumBossContact => Mathf.Max(1, MediumBossContactDamage),
            EnemyAttackType.MediumBossRush => Mathf.Max(1, MediumBossRushDamage),
            EnemyAttackType.BossAttack => Mathf.Max(1, BossAttackDamage),
            EnemyAttackType.Hazard => Mathf.Max(1, HazardDamage),
            _ => Mathf.Max(1, NormalContactDamage),
        };
    }
}

/// <summary>
/// 接触した敵・弾・攻撃オブジェクトから、サバイバルモードでプレイヤーに与える最終ダメージ量を解決する。
/// </summary>
public static class SurvivalDamageResolver
{
    public static int ResolveDamage(
        GameObject attacker,
        EnemyAttackType hintType,
        SurvivalDamageTable table)
    {
        if (table.NormalContactDamage <= 0)
        {
            table = SurvivalDamageTable.Default;
        }

        if (attacker != null)
        {
            bool isRushing = hintType == EnemyAttackType.MediumBossRush;
            if (!isRushing && attacker.TryGetComponent<ArmorMove>(out var armorMove))
            {
                isRushing = armorMove.InitState == ArmorState.Rush;
            }

            // 個別に EnemyAttackPower がアタッチされていれば最優先で採用
            var attackPower = attacker.GetComponent<EnemyAttackPower>() ?? attacker.GetComponentInParent<EnemyAttackPower>();
            if (attackPower != null)
            {
                return attackPower.ResolveDamage(isRushing);
            }

            // 未アタッチの既存プレハブはコンポーネント・タグから自動判別
            EnemyAttackType detectedType = DetectAttackType(attacker, hintType, isRushing);
            return table.GetDamage(detectedType);
        }

        return table.GetDamage(hintType);
    }

    private static EnemyAttackType DetectAttackType(GameObject attacker, EnemyAttackType hintType, bool isRushing)
    {
        if (hintType != EnemyAttackType.NormalContact)
        {
            return hintType;
        }

        if (attacker.CompareTag("MirrorBullet"))
        {
            return EnemyAttackType.MirrorBullet;
        }

        if (attacker.CompareTag("EnemyBullet") || attacker.GetComponent<EnemyShotBullet>() != null)
        {
            return EnemyAttackType.EnemyBullet;
        }

        if (attacker.CompareTag("MediumArmor") ||
            attacker.GetComponent<MediumArmorTakeDamage>() != null ||
            attacker.GetComponentInParent<MediumArmorTakeDamage>() != null)
        {
            return isRushing ? EnemyAttackType.MediumBossRush : EnemyAttackType.MediumBossContact;
        }

        if (attacker.GetComponent<BossHP>() != null ||
            attacker.GetComponentInParent<BossHP>() != null ||
            attacker.GetComponent<BossStateManagement>() != null ||
            attacker.GetComponentInParent<BossStateManagement>() != null)
        {
            return EnemyAttackType.BossAttack;
        }

        if (attacker.CompareTag("Bomb"))
        {
            return EnemyAttackType.Explosion;
        }

        return EnemyAttackType.NormalContact;
    }
}
