using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// サバイバルモード用の画面下部マルチプレイヤーHP HUD（最大8人分・ロビーUIデザイン準拠）。
/// MP_SurvivalMode シーン上に直接配置された 8 枚の SurvivalPlayerCardView を管理・更新する。
/// </summary>
public class SurvivalPlayerHudUI : MonoBehaviour
{
    // ロビーUIの遺跡・真鍮・翡翠パレットと調和する8人分のスロットアクセントカラー
    private static readonly Color[] DefaultSlotColors =
    {
        new Color(0.94f, 0.42f, 0.35f, 1f), // P1: コーラルクリムゾン
        new Color(0.36f, 0.92f, 0.80f, 1f), // P2: ジェイドターコイズ
        new Color(0.98f, 0.83f, 0.43f, 1f), // P3: ブラスゴールド
        new Color(0.48f, 0.88f, 0.54f, 1f), // P4: セラドンエメラルド
        new Color(0.96f, 0.60f, 0.28f, 1f), // P5: アンバーカッパー
        new Color(0.42f, 0.72f, 0.96f, 1f), // P6: アストラルアズール
        new Color(0.94f, 0.54f, 0.74f, 1f), // P7: ローズクォーツ
        new Color(0.74f, 0.56f, 0.96f, 1f), // P8: アメジスト
    };

    [Header("シーン上のカード一覧（最大8枚）")]
    [SerializeField] private HorizontalLayoutGroup _cardsLayoutGroup;
    [SerializeField] private SurvivalPlayerCardView[] _playerCards = new SurvivalPlayerCardView[8];

    [Header("人数に応じたカードサイズ自動調整（OFFにするとシーン上のサイズをそのまま使用）")]
    [SerializeField] private bool _autoResizeCardsByPlayerCount = true;
    [SerializeField] private Color[] _slotAccentColors = DefaultSlotColors;

    private readonly List<PlayerDamageKnockBack> _sortedPlayers = new List<PlayerDamageKnockBack>(8);
    private int _boundPlayerCount;

    private void OnEnable()
    {
        PlayerDamageKnockBack.OnActivePlayersChanged -= RefreshAllCards;
        PlayerDamageKnockBack.OnActivePlayersChanged += RefreshAllCards;
        PlayerDamageKnockBack.OnAnySurvivalHealthChanged -= HandleAnyHealthChanged;
        PlayerDamageKnockBack.OnAnySurvivalHealthChanged += HandleAnyHealthChanged;
        PlayerDamageKnockBack.OnAnySurvivalPlayerDied -= HandleAnyPlayerDied;
        PlayerDamageKnockBack.OnAnySurvivalPlayerDied += HandleAnyPlayerDied;

        RefreshAllCards();
    }

    private void OnDisable()
    {
        PlayerDamageKnockBack.OnActivePlayersChanged -= RefreshAllCards;
        PlayerDamageKnockBack.OnAnySurvivalHealthChanged -= HandleAnyHealthChanged;
        PlayerDamageKnockBack.OnAnySurvivalPlayerDied -= HandleAnyPlayerDied;
    }

    private void Update()
    {
        if (_boundPlayerCount != PlayerDamageKnockBack.ActivePlayers.Count)
        {
            RefreshAllCards();
        }

        if (_playerCards == null) return;
        float dt = Time.unscaledDeltaTime;
        for (int i = 0; i < _playerCards.Length; i++)
        {
            var card = _playerCards[i];
            if (card != null && card.gameObject.activeSelf && card.Target != null)
            {
                card.TickAnimation(dt, i);
            }
        }
    }

    public void RefreshAllCards()
    {
        if (_playerCards == null || _playerCards.Length == 0) return;

        _sortedPlayers.Clear();
        var active = PlayerDamageKnockBack.ActivePlayers;
        for (int i = 0; i < active.Count; i++)
        {
            if (active[i] != null)
            {
                _sortedPlayers.Add(active[i]);
            }
        }

        _sortedPlayers.Sort((a, b) => a.OwnerClientId.CompareTo(b.OwnerClientId));
        _boundPlayerCount = _sortedPlayers.Count;

        int displayCount = Mathf.Min(_sortedPlayers.Count, _playerCards.Length);

        if (_autoResizeCardsByPlayerCount && displayCount > 0)
        {
            float cardWidth = displayCount <= 4 ? 316f : (displayCount <= 6 ? 258f : 218f);
            float cardHeight = displayCount <= 4 ? 104f : (displayCount <= 6 ? 98f : 96f);
            float spacing = displayCount <= 4 ? 18f : (displayCount <= 6 ? 12f : 8f);

            if (_cardsLayoutGroup != null)
            {
                _cardsLayoutGroup.spacing = spacing;
            }

            for (int i = 0; i < displayCount; i++)
            {
                _playerCards[i]?.ApplyCardSize(cardWidth, cardHeight);
            }
        }

        for (int i = 0; i < _playerCards.Length; i++)
        {
            var card = _playerCards[i];
            if (card == null) continue;

            if (i < displayCount)
            {
                Color accent = (_slotAccentColors != null && _slotAccentColors.Length > 0)
                    ? _slotAccentColors[i % _slotAccentColors.Length]
                    : DefaultSlotColors[i % DefaultSlotColors.Length];

                if (!card.gameObject.activeSelf)
                {
                    card.gameObject.SetActive(true);
                }
                card.BindPlayer(_sortedPlayers[i], i, accent);
            }
            else
            {
                card.Unbind();
                if (card.gameObject.activeSelf)
                {
                    card.gameObject.SetActive(false);
                }
            }
        }
    }

    private void HandleAnyHealthChanged(PlayerDamageKnockBack player, int currentHp, int maxHp)
    {
        if (player == null || _playerCards == null) return;

        for (int i = 0; i < _playerCards.Length; i++)
        {
            var card = _playerCards[i];
            if (card != null && card.Target == player)
            {
                card.RefreshHealthImmediate(triggerDamageEffect: true);
                return;
            }
        }

        RefreshAllCards();
    }

    private void HandleAnyPlayerDied(PlayerDamageKnockBack player)
    {
        if (player == null || _playerCards == null) return;

        for (int i = 0; i < _playerCards.Length; i++)
        {
            var card = _playerCards[i];
            if (card != null && card.Target == player)
            {
                card.RefreshHealthImmediate(triggerDamageEffect: true);
                return;
            }
        }
    }
}
