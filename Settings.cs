using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AssetNotify;

internal enum Source { Eodhd, CoinGecko }
internal enum IntervalUnit { Minuti, Ore }

internal sealed record Asset(Source Source, string Symbol, string Currency, int Every, IntervalUnit Unit)
{
    public const int DefaultEvery = 30;
    public const IntervalUnit DefaultUnit = IntervalUnit.Minuti;

    public (Source, string, string) Id => (Source, Symbol, Currency);
    public TimeSpan Interval => Unit == IntervalUnit.Ore ? TimeSpan.FromHours(Every) : TimeSpan.FromMinutes(Every);

    public static Asset Parse(Source source, string symbol, string currency, string every, IntervalUnit unit)
    {
        symbol = symbol.Trim();
        currency = currency.Trim();
        if (source == Source.Eodhd)
        {
            symbol = symbol.ToUpperInvariant();
            if (!Regex.IsMatch(symbol, @"^[A-Z0-9][A-Z0-9.-]{0,39}\.[A-Z0-9]{1,12}\z"))
                throw new FormatException("Indica il simbolo con borsa, ad esempio ENI.MI o AAPL.US.");
        }
        else
        {
            symbol = symbol.ToLowerInvariant();
            if (!Regex.IsMatch(symbol, @"^[a-z0-9][a-z0-9_-]{0,79}\z"))
                throw new FormatException("Usa l'ID CoinGecko, ad esempio bitcoin.");
        }

        currency = currency.ToUpperInvariant();
        if (!Regex.IsMatch(currency, @"^[A-Z]{3}\z"))
            throw new FormatException("Indica la valuta con tre lettere, ad esempio EUR o USD.");
        if (!int.TryParse(every, out int count) || count is < 1 or > 10080)
            throw new FormatException("La frequenza deve essere un intero da 1 a 10080.");

        return new Asset(source, symbol, currency, count, unit);
    }
}

internal sealed record Settings(Asset[] Assets, string? EodhdSecret, string? CoinGeckoSecret)
{
    public static Settings Empty { get; } = new([], null, null);
    public string? Secret(Source source) => source == Source.Eodhd ? EodhdSecret : CoinGeckoSecret;
}

internal sealed class SettingsStore
{
    private readonly string path;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public SettingsStore(string? directory = null)
    {
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AssetNotify");
        path = Path.Combine(directory, "settings.json");
    }

    public bool Exists => File.Exists(path);
    public string FilePath => path;

    public Settings Load()
    {
        if (!Exists)
            return Settings.Empty;

        var data = JsonSerializer.Deserialize<StoredSettings>(File.ReadAllText(path))
            ?? throw new JsonException("Configurazione vuota.");
        if (data.Assets is null || data.Assets.Any(a => a is null || a.Symbol is null || a.Currency is null
            || !Enum.IsDefined(a.Source) || !Enum.IsDefined(a.Unit)
            || Asset.Parse(a.Source, a.Symbol, a.Currency, a.Every.ToString(), a.Unit) != a))
            throw new FormatException("La configurazione contiene asset non validi.");
        if (data.Assets.Select(a => a.Id).Distinct().Count() != data.Assets.Length)
            throw new FormatException("La configurazione contiene asset duplicati.");

        return new Settings(data.Assets, Decode(data.EodhdSecret), Decode(data.CoinGeckoSecret));
    }

    public void Save(Settings settings)
    {
        var data = new StoredSettings(settings.Assets, Encode(settings.EodhdSecret), Encode(settings.CoinGeckoSecret));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string staging = path + ".tmp";
        try
        {
            File.WriteAllText(staging, JsonSerializer.Serialize(data, JsonOptions));
            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
    }

    private static string? Encode(string? key) => key is null ? null :
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));

    private static string? Decode(string? key) => key is null ? null :
        Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(key), null, DataProtectionScope.CurrentUser));

    private sealed record StoredSettings(Asset[] Assets, string? EodhdSecret, string? CoinGeckoSecret);
}
