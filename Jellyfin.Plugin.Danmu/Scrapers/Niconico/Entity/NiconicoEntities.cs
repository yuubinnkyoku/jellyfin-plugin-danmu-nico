using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Danmu.Scrapers.Niconico.Entity;

/// <summary>
/// スナップショット検索API (snapshot.search.nicovideo.jp) の動画1件。
/// </summary>
public class NiconicoVideo
{
    [JsonPropertyName("contentId")]
    public string ContentId { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("channelId")]
    public long? ChannelId { get; set; }

    [JsonPropertyName("userId")]
    public long? UserId { get; set; }

    [JsonPropertyName("lengthSeconds")]
    public int LengthSeconds { get; set; }

    [JsonPropertyName("commentCounter")]
    public int CommentCounter { get; set; }

    [JsonPropertyName("startTime")]
    public string? StartTime { get; set; }

    [JsonPropertyName("tags")]
    public string? Tags { get; set; }
}

public class SnapshotResponse
{
    [JsonPropertyName("meta")]
    public SnapshotMeta? Meta { get; set; }

    [JsonPropertyName("data")]
    public List<NiconicoVideo>? Data { get; set; }
}

public class SnapshotMeta
{
    [JsonPropertyName("status")]
    public int Status { get; set; }

    [JsonPropertyName("totalCount")]
    public int TotalCount { get; set; }
}

/// <summary>
/// 視聴ページから取り出す nvComment 情報。
/// params はそのまま threads API に渡すため JsonElement で保持する。
/// </summary>
public class NvCommentInfo
{
    public string Server { get; set; } = string.Empty;

    public JsonElement Params { get; set; }

    public string? ThreadKey { get; set; }
}

public class ThreadsResponse
{
    [JsonPropertyName("meta")]
    public ThreadsMeta? Meta { get; set; }

    [JsonPropertyName("data")]
    public ThreadsData? Data { get; set; }
}

public class ThreadsMeta
{
    [JsonPropertyName("status")]
    public int Status { get; set; }

    [JsonPropertyName("errorCode")]
    public string? ErrorCode { get; set; }
}

public class ThreadsData
{
    [JsonPropertyName("threads")]
    public List<NiconicoThread>? Threads { get; set; }
}

public class NiconicoThread
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("fork")]
    public string? Fork { get; set; }

    [JsonPropertyName("commentCount")]
    public int CommentCount { get; set; }

    [JsonPropertyName("comments")]
    public List<NiconicoComment>? Comments { get; set; }
}

public class NiconicoComment
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("no")]
    public long No { get; set; }

    [JsonPropertyName("vposMs")]
    public int VposMs { get; set; }

    [JsonPropertyName("body")]
    public string? Body { get; set; }

    [JsonPropertyName("commands")]
    public List<string>? Commands { get; set; }

    [JsonPropertyName("userId")]
    public string? UserId { get; set; }

    [JsonPropertyName("postedAt")]
    public string? PostedAt { get; set; }

    [JsonPropertyName("score")]
    public int Score { get; set; }
}
