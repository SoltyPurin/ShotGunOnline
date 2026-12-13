using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// サバイバルモードのウェーブクリアごとに提示される強化の種類。
/// </summary>
public enum SurvivalUpgradeKind : byte
{
    AttackPowerUp = 0,
    RapidChargeUp = 1,
    MoveSpeedUp = 2,
    DamageReduction = 3,
    MaxHpAndHeal = 4,
    ReviveSpeedUp = 5
}

/// <summary>
/// 各強化項目の表示情報・効果説明。
/// </summary>
[Serializable]
public readonly struct SurvivalUpgradeDefinition
{
    public readonly SurvivalUpgradeKind Kind;
    public readonly string Tag;
    public readonly string Title;
    public readonly string Description;
    public readonly Color AccentColor;

    public SurvivalUpgradeDefinition(
        SurvivalUpgradeKind kind,
        string tag,
        string title,
        string description,
        Color accentColor)
    {
        Kind = kind;
        Tag = tag;
        Title = title;
        Description = description;
        AccentColor = accentColor;
    }
}

/// <summary>
/// サバイバルモードの強化3択カタログ。
/// </summary>
public static class SurvivalUpgradeCatalog
{
    private static readonly SurvivalUpgradeDefinition[] AllDefinitions =
    {
        new SurvivalUpgradeDefinition(
            SurvivalUpgradeKind.AttackPowerUp,
            "ATK +25%",
            "ショットガン強化",
            "ショットガンの攻撃力が +25% アップします。",
            new Color(0.94f, 0.42f, 0.35f, 1f)),
        new SurvivalUpgradeDefinition(
            SurvivalUpgradeKind.RapidChargeUp,
            "CHARGE +20%",
            "クイックチャージ",
            "チャージ速度が +20% 速くなります。",
            new Color(0.98f, 0.83f, 0.43f, 1f)),
        new SurvivalUpgradeDefinition(
            SurvivalUpgradeKind.MoveSpeedUp,
            "SPEED +15%",
            "フットワーク",
            "移動速度が +15% アップします。",
            new Color(0.36f, 0.92f, 0.80f, 1f)),
        new SurvivalUpgradeDefinition(
            SurvivalUpgradeKind.DamageReduction,
            "GUARD +15%",
            "ガードアップ",
            "敵から受けるダメージを 15% へらします（最大60%）。",
            new Color(0.42f, 0.72f, 0.96f, 1f)),
        new SurvivalUpgradeDefinition(
            SurvivalUpgradeKind.MaxHpAndHeal,
            "HP +25 & HEAL",
            "ライフブースト",
            "最大HPが +25 増え、HPが 40 回復します。",
            new Color(0.48f, 0.88f, 0.54f, 1f)),
        new SurvivalUpgradeDefinition(
            SurvivalUpgradeKind.ReviveSpeedUp,
            "REVIVE +40%",
            "レスキューマスター",
            "ダウン中の仲間を助ける速さが +40% アップします。",
            new Color(0.96f, 0.60f, 0.28f, 1f))
    };

    public static SurvivalUpgradeDefinition GetDefinition(SurvivalUpgradeKind kind)
    {
        int index = (int)kind;
        if (index >= 0 && index < AllDefinitions.Length)
        {
            return AllDefinitions[index];
        }
        return AllDefinitions[0];
    }

    public static void SampleThreeChoices(List<SurvivalUpgradeDefinition> buffer)
    {
        if (buffer == null) return;
        buffer.Clear();

        var pool = new List<SurvivalUpgradeDefinition>(AllDefinitions);
        for (int i = 0; i < 3 && pool.Count > 0; i++)
        {
            int idx = UnityEngine.Random.Range(0, pool.Count);
            buffer.Add(pool[idx]);
            pool.RemoveAt(idx);
        }
    }
}
