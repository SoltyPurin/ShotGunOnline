using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public class CanvasChanger : MonoBehaviour
{
    [SerializeField, Header("細かいスコアを表示するスクリプト")]
    private CreateWavesTexts _nextScores = default;
    [SerializeField,Header("敵のキル数を表示するスクリプト")]
    private CreateAllEnemyKillCount _allEnemyKillCount = default;

    [SerializeField, Header("最初に表示するスコア")]
    private GameObject _firstScores = default;

    [SerializeField, Header("戻るボタン")]
    private GameObject _returnButton = default;

    [SerializeField, Header("詳細を表示するボタン")]
    private GameObject _showDetailButton = default;

    [SerializeField, Header("タイトルに戻るボタン")]
    private Button _titleButton = default;

    private ScoreData _scoreData = default;

    private void Start()
    {
        GameObject scoreObject = GameObject.FindWithTag("WaveScore");
        _scoreData = scoreObject.GetComponent<ScoreData>();
    }
    /// <summary>
    /// ボタンを押したら実行。
    /// 各ウェーブのスコア表示を行う、最初に表示してるやつらを非表示にして詳細情報を表示する
    /// </summary>
    public void NextScoreShow()
    {
        _returnButton.SetActive(true);
        _firstScores.SetActive(false);
        //ゾンビモードの時はキル数を表示する
        if (_scoreData.IsZombiMode)
        {
            _allEnemyKillCount.ShowKillCount();
        }
        else
        {
            _nextScores.ShowWaveScores();
        }
        Navigation nav = _titleButton.navigation;
        Button button = _returnButton.GetComponent<Button>();
        nav.selectOnUp = button;
        nav.selectOnDown = button;
        _titleButton.navigation = nav;
        EventSystem.current.SetSelectedGameObject(_returnButton);
    }

    /// <summary>
    /// ボタンを押したら実行。
    /// 各ウェーブのスコアを非表示にして最初のトータルスコアを表示
    /// </summary>
    public void FirstScoreShow()
    {
        _returnButton.SetActive(false);
        _firstScores.SetActive(true);
        if (_scoreData.IsZombiMode)
        {
            _allEnemyKillCount.HideKillCount();
        }
        else
        {
            _nextScores.HideWaveScores();
        }
        Navigation nav = _titleButton.navigation;
        Button button = _showDetailButton.GetComponent<Button>();
        nav.selectOnUp = button;
        nav.selectOnDown = button;
        _titleButton.navigation = nav;
        EventSystem.current.SetSelectedGameObject(_showDetailButton);
    }

}
