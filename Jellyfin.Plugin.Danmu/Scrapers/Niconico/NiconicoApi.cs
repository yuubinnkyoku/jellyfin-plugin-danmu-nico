using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ComposableAsync;
using Jellyfin.Plugin.Danmu.Scrapers.Niconico.Entity;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using RateLimiter;

namespace Jellyfin.Plugin.Danmu.Scrapers.Niconico;

/// <summary>
/// ニコニコ動画 API クライアント。
/// 検索は公式スナップショット検索API、コメントは視聴ページの nvComment 情報を
/// 使って nvcomment threads API から取得する（NCOverlay / nco-utils と同じ方式）。
/// ログイン不要の範囲のみを使うため、年齢制限・有料動画のコメントは取得できない場合がある。
/// </summary>
public class NiconicoApi : AbstractApi
{
    /// <summary>dアニメストア ニコニコ支店のチャンネルID。</summary>
    public const long DanimeChannelId = 2632720;

    private const string SnapshotApiUrl = "https://snapshot.search.nicovideo.jp/api/v2/snapshot/video/contents/search";
    private const string WatchBaseUrl = "https://www.nicovideo.jp/watch/";
    private const string ThreadKeyApiUrl = "https://nvapi.nicovideo.jp/v1/comment/keys/thread";
    private const string ContextName = "jellyfin-plugin-danmu";

    private readonly TimeLimiter _timeConstraint = TimeLimiter.GetFromMaxCountByInterval(2, TimeSpan.FromSeconds(1));

    public NiconicoApi(ILoggerFactory loggerFactory)
        : base(loggerFactory.CreateLogger<NiconicoApi>())
    {
        httpClient.Timeout = TimeSpan.FromSeconds(30);
    }

    /// <summary>
    /// タイトルで動画を検索する。アニメジャンル・長尺動画に絞る。
    /// </summary>
    public async Task<List<NiconicoVideo>> SearchAsync(string keyword, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(keyword))
        {
            return new List<NiconicoVideo>();
        }

        var cacheKey = $"niconico_search_{keyword}";
        if (_memoryCache.TryGetValue<List<NiconicoVideo>>(cacheKey, out var cacheValue) && cacheValue != null)
        {
            return cacheValue;
        }

        await _timeConstraint;

        var jsonFilter = "{\"type\":\"and\",\"filters\":["
            + "{\"type\":\"equal\",\"field\":\"contentType\",\"value\":\"long\"},"
            + "{\"type\":\"equal\",\"field\":\"genre.keyword\",\"value\":\"アニメ\"}]}";

        var url = SnapshotApiUrl
            + "?q=" + Uri.EscapeDataString(keyword)
            + "&targets=title"
            + "&fields=contentId,title,channelId,userId,lengthSeconds,commentCounter,startTime,tags"
            + "&_sort=-commentCounter"
            + "&_limit=100"
            + "&_context=" + ContextName
            + "&jsonFilter=" + Uri.EscapeDataString(jsonFilter);

