using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// サーバー側でダウン中プレイヤーの出血タイマー・味方接近による蘇生進行・全滅時の即死移行を管理するシステム。
/// </summary>
public class SurvivalReviveSystem
{
    private readonly List<SurvivalPlayerState> _reviverStatesBuffer = new List<SurvivalPlayerState>(8);

    public bool HasOtherStandingAlly(
        ulong targetClientId,
        IReadOnlyList<SurvivalPlayerAgent> agents,
        Func<ulong, SurvivalPlayerState> getState)
    {
        for (int i = 0; i < agents.Count; i++)
        {
            var agent = agents[i];
            if (agent == null || agent.OwnerClientId == targetClientId) continue;
            var st = getState(agent.OwnerClientId);
            if (st != null && !st.IsIncapacitated)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 毎フレーム（サーバー側）ダウン中プレイヤーの状態を進める。
    /// 状態変化（蘇生完了・出血死・進行更新）があった場合は true を返す。
    /// </summary>
    public bool Tick(
        float dt,
        float reviveRadius,
        float reviveDurationSeconds,
        float bleedoutSeconds,
        IReadOnlyList<SurvivalPlayerAgent> agents,
        Func<ulong, SurvivalPlayerState> getState,
        Action<ulong> onPlayerRevived,
        Action<ulong> onPlayerBledOut)
    {
        bool anyChanged = false;
        float radiusSqr = reviveRadius * reviveRadius;
        float safeDuration = Mathf.Max(0.5f, reviveDurationSeconds);

        for (int i = 0; i < agents.Count; i++)
        {
            var downedAgent = agents[i];
            if (downedAgent == null) continue;

            var state = getState(downedAgent.OwnerClientId);
            if (state == null || !state.IsDowned || state.IsDead) continue;

            if (!HasOtherStandingAlly(downedAgent.OwnerClientId, agents, getState))
            {
                state.IsDowned = false;
                state.IsDead = true;
                state.ReviveProgress = 0f;
                anyChanged = true;
                onPlayerBledOut?.Invoke(downedAgent.OwnerClientId);
                continue;
            }

            _reviverStatesBuffer.Clear();
            float combinedSpeed = 0f;
            Vector2 downedPos = downedAgent.transform.position;

            for (int j = 0; j < agents.Count; j++)
            {
                var other = agents[j];
                if (other == null || other == downedAgent) continue;

                var otherState = getState(other.OwnerClientId);
                if (otherState == null || otherState.IsIncapacitated) continue;

                Vector2 diff = (Vector2)other.transform.position - downedPos;
                if (diff.sqrMagnitude <= radiusSqr)
                {
                    combinedSpeed += otherState.Upgrades.ReviveSpeedMultiplier;
                    _reviverStatesBuffer.Add(otherState);
                }
            }

            if (_reviverStatesBuffer.Count > 0)
            {
                state.ReviveProgress = Mathf.Clamp01(state.ReviveProgress + (dt * combinedSpeed / safeDuration));
                anyChanged = true;

                if (state.ReviveProgress >= 1f)
                {
                    for (int k = 0; k < _reviverStatesBuffer.Count; k++)
                    {
                        _reviverStatesBuffer[k].Stats.Revives++;
                    }
                    state.Revive(0.5f, bleedoutSeconds);
                    onPlayerRevived?.Invoke(downedAgent.OwnerClientId);
                }
            }
            else
            {
                state.ReviveProgress = Mathf.Max(0f, state.ReviveProgress - dt * 0.25f);
                state.BleedoutRemaining = Mathf.Max(0f, state.BleedoutRemaining - dt);
                anyChanged = true;

                if (state.BleedoutRemaining <= 0f)
                {
                    state.IsDowned = false;
                    state.IsDead = true;
                    state.ReviveProgress = 0f;
                    onPlayerBledOut?.Invoke(downedAgent.OwnerClientId);
                }
            }
        }

        return anyChanged;
    }
}
