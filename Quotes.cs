using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AssetNotify;

internal sealed record Quote(decimal Price, DateTimeOffset AsOf);
internal sealed record Listing(Asset Asset, string Name)
{
    public string Display => $"{Asset.Symbol} — {Asset.Currency} — {Name}";
}
internal sealed record QuoteResult(Quote? Quote, string? Error)
{
    public static QuoteResult Missing { get; } = new(null, "Quotazione o data/ora non disponibile.");
}

internal sealed class FeedException(string message, DateTimeOffset? retryAt = null) : Exception(message)
{
    public DateTimeOffset? RetryAt { get; } = retryAt;
}

internal interface IQuoteFeed
{
    int BatchSize(Source source);
    Task<QuoteResult[]> GetAsync(Source source, IReadOnlyList<Asset> assets, string key, CancellationToken token);
}

internal sealed class QuoteFeeds(HttpClient http, TimeProvider clock) : IQuoteFeed
{
    public int BatchSize(Source source) => source == Source.Eodhd ? 1 : 50;

    public async Task<QuoteResult[]> GetAsync(Source source, IReadOnlyList<Asset> assets, string key, CancellationToken token)
    {
        using var request = source == Source.Eodhd
            ? EodhdRequest("real-time", assets[0].Symbol, key)
            : CoinGeckoRequest(assets, key);
        using var json = await ReadJsonAsync(request, source, "Simbolo non trovato o non disponibile con questa chiave API.", token);
        DateTimeOffset now = clock.GetUtcNow();
        return assets.Select(a => ReadQuote(source, json.RootElement, a, now)).ToArray();
    }

    public async Task<Listing[]> FindIsinAsync(string input, string key, CancellationToken token)
    {
        string isin = input.Trim().ToUpperInvariant();
        if (!Regex.IsMatch(isin, @"\A[A-Z]{2}[A-Z0-9]{9}[0-9]\z") || !HasValidIsinCheckDigit(isin))
            throw new FormatException("Inserisci un ISIN valido di 12 caratteri (es. IT0003132476).");

        using var request = EodhdRequest("search", isin, key, "&limit=100");
        using var json = await ReadJsonAsync(request, Source.Eodhd,
            "Ricerca ISIN non disponibile con questa chiave EODHD. Serve una chiave personale, non il token demo.", token);
        if (json.RootElement.ValueKind != JsonValueKind.Array)
            throw new JsonException("Risposta di ricerca EODHD non valida.");

        List<Listing> listings = [];
        foreach (var item in json.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new JsonException("Elemento della ricerca EODHD non valido.");
            if (!string.Equals(Text("ISIN"), isin, StringComparison.OrdinalIgnoreCase))
                continue;
            if (Text("Type")?.ToUpperInvariant() is not ("COMMON STOCK" or "PREFERRED STOCK" or "STOCK" or "ETF"))
                continue;

            string? code = Text("Code");
            string? exchange = Text("Exchange");
            string? currency = Text("Currency");
            string? name = Text("Name");
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(exchange)
                || string.IsNullOrWhiteSpace(currency) || string.IsNullOrWhiteSpace(name))
                throw new JsonException("Dati mancanti nella quotazione trovata tramite ISIN.");
            try
            {
                var asset = Asset.Parse(Source.Eodhd, $"{code}.{exchange}", currency, Asset.DefaultEvery.ToString(), Asset.DefaultUnit);
                listings.Add(new Listing(asset, name));
            }
            catch (FormatException e)
            {
                throw new JsonException("Dati non validi nella quotazione trovata tramite ISIN.", e);
            }

            string? Text(string field) => item.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        return listings.DistinctBy(listing => listing.Asset.Id).ToArray();
    }

    private static bool HasValidIsinCheckDigit(string isin)
    {
        int sum = 0;
        bool doubleDigit = false;
        for (int i = isin.Length - 1; i >= 0; i--)
        {
            int value = isin[i] <= '9' ? isin[i] - '0' : isin[i] - 'A' + 10;
            AddDigit(value % 10);
            if (value >= 10)
                AddDigit(value / 10);
        }
        return sum % 10 == 0;

        void AddDigit(int digit)
        {
            int weighted = doubleDigit ? digit * 2 : digit;
            sum += weighted > 9 ? weighted - 9 : weighted;
            doubleDigit = !doubleDigit;
        }
    }

