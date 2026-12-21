using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public enum SurvivalLiveActionKind : byte
{
    Knockdown = 0,
    Revived = 1,
    Death = 2,
    LevelUp = 3,
    Ultimate = 4,
}

/// <summary>
/// サバイバルモード画面左上に配置する、顔アイコン付きライブアクション通知フィード。
/// 最大8人プレイでも見やすくするため、同時表示は最大4枠・超過分はキュー待機で順次表示する。
/// UI要素は MP_SurvivalMode シーン上に事前配置し、本クラスは値反映とアニメーション制御のみ行う。
/// </summary>
public class SurvivalLiveActionFeedUI : MonoBehaviour
{
    private const int MaxQueueSize = 24;

    private static readonly Color KnockdownAccent = new Color(0.961f, 0.620f, 0.239f, 1f);
    private static readonly Color RevivedAccent = new Color(0.361f, 0.918f, 0.784f, 1f);
    private static readonly Color DeathAccent = new Color(0.910f, 0.329f, 0.271f, 1f);
    private static readonly Color LevelUpAccent = new Color(0.976f, 0.827f, 0.427f, 1f);
    private static readonly Color UltimateAccent = new Color(0.337f, 0.831f, 1.000f, 1f);

    [Serializable]
    public class NotificationSlot
    {
        public GameObject Root;
        public CanvasGroup CanvasGroup;
        public RectTransform SlideRect;
        public Image AccentBarImage;
        public Outline FrameOutline;
        public Image PortraitImage;
        public TMP_Text MessageText;

        [NonSerialized] public bool IsActive;
        [NonSerialized] public float Elapsed;
        [NonSerialized] public float HoldDuration;
    }

    private readonly struct QueuedNotification
    {
        public readonly SurvivalLiveActionKind Kind;
        public readonly string PlayerName;
        public readonly int SkinIndex;
        public readonly int Param;

        public QueuedNotification(SurvivalLiveActionKind kind, string playerName, int skinIndex, int param)
        {
            Kind = kind;
            PlayerName = playerName;
            SkinIndex = skinIndex;
            Param = param;
        }
    }

    [Header("通知スロット参照（最大4枠・シーン上に配置）")]
    [SerializeField] private NotificationSlot[] _slots = new NotificationSlot[4];

    [Header("スキン別ポートレート（SurvivalPlayerCardView と共通）")]
    [SerializeField] private Sprite[] _skinPortraits;

    [Header("アニメーション設定")]
    [Min(0.05f)] [SerializeField] private float _slideInSeconds = 0.22f;
    [Min(0.5f)] [SerializeField] private float _normalHoldSeconds = 3.0f;
    [Min(0.5f)] [SerializeField] private float _queuedHoldSeconds = 2.0f;
    [Min(0.05f)] [SerializeField] private float _fadeOutSeconds = 0.28f;
    [SerializeField] private float _slideOffsetX = -44f;

    private readonly Queue<QueuedNotification> _queue = new Queue<QueuedNotification>(16);

    private void Awake()
    {
        HideAllSlotsImmediate();
    }

    /// <summary>
    /// 指定プレイヤーのアクション通知をキューへ追加し、空きスロットがあれば即座に表示する。
    /// </summary>
    public void EnqueueAction(SurvivalLiveActionKind kind, ulong subjectClientId, int param = 0)
    {
        ResolvePlayerVisuals(subjectClientId, out string displayName, out int skinIndex);
        EnqueueAction(kind, displayName, skinIndex, param);
    }

    /// <summary>
    /// 名前・スキンインデックス指定で通知をキューへ追加する。
    /// </summary>
    public void EnqueueAction(SurvivalLiveActionKind kind, string playerName, int skinIndex, int param = 0)
    {
        if (_slots == null || _slots.Length == 0) return;

        while (_queue.Count >= MaxQueueSize)
        {
            _queue.Dequeue();
        }

        string safeName = string.IsNullOrEmpty(playerName) ? "Player" : EscapeRichText(playerName);
        _queue.Enqueue(new QueuedNotification(kind, safeName, skinIndex, param));
        TryDispatchQueuedNotifications();
    }

