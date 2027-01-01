using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.Danmu.Scrapers.Niconico;

/// <summary>
/// ニコニコ動画のタイトル（例: 「葬送のフリーレン　第1話　冒険の終わり」）から
/// シリーズ名・話数・サブタイトルを取り出す。
/// NCOverlay (nco-utils) の parse/compare の方針を簡略化して移植したもの。
/// </summary>
public static class NiconicoTitleParser
{
    // 第1話 / 第01話 / #1 / #01 / EP1 / ep.1 / episode 1 / エピソード1 / 1話
    private static readonly Regex EpisodeRegex = new(
        @"(?:第\s*(?<n1>\d{1,4})\s*[話回]|#\s*(?<n2>\d{1,4})(?!\d)|(?i:episode|ep)\.?\s*(?<n3>\d{1,4})(?!\d)|エピソード\s*(?<n4>\d{1,4})|(?<![\d第])(?<n5>\d{1,4})\s*話)",
        RegexOptions.Compiled);

    private static readonly Regex BracketPrefixRegex = new(@"^\s*[【\[][^】\]]*[】\]]\s*", RegexOptions.Compiled);

    private static readonly Regex ChapterRegex = new(@"^(?<title>.+?)Chapter\.(?<chapter>[1-6])$", RegexOptions.Compiled);

    public sealed class ParsedTitle
    {
        public string SeriesTitle { get; set; } = string.Empty;

        public int? EpisodeNumber { get; set; }

        public string Subtitle { get; set; } = string.Empty;

        /// <summary>dアニメ分割配信の Chapter 番号（1-6）。通常動画は null。</summary>
        public int? ChapterNumber { get; set; }
    }

    public static ParsedTitle Parse(string? title)
    {
        var result = new ParsedTitle();
        if (string.IsNullOrWhiteSpace(title))
        {
            return result;
        }

        var text = NormalizeWidth(title.Trim());

        // 【公式】等の接頭辞を除去
        while (BracketPrefixRegex.IsMatch(text))
        {
            text = BracketPrefixRegex.Replace(text, string.Empty, 1).Trim();
        }

        var chapterMatch = ChapterRegex.Match(text);
        if (chapterMatch.Success)
        {
            result.ChapterNumber = int.Parse(chapterMatch.Groups["chapter"].Value, CultureInfo.InvariantCulture);
            text = chapterMatch.Groups["title"].Value.Trim();
        }

        var match = EpisodeRegex.Match(text);
        if (match.Success)
        {
            foreach (var groupName in new[] { "n1", "n2", "n3", "n4", "n5" })
            {
                var group = match.Groups[groupName];
                if (group.Success && int.TryParse(group.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                {
                    result.EpisodeNumber = number;
                    break;
                }
            }

            result.SeriesTitle = CleanSeriesTitle(text[..match.Index]);
            result.Subtitle = CleanSubtitle(text[(match.Index + match.Length)..]);
        }
        else
        {
            result.SeriesTitle = CleanSeriesTitle(text);
        }

        return result;
    }

    /// <summary>
    /// 比較用に空白・記号を取り除いた文字列を返す。
    /// </summary>
    public static string StripForCompare(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var normalized = NormalizeWidth(text);
        var builder = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(char.ToLowerInvariant(ch));
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// 全角英数字を半角に寄せる。
    /// </summary>
    public static string NormalizeWidth(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch >= '！' && ch <= '～')
            {
                builder.Append((char)(ch - '！' + '!'));
            }
            else if (ch == '　')
            {
                builder.Append(' ');
            }
            else
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }

    private static string CleanSeriesTitle(string text)
    {
        var cleaned = text.Trim().Trim('「', '『', '」', '』', '"', '\'', ':', '：', '-', '―', '～', '~', ' ');
        // 末尾のシーズン表記は比較を邪魔するので落とす（例: 「〇〇 2期」「〇〇 第2期」）
        cleaned = Regex.Replace(cleaned, @"\s*第?\d+\s*期$", string.Empty).Trim();
        cleaned = Regex.Replace(cleaned, @"\s*(?i:season)\s*\d+$", string.Empty).Trim();
        return cleaned;
    }

    private static string CleanSubtitle(string text)
    {
        return text.Trim().Trim('「', '『', '」', '』', '"', '\'', ':', '：', '-', '―', ' ', '　');
    }
}