        var result = new List<NiconicoVideo>();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var snapshot = await response.Content.ReadFromJsonAsync<SnapshotResponse>(_jsonOptions, cancellationToken).ConfigureAwait(false);
            if (snapshot?.Meta?.Status == 200 && snapshot.Data != null)
            {
                result = snapshot.Data;
            }
            else
            {
                _logger.LogWarning("[Niconico] 検索APIがエラーを返した: status={Status}", snapshot?.Meta?.Status);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Niconico] 検索失敗: {Keyword}", keyword);
        }

        _memoryCache.Set(cacheKey, result, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30),
        });
        return result;
    }

    /// <summary>
    /// 動画ID（so12345678 等）のコメントを全スレッド分取得する。
    /// </summary>
    public async Task<List<NiconicoComment>> GetCommentsAsync(string contentId, CancellationToken cancellationToken)
    {
        var comments = new List<NiconicoComment>();
        if (string.IsNullOrWhiteSpace(contentId))
        {
            return comments;
        }

        var nvComment = await GetNvCommentInfoAsync(contentId, cancellationToken).ConfigureAwait(false);
        if (nvComment == null)
        {
            _logger.LogWarning("[Niconico] nvComment情報を取得できない: {ContentId}", contentId);
            return comments;
        }

        var threads = await PostThreadsAsync(contentId, nvComment, cancellationToken).ConfigureAwait(false);
        if (threads == null)
        {
            // threadKey 期限切れの可能性があるので再取得して1回だけ再試行する
            var refreshedKey = await GetThreadKeyAsync(contentId, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(refreshedKey))
            {
                nvComment.ThreadKey = refreshedKey;
                threads = await PostThreadsAsync(contentId, nvComment, cancellationToken).ConfigureAwait(false);
            }
        }

        if (threads?.Data?.Threads == null)
        {
            return comments;
        }

        var seen = new HashSet<string>();
        foreach (var thread in threads.Data.Threads)
        {
            if (thread.Comments == null)
            {
                continue;
            }

            foreach (var comment in thread.Comments)
            {
                // owner/main/easy 等の重複を除去
                var key = comment.Id ?? $"{comment.No}:{comment.VposMs}:{comment.Body}";
                if (seen.Add(key))
                {
                    comments.Add(comment);
                }
            }
        }

        return comments;
    }

    private async Task<ThreadsResponse?> PostThreadsAsync(string contentId, NvCommentInfo nvComment, CancellationToken cancellationToken)
    {
        await _timeConstraint;

        var body = new Dictionary<string, object?>
        {
            ["params"] = nvComment.Params,
            ["threadKey"] = nvComment.ThreadKey,
            ["additionals"] = new Dictionary<string, object>(),
        };

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, nvComment.Server.TrimEnd('/') + "/v1/threads");
            request.Headers.TryAddWithoutValidation("X-Frontend-Id", "6");
            request.Headers.TryAddWithoutValidation("X-Frontend-Version", "0");
            request.Headers.TryAddWithoutValidation("X-Client-Os-Type", "others");
            request.Content = new StringContent(JsonSerializer.Serialize(body, _jsonOptions), Encoding.UTF8, "application/json");

            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var threads = await response.Content.ReadFromJsonAsync<ThreadsResponse>(_jsonOptions, cancellationToken).ConfigureAwait(false);
            if (threads?.Meta?.Status == 200)
            {
                return threads;
            }

            _logger.LogWarning(
                "[Niconico] threads APIエラー: {ContentId} status={Status} errorCode={ErrorCode}",
                contentId,
                threads?.Meta?.Status,
                threads?.Meta?.ErrorCode);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Niconico] コメント取得失敗: {ContentId}", contentId);
        }

        return null;
    }

    private async Task<string?> GetThreadKeyAsync(string contentId, CancellationToken cancellationToken)
    {
        await _timeConstraint;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ThreadKeyApiUrl + "?videoId=" + Uri.EscapeDataString(contentId));
            request.Headers.TryAddWithoutValidation("X-Frontend-Id", "6");
            request.Headers.TryAddWithoutValidation("X-Frontend-Version", "0");
            request.Headers.TryAddWithoutValidation("X-Niconico-Language", "ja-jp");

            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            if (document.RootElement.TryGetProperty("data", out var data)
                && data.TryGetProperty("threadKey", out var threadKey)
                && threadKey.ValueKind == JsonValueKind.String)
            {
                return threadKey.GetString();
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Niconico] threadKey取得失敗: {ContentId}", contentId);
        }

        return null;
    }

    /// <summary>
    /// 視聴ページHTMLに埋め込まれた nvComment 情報を取り出す。
    /// responseType=json 形式は未ログインだと FORBIDDEN になることがあるためHTMLを使う。
    /// </summary>
    private async Task<NvCommentInfo?> GetNvCommentInfoAsync(string contentId, CancellationToken cancellationToken)
    {
        await _timeConstraint;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, WatchBaseUrl + Uri.EscapeDataString(contentId));
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("[Niconico] 視聴ページ取得失敗: {ContentId} status={Status}", contentId, response.StatusCode);
                return null;
            }

            var html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseNvCommentInfo(html);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Niconico] 視聴ページ取得失敗: {ContentId}", contentId);
            return null;
        }
    }

    /// <summary>
    /// HTML（エンティティエスケープ済みJSONを含む）から nvComment オブジェクトを抽出する。
    /// テスト可能なように static にしてある。
    /// </summary>
    public static NvCommentInfo? ParseNvCommentInfo(string html)
    {
        if (string.IsNullOrEmpty(html))
        {
            return null;
        }

        var decoded = WebUtility.HtmlDecode(html);
        var markerIndex = decoded.IndexOf("\"nvComment\":", StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return null;
        }

        var start = decoded.IndexOf('{', markerIndex);
        if (start < 0)
        {
            return null;
        }

        var end = FindMatchingBrace(decoded, start);
        if (end < 0)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(decoded[start..(end + 1)]);
            var root = document.RootElement;
            if (!root.TryGetProperty("server", out var server) || server.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var info = new NvCommentInfo
            {
                Server = server.GetString() ?? string.Empty,
            };

            if (root.TryGetProperty("params", out var paramsElement))
            {
                info.Params = paramsElement.Clone();
            }

            if (root.TryGetProperty("threadKey", out var threadKey) && threadKey.ValueKind == JsonValueKind.String)
            {
                info.ThreadKey = threadKey.GetString();
            }

            return string.IsNullOrEmpty(info.Server) ? null : info;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int FindMatchingBrace(string text, int start)
    {
        var depth = 0;
        var inString = false;
        var escaped = false;
        for (var i = start; i < text.Length; i++)
        {
            var ch = text[i];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (ch == '\\')
                {
                    escaped = true;
                }
                else if (ch == '"')
                {
                    inString = false;
                }

                continue;
            }

            switch (ch)
            {
                case '"':
                    inString = true;
                    break;
                case '{':
                    depth++;
                    break;
                case '}':
                    depth--;
                    if (depth == 0)
                    {
                        return i;
                    }

                    break;
            }
        }

        return -1;
    }

    // 未使用警告回避用（将来のタグ判定で使う）
    internal static bool IsSzbhVideo(NiconicoVideo video)
    {
        return video.Tags != null
            && Regex.IsMatch(video.Tags, @"(^|\s)(コメント専用動画|SZBH方式)(\s|$)", RegexOptions.IgnoreCase);
    }
}