    /// <summary>
    /// 全スロットおよび待機キューを即時クリアする（ゲーム開始・終了時）。
    /// </summary>
    public void ClearAll()
    {
        _queue.Clear();
        HideAllSlotsImmediate();
    }

    private void Update()
    {
        if (_slots == null || _slots.Length == 0) return;

        float dt = Time.unscaledDeltaTime;
        bool anyFreed = false;

        for (int i = 0; i < _slots.Length; i++)
        {
            var slot = _slots[i];
            if (slot == null || !slot.IsActive) continue;

            // キューに待機がある場合は表示時間を短縮して回転を早める
            if (_queue.Count > 0 && slot.HoldDuration > _queuedHoldSeconds)
            {
                slot.HoldDuration = _queuedHoldSeconds;
            }

            slot.Elapsed += dt;
            float fadeOutStart = _slideInSeconds + slot.HoldDuration;
            float totalDuration = fadeOutStart + _fadeOutSeconds;

            if (slot.Elapsed < _slideInSeconds)
            {
                float t = Mathf.Clamp01(slot.Elapsed / _slideInSeconds);
                float eased = 1f - Mathf.Pow(1f - t, 3f);
                ApplySlotVisualTransform(slot, eased, Mathf.Lerp(_slideOffsetX, 0f, eased));
            }
            else if (slot.Elapsed < fadeOutStart)
            {
                ApplySlotVisualTransform(slot, 1f, 0f);
            }
            else if (slot.Elapsed < totalDuration)
            {
                float t = Mathf.Clamp01((slot.Elapsed - fadeOutStart) / _fadeOutSeconds);
                ApplySlotVisualTransform(slot, 1f - t, Mathf.Lerp(0f, _slideOffsetX * 0.45f, t));
            }
            else
            {
                DeactivateSlot(slot);
                anyFreed = true;
            }
        }

        if (anyFreed && _queue.Count > 0)
        {
            TryDispatchQueuedNotifications();
        }
    }

    private void TryDispatchQueuedNotifications()
    {
        if (_slots == null) return;

        while (_queue.Count > 0)
        {
            NotificationSlot freeSlot = FindFreeSlot();
            if (freeSlot == null) break;

            QueuedNotification next = _queue.Dequeue();
            ActivateSlot(freeSlot, in next);
        }
    }

    private NotificationSlot FindFreeSlot()
    {
        for (int i = 0; i < _slots.Length; i++)
        {
            var slot = _slots[i];
            if (slot != null && slot.Root != null && !slot.IsActive)
            {
                return slot;
            }
        }
        return null;
    }

    private void ActivateSlot(NotificationSlot slot, in QueuedNotification item)
    {
        slot.IsActive = true;
        slot.Elapsed = 0f;
        slot.HoldDuration = _queue.Count > 0 ? _queuedHoldSeconds : _normalHoldSeconds;

        Color accent = GetAccentColor(item.Kind);
        if (slot.AccentBarImage != null)
        {
            slot.AccentBarImage.color = accent;
        }
        if (slot.FrameOutline != null)
        {
            Color outlineColor = accent;
            outlineColor.a = 0.72f;
            slot.FrameOutline.effectColor = outlineColor;
        }
        if (slot.PortraitImage != null)
        {
            Sprite portrait = ResolvePortraitSprite(item.SkinIndex);
            if (portrait != null)
            {
                slot.PortraitImage.sprite = portrait;
                slot.PortraitImage.enabled = true;
            }
            slot.PortraitImage.color = item.Kind == SurvivalLiveActionKind.Death
                ? new Color(0.55f, 0.50f, 0.48f, 0.85f)
                : Color.white;
        }
        if (slot.MessageText != null)
        {
            slot.MessageText.text = FormatMessage(item.Kind, item.PlayerName, item.Param);
        }

        slot.Root.transform.SetAsLastSibling();
        slot.Root.SetActive(true);
        ApplySlotVisualTransform(slot, 0f, _slideOffsetX);
    }

