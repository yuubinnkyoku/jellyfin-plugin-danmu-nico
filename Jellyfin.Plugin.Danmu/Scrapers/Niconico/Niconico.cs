using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Danmu.Core.Extensions;
using Jellyfin.Plugin.Danmu.Scrapers.Entity;
using Jellyfin.Plugin.Danmu.Scrapers.Niconico.Entity;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Danmu.Scrapers.Niconico;

/// <summary>
/// ニコニコ動画（dアニメストア ニコニコ支店・公式チャンネル・コメント専用動画）から
/// 弾幕を取得するスクレイパー。
///
/// ニコニコにはシリーズという実体がないため、シーズンの ProviderId には
/// 「series:&lt;シリーズ名&gt;」を保存し、GetMedia のたびに検索して話数を対応付ける。
/// エピソード／映画の ProviderId は動画ID（so12345678 等）そのもの。
///
/// マッチング方針は NCOverlay (nco-utils) を移植:
/// - シリーズ名の類似度 0.85 以上かつ話数が完全一致した場合のみ採用
/// - サブタイトルが短い（6文字未満）場合はサブタイトル一致を根拠にしない
/// - 同順位の候補が多すぎる場合は誤マッチを避けて採用しない
/// - 優先順位は dアニメ支店 &gt; 公式チャンネル &gt; コメント専用動画
/// </summary>
public class Niconico : AbstractScraper
{
    public const string ScraperProviderName = "ニコニコ動画";
    public const string ScraperProviderId = "NiconicoID";

    private const string SeriesIdPrefix = "series:";
    private const double TitleSimilarityThreshold = 0.85;
    private const int MaxCandidatesPerEpisode = 3;
    private const int ShortSubtitleLength = 6;

    private readonly NiconicoApi _api;

    public Niconico(ILoggerFactory logManager)
        : base(logManager.CreateLogger<Niconico>())
    {
        _api = new NiconicoApi(logManager);
    }

    public override int DefaultOrder => 8;

    // 既存ユーザーの自動ダウンロード対象に勝手に入らないよう既定では無効
    public override bool DefaultEnable => false;

    public override string Name => "ニコニコ動画";

    public override string ProviderName => ScraperProviderName;

    public override string ProviderId => ScraperProviderId;

    public override uint HashPrefix => 18;

    public override async Task<List<ScraperSearchInfo>> Search(BaseItem item)
    {
        var list = new List<ScraperSearchInfo>();
        var searchName = NormalizeSearchName(item.Name);
        var videos = await _api.SearchAsync(searchName, CancellationToken.None).ConfigureAwait(false);

        if (item is Movie)
        {
            foreach (var video in videos.Where(v => IsCandidateSource(v)))
            {
                var parsed = NiconicoTitleParser.Parse(video.Title);
                if (!IsTitleMatch(searchName, parsed.SeriesTitle))
                {
                    continue;
                }

                list.Add(new ScraperSearchInfo
                {
                    Id = video.ContentId,
                    Name = video.Title,
                    Category = SourceLabel(video),
                    Year = ParseYear(video.StartTime),
                    EpisodeSize = 1,
                });
            }

            return list;
        }

        foreach (var group in GroupBySeries(videos))
        {
            if (!IsTitleMatch(searchName, group.SeriesTitle))
            {
                continue;
            }

            list.Add(new ScraperSearchInfo
            {
                Id = SeriesIdPrefix + group.SeriesTitle,
                Name = group.SeriesTitle,
                Category = group.SourceLabel,
                Year = group.Year,
                EpisodeSize = group.Episodes.Count,
            });
        }

        return list;
    }

    public override async Task<string?> SearchMediaId(BaseItem item)
    {
        var results = await Search(item).ConfigureAwait(false);
        if (results.Count == 0)
        {
            return null;
        }

        var searchName = NormalizeSearchName(item.Name);

        // 年が一致するものを優先し、次に類似度・話数の多い順
        var best = results
            .OrderByDescending(r => item.ProductionYear.HasValue && r.Year == item.ProductionYear ? 1 : 0)
            .ThenByDescending(r => searchName.Distance(r.Name))
            .ThenByDescending(r => r.EpisodeSize)
            .First();

        // 候補が複数あって最良候補と僅差の場合は誤マッチを避ける
        if (results.Count > 1)
        {
            var bestScore = searchName.Distance(best.Name);
            var rivals = results.Count(r => r.Id != best.Id && searchName.Distance(r.Name) >= bestScore - 0.01);
            if (rivals >= MaxCandidatesPerEpisode)
            {
                log.LogInformation("[{0}] 候補が多すぎるため自動マッチを見送る: {1}", Name, searchName);
                return null;
            }
        }

        return best.Id;
    }

    public override async Task<ScraperMedia?> GetMedia(BaseItem item, string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return null;
        }

