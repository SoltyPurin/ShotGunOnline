using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public class CreateAllEnemyKillCount : MonoBehaviour
{
    [SerializeField, Header("雑魚のカウント")]
    private Text _normalEnemyCount = default;
    [SerializeField, Header("中ボスのカウント")]
    private Text _middleEnemyCount = default;
    [SerializeField,Header("ボスのカウント")]
    private Text _bossEnemyCount = default;

    private void Start()
    {
        GameObject scoreObject = GameObject.FindWithTag("WaveScore");
        ScoreData scoreData = scoreObject.GetComponent<ScoreData>();
        _normalEnemyCount.text = "ザコのキル数 : " + scoreData.GetEnemyKillCount.normalEnemyCount;
        _middleEnemyCount.text = "中ボスのキル数 : " + scoreData.GetEnemyKillCount.middleEnemyCount;
        _bossEnemyCount.text = "ボスのキル数 : " + scoreData?.GetEnemyKillCount.bossEnemyCount;

        _normalEnemyCount.enabled = false;
        _middleEnemyCount.enabled = false;
        _bossEnemyCount.enabled = false;
    }

    public void ShowKillCount()
    {
        _normalEnemyCount.enabled = true;
        _middleEnemyCount.enabled = true;
        _bossEnemyCount.enabled = true;
    }

    public void HideKillCount()
    {
        _normalEnemyCount.enabled = false;
        _middleEnemyCount.enabled = false;
        _bossEnemyCount.enabled = false;
    }

}
