using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// サバイバルモードにおけるプレイヤー1人分の強化倍率・ビルド変容パラメータを保持するデータモデル。
/// </summary>
public struct SurvivalPlayerUpgrades
{
    public float AttackMultiplier;
    public float ChargeSpeedMultiplier;
    public float MoveSpeedMultiplier;
    public float DamageTakenScale;
    public float ReviveSpeedMultiplier;

    // --- ハクスラ・ビルド拡張パラメータ ---
    public float SoulCollectRadiusMultiplier;
    public float KnockbackMultiplier;
    public float ShotSpreadMultiplier;
    public float ShotRangeMultiplier;
    public int PelletBonus;
    public bool IsPiercingShot;
    public float LowHpThreshold01;
    public float LowHpAttackBonus;
    public float LowHpChargeBonus;

    // --- ボス宝箱レア能力 & 全体調整拡張パラメータ ---
    public bool HasTwoStageUltCharge;
    public bool HasSmgMode;
    public bool HasAutoCharge;
    public float GunScaleMultiplier;
    public float NormalEnemyDamageMultiplier;
    public float BossEnemyDamageMultiplier;

    public static SurvivalPlayerUpgrades Default => new SurvivalPlayerUpgrades
    {
        AttackMultiplier = 1f,
        ChargeSpeedMultiplier = 1f,
        MoveSpeedMultiplier = 1f,
        DamageTakenScale = 1f,
        ReviveSpeedMultiplier = 1f,
        SoulCollectRadiusMultiplier = 1f,
        KnockbackMultiplier = 1f,
        ShotSpreadMultiplier = 1f,
        ShotRangeMultiplier = 1f,
        PelletBonus = 0,
        IsPiercingShot = false,
        LowHpThreshold01 = 0.5f,
        LowHpAttackBonus = 0f,
        LowHpChargeBonus = 0f,
        HasTwoStageUltCharge = false,
        HasSmgMode = false,
        HasAutoCharge = false,
        GunScaleMultiplier = 1f,
        NormalEnemyDamageMultiplier = 1f,
        BossEnemyDamageMultiplier = 1f,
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
/// サバイバルモードにおけるプレイヤー1人分の戦績（MVP・リザルト称号集計用）。
/// </summary>
public struct SurvivalPlayerStats
{
    public int Kills;
    public int Revives;
    public int DamageTaken;
    public int SoulsCollected;
    public int EventsWon;
}

/// <summary>
/// サバイバルモードにおけるプレイヤー1人分の体力・ダウン/蘇生・強化・所持ビルド・戦績の集約状態。
/// サーバーが権威を持ち、スナップショットで全クライアントに同期される。
/// </summary>
public class SurvivalPlayerState
{
    private const int MaxSyncedUpgradeEntries = 64;

    private readonly Dictionary<int, int> _ownedUpgradeStacks = new Dictionary<int, int>(16);
    private readonly Dictionary<string, float> _skillCooldownUntil = new Dictionary<string, float>(8);
    private readonly Dictionary<string, float> _localCooldownEndTimes = new Dictionary<string, float>(8);
    private readonly Dictionary<string, float> _localCooldownDurations = new Dictionary<string, float>(8);

    /// <summary>
    /// サーバー上でスキルがクールタイムに入った瞬間に発火する通知（clientId, skillId, cooldownSeconds）。
    /// </summary>
    public static event System.Action<ulong, string, float> OnSkillCooldownTriggeredServer;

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
    public int RerollTokens { get; set; } = 2;

    public SurvivalPlayerUpgrades Upgrades;
    public SurvivalPlayerStats Stats;

    // --- 時限バフ（永続倍率を汚染せず、切れたら元に戻る） ---
    public float TimedMoveSpeedBonus { get; private set; }
    public float TimedMoveSpeedRemaining { get; private set; }
    public float TimedAttackBonus { get; private set; }
    public float TimedAttackRemaining { get; private set; }

    public IReadOnlyDictionary<int, int> OwnedUpgradeStacks => _ownedUpgradeStacks;
    public bool IsIncapacitated => IsDead || IsDowned;

    public bool IsLowHpActive =>
        !IsIncapacitated &&
        MaxHp > 0 &&
        ((float)CurrentHp / MaxHp) <= Mathf.Clamp(Upgrades.LowHpThreshold01, 0.1f, 0.9f);

    public float EffectiveAttackMultiplier =>
        Mathf.Max(
            0.1f,
            Upgrades.AttackMultiplier +
            (TimedAttackRemaining > 0f ? TimedAttackBonus : 0f) +
            (IsLowHpActive ? Upgrades.LowHpAttackBonus : 0f));

    public float EffectiveChargeSpeedMultiplier =>
        Mathf.Max(
            0.2f,
            Upgrades.ChargeSpeedMultiplier +
            (IsLowHpActive ? Upgrades.LowHpChargeBonus : 0f));

    public float EffectiveMoveSpeedMultiplier =>
        Mathf.Max(
            0.2f,
            Upgrades.MoveSpeedMultiplier +
            (TimedMoveSpeedRemaining > 0f ? TimedMoveSpeedBonus : 0f));

    public SurvivalPlayerState(ulong clientId, int maxHp, float bleedoutSeconds, int baseExpToNextLevel = 5, int initialRerollTokens = 2)
    {
        ClientId = clientId;
        Reset(maxHp, bleedoutSeconds, baseExpToNextLevel, initialRerollTokens);
    }

    public void Reset(int maxHp, float bleedoutSeconds, int baseExpToNextLevel = 5, int initialRerollTokens = 2)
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
        RerollTokens = Mathf.Max(0, initialRerollTokens);
        Upgrades = SurvivalPlayerUpgrades.Default;
        Stats = default;
        TimedMoveSpeedBonus = 0f;
        TimedMoveSpeedRemaining = 0f;
        TimedAttackBonus = 0f;
        TimedAttackRemaining = 0f;
        _ownedUpgradeStacks.Clear();
        _skillCooldownUntil.Clear();
        _localCooldownEndTimes.Clear();
        _localCooldownDurations.Clear();
    }

    /// <summary>
    /// 指定スキルIDのクールタイム（サーバー時間基準）を確認し、発動可能ならクールタイムをセットして true を返す。
    /// </summary>
    public bool TryConsumeSkillCooldown(string skillId, float cooldownSeconds)
    {
        if (string.IsNullOrEmpty(skillId)) return true;
        float now = Time.time;
        if (_skillCooldownUntil.TryGetValue(skillId, out float readyAt) && now < readyAt)
        {
            return false;
        }
        float safeCd = Mathf.Max(0f, cooldownSeconds);
        _skillCooldownUntil[skillId] = now + safeCd;
        if (safeCd > 0f)
        {
            OnSkillCooldownTriggeredServer?.Invoke(ClientId, skillId, safeCd);
        }
        return true;
    }

    /// <summary>
    /// クライアント側HUD表示用にスキルのクールタイム開始を記録する。
    /// </summary>
    public void RecordLocalSkillCooldown(string skillId, float durationSeconds)
    {
        if (string.IsNullOrEmpty(skillId) || durationSeconds <= 0f) return;
        _localCooldownDurations[skillId] = durationSeconds;
        _localCooldownEndTimes[skillId] = Time.unscaledTime + durationSeconds;
    }

    /// <summary>
    /// クライアント側HUD表示用にスキルの残りクールタイムと総時間を取得する。
    /// </summary>
    public bool TryGetLocalSkillCooldown(string skillId, out float remainingSeconds, out float totalDurationSeconds)
    {
        remainingSeconds = 0f;
        totalDurationSeconds = 0f;
        if (string.IsNullOrEmpty(skillId)) return false;

        if (!_localCooldownEndTimes.TryGetValue(skillId, out float endTime)) return false;
        float rem = endTime - Time.unscaledTime;
        if (rem <= 0f) return false;

        remainingSeconds = rem;
        totalDurationSeconds = _localCooldownDurations.TryGetValue(skillId, out float dur) ? Mathf.Max(0.01f, dur) : rem;
        return true;
    }

    public void ApplyTimedMoveSpeedBuff(float bonusAdd, float durationSeconds)
    {
        if (bonusAdd <= 0f || durationSeconds <= 0f) return;
        TimedMoveSpeedBonus = Mathf.Max(TimedMoveSpeedBonus, bonusAdd);
        TimedMoveSpeedRemaining = Mathf.Max(TimedMoveSpeedRemaining, durationSeconds);
    }

    public void ApplyTimedAttackBuff(float bonusAdd, float durationSeconds)
    {
        if (bonusAdd <= 0f || durationSeconds <= 0f) return;
        TimedAttackBonus = Mathf.Max(TimedAttackBonus, bonusAdd);
        TimedAttackRemaining = Mathf.Max(TimedAttackRemaining, durationSeconds);
    }

    public bool TickBuffs(float dt)
    {
        if (dt <= 0f) return false;
        bool expired = false;

        if (TimedMoveSpeedRemaining > 0f)
        {
            TimedMoveSpeedRemaining -= dt;
            if (TimedMoveSpeedRemaining <= 0f)
            {
                TimedMoveSpeedRemaining = 0f;
                TimedMoveSpeedBonus = 0f;
                expired = true;
            }
        }

        if (TimedAttackRemaining > 0f)
        {
            TimedAttackRemaining -= dt;
            if (TimedAttackRemaining <= 0f)
            {
                TimedAttackRemaining = 0f;
                TimedAttackBonus = 0f;
                expired = true;
            }
        }

        return expired;
    }

    public int GetUpgradeStack(int catalogIndex)
    {
        return _ownedUpgradeStacks.TryGetValue(catalogIndex, out int count) ? count : 0;
    }

    public int RecordUpgradeStack(int catalogIndex, int addCount = 1)
    {
        if (catalogIndex < 0 || addCount <= 0) return 0;
        int next = GetUpgradeStack(catalogIndex) + addCount;
        _ownedUpgradeStacks[catalogIndex] = next;
        return next;
    }

    public void SetUpgradeStack(int catalogIndex, int stackCount)
    {
        if (catalogIndex < 0) return;
        if (stackCount <= 0)
        {
            _ownedUpgradeStacks.Remove(catalogIndex);
        }
        else
        {
            _ownedUpgradeStacks[catalogIndex] = stackCount;
        }
    }

    public void ResetUpgradesForRebuild(int baseMaxHp, bool clearOwnedMap)
    {
        Upgrades = SurvivalPlayerUpgrades.Default;
        MaxHp = Mathf.Max(1, baseMaxHp);
        CurrentHp = Mathf.Clamp(CurrentHp, 0, MaxHp);
        TimedMoveSpeedBonus = 0f;
        TimedMoveSpeedRemaining = 0f;
        TimedAttackBonus = 0f;
        TimedAttackRemaining = 0f;
        _skillCooldownUntil.Clear();
        _localCooldownEndTimes.Clear();
        _localCooldownDurations.Clear();
        if (clearOwnedMap)
        {
            _ownedUpgradeStacks.Clear();
        }
    }

    public bool TryConsumeRerollToken()
    {
        if (RerollTokens <= 0) return false;
        RerollTokens--;
        return true;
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

    public int EstimateSerializedBytes()
    {
        int stackEntries = Mathf.Min(MaxSyncedUpgradeEntries, _ownedUpgradeStacks.Count);
        return 200 + stackEntries * 8;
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
        writer.WriteValueSafe(Upgrades.SoulCollectRadiusMultiplier);
        writer.WriteValueSafe(Upgrades.KnockbackMultiplier);
        writer.WriteValueSafe(Upgrades.ShotSpreadMultiplier);
        writer.WriteValueSafe(Upgrades.ShotRangeMultiplier);
        writer.WriteValueSafe(Upgrades.PelletBonus);
        writer.WriteValueSafe(Upgrades.IsPiercingShot);
        writer.WriteValueSafe(Upgrades.LowHpThreshold01);
        writer.WriteValueSafe(Upgrades.LowHpAttackBonus);
        writer.WriteValueSafe(Upgrades.LowHpChargeBonus);
        writer.WriteValueSafe(Upgrades.HasTwoStageUltCharge);
        writer.WriteValueSafe(Upgrades.HasSmgMode);
        writer.WriteValueSafe(Upgrades.HasAutoCharge);
        writer.WriteValueSafe(Upgrades.GunScaleMultiplier);
        writer.WriteValueSafe(Upgrades.NormalEnemyDamageMultiplier);
        writer.WriteValueSafe(Upgrades.BossEnemyDamageMultiplier);
        writer.WriteValueSafe(TimedMoveSpeedBonus);
        writer.WriteValueSafe(TimedMoveSpeedRemaining);
        writer.WriteValueSafe(TimedAttackBonus);
        writer.WriteValueSafe(TimedAttackRemaining);
        writer.WriteValueSafe(Stats.Kills);
        writer.WriteValueSafe(Stats.Revives);
        writer.WriteValueSafe(Stats.DamageTaken);
        writer.WriteValueSafe(Stats.SoulsCollected);
        writer.WriteValueSafe(Stats.EventsWon);
        writer.WriteValueSafe(Level);
        writer.WriteValueSafe(Exp);
        writer.WriteValueSafe(ExpToNextLevel);
        writer.WriteValueSafe(RerollTokens);

        int entryCount = Mathf.Min(MaxSyncedUpgradeEntries, _ownedUpgradeStacks.Count);
        writer.WriteValueSafe(entryCount);
        int written = 0;
        foreach (var kv in _ownedUpgradeStacks)
        {
            if (written >= entryCount) break;
            writer.WriteValueSafe(kv.Key);
            writer.WriteValueSafe(kv.Value);
            written++;
        }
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
        reader.ReadValueSafe(out float soulRadiusMul);
        reader.ReadValueSafe(out float knockbackMul);
        reader.ReadValueSafe(out float shotSpreadMul);
        reader.ReadValueSafe(out float shotRangeMul);
        reader.ReadValueSafe(out int pelletBonus);
        reader.ReadValueSafe(out bool isPiercing);
        reader.ReadValueSafe(out float lowHpThreshold01);
        reader.ReadValueSafe(out float lowHpAttackBonus);
        reader.ReadValueSafe(out float lowHpChargeBonus);
        reader.ReadValueSafe(out bool hasTwoStageUlt);
        reader.ReadValueSafe(out bool hasSmgMode);
        reader.ReadValueSafe(out bool hasAutoCharge);
        reader.ReadValueSafe(out float gunScaleMul);
        reader.ReadValueSafe(out float normalEnemyDmgMul);
        reader.ReadValueSafe(out float bossEnemyDmgMul);
        reader.ReadValueSafe(out float timedMoveBonus);
        reader.ReadValueSafe(out float timedMoveRemaining);
        reader.ReadValueSafe(out float timedAtkBonus);
        reader.ReadValueSafe(out float timedAtkRemaining);
        reader.ReadValueSafe(out int kills);
        reader.ReadValueSafe(out int revives);
        reader.ReadValueSafe(out int damageTaken);
        reader.ReadValueSafe(out int soulsCollected);
        reader.ReadValueSafe(out int eventsWon);
        reader.ReadValueSafe(out int level);
        reader.ReadValueSafe(out int exp);
        reader.ReadValueSafe(out int expToNext);
        reader.ReadValueSafe(out int rerollTokens);
        reader.ReadValueSafe(out int entryCount);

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
        Upgrades.SoulCollectRadiusMultiplier = Mathf.Max(0.2f, soulRadiusMul);
        Upgrades.KnockbackMultiplier = Mathf.Max(0.1f, knockbackMul);
        Upgrades.ShotSpreadMultiplier = Mathf.Max(0.1f, shotSpreadMul);
        Upgrades.ShotRangeMultiplier = Mathf.Clamp(shotRangeMul, 0.4f, 2.5f);
        Upgrades.PelletBonus = pelletBonus;
        Upgrades.IsPiercingShot = isPiercing;
        Upgrades.LowHpThreshold01 = Mathf.Clamp(lowHpThreshold01, 0.1f, 0.9f);
        Upgrades.LowHpAttackBonus = Mathf.Max(0f, lowHpAttackBonus);
        Upgrades.LowHpChargeBonus = Mathf.Max(0f, lowHpChargeBonus);
        Upgrades.HasTwoStageUltCharge = hasTwoStageUlt;
        Upgrades.HasSmgMode = hasSmgMode;
        Upgrades.HasAutoCharge = hasAutoCharge;
        Upgrades.GunScaleMultiplier = Mathf.Clamp(gunScaleMul, 0.5f, 3.0f);
        Upgrades.NormalEnemyDamageMultiplier = Mathf.Max(0.1f, normalEnemyDmgMul);
        Upgrades.BossEnemyDamageMultiplier = Mathf.Max(0.1f, bossEnemyDmgMul);
        TimedMoveSpeedBonus = Mathf.Max(0f, timedMoveBonus);
        TimedMoveSpeedRemaining = Mathf.Max(0f, timedMoveRemaining);
        TimedAttackBonus = Mathf.Max(0f, timedAtkBonus);
        TimedAttackRemaining = Mathf.Max(0f, timedAtkRemaining);
        Stats.Kills = kills;
        Stats.Revives = revives;
        Stats.DamageTaken = damageTaken;
        Stats.SoulsCollected = soulsCollected;
        Stats.EventsWon = eventsWon;
        Level = Mathf.Max(1, level);
        Exp = Mathf.Max(0, exp);
        ExpToNextLevel = Mathf.Max(1, expToNext);
        RerollTokens = Mathf.Max(0, rerollTokens);

        _ownedUpgradeStacks.Clear();
        int safeCount = Mathf.Clamp(entryCount, 0, MaxSyncedUpgradeEntries);
        for (int i = 0; i < safeCount; i++)
        {
            reader.ReadValueSafe(out int idx);
            reader.ReadValueSafe(out int stacks);
            if (idx >= 0 && stacks > 0)
            {
                _ownedUpgradeStacks[idx] = stacks;
            }
        }
    }
}
