using System;
using System.Collections.Generic;
using System.Globalization;
using Jellyfin.Plugin.Danmu.Scrapers.Entity;
using Jellyfin.Plugin.Danmu.Scrapers.Niconico.Entity;

namespace Jellyfin.Plugin.Danmu.Scrapers.Niconico;

/// <summary>
/// ニコニコのコメント（nvcomment threads 形式）をプラグイン既存の
/// Bilibili 形式 ScraperDanmaku に変換する。
/// コマンド（色・位置・サイズ）は可能な範囲で保持する。
/// </summary>
public static class NiconicoCommentConverter
{
    // ニコニコの名前付き色コマンド -> RGB
    private static readonly Dictionary<string, uint> NamedColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["white"] = 0xFFFFFF,
        ["red"] = 0xFF0000,
        ["pink"] = 0xFF8080,
        ["orange"] = 0xFFC000,
        ["yellow"] = 0xFFFF00,
        ["green"] = 0x00FF00,
        ["cyan"] = 0x00FFFF,
        ["blue"] = 0x0000FF,
        ["purple"] = 0xC000FF,
        ["black"] = 0x000000,
        // プレミアム色
        ["white2"] = 0xCCCC99,
        ["niconicowhite"] = 0xCCCC99,
        ["red2"] = 0xCC0033,
        ["truered"] = 0xCC0033,
        ["pink2"] = 0xFF33CC,
        ["orange2"] = 0xFF6600,
        ["passionorange"] = 0xFF6600,
        ["yellow2"] = 0x999900,
        ["madyellow"] = 0x999900,
        ["green2"] = 0x00CC66,
        ["elementalgreen"] = 0x00CC66,
        ["cyan2"] = 0x00CCCC,
        ["blue2"] = 0x3399FF,
        ["marineblue"] = 0x3399FF,
        ["purple2"] = 0x6633CC,
        ["nobleviolet"] = 0x6633CC,
        ["black2"] = 0x666666,
    };

    public static ScraperDanmaku Convert(IEnumerable<NiconicoComment> comments)
    {
        var danmaku = new ScraperDanmaku
        {
            ChatId = 0,
            ChatServer = "public.nvcomment.nicovideo.jp",
        };

        foreach (var comment in comments)
        {
            var text = ConvertComment(comment);
            if (text != null)
            {
                danmaku.Items.Add(text);
            }
        }

        danmaku.Items.Sort((a, b) => a.Progress.CompareTo(b.Progress));
        return danmaku;
    }

    public static ScraperDanmakuText? ConvertComment(NiconicoComment comment)
    {
        if (string.IsNullOrEmpty(comment.Body))
        {
            return null;
        }

        // Bilibili mode: 1=スクロール, 4=下固定, 5=上固定
        var mode = 1;
        var fontSize = 25;
        uint color = 0xFFFFFF;

        if (comment.Commands != null)
        {
            foreach (var command in comment.Commands)
            {
                if (string.IsNullOrEmpty(command))
                {
                    continue;
                }

                var cmd = command.Trim();
                switch (cmd.ToLowerInvariant())
                {
                    case "ue":
                        mode = 5;
                        break;
                    case "shita":
                        mode = 4;
                        break;
                    case "naka":
                        mode = 1;
                        break;
                    case "big":
                        fontSize = 36;
                        break;
                    case "small":
                        fontSize = 18;
                        break;
                    case "medium":
                        fontSize = 25;
                        break;
                    default:
                        if (NamedColors.TryGetValue(cmd, out var named))
                        {
                            color = named;
                        }
                        else if (cmd.StartsWith("#", StringComparison.Ordinal)
                            && cmd.Length == 7
                            && uint.TryParse(cmd.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
                        {
                            color = hex;
                        }

                        break;
                }
            }
        }

        long ctime = 0;
        if (!string.IsNullOrEmpty(comment.PostedAt)
            && DateTimeOffset.TryParse(comment.PostedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var postedAt))
        {
            ctime = postedAt.ToUnixTimeSeconds();
        }

        return new ScraperDanmakuText
        {
            Id = comment.No,
            Progress = Math.Max(0, comment.VposMs),
            Mode = mode,
            Fontsize = fontSize,
            Color = color,
            MidHash = "[niconico]" + (comment.UserId ?? string.Empty),
            Content = comment.Body,
            Ctime = ctime,
            Weight = 1,
            Pool = 0,
        };
    }
}