    private static HttpRequestMessage EodhdRequest(string endpoint, string target, string key, string query = "") =>
        new(HttpMethod.Get,
            $"https://eodhd.com/api/{endpoint}/{Uri.EscapeDataString(target)}?fmt=json&api_token={Uri.EscapeDataString(key)}{query}");

    private async Task<JsonDocument> ReadJsonAsync(HttpRequestMessage request, Source source, string unavailable, CancellationToken token)
    {
        using var response = await http.SendAsync(request, token);
        DateTimeOffset now = clock.GetUtcNow();
        if (response.StatusCode == HttpStatusCode.PaymentRequired && source == Source.Eodhd)
            throw new FeedException("Quota EODHD esaurita.",
                new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero));
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAt = response.Headers.RetryAfter?.Date ?? now.Add(response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(5));
            throw new FeedException("Limite di richieste del fornitore raggiunto.", retryAt > now ? retryAt : now.AddMinutes(1));
        }
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new FeedException("Chiave API rifiutata. Verificala nelle impostazioni.", DateTimeOffset.MaxValue);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            throw new FeedException(unavailable);
        if (!response.IsSuccessStatusCode)
            throw new FeedException($"Il fornitore ha risposto con HTTP {(int)response.StatusCode}.");

        await using var stream = await response.Content.ReadAsStreamAsync(token);
        return await JsonDocument.ParseAsync(stream, cancellationToken: token);
    }

    private static HttpRequestMessage CoinGeckoRequest(IReadOnlyList<Asset> assets, string key)
    {
        string ids = string.Join(',', assets.Select(a => a.Symbol).Distinct());
        string currencies = string.Join(',', assets.Select(a => a.Currency.ToLowerInvariant()).Distinct());
        var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.coingecko.com/api/v3/simple/price?ids={Uri.EscapeDataString(ids)}&vs_currencies={Uri.EscapeDataString(currencies)}&include_last_updated_at=true");
        request.Headers.Add("x-cg-demo-api-key", key);
        return request;
    }

    private static QuoteResult ReadQuote(Source source, JsonElement root, Asset asset, DateTimeOffset now)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return QuoteResult.Missing;

        string priceField = "close";
        string dateField = "timestamp";
        if (source == Source.Eodhd)
        {
            if (!root.TryGetProperty("code", out var code) || code.ValueKind != JsonValueKind.String
                || !string.Equals(code.GetString(), asset.Symbol, StringComparison.OrdinalIgnoreCase))
                return QuoteResult.Missing;
        }
        else
        {
            if (!root.TryGetProperty(asset.Symbol, out var coin) || coin.ValueKind != JsonValueKind.Object)
                return QuoteResult.Missing;
            root = coin;
            priceField = asset.Currency.ToLowerInvariant();
            dateField = "last_updated_at";
        }

        if (!root.TryGetProperty(priceField, out var price) || !TryDecimal(price, out decimal amount) || amount <= 0
            || !root.TryGetProperty(dateField, out var timestamp) || timestamp.ValueKind != JsonValueKind.Number
            || !timestamp.TryGetInt64(out long seconds) || seconds <= 0 || seconds > now.AddMinutes(5).ToUnixTimeSeconds())
            return QuoteResult.Missing;

        return new QuoteResult(new Quote(amount, DateTimeOffset.FromUnixTimeSeconds(seconds)), null);
    }

    private static bool TryDecimal(JsonElement value, out decimal amount)
    {
        if (value.ValueKind == JsonValueKind.Number)
            return value.TryGetDecimal(out amount);
        return decimal.TryParse(value.ValueKind == JsonValueKind.String ? value.GetString() : null,
            NumberStyles.Float, CultureInfo.InvariantCulture, out amount);
    }
}
