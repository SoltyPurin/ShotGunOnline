using NUnit.Framework;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
///ウェーブ中に出てくるUIのアニメーションや文言を管理するクラス
/// </summary>
public class WaveUIManager : NetworkBehaviour
{
    [SerializeField, Header("表示用テキスト")]
    private Text[] _waveTexts = new Text[3];

    [SerializeField, Header("テキストのアニメータ")]
    private Animator[] _animators = new Animator[2];
    [SerializeField, Header("フェードのアニメータ")]
    private Animator _fadeAnimator = default;

    [SerializeField, Header("敵の数を表示するテキスト")]
    private Text _enemyCountText = default;

    private int _firstEnemyCount = 0;
    private int _pendingHiddenMask = 0;

    private void Awake()
    {
        // シーン開始直後にプレハブの仮文言（「- ダンジョン 地下6階 -」等）が見え続けないよう初期化
        ClearWaveBannerTexts();
    }

    private void Update()
    {
        if (_pendingHiddenMask == 0 || _animators == null) return;

        for (int i = 0; i < _animators.Length; i++)
        {
            int bit = 1 << i;
            if ((_pendingHiddenMask & bit) == 0) continue;

            var anim = _animators[i];
            if (anim != null && anim.isActiveAndEnabled && anim.gameObject.activeInHierarchy)
            {
                anim.SetTrigger("Hidden");
                _pendingHiddenMask &= ~bit;
            }
        }
    }

    /// <summary>
    /// ウェーブ開始テロップ（地下〇階・ウェーブ番号）を即座に空文字へクリアする
    /// </summary>
    public void ClearWaveBannerTexts()
    {
        _pendingHiddenMask = 0;
        if (_waveTexts != null)
        {
            if (_waveTexts.Length > 0 && _waveTexts[0] != null) _waveTexts[0].text = string.Empty;
            if (_waveTexts.Length > 1 && _waveTexts[1] != null) _waveTexts[1].text = string.Empty;
        }
    }

    public void PopText(string text, int count)
    {
        if (_waveTexts[count] != null)
        {
            _waveTexts[count].text = text;
            _animators[count].SetTrigger("Pop");
        }
    }

    public void ReMoveRank()
    {
        _waveTexts[2].text = " ";
    }

    [ClientRpc]
    public void TextChangeClientRpc(string text, int count)
    {
        SetTextLocal(text, count);
    }

    /// <summary>
    /// ローカル端末のウェーブテキストを直接更新する（既に ClientRpc 内で各端末実行されている場合に使用）。
    /// </summary>
    public void SetTextLocal(string text, int count)
    {
        if (_waveTexts != null && count >= 0 && count < _waveTexts.Length && _waveTexts[count] != null)
        {
            _waveTexts[count].text = text;
        }
    }

    [ClientRpc]
    public void HiddenTextClientRpc(int count)
    {
        HiddenText(count);
    }

    public void HiddenText(int count)
    {
        if (_animators != null && count >= 0 && count < _animators.Length && _animators[count] != null)
        {
            var anim = _animators[count];
            if (anim.isActiveAndEnabled && anim.gameObject.activeInHierarchy)
            {
                anim.SetTrigger("Hidden");
                _pendingHiddenMask &= ~(1 << count);
            }
            else
            {
                // 開始ムービー中等で HUD Canvas が非アクティブな間に呼ばれた場合、表示直後に確実に再生する
                _pendingHiddenMask |= (1 << count);
            }
        }
    }

    [ClientRpc]
    public void FadeOutImageClientRpc()
    {
        FadeOutImage();
    }

    public void FadeOutImage()
    {
        // ヒットストップ等で Time.timeScale が 0 のままになっていてもフェードが止まらないようリセット＋UnscaledTime化
        Time.timeScale = 1.0f;
        SceneTransitionManager.FreezeGameplayBeforeSceneUnload();
        if (_fadeAnimator != null)
        {
            _fadeAnimator.updateMode = AnimatorUpdateMode.UnscaledTime;
            _fadeAnimator.SetTrigger("FadeOut");
        }
    }

    /// <summary>
    /// シーン遷移直前に全端末の SpriteRenderer・コルーチン・イベント購読・アンロード時破棄を一括停止する
    /// </summary>
    [ClientRpc]
    public void PrepareAllClientsForSceneUnloadClientRpc()
    {
        SceneTransitionManager.DisableAllSceneRenderersAndBehaviours();
    }

    public void FadeInImage()
    {
        if (_fadeAnimator != null)
        {
            _fadeAnimator.SetTrigger("FadeIn");
        }
    }

    public void SetFirstEnemyCounter(int count)
    {
        if(_enemyCountText != null)
        {
            _firstEnemyCount = count;
            _enemyCountText.text = "ノコリ : " +count.ToString();
        }
    }

    public void SetEnemyCounter(int count)
    {
        if(_enemyCountText != null)
        {
            _enemyCountText.text = "ノコリ : " + count.ToString();
        }
    }

    public void BossMoveName()
    {

    }
}
