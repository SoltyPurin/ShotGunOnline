using System.Text.RegularExpressions;
using UnityEngine;

/// <summary>
/// サバイバルモードのアップグレード説明文に対して、数値・発動条件・主要効果などの
/// 重要テキストを「能力ごとのアクセントカラー1色」で統一強調するフォーマッタ。
/// 3択パネル・ビルド一覧HUD・ロビーのスキル一覧で共通利用する。
/// </summary>
public static class SurvivalUpgradeDescriptionFormatter
{
    private static readonly Color DefaultAccentColor = new Color(1f, 0.86f, 0.38f, 1f);

    // 既に RichText タグが含まれている場合は二重適用しない
    private static readonly Regex ExistingTagRegex = new Regex(@"<color=", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // 1カード内で強調する重要語句（数値・CT・発動条件・排他表記・主要効果）をまとめて1色でハイライト
    private static readonly Regex HighlightTokenRegex = new Regex(
        @"(?:（[^）]*(?:排他|CT)[^）]*）|\([^)]*(?:排他|CT)[^)]*\)|" +
        @"フルチャージはっしゃ時|フルチャージめいちゅう時|フルチャージで|ノーチャージめいちゅう時|ノーチャージで|" +
        @"オーバーヒート時に|てきを\s*たおすたびに|てきを\s*たおすと|げきはじに|HP\s*\d+%\s*いかのとき|たすけると|とると|" +
        @"[+\-][0-9]+(?:\.[0-9]+)?(?:%|ストック)?|[0-9]+(?:\.[0-9]+)?(?:ほん|たい|ど|びょう|%))",
        RegexOptions.Compiled);

    /// <summary>
    /// 既定色（ゴールド1色）で説明文の重要テキストを強調する。
    /// </summary>
    public static string Format(string rawDescription)
    {
        return Format(rawDescription, DefaultAccentColor);
    }

    /// <summary>
    /// 指定された能力のアクセントカラー1色で説明文の重要テキストを強調する。
    /// 暗い背景上で見にくくならないよう、明度が低い色は自動で明るく補正する。
    /// </summary>
    public static string Format(string rawDescription, Color accentColor)
    {
        if (string.IsNullOrEmpty(rawDescription))
        {
            return string.Empty;
        }

        if (ExistingTagRegex.IsMatch(rawDescription))
        {
            return rawDescription;
        }

        string hex = ToReadableHighlightHex(accentColor);
        return HighlightTokenRegex.Replace(rawDescription, m => $"<color=#{hex}><b>{m.Value}</b></color>");
    }

    private static string ToReadableHighlightHex(Color color)
    {
        Color.RGBToHSV(color, out float h, out float s, out float v);
        // 暗い背景カード上でくっきり読めるよう、明度と彩度を適度に整える
        v = Mathf.Max(v, 0.88f);
        s = Mathf.Clamp(s, 0.35f, 0.82f);
        Color readable = Color.HSVToRGB(h, s, v);
        return ColorUtility.ToHtmlStringRGB(readable);
    }
}