        if (item is Movie || !id.StartsWith(SeriesIdPrefix, StringComparison.Ordinal))
        {
            return new ScraperMedia
            {
                Id = id,
                CommentId = id,
                Episodes = new List<ScraperEpisode>
                {
                    new() { Id = id, CommentId = id, Title = item.Name ?? string.Empty },
                },
            };
        }

        var seriesTitle = id[SeriesIdPrefix.Length..];
        var videos = await _api.SearchAsync(seriesTitle, CancellationToken.None).ConfigureAwait(false);
        var episodeMap = BuildEpisodeMap(seriesTitle, videos, item);

        if (episodeMap.Count == 0)
        {
            log.LogInformation("[{0}] 話数を対応付けられる動画が見つからない: {1}", Name, seriesTitle);
            return null;
        }

        var media = new ScraperMedia { Id = id };
        var maxEpisode = episodeMap.Keys.Max();
        for (var number = 1; number <= maxEpisode; number++)
        {
            if (episodeMap.TryGetValue(number, out var video))
            {
                media.Episodes.Add(new ScraperEpisode
                {
                    Id = video.ContentId,
                    CommentId = video.ContentId,
                    Title = video.Title,
                });
            }
            else
            {
                // 欠番は位置合わせのため空エピソードで埋める
                media.Episodes.Add(new ScraperEpisode
                {
                    Id = string.Empty,
                    CommentId = string.Empty,
                    Title = $"第{number}話",
                });
            }
        }