    private void DeactivateSlot(NotificationSlot slot)
    {
        slot.IsActive = false;
        slot.Elapsed = 0f;
        if (slot.CanvasGroup != null)
        {
            slot.CanvasGroup.alpha = 0f;
        }
        if (slot.Root != null)
        {
            slot.Root.SetActive(false);
        }
    }

    private void HideAllSlotsImmediate()
    {
        if (_slots == null) return;
        for (int i = 0; i < _slots.Length; i++)
        {
            if (_slots[i] != null)
            {
                DeactivateSlot(_slots[i]);
            }
        }
    }

    private static void ApplySlotVisualTransform(NotificationSlot slot, float alpha, float offsetX)
    {
        if (slot.CanvasGroup != null)
        {
            slot.CanvasGroup.alpha = alpha;
        }
        if (slot.SlideRect != null)
        {
            Vector2 pos = slot.SlideRect.anchoredPosition;
            pos.x = offsetX;
            slot.SlideRect.anchoredPosition = pos;
        }
    }

    private Sprite ResolvePortraitSprite(int skinIndex)
    {
        if (_skinPortraits == null || _skinPortraits.Length == 0) return null;
        int safeIndex = ((skinIndex % _skinPortraits.Length) + _skinPortraits.Length) % _skinPortraits.Length;
        return _skinPortraits[safeIndex];
    }

    private static void ResolvePlayerVisuals(ulong clientId, out string displayName, out int skinIndex)
    {
        var agent = SurvivalPlayerAgent.FindByClientId(clientId);
        if (agent != null)
        {
            displayName = agent.DisplayName;
            var skinSync = agent.GetComponentInChildren<PlayerSkinSync>(true);
            skinIndex = skinSync != null ? skinSync.SkinId : (int)(clientId & 0x7FFFFFFF);
            return;
        }

        displayName = $"Player {clientId + 1}";
        skinIndex = (int)(clientId & 0x7FFFFFFF);
    }

    private static Color GetAccentColor(SurvivalLiveActionKind kind)
    {
        return kind switch
        {
            SurvivalLiveActionKind.Knockdown => KnockdownAccent,
            SurvivalLiveActionKind.Revived => RevivedAccent,
            SurvivalLiveActionKind.Death => DeathAccent,
            SurvivalLiveActionKind.LevelUp => LevelUpAccent,
            SurvivalLiveActionKind.Ultimate => UltimateAccent,
            _ => LevelUpAccent,
        };
    }

    private static string FormatMessage(SurvivalLiveActionKind kind, string playerName, int param)
    {
        return kind switch
        {
            SurvivalLiveActionKind.Knockdown => $"<b>{playerName}</b> <color=#FFB25C>がダウン！ たすけよう！</color>",
            SurvivalLiveActionKind.Revived => $"<b>{playerName}</b> <color=#5CEAC8>がふっかつ！</color>",
            SurvivalLiveActionKind.Death => $"<b>{playerName}</b> <color=#F06652>がたおれた...</color>",
            SurvivalLiveActionKind.LevelUp => $"<b>{playerName}</b> <color=#F9D36D>が Lv.{Mathf.Max(1, param)} にアップ！</color>",
            SurvivalLiveActionKind.Ultimate => $"<b>{playerName}</b> <color=#7BE3FF>がひっさつわざをはつどう！</color>",
            _ => $"<b>{playerName}</b>",
        };
    }

    private static string EscapeRichText(string raw)
    {
        return raw.Replace("<", "\u200B<").Replace(">", ">\u200B");
    }
}
