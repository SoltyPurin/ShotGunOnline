using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Dedicated Server で全員準備完了になった際のゲーム開始カウントダウン演出バナー。
/// シーン（MultiplayerLobbyScene）上に配置された UI 要素を [SerializeField] で参照し、
/// カウントダウン表示・ゲージ減衰・数字パルスアニメーション・SE 再生のみを制御する。
/// </summary>
public class DirectReadyCountdownUI : MonoBehaviour
{
    [Header("シーン配置 UI 参照")]
    [SerializeField] private CanvasGroup _canvasGroup;
    [SerializeField] private RectTransform _panelRect;
    [SerializeField] private Text _headerTagText;
    [SerializeField] private Text _countdownNumberText;
    [SerializeField] private Text _subtitleText;
    [SerializeField] private Image _progressFillImage;
    [SerializeField] private Image _topAccentBar;

    [Header("色設定（ロビーUI統一パレット）")]
    [SerializeField] private Color _normalAccentColor = new Color(0.361f, 0.918f, 0.800f, 1f); // 準備完了シアン
    [SerializeField] private Color _finalAccentColor = new Color(0.976f, 0.827f, 0.427f, 1f);  // 最終1秒ゴールド

    [Header("アニメーション設定")]
    [SerializeField] private float _fadeSpeed = 10f;
    [SerializeField] private float _numberPunchScale = 1.38f;
    [SerializeField] private float _numberReturnSpeed = 7.5f;

    private bool _isCountingDown;
    private float _smoothedRemaining = -1f;
    private float _totalDuration = 3f;
    private int _lastDisplayedSecond = -1;
    private float _currentNumberScale = 1f;
    private Vector2 _basePanelAnchoredPos;
    private bool _hasCapturedBasePos;

    private void Awake()
    {
        if (_panelRect != null)
        {
            _basePanelAnchoredPos = _panelRect.anchoredPosition;
            _hasCapturedBasePos = true;
        }
        if (_canvasGroup != null)
        {
            _canvasGroup.alpha = 0f;
            _canvasGroup.blocksRaycasts = false;
            _canvasGroup.interactable = false;
        }
        SetChildrenVisualActive(false);
    }

    private void OnEnable()
    {
        DirectLobbyReadySync.OnReadyStateChanged -= HandleReadyStateChanged;
        DirectLobbyReadySync.OnReadyStateChanged += HandleReadyStateChanged;
        SyncFromReadyState();
    }

    private void OnDisable()
    {
        DirectLobbyReadySync.OnReadyStateChanged -= HandleReadyStateChanged;
    }

    private void HandleReadyStateChanged()
    {
        SyncFromReadyState();
    }

    private void SyncFromReadyState()
    {
        bool active = DirectLobbyReadySync.IsDirectReadyActive && DirectLobbyReadySync.CountdownSeconds >= 0f;
        if (!active)
        {
            _isCountingDown = false;
            _smoothedRemaining = -1f;
            _lastDisplayedSecond = -1;
            return;
        }

        _totalDuration = Mathf.Max(0.5f, DirectLobbyReadySync.CountdownDurationSeconds);
        float serverRemaining = DirectLobbyReadySync.CountdownSeconds;

        // 初回またはサーバーとのズレが大きい場合はスナップし、それ以外は滑らかに補間追従
        if (!_isCountingDown || _smoothedRemaining < 0f || Mathf.Abs(_smoothedRemaining - serverRemaining) > 0.35f)
        {
            _smoothedRemaining = serverRemaining;
        }
        else
        {
            _smoothedRemaining = Mathf.Lerp(_smoothedRemaining, serverRemaining, 0.45f);
        }

        _isCountingDown = true;
        SetChildrenVisualActive(true);
        UpdateStaticTexts();
    }

    private void Update()
    {
        float dt = Time.unscaledDeltaTime;

        if (_isCountingDown)
        {
            _smoothedRemaining = Mathf.Max(0f, _smoothedRemaining - dt);
            int displaySec = Mathf.Max(1, Mathf.CeilToInt(_smoothedRemaining));

            if (displaySec != _lastDisplayedSecond)
            {
                _lastDisplayedSecond = displaySec;
                _currentNumberScale = _numberPunchScale;
                if (_countdownNumberText != null)
                {
                    _countdownNumberText.text = displaySec.ToString();
                }
                UISound.Play(UISoundType.Enter);
            }

            // 数字のパンチスケール減衰
            _currentNumberScale = Mathf.Lerp(_currentNumberScale, 1f, Mathf.Clamp01(dt * _numberReturnSpeed));
            if (_countdownNumberText != null)
            {
                _countdownNumberText.rectTransform.localScale = Vector3.one * _currentNumberScale;
            }

            // ゲージ減衰 & 残り1秒でゴールドへ強調
            float ratio = Mathf.Clamp01(_smoothedRemaining / Mathf.Max(0.1f, _totalDuration));
            bool isFinalSecond = _smoothedRemaining <= 1.05f;
            Color accent = Color.Lerp(_normalAccentColor, _finalAccentColor, isFinalSecond ? 1f : (1f - ratio) * 0.5f);

            if (_progressFillImage != null)
            {
                _progressFillImage.fillAmount = ratio;
                _progressFillImage.color = accent;
            }
            if (_topAccentBar != null)
            {
                _topAccentBar.color = accent;
            }
            if (_countdownNumberText != null)
            {
                _countdownNumberText.color = isFinalSecond ? _finalAccentColor : _normalAccentColor;
            }
        }

        // フェードイン / フェードアウト + わずかなスライド演出
        if (_canvasGroup != null)
        {
            float targetAlpha = _isCountingDown ? 1f : 0f;
            float nextAlpha = Mathf.MoveTowards(_canvasGroup.alpha, targetAlpha, dt * _fadeSpeed);
            _canvasGroup.alpha = nextAlpha;

            if (_panelRect != null && _hasCapturedBasePos)
            {
                float slideOffset = (1f - nextAlpha) * 24f;
                _panelRect.anchoredPosition = new Vector2(_basePanelAnchoredPos.x, _basePanelAnchoredPos.y + slideOffset);
            }

            if (!_isCountingDown && nextAlpha <= 0.001f)
            {
                SetChildrenVisualActive(false);
            }
        }
    }

    private void UpdateStaticTexts()
    {
        if (_headerTagText != null)
        {
            var mode = GameModeCatalogSO.Instance.GetModeById(DirectLobbyReadySync.GameModeId);
            string modeLabel = mode != null ? mode.DisplayName : "通常モード";
            _headerTagText.text = $"ALL PLAYERS READY  //  {modeLabel}";
        }

        if (_subtitleText != null)
        {
            _subtitleText.text = $"出撃までまもなく... ({DirectLobbyReadySync.ReadyCount}/{DirectLobbyReadySync.TotalCount} READY)";
        }
    }

    private void SetChildrenVisualActive(bool active)
    {
        if (_panelRect != null && _panelRect.gameObject != gameObject)
        {
            if (_panelRect.gameObject.activeSelf != active)
            {
                _panelRect.gameObject.SetActive(active);
            }
        }
    }
}
