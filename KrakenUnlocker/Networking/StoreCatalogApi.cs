using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

// Live lookup against the Microsoft Store catalog. The local xbox_games.db only
// refreshes when a new DB is published, so brand-new titles (like this week's
// releases) are missing from it. This class searches the live store instead and
// resolves each result's Xbox title ID, so new titles show up in Title ID Search.
public class StoreCatalogApi
{
    private readonly HttpClient _httpClient;

    public StoreCatalogApi()
    {
        var handler = new HttpClientHandler()
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        _httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        _httpClient.DefaultRequestHeaders.Add("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
    }

    public async Task<List<GameItem>> SearchByTitleAsync(string searchText)
    {
        var results = new List<GameItem>();
        if (string.IsNullOrWhiteSpace(searchText))
            return results;

        // 1) Search page on microsoft.com — embeds a JSON blob with matching products.
        var searchUrl = "https://www.microsoft.com/en-us/search/shop/games?q=" + Uri.EscapeDataString(searchText.Trim());
        var html = await _httpClient.GetStringAsync(searchUrl);

        var productIds = new List<string>();
        var pageTitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var marker = "window.__Search__=";
        var start = html.IndexOf(marker, StringComparison.Ordinal);
        if (start >= 0)
        {
            var jsonStart = html.IndexOf('{', start + marker.Length);
            var scriptEnd = html.IndexOf("</script>", jsonStart, StringComparison.OrdinalIgnoreCase);
            if (jsonStart >= 0 && scriptEnd > jsonStart)
            {
                var json = html.Substring(jsonStart, scriptEnd - jsonStart).Trim().TrimEnd(';', ' ', '\t', '\r', '\n');
                try
                {
                    var root = JObject.Parse(json);
                    var products = root["shopDepartmentProducts"]?["cards"]?["products"] as JArray;
                    if (products != null)
                    {
                        foreach (var p in products)
                        {
                            var id = p["productId"]?.ToString();
                            if (string.IsNullOrWhiteSpace(id)) continue;
                            productIds.Add(id);
                            var title = p["title"]?.ToString();
                            if (!string.IsNullOrWhiteSpace(title))
                                pageTitles[id] = title;
                            if (productIds.Count >= 10) break;
                        }
                    }
                }
                catch { }
            }
        }

        if (productIds.Count == 0)
            return results;

        // 2) Resolve each product's Xbox title ID from the display catalog.
        foreach (var chunk in productIds.Chunk(10))
        {
            var ids = string.Join(",", chunk);
            var catalogUrl = "https://displaycatalog.mp.microsoft.com/v7.0/products?bigIds=" +
                             Uri.EscapeDataString(ids) + "&market=US&languages=en-us&MS-CV=DGU1mRt20pE4kpGb";
            var jsonString = await _httpClient.GetStringAsync(catalogUrl);
            var catalog = JObject.Parse(jsonString);

            var items = catalog["Products"] as JArray;
            if (items == null) continue;

            foreach (var product in items)
            {
                var title = product["LocalizedProperties"]?[0]?["ProductTitle"]?.ToString();
                if (string.IsNullOrWhiteSpace(title)) continue;

                var titleId = "";
                var altIds = product["AlternateIds"] as JArray;
                if (altIds != null)
                {
                    foreach (var alt in altIds)
                    {
                        if (string.Equals(alt["IdType"]?.ToString(), "XboxTitleId", StringComparison.OrdinalIgnoreCase))
                        {
                            if (long.TryParse(alt["Value"]?.ToString(), out var decimalId) && decimalId > 0)
                            {
                                titleId = decimalId.ToString();
                                break;
                            }
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(titleId)) continue;

                bool isTitleBased = false;
                var attributes = product["Properties"]?["Attributes"] as JArray;
                if (attributes != null)
                {
                    foreach (var attr in attributes)
                    {
                        if (string.Equals(attr["Name"]?.ToString(), "XblAchievements", StringComparison.OrdinalIgnoreCase))
                        {
                            isTitleBased = true;
                            break;
                        }
                    }
                }

                if (results.All(r => !string.Equals(r.TitleId, titleId, StringComparison.OrdinalIgnoreCase)))
                {
                    results.Add(new GameItem
                    {
                        Title = title,
                        TitleId = titleId,
                        IsTitleBased = isTitleBased
                    });
                }
            }
        }

        return results;
    }
}
