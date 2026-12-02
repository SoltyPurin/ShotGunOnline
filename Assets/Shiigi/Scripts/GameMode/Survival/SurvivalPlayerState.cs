using Unity.Netcode;
using UnityEngine;

/// <summary>
/// サバイバルモードにおけるプレイヤー1人分の強化倍率を保持するデータモデル。
/// </summary>
public struct SurvivalPlayerUpgrades
{
    public float AttackMultiplier;
    public float ChargeSpeedMultiplier;
    public float MoveSpeedMultiplier;
    public float DamageTakenScale;
    public float ReviveSpeedMultiplier;

    public static SurvivalPlayerUpgrades Default => new SurvivalPlayerUpgrades
    {
        AttackMultiplier = 1f,
        ChargeSpeedMultiplier = 1f,
        MoveSpeedMultiplier = 1f,
        DamageTakenScale = 1f,
        ReviveSpeedMultiplier = 1f,
    };

    public void ApplyUpgrade(SurvivalUpgradeKind kind, ref int maxHp, ref int currentHp, bool isIncapacitated)
    {
        switch (kind)
        {
            case SurvivalUpgradeKind.AttackPowerUp:
                AttackMultiplier += 0.25f;
                break;

            case SurvivalUpgradeKind.RapidChargeUp:
                ChargeSpeedMultiplier += 0.20f;
                break;

            case SurvivalUpgradeKind.MoveSpeedUp:
                MoveSpeedMultiplier += 0.15f;
                break;

            case SurvivalUpgradeKind.DamageReduction:
                DamageTakenScale = Mathf.Max(0.40f, DamageTakenScale - 0.15f);
                break;

            case SurvivalUpgradeKind.MaxHpAndHeal:
                maxHp += 25;
                if (!isIncapacitated)
                {
                    currentHp = Mathf.Min(maxHp, currentHp + 40);
                }
                break;

            case SurvivalUpgradeKind.ReviveSpeedUp:
                ReviveSpeedMultiplier += 0.40f;
                break;
        }
    }
}

/// <summary>
/// サバイバルモードにおけるプレイヤー1人分の戦績（MVP集計用）。
/// </summary>
public struct SurvivalPlayerStats
{
    public int Kills;
    public int Revives;
    public int DamageTaken;
}

/// <summary>
/// サバイバルモードにおけるプレイヤー1人分の体力・ダウン/蘇生・強化・戦績の集約状態。
/// サーバーが権威を持ち、スナップショットで全クライアントに同期される。
/// </summary>
public class SurvivalPlayerState
{
    public ulong ClientId { get; }
    public int MaxHp { get; set; }
    public int CurrentHp { get; set; }
    public bool IsDowned { get; set; }
    public bool IsDead { get; set; }
    public float ReviveProgress { get; set; }
    public float BleedoutRemaining { get; set; }
    public int Level { get; set; } = 1;
    public int Exp { get; set; }
    public int ExpToNextLevel { get; set; } = 5;

    public SurvivalPlayerUpgrades Upgrades;
    public SurvivalPlayerStats Stats;

    public bool IsIncapacitated => IsDead || IsDowned;

    public SurvivalPlayerState(ulong clientId, int maxHp, float bleedoutSeconds, int baseExpToNextLevel = 5)
    {
        ClientId = clientId;
        Reset(maxHp, bleedoutSeconds, baseExpToNextLevel);
    }

    public void Reset(int maxHp, float bleedoutSeconds, int baseExpToNextLevel = 5)
    {
        MaxHp = Mathf.Max(1, maxHp);
        CurrentHp = MaxHp;
        IsDowned = false;
        IsDead = false;
        ReviveProgress = 0f;
        BleedoutRemaining = Mathf.Max(1f, bleedoutSeconds);
        Level = 1;
        Exp = 0;
        ExpToNextLevel = Mathf.Max(1, baseExpToNextLevel);
        Upgrades = SurvivalPlayerUpgrades.Default;
        Stats = default;
    }

    public bool AddExperience(int expAmount, int baseExpToNextLevel, int expIncreasePerLevel, System.Action<int> onLevelUp)
    {
        Exp += Mathf.Max(1, expAmount);
        bool leveledUp = false;
        int safeBase = Mathf.Max(1, baseExpToNextLevel);
        int safeInc = Mathf.Max(0, expIncreasePerLevel);

        while (Exp >= ExpToNextLevel)
        {
            Exp -= ExpToNextLevel;
            Level++;
            ExpToNextLevel = safeBase + (Level - 1) * safeInc;
            leveledUp = true;
            onLevelUp?.Invoke(Level);
        }

        return leveledUp;
    }

