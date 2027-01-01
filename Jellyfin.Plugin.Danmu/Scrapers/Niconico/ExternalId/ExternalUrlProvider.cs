using System.Collections.Generic;
using Jellyfin.Plugin.Danmu.Core;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Plugin.Danmu.Scrapers.Niconico.ExternalId;

public class ExternalUrlProvider : IExternalUrlProvider
{
    public string Name => Niconico.ScraperProviderName;

    public IEnumerable<string> GetExternalUrls(BaseItem item)
    {
        switch (item)
        {
            case Episode:
            case Movie:
                if (DanmuProviderId.TryGet(item, Niconico.ScraperProviderId, out var externalId)
                    && !externalId.StartsWith("series:", System.StringComparison.Ordinal))
                {
                    yield return $"https://www.nicovideo.jp/watch/{externalId}";
                }

                break;
        }
    }
}
