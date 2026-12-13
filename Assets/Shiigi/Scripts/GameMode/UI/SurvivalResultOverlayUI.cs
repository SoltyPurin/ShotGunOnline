using TMPro;
using UnityEngine;

/// <summary>
/// 全員が倒れた瞬間に表示するサバイバルモード表彰オーバーレイ（到達ウェーブ・自己ベスト・MVP）。
/// MP_SurvivalMode シーン上に直接配置される。
/// </summary>
public class SurvivalResultOverlayUI : MonoBehaviour
{
    [SerializeField] private GameObject _overlayRoot;
    [SerializeField] private TMP_Text _reachedWaveText;
    [SerializeField] private TMP_Text _bestRecordText;
    [SerializeField] private TMP_Text _mvpKillText;
    [SerializeField] private TMP_Text _mvpReviveText;
    [SerializeField] private TMP_Text _mvpSurvivorText;
    [SerializeField] private TMP_Text _transitionNoticeText;

    private void Awake()
    {
        if (_overlayRoot != null)
        {
            _overlayRoot.SetActive(false);
        }
    }

    public void ShowResult(int reachedWave, int bestWave, bool isNewRecord, bool isClear = false)
    {
        if (_reachedWaveText != null)
        {
            _reachedWaveText.text = isClear
                ? $"SURVIVAL CLEAR!  (WAVE {reachedWave:00})"
                : $"WAVE {reachedWave:00}";
            _reachedWaveText.color = isClear
                ? new Color(1.0f, 0.86f, 0.32f, 1f)
                : Color.white;
        }

        if (_bestRecordText != null)
        {
            _bestRecordText.text = isNewRecord
                ? $"NEW RECORD!  BEST WAVE {bestWave:00}"
                : $"BEST RECORD : WAVE {bestWave:00}";
            _bestRecordText.color = isNewRecord
                ? new Color(0.976f, 0.827f, 0.427f, 1f)
                : new Color(0.780f, 0.686f, 0.514f, 1f);
        }

        BuildMvpAwards();

        if (_transitionNoticeText != null)
        {
            _transitionNoticeText.text = "まもなくリザルト画面へ移動します...";
        }

        if (_overlayRoot != null)
        {
            _overlayRoot.SetActive(true);
        }
    }

    private void BuildMvpAwards()
    {
        var agents = SurvivalPlayerAgent.ActiveAgents;
        var mgr = SurvivalModeManager.Instance;

        SurvivalPlayerAgent topKiller = null;
        int topKills = -1;
        SurvivalPlayerAgent topReviver = null;
        int topRevives = -1;
        SurvivalPlayerAgent minDamageAgent = null;
        int minDamage = int.MaxValue;

        for (int i = 0; i < agents.Count; i++)
        {
            var agent = agents[i];
            if (agent == null) continue;
            var state = mgr != null ? mgr.GetPlayerState(agent.OwnerClientId) : null;
            if (state == null) continue;

            if (state.Stats.Kills > topKills)
            {
                topKills = state.Stats.Kills;
                topKiller = agent;
            }
            if (state.Stats.Revives > topRevives)
            {
                topRevives = state.Stats.Revives;
                topReviver = agent;
            }
            if (state.Stats.DamageTaken < minDamage)
            {
                minDamage = state.Stats.DamageTaken;
                minDamageAgent = agent;
            }
        }

        if (_mvpKillText != null)
        {
            _mvpKillText.text = topKiller != null
                ? $"KILLS MVP : {topKiller.DisplayName} ({topKills})"
                : "KILLS MVP : -";
        }

        if (_mvpReviveText != null)
        {
            _mvpReviveText.text = topReviver != null && topRevives > 0
                ? $"RESCUE MVP : {topReviver.DisplayName} ({topRevives})"
                : "RESCUE MVP : -";
        }

        if (_mvpSurvivorText != null)
        {
            _mvpSurvivorText.text = minDamageAgent != null
                ? $"GUARD MVP : {minDamageAgent.DisplayName} (DMG {minDamage})"
                : "GUARD MVP : -";
        }
    }
}