    public void ApplyUpgrade(SurvivalUpgradeKind kind)
    {
        int maxHp = MaxHp;
        int currentHp = CurrentHp;
        Upgrades.ApplyUpgrade(kind, ref maxHp, ref currentHp, IsIncapacitated);
        MaxHp = maxHp;
        CurrentHp = currentHp;
    }

    public int ApplyDamage(int rawDamage)
    {
        if (IsIncapacitated) return 0;
        int damage = Mathf.Max(1, Mathf.RoundToInt(rawDamage * Upgrades.DamageTakenScale));
        Stats.DamageTaken += damage;
        CurrentHp = Mathf.Max(0, CurrentHp - damage);
        return damage;
    }

    public bool Heal(int amount)
    {
        if (IsIncapacitated || amount <= 0 || CurrentHp >= MaxHp) return false;
        CurrentHp = Mathf.Min(MaxHp, CurrentHp + amount);
        return true;
    }

    public void Revive(float hpRatio, float bleedoutSeconds)
    {
        float clampedRatio = Mathf.Clamp(hpRatio, 0.1f, 1f);
        IsDead = false;
        IsDowned = false;
        ReviveProgress = 0f;
        BleedoutRemaining = Mathf.Max(1f, bleedoutSeconds);
        CurrentHp = Mathf.Max(1, Mathf.RoundToInt(MaxHp * clampedRatio));
    }

    public void WriteTo(FastBufferWriter writer)
    {
        writer.WriteValueSafe(ClientId);
        writer.WriteValueSafe(MaxHp);
        writer.WriteValueSafe(CurrentHp);
        writer.WriteValueSafe(IsDowned);
        writer.WriteValueSafe(IsDead);
        writer.WriteValueSafe(ReviveProgress);
        writer.WriteValueSafe(BleedoutRemaining);
        writer.WriteValueSafe(Upgrades.AttackMultiplier);
        writer.WriteValueSafe(Upgrades.ChargeSpeedMultiplier);
        writer.WriteValueSafe(Upgrades.MoveSpeedMultiplier);
        writer.WriteValueSafe(Upgrades.DamageTakenScale);
        writer.WriteValueSafe(Upgrades.ReviveSpeedMultiplier);
        writer.WriteValueSafe(Stats.Kills);
        writer.WriteValueSafe(Stats.Revives);
        writer.WriteValueSafe(Stats.DamageTaken);
        writer.WriteValueSafe(Level);
        writer.WriteValueSafe(Exp);
        writer.WriteValueSafe(ExpToNextLevel);
    }

    public void ReadFrom(FastBufferReader reader)
    {
        reader.ReadValueSafe(out int maxHp);
        reader.ReadValueSafe(out int currentHp);
        reader.ReadValueSafe(out bool isDowned);
        reader.ReadValueSafe(out bool isDead);
        reader.ReadValueSafe(out float reviveProgress);
        reader.ReadValueSafe(out float bleedoutRemaining);
        reader.ReadValueSafe(out float attackMul);
        reader.ReadValueSafe(out float chargeMul);
        reader.ReadValueSafe(out float moveMul);
        reader.ReadValueSafe(out float damageScale);
        reader.ReadValueSafe(out float reviveMul);
        reader.ReadValueSafe(out int kills);
        reader.ReadValueSafe(out int revives);
        reader.ReadValueSafe(out int damageTaken);
        reader.ReadValueSafe(out int level);
        reader.ReadValueSafe(out int exp);
        reader.ReadValueSafe(out int expToNext);

        MaxHp = Mathf.Max(1, maxHp);
        CurrentHp = Mathf.Clamp(currentHp, 0, MaxHp);
        IsDowned = isDowned;
        IsDead = isDead;
        ReviveProgress = reviveProgress;
        BleedoutRemaining = bleedoutRemaining;
        Upgrades.AttackMultiplier = attackMul;
        Upgrades.ChargeSpeedMultiplier = chargeMul;
        Upgrades.MoveSpeedMultiplier = moveMul;
        Upgrades.DamageTakenScale = damageScale;
        Upgrades.ReviveSpeedMultiplier = reviveMul;
        Stats.Kills = kills;
        Stats.Revives = revives;
        Stats.DamageTaken = damageTaken;
        Level = Mathf.Max(1, level);
        Exp = Mathf.Max(0, exp);
        ExpToNextLevel = Mathf.Max(1, expToNext);
    }
}
