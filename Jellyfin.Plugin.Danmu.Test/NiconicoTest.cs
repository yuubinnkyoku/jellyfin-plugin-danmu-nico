using System.Collections.Generic;
using Jellyfin.Plugin.Danmu.Core;
using Jellyfin.Plugin.Danmu.Scrapers.Niconico;
using Jellyfin.Plugin.Danmu.Scrapers.Niconico.Entity;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Danmu.Test;

[TestClass]
public class NiconicoTest : BaseTest
{
    [TestMethod]
    public void Parse_DanimeTitle()
    {
        var parsed = NiconicoTitleParser.Parse("葬送のフリーレン　第1話　冒険の終わり");

        Assert.AreEqual("葬送のフリーレン", parsed.SeriesTitle);
        Assert.AreEqual(1, parsed.EpisodeNumber);
        Assert.AreEqual("冒険の終わり", parsed.Subtitle);
    }

    [TestMethod]
    public void Parse_OfficialTitleWithBrackets()
    {
        var parsed = NiconicoTitleParser.Parse("葬送のフリーレン 第12話「本物の勇者」");

        Assert.AreEqual("葬送のフリーレン", parsed.SeriesTitle);
        Assert.AreEqual(12, parsed.EpisodeNumber);
        Assert.AreEqual("本物の勇者", parsed.Subtitle);
    }

    [TestMethod]
    public void Parse_HashEpisodeAndFullWidth()
    {
        var parsed = NiconicoTitleParser.Parse("【公式】テストアニメ ＃０３ サブタイトル");

        Assert.AreEqual("テストアニメ", parsed.SeriesTitle);
        Assert.AreEqual(3, parsed.EpisodeNumber);
    }

    [TestMethod]
    public void Parse_Chapter()
    {
        var parsed = NiconicoTitleParser.Parse("テストアニメ 第1話 サブChapter.2");

        Assert.AreEqual(2, parsed.ChapterNumber);
        Assert.AreEqual(1, parsed.EpisodeNumber);
    }

    [TestMethod]
    public void Parse_NoEpisode()
    {
        var parsed = NiconicoTitleParser.Parse("劇場版 テストアニメ");

        Assert.AreEqual("劇場版 テストアニメ", parsed.SeriesTitle);
        Assert.IsNull(parsed.EpisodeNumber);
    }

    [TestMethod]
    public void ConvertComment_Commands()
    {
        var comment = new NiconicoComment
        {
            No = 42,
            VposMs = 12345,
            Body = "テスト",
            Commands = new List<string> { "ue", "red", "big" },
            UserId = "user1",
            PostedAt = "2026-01-01T00:00:00+09:00",
        };

        var converted = NiconicoCommentConverter.ConvertComment(comment);

        Assert.IsNotNull(converted);
        Assert.AreEqual(12345, converted.Progress);
        Assert.AreEqual(5, converted.Mode);
        Assert.AreEqual(36, converted.Fontsize);
        Assert.AreEqual(0xFF0000u, converted.Color);
        Assert.AreEqual("テスト", converted.Content);
    }

    [TestMethod]
    public void ConvertComment_HexColorAndShita()
    {
        var comment = new NiconicoComment
        {
            VposMs = 1000,
            Body = "色指定",
            Commands = new List<string> { "shita", "#123abc", "small" },
        };

        var converted = NiconicoCommentConverter.ConvertComment(comment);

        Assert.IsNotNull(converted);
        Assert.AreEqual(4, converted.Mode);
        Assert.AreEqual(18, converted.Fontsize);
        Assert.AreEqual(0x123abcu, converted.Color);
    }

    [TestMethod]
    public void ParseNvCommentInfo_FromEscapedHtml()
    {
        var html = "<div data-props=\"{&quot;nvComment&quot;:{&quot;threadKey&quot;:null,"
            + "&quot;server&quot;:&quot;https://public.nvcomment.nicovideo.jp&quot;,"
            + "&quot;params&quot;:{&quot;targets&quot;:[{&quot;id&quot;:&quot;123&quot;,&quot;fork&quot;:&quot;main&quot;}],"
            + "&quot;language&quot;:&quot;ja-jp&quot;}}}\"></div>";

        var info = NiconicoApi.ParseNvCommentInfo(html);

        Assert.IsNotNull(info);
        Assert.AreEqual("https://public.nvcomment.nicovideo.jp", info.Server);
        Assert.IsNull(info.ThreadKey);
    }

    [TestMethod]
    public void BuildEpisodeMap_PrefersDanimeAndRejectsMismatch()
    {
        var scraper = new Niconico(loggerFactory);
        var videos = new List<NiconicoVideo>
        {
            new()
            {
                ContentId = "so1",
                Title = "テストアニメ 第1話 はじまり",
                ChannelId = 999,
                CommentCounter = 10000,
            },
            new()
            {
                ContentId = "so2",
                Title = "テストアニメ　第1話　はじまり",
                ChannelId = NiconicoApi.DanimeChannelId,
                CommentCounter = 10,
            },
            new()
            {
                ContentId = "so3",
                Title = "全然違うアニメ 第2話 はじまり",
                ChannelId = NiconicoApi.DanimeChannelId,
                CommentCounter = 10,
            },
            new()
            {
                ContentId = "so4",
                Title = "テストアニメ 第2話 つづき",
                ChannelId = NiconicoApi.DanimeChannelId,
                CommentCounter = 10,
            },
        };

        var map = scraper.BuildEpisodeMap("テストアニメ", videos, null);

        Assert.AreEqual(2, map.Count);
        Assert.AreEqual("so2", map[1].ContentId);
        Assert.AreEqual("so4", map[2].ContentId);
    }

    [TestMethod]
    public void ProviderId_EncodeDecode()
    {
        var encoded = DanmuProviderId.Encode(Niconico.ScraperProviderId, "so12345678");

        Assert.AreEqual("niconico:so12345678", encoded);
        Assert.IsTrue(DanmuProviderId.TryDecode(encoded, out var providerId, out var value));
        Assert.AreEqual(Niconico.ScraperProviderId, providerId);
        Assert.AreEqual("so12345678", value);
    }
}
