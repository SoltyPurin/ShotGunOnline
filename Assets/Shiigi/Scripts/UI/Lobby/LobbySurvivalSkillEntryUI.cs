using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// ロビーのサバイバルスキル一覧ダイアログ内に並べる1スキル分のカードUI。
/// 見た目・レイアウトは SurvivalSkillCard.prefab 側で定義し、スクリプトは表示値の反映のみ行う。
/// </summary>
public class LobbySurvivalSkillEntryUI : MonoBehaviour
{
    [SerializeField] private Image _accentBarImage;
    [SerializeField] private Outline _cardOutline;
    [SerializeField] private TMP_Text _tagText;
    [SerializeField] private TMP_Text _titleText;
    [SerializeField] private TMP_Text _metaText;
    [SerializeField] private TMP_Text _descriptionText;

    public void Setup(SurvivalUpgradeEffectSO effect)
    {
        if (effect == null) return;

        Color accent = effect.AccentColor;
        if (_accentBarImage != null)
        {
            _accentBarImage.color = accent;
        }
        if (_cardOutline != null)
        {
            _cardOutline.effectColor = new Color(accent.r, accent.g, accent.b, 0.72f);
        }
        if (_tagText != null)
        {
            _tagText.text = string.IsNullOrWhiteSpace(effect.Tag)
                ? SurvivalUpgradeRarityUtility.GetDisplayLabel(effect.Rarity)
                : effect.Tag;
            _tagText.color = accent;
        }
        if (_titleText != null)
        {
            _titleText.text = effect.IsEvolution ? $"★ {effect.Title}" : effect.Title;
        }
        if (_metaText != null)
        {
            string maxLabel = effect.MaxStacks > 0 ? $"MAX Lv.{effect.MaxStacks}" : "むせいげん";
            if (effect.IsEvolution && effect.EvolvesFrom != null)
            {
                _metaText.text = $"しんか元: {effect.EvolvesFrom.Title}  /  {maxLabel}";
            }
            else if (effect.BossChestOnly)
            {
                _metaText.text = $"ボスたからばこ限定  /  {maxLabel}";
            }
            else
            {
                string rarityLabel = SurvivalUpgradeRarityUtility.GetDisplayLabel(effect.Rarity);
                _metaText.text = $"{rarityLabel}  /  {maxLabel}";
            }
        }
        if (_descriptionText != null)
        {
            _descriptionText.richText = true;
            _descriptionText.text = SurvivalUpgradeDescriptionFormatter.Format(effect.GetDisplayDescription(0), accent);
        }
    }
}
