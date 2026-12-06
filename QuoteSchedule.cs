using System.Text.Json;

namespace AssetNotify;

internal sealed record Update(Asset Asset, QuoteResult Result);

internal sealed class QuoteSchedule(IQuoteFeed feed, TimeProvider clock)
{
    private readonly Dictionary<(Source, string, string), DateTimeOffset> due = [];
    private readonly Dictionary<Source, FeedException> blocked = [];
    private Settings settings = Settings.Empty;

    public void Apply(Settings next)
    {
        var previous = settings.Assets.ToDictionary(a => a.Id);
        DateTimeOffset now = clock.GetUtcNow();
        foreach (var source in Enum.GetValues<Source>())
            if (next.Secret(source) != settings.Secret(source))
                blocked.Remove(source);

        var wanted = next.Assets.Select(a => a.Id).ToHashSet();
        foreach (var id in due.Keys.Where(id => !wanted.Contains(id)).ToArray())
            due.Remove(id);
        foreach (var asset in next.Assets)
        {
            bool keyChanged = next.Secret(asset.Source) != settings.Secret(asset.Source);
            if (keyChanged || !previous.TryGetValue(asset.Id, out var old))
                due[asset.Id] = now;
            else if (old.Interval != asset.Interval)
                due[asset.Id] = now.Add(asset.Interval);
        }
        settings = next;
    }

    public async Task ProcessAsync(Action<Update> report, CancellationToken token)
    {
        DateTimeOffset now = clock.GetUtcNow();
        foreach (var group in settings.Assets.Where(a => due[a.Id] <= now).OrderBy(a => due[a.Id]).GroupBy(a => a.Source))
        {
            foreach (var batch in group.Chunk(feed.BatchSize(group.Key)))
            {
                var (results, retryAt) = await CheckAsync(group.Key, batch, settings.Secret(group.Key), token);
                token.ThrowIfCancellationRequested();
                DateTimeOffset completed = clock.GetUtcNow();
                for (int i = 0; i < batch.Length; i++)
                {
                    due[batch[i].Id] = retryAt ?? completed.Add(batch[i].Interval);
                    report(new Update(batch[i], results[i]));
                }
            }
        }
    }

    public async Task<Update> TestAsync(Asset asset, string key, CancellationToken token)
    {
        var (results, _) = await CheckAsync(asset.Source, [asset], key, token);
        token.ThrowIfCancellationRequested();
        return new Update(asset, results[0]);
    }

    private async Task<(QuoteResult[] Results, DateTimeOffset? RetryAt)> CheckAsync(
        Source source, Asset[] assets, string? key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (key is null)
            return Failure("Configura la chiave API del fornitore.", DateTimeOffset.MaxValue);
        if (key == settings.Secret(source) && blocked.GetValueOrDefault(source) is { } block
            && block.RetryAt > clock.GetUtcNow())
            return Failure(block.Message, block.RetryAt);

        try
        {
            return (await feed.GetAsync(source, assets, key, token), null);
        }
        catch (FeedException e)
        {
            token.ThrowIfCancellationRequested();
            if (e.RetryAt.HasValue && key == settings.Secret(source))
                blocked[source] = e;
            return Failure(e.Message, e.RetryAt);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return Failure("Il fornitore non ha risposto in tempo.");
        }
        catch (HttpRequestException)
        {
            return Failure("Impossibile contattare il fornitore. Verifica la connessione.");
        }
        catch (JsonException)
        {
            return Failure("Risposta non valida dal fornitore.");
        }
        catch (IOException)
        {
            return Failure("Connessione interrotta durante la lettura della quotazione.");
        }

        (QuoteResult[], DateTimeOffset?) Failure(string message, DateTimeOffset? retryAt = null)
        {
            token.ThrowIfCancellationRequested();
            string status = retryAt is { } retry && retry != DateTimeOffset.MaxValue
                ? $"{message} Riprova dal {retry.ToLocalTime():dd/MM/yyyy HH:mm}."
                : message;
            return (assets.Select(_ => new QuoteResult(null, status)).ToArray(), retryAt);
        }
    }
}
