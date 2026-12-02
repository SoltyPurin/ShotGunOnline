using System;
using UnityEngine;

/// <summary>
/// サバイバルモードのチーム共通経験値とレベルアップ進行を管理するシステム。
/// </summary>
public class SurvivalExperienceSystem
{
    private readonly int _baseExpToNextLevel;
    private readonly int _expIncreasePerLevel;
    private readonly int _expNormalEnemy;
    private readonly int _expMiddleBoss;
    private readonly int _expBoss;

    public int CurrentLevel { get; private set; } = 1;
    public int CurrentExp { get; private set; }
    public int ExpToNextLevel { get; private set; } = 5;

    public SurvivalExperienceSystem(
        int baseExpToNextLevel,
        int expIncreasePerLevel,
        int expNormalEnemy,
        int expMiddleBoss,
        int expBoss)
    {
        _baseExpToNextLevel = Mathf.Max(1, baseExpToNextLevel);
        _expIncreasePerLevel = Mathf.Max(0, expIncreasePerLevel);
        _expNormalEnemy = Mathf.Max(1, expNormalEnemy);
        _expMiddleBoss = Mathf.Max(1, expMiddleBoss);
        _expBoss = Mathf.Max(1, expBoss);
        Reset();
    }

    public void Reset()
    {
        CurrentLevel = 1;
        CurrentExp = 0;
        ExpToNextLevel = _baseExpToNextLevel;
    }

    public void ApplySyncedSnapshot(int level, int exp, int expToNextLevel)
    {
        CurrentLevel = Mathf.Max(1, level);
        CurrentExp = Mathf.Max(0, exp);
        ExpToNextLevel = Mathf.Max(1, expToNextLevel);
    }

    /// <summary>
    /// 敵撃破時の経験値を加算し、レベルアップが発生するたびに onLevelUp(到達レベル) を呼ぶ。
    /// </summary>
    public bool AddExperience(EnemyType enemyType, Action<int> onLevelUp)
    {
        int gain = GetExpForEnemy(enemyType);
        return AddRawExperience(gain, onLevelUp);
    }

    public int GetExpForEnemy(EnemyType enemyType)
    {
        return enemyType switch
        {
            EnemyType.Boss => _expBoss,
            EnemyType.Middle => _expMiddleBoss,
            _ => _expNormalEnemy
        };
    }

    public bool AddRawExperience(int expAmount, Action<int> onLevelUp)
    {
        CurrentExp += Mathf.Max(1, expAmount);
        bool leveledUp = false;

        while (CurrentExp >= ExpToNextLevel)
        {
            CurrentExp -= ExpToNextLevel;
            CurrentLevel++;
            ExpToNextLevel = _baseExpToNextLevel + (CurrentLevel - 1) * _expIncreasePerLevel;
            leveledUp = true;
            onLevelUp?.Invoke(CurrentLevel);
        }

        return leveledUp;
    }
}