        return media;
    }

    public override Task<ScraperEpisode?> GetMediaEpisode(BaseItem item, string id)
    {
        if (string.IsNullOrEmpty(id) || id.StartsWith(SeriesIdPrefix, StringComparison.Ordinal))
        {
            return Task.FromResult<ScraperEpisode?>(null);
        }

        return Task.FromResult<ScraperEpisode?>(new ScraperEpisode
        {
            Id = id,
            CommentId = id,
            Title = item.Name ?? string.Empty,
        });
    }

    public override async Task<ScraperDanmaku?> GetDanmuContent(BaseItem item, string commentId)
    {
        if (string.IsNullOrWhiteSpace(commentId) || commentId.StartsWith(SeriesIdPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var comments = await _api.GetCommentsAsync(commentId, CancellationToken.None).ConfigureAwait(false);
        if (comments.Count == 0)
        {
            log.LogInformation("[{0}] コメントを取得できなかった: {1}", Name, commentId);
            return null;
        }

        return NiconicoCommentConverter.Convert(comments);
    }

    public override async Task<List<ScraperSearchInfo>> SearchForApi(string keyword)
    {
        var videos = await _api.SearchAsync(keyword, CancellationToken.None).ConfigureAwait(false);
        return videos
            .Where(v => IsCandidateSource(v))
            .Select(v => new ScraperSearchInfo
            {
                Id = v.ContentId,
                Name = v.Title,
                Category = SourceLabel(v),
                Year = ParseYear(v.StartTime),
                EpisodeSize = 1,
            })
            .ToList();
    }

    public override async Task<List<ScraperEpisode>> GetEpisodesForApi(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return new List<ScraperEpisode>();
        }

        if (!id.StartsWith(SeriesIdPrefix, StringComparison.Ordinal))
        {
            return new List<ScraperEpisode>
            {
                new() { Id = id, CommentId = id, Title = id },
            };
        }

        var seriesTitle = id[SeriesIdPrefix.Length..];
        var videos = await _api.SearchAsync(seriesTitle, CancellationToken.None).ConfigureAwait(false);
        var episodeMap = BuildEpisodeMap(seriesTitle, videos, null);
        return episodeMap
            .OrderBy(pair => pair.Key)
            .Select(pair => new ScraperEpisode
            {
                Id = pair.Value.ContentId,
                CommentId = pair.Value.ContentId,
                Title = pair.Value.Title,
            })
            .ToList();
    }

    public override async Task<ScraperDanmaku?> DownloadDanmuForApi(string commentId)
    {
        return await GetDanmuContent(null!, commentId).ConfigureAwait(false);
    }

    /// <summary>
    /// シリーズ名に一致する動画から 話数 -> 動画 の対応表を作る。
    /// 同じ話数に複数候補がある場合はソース優先順位とコメント数で選ぶ。
    /// </summary>
    internal Dictionary<int, NiconicoVideo> BuildEpisodeMap(string seriesTitle, List<NiconicoVideo> videos, BaseItem? item)
    {
        var candidates = new Dictionary<int, List<NiconicoVideo>>();

        foreach (var video in videos)
        {
            if (!IsCandidateSource(video))
            {
                continue;
            }

            var parsed = NiconicoTitleParser.Parse(video.Title);

            // 分割配信 (Chapter) は単体では話として扱わない
            if (parsed.ChapterNumber.HasValue || !parsed.EpisodeNumber.HasValue)
            {
                continue;
            }

            if (!IsTitleMatch(seriesTitle, parsed.SeriesTitle))
            {
                continue;
            }

            // Jellyfin 側にサブタイトルがあり、十分な長さがある場合のみ照合する。
            // 短いサブタイトルは偶然一致しやすいので根拠にしない (nco-utils の方針)。
            if (item is Episode episode
                && episode.IndexNumber == parsed.EpisodeNumber
                && !string.IsNullOrEmpty(episode.Name)
                && !string.IsNullOrEmpty(parsed.Subtitle)
                && NiconicoTitleParser.StripForCompare(parsed.Subtitle).Length >= ShortSubtitleLength
                && NiconicoTitleParser.StripForCompare(episode.Name).Length >= ShortSubtitleLength
                && episode.Name.Distance(parsed.Subtitle) < 0.5)
            {
                log.LogDebug("[{0}] サブタイトル不一致のため除外: {1} / {2}", Name, episode.Name, parsed.Subtitle);
                continue;
            }

            var number = parsed.EpisodeNumber.Value;
            if (!candidates.TryGetValue(number, out var list))
            {
                list = new List<NiconicoVideo>();
                candidates[number] = list;
            }

            list.Add(video);
        }

        var result = new Dictionary<int, NiconicoVideo>();
        foreach (var (number, list) in candidates)
        {
            var bestTier = list.Min(SourceTier);
            var best = list
                .Where(v => SourceTier(v) == bestTier)
                .OrderByDescending(v => v.CommentCounter)
                .ToList();

            if (best.Count > MaxCandidatesPerEpisode)
            {
                log.LogInformation("[{0}] 第{1}話の候補が多すぎるため見送る: {2}件", Name, number, best.Count);
                continue;
            }

            result[number] = best[0];
        }

        return result;
    }

    private sealed class SeriesGroup
    {
        public string SeriesTitle { get; set; } = string.Empty;

        public string SourceLabel { get; set; } = string.Empty;

        public int? Year { get; set; }

        public HashSet<int> Episodes { get; } = new();
    }

    private List<SeriesGroup> GroupBySeries(List<NiconicoVideo> videos)
    {
        var groups = new Dictionary<string, SeriesGroup>(StringComparer.OrdinalIgnoreCase);

        foreach (var video in videos)
        {
            if (!IsCandidateSource(video))
            {
                continue;
            }

            var parsed = NiconicoTitleParser.Parse(video.Title);
            if (parsed.ChapterNumber.HasValue || !parsed.EpisodeNumber.HasValue || string.IsNullOrEmpty(parsed.SeriesTitle))
            {
                continue;
            }

            var key = NiconicoTitleParser.StripForCompare(parsed.SeriesTitle);
            if (!groups.TryGetValue(key, out var group))
            {
                group = new SeriesGroup
                {
                    SeriesTitle = parsed.SeriesTitle,
                    SourceLabel = SourceLabel(video),
                    Year = ParseYear(video.StartTime),
                };
                groups[key] = group;
            }

            group.Episodes.Add(parsed.EpisodeNumber.Value);
            var year = ParseYear(video.StartTime);
            if (year.HasValue && (!group.Year.HasValue || year < group.Year))
            {
                group.Year = year;
            }
        }

        return groups.Values.OrderByDescending(g => g.Episodes.Count).ToList();
    }

    private static bool IsTitleMatch(string expected, string actual)
    {
        var strippedExpected = NiconicoTitleParser.StripForCompare(expected);
        var strippedActual = NiconicoTitleParser.StripForCompare(actual);
        if (string.IsNullOrEmpty(strippedExpected) || string.IsNullOrEmpty(strippedActual))
        {
            return false;
        }

        if (strippedExpected == strippedActual)
        {
            return true;
        }

        return expected.Distance(actual) >= TitleSimilarityThreshold;
    }

    /// <summary>
    /// 弾幕ソースとして採用する動画か（dアニメ支店・公式チャンネル・コメント専用）。
    /// </summary>
    private static bool IsCandidateSource(NiconicoVideo video)
    {
        return video.ChannelId.HasValue || NiconicoApi.IsSzbhVideo(video);
    }

    /// <summary>
    /// ソース優先順位（小さいほど優先）。
    /// </summary>
    private static int SourceTier(NiconicoVideo video)
    {
        if (video.ChannelId == NiconicoApi.DanimeChannelId)
        {
            return 0;
        }

        if (video.ChannelId.HasValue)
        {
            return 1;
        }

        return 2;
    }

    private static string SourceLabel(NiconicoVideo video)
    {
        return SourceTier(video) switch
        {
            0 => "dアニメストア ニコニコ支店",
            1 => "公式チャンネル",
            _ => "コメント専用動画",
        };
    }

    private static int? ParseYear(string? startTime)
    {
        if (!string.IsNullOrEmpty(startTime) && startTime.Length >= 4
            && int.TryParse(startTime.AsSpan(0, 4), out var year))
        {
            return year;
        }

        return null;
    }
}
