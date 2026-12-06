using System.Net;
using System.Diagnostics;
using AssetNotify;

internal static class Program
{
    private static readonly Asset Eni = Asset.Parse(Source.Eodhd, " eni.mi ", "eur", "1", IntervalUnit.Minuti);
    private static readonly Asset Bitcoin = Asset.Parse(Source.CoinGecko, "bitcoin", "usd", "1", IntervalUnit.Ore);
    private static readonly Asset Ethereum = Bitcoin with { Symbol = "ethereum" };

    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        if (!SystemInformation.HighContrast)
            Application.SetColorMode(SystemColorMode.Dark);
        SchedulesAndResumes().GetAwaiter().GetResult();
        IsolatesQuota().GetAwaiter().GetResult();
        TestsWithoutRescheduling().GetAwaiter().GetResult();
        ValidatesProviderResponses().GetAwaiter().GetResult();
        var listings = FindsIsinListings().GetAwaiter().GetResult();
        AddsChosenListing(listings);
        PersistsLocallyAndHidesToTray();
        Console.WriteLine("OK: pianificazione/ripresa, prova notifica, quota, API, ISIN, DPAPI e finestra tray.");
    }

    private static async Task SchedulesAndResumes()
    {
        var clock = new TestClock();
        var feed = new TestFeed(clock);
        var schedule = new QuoteSchedule(feed, clock);
        var all = new Settings([Eni, Bitcoin], "market", "crypto");
        schedule.Apply(all);
        List<Update> updates = [];
        await Tick();
        Check(updates.Select(u => u.Asset).SequenceEqual([Eni, Bitcoin]), "Primo controllo immediato.");

        updates.Clear();
        clock.Advance(TimeSpan.FromMinutes(1));
        await Tick();
        Check(updates.Select(u => u.Asset).SequenceEqual([Eni]), "Intervalli indipendenti.");

        clock.Advance(TimeSpan.FromHours(6));
        updates.Clear();
        await Tick();
        await Tick();
        Check(updates.Select(u => u.Asset).SequenceEqual([Eni, Bitcoin]), "Ripresa: un controllo per asset senza arretrati.");

        updates.Clear();
        var newEni = Eni with { Every = 4 };
        schedule.Apply(all with { Assets = [newEni, Ethereum] });
        await Tick();
        Check(updates.Select(u => u.Asset).SequenceEqual([Ethereum]), "Aggiunta immediata, cambio intervallo non immediato.");
        updates.Clear();
        clock.Advance(TimeSpan.FromHours(1));
        await Tick();
        Check(updates.Select(u => u.Asset).SequenceEqual([newEni, Ethereum]), "Rimozione e cambio frequenza.");

        Task Tick() => schedule.ProcessAsync(updates.Add, CancellationToken.None);
    }

    private static async Task IsolatesQuota()
    {
        var clock = new TestClock();
        var feed = new TestFeed(clock) { LimitUntil = clock.GetUtcNow().AddHours(3) };
        var schedule = new QuoteSchedule(feed, clock);
        var sap = Eni with { Symbol = "SAP.XETRA" };
        schedule.Apply(new Settings([Eni, sap, Bitcoin, Ethereum], "market", "crypto"));
        List<Update> updates = [];
        await schedule.ProcessAsync(updates.Add, CancellationToken.None);
        Check(updates.Count(u => u.Result.Error?.StartsWith("Quota ", StringComparison.Ordinal) == true) == 2
            && feed.Calls[Source.Eodhd] == 1,
            "La quota blocca anche gli altri asset della fonte.");
        Check(updates.Count(u => u.Result.Quote is not null) == 2 && feed.Calls[Source.CoinGecko] == 1,
            "Le crypto non vengono bloccate e sono raggruppate.");
        clock.Advance(TimeSpan.FromHours(2));
        await schedule.ProcessAsync(updates.Add, CancellationToken.None);
        Check(feed.Calls[Source.Eodhd] == 1 && feed.Calls[Source.CoinGecko] == 2, "Nessun tentativo prima del ripristino.");
        clock.Advance(TimeSpan.FromHours(1));
        await schedule.ProcessAsync(updates.Add, CancellationToken.None);
        Check(feed.Calls[Source.Eodhd] == 3, "Ripresa della fonte al ripristino della quota.");
    }

    private static async Task ValidatesProviderResponses()
    {
        var clock = new TestClock();
        long timestamp = clock.GetUtcNow().AddMinutes(-15).ToUnixTimeSeconds();
        using var http = new HttpClient(new Handler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "api.coingecko.com")
            {
                Check(uri.Query.Contains("bitcoin%2Cethereum") && request.Headers.GetValues("x-cg-demo-api-key").Single() == "test",
                    "Aggregazione di ID e autenticazione CoinGecko.");
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent($$$"""
                        {"bitcoin":{"usd":100.25,"last_updated_at":{{{timestamp}}}},"ethereum":{"usd":12,"last_updated_at":null}}
                        """)
                };
            }
            Check(uri.AbsolutePath.EndsWith("/ENI.MI"), "Identificazione mercato EODHD.");
            if (uri.Query.Contains("quota"))
                return new(HttpStatusCode.PaymentRequired);
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""
                    {"code":"ENI.MI","close":15.125,"timestamp":{{timestamp}}}
                    """)
            };
        }));

        var feeds = new QuoteFeeds(http, clock);
        var crypto = await feeds.GetAsync(Source.CoinGecko, [Bitcoin, Ethereum], "test", CancellationToken.None);
        Check(crypto[0].Quote?.Price == 100.25m && crypto[1].Quote is null, "Una quotazione senza timestamp non è mostrata.");
        var stock = await feeds.GetAsync(Source.Eodhd, [Eni], "test", CancellationToken.None);
        Check(stock[0].Quote == new Quote(15.125m, DateTimeOffset.FromUnixTimeSeconds(timestamp)),
            "Prezzo e timestamp della fonte, non dell'orologio locale.");
        try
        {
            await feeds.GetAsync(Source.Eodhd, [Eni], "quota", CancellationToken.None);
            throw new InvalidOperationException("HTTP 402 non segnalato.");
        }
        catch (FeedException e)
        {
            Check(e.RetryAt == new DateTimeOffset(2026, 11, 28, 0, 0, 0, TimeSpan.Zero), "Quota EODHD a mezzanotte UTC.");
        }
    }

    private static async Task<Listing[]> FindsIsinListings()
    {
        int requests = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            requests++;
            var uri = request.RequestUri!;
            Check(uri.Host == "eodhd.com" && uri.AbsolutePath == "/api/search/IE00B4L5Y983"
                && uri.Query.Contains("api_token=test"), "Ricerca per ISIN normalizzato con la chiave EODHD.");
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    [
                      {"ISIN":"IE00B4L5Y983","Type":"ETF","Code":"SWDA","Exchange":"MI","Currency":"EUR","Name":"iShares Core MSCI World"},
                      {"ISIN":"IE00B4L5Y983","Type":"ETF","Code":"SWDA","Exchange":"LSE","Currency":"GBP","Name":"iShares Core MSCI World"},
                      {"ISIN":"IE00B4L5Y983","Type":"ETF","Code":"SWDA","Exchange":"MI","Currency":"EUR","Name":"Duplicato"},
                      {"ISIN":"IT0003132476","Type":"Common Stock","Code":"ENI","Exchange":"MI","Currency":"EUR","Name":"Eni"}
                    ]
                    """)
            };
        }));
        var feed = new QuoteFeeds(http, new TestClock());
        try
        {
            await feed.FindIsinAsync("IE00B4L5Y984", "test", CancellationToken.None);
            throw new InvalidOperationException("ISIN con cifra di controllo errata accettato.");
        }
        catch (FormatException)
        {
            Check(requests == 0, "Un ISIN non valido non consuma chiamate.");
        }
        var listings = await feed.FindIsinAsync(" ie00b4l5y983 ", "test", CancellationToken.None);
        Check(listings.Select(l => (l.Asset.Symbol, l.Asset.Currency)).SequenceEqual([("SWDA.MI", "EUR"), ("SWDA.LSE", "GBP")]),
            "Solo quotazioni distinte dell'ISIN esatto, con borsa e valuta.");
        return listings;
    }

    private static void AddsChosenListing(Listing[] listings)
    {
        Settings? saved = null;
        using var panel = new SettingsPanel(Settings.Empty, next => { saved = next; return true; }, () => { },
            (isin, key, _) =>
            {
                Check(isin == "IE00B4L5Y983" && key == "test-key", "Il pannello usa la chiave immessa senza richiedere un salvataggio.");
                return Task.FromResult(listings);
            }, (_, _, _) => throw new InvalidOperationException("Prova notifica non richiesta."));
        panel.Size = panel.MinimumSize;
        panel.Show();
        Application.DoEvents();
        var controls = Descendants(panel).ToArray();
        var save = controls.OfType<Button>().Single(button => button.Text == "Salva");
        var grid = controls.OfType<DataGridView>().Single();
        var clientBounds = panel.RectangleToScreen(panel.ClientRectangle);
        Check(grid.ClientSize.Height > grid.ColumnHeadersHeight + grid.RowTemplate.Height,
            "Alla dimensione minima rimane spazio per le righe della tabella.");
        foreach (var button in controls.OfType<Button>())
        {
            var bounds = button.RectangleToScreen(button.ClientRectangle);
            Check(clientBounds.Contains(bounds) && button.Parent!.ClientRectangle.Contains(button.Bounds),
                $"Il pulsante {button.Text} non deve essere tagliato alla dimensione minima.");
        }
        controls.OfType<TextBox>().Single(box => box.AccessibleName == "Chiave EODHD").Text = "test-key";
        var input = controls.OfType<TextBox>().Single(box => box.AccessibleName == "ISIN");
        var search = controls.OfType<Button>().Single(button => button.Text == "Cerca ISIN");
        var add = controls.OfType<Button>().Single(button => button.Text == "Aggiungi quotazione");
        var results = controls.OfType<ComboBox>().Single(box => box.AccessibleName == "Quotazioni trovate");
        for (int i = 0; i < 2; i++)
        {
            input.Text = "IE00B4L5Y983";
            search.PerformClick();
            Check(results.Items.Count == 2 && results.SelectedIndex == -1 && !add.Enabled, "La borsa non è scelta automaticamente.");
            Check(results.GetItemText(results.Items[1])?.Contains("SWDA.LSE") == true, "Il risultato mostra il ticker e la borsa.");
            results.SelectedIndex = 1;
            add.PerformClick();
            input.Clear();
            Check(!add.Enabled, "Modificare l'ISIN rimuove i vecchi risultati.");
        }
        save.PerformClick();
        Check(saved?.Assets is [{ Symbol: "SWDA.LSE", Currency: "GBP", Every: 30, Unit: IntervalUnit.Minuti }],
            "Viene salvata soltanto la quotazione scelta, senza duplicati e con intervallo di 30 minuti.");

        List<string> editErrors = [];
        grid.DataError += (_, e) => editErrors.Add($"{e.Context}: {e.Exception?.Message}");
        grid.CurrentCell = grid.Rows[0].Cells[4];
        Check(grid.BeginEdit(selectAll: false), "Apre il menu Unità.");
        var editor = grid.EditingControl as DataGridViewComboBoxEditingControl
            ?? throw new InvalidOperationException("Editor Unità non aperto.");
        editor.SelectedIndex = 1;
        bool committed = grid.EndEdit();
        var cell = grid.Rows[0].Cells[4];
        Check(committed && Equals(cell.FormattedValue, "Ore") && editErrors.Count == 0 && Equals(cell.Value, IntervalUnit.Ore),
            $"L'unità si può cambiare senza errori: {cell.Value} ({cell.Value?.GetType().Name}); {string.Join("; ", editErrors)}");
        save.PerformClick();
        Check(saved?.Assets is [{ Every: 30, Unit: IntervalUnit.Ore }],
            "La scelta dal menu Unità viene salvata.");
    }

    private static async Task TestsWithoutRescheduling()
    {
        var clock = new TestClock();
        var feed = new TestFeed(clock);
        var schedule = new QuoteSchedule(feed, clock);
        schedule.Apply(new Settings([Eni, Bitcoin], "market", "crypto"));
        List<Update> updates = [];
        await schedule.ProcessAsync(updates.Add, CancellationToken.None);
        updates.Clear();
        clock.Advance(TimeSpan.FromSeconds(30));
        var immediate = await schedule.TestAsync(Eni, "market", CancellationToken.None);
        Check(immediate.Asset == Eni && immediate.Result.Quote?.Price == 42m
            && feed.Calls[Source.Eodhd] == 2 && feed.Calls[Source.CoinGecko] == 1, "Prova immediata solo per l'asset selezionato.");
        await schedule.ProcessAsync(updates.Add, CancellationToken.None);
        Check(updates.Count == 0, "La prova non forza un controllo periodico.");
        clock.Advance(TimeSpan.FromSeconds(30));
        await schedule.ProcessAsync(updates.Add, CancellationToken.None);
        Check(updates.Select(u => u.Asset).SequenceEqual([Eni]), "La prova non sposta la scadenza.");
    }

    private static void PersistsLocallyAndHidesToTray()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"AssetNotify-tests-{Guid.NewGuid():N}");
        try
        {
            var store = new SettingsStore(directory);
            var clock = new TestClock();
            var feed = new TestFeed(clock) { LimitUntil = DateTimeOffset.MaxValue };
            List<(string Title, string Body)> notifications = [];
            void CaptureNotification(string title, string body) => notifications.Add((title, body));
            using (var first = new TrayApp(store, feed, clock, CaptureNotification))
            {
                var panel = Application.OpenForms.OfType<SettingsPanel>().Single();
                Check(panel.Visible && panel.ShowInTaskbar, "Al primo avvio si apre il pannello.");
                var grid = Descendants(panel).OfType<DataGridView>().Single();
                var test = Descendants(panel).OfType<Button>().Single(b => b.Text == "Prova notifica");
                Check(!test.Enabled, "Nessuna prova senza un asset selezionato.");
                Descendants(panel).OfType<Button>().Single(b => b.Text == "Aggiungi asset").PerformClick();
                var editor = grid.EditingControl as TextBox ?? throw new InvalidOperationException("Editor simbolo non aperto.");
                editor.Text = "ENI.MI";
                Descendants(panel).OfType<TextBox>().Single(t => t.AccessibleName == "Chiave EODHD").Text = "test-market-key";
                Check(test.Enabled, "Prova disponibile per un asset non ancora salvato.");
                test.PerformClick();
                Check(feed.Calls[Source.Eodhd] == 1 && !store.Exists && notifications.Count == 0
                    && Descendants(panel).OfType<Label>().Any(l => l.Text.StartsWith("ENI.MI: Quota", StringComparison.Ordinal)),
                    "La prova usa l'asset selezionato e mostra l'errore del provider senza salvare.");
                feed.LimitUntil = null;
                test.PerformClick();
                Check(feed.Calls[Source.Eodhd] == 2 && !store.Exists
                    && notifications is [{ Title: "ENI.MI" }] && notifications[0].Body.StartsWith("42 EUR", StringComparison.Ordinal)
                    && Descendants(panel).OfType<Label>().Any(l => l.Text == "Notifica di prova richiesta a Windows per ENI.MI."),
                    "Una quotazione valida produce una sola notifica di prova senza salvare.");
                panel.WindowState = FormWindowState.Minimized;
                Application.DoEvents();
                Check(!panel.Visible, "Minimizza nasconde il pannello.");
                var loaded = store.Load();
                Check(loaded.Assets is [{ Symbol: "ENI.MI", Every: 30, Unit: IntervalUnit.Minuti }]
                    && loaded.EodhdSecret == "test-market-key", "Minimizza salva l'asset manuale con intervallo di 30 minuti e la credenziale.");
                Check(!File.ReadAllText(Path.Combine(directory, "settings.json")).Contains("test-market-key"),
                    "La chiave non è salvata in chiaro.");
                first.ShowPanel();
                Application.DoEvents();
                Check(panel.Visible && panel.WindowState == FormWindowState.Normal, $"Il pannello è riapribile ({panel.Visible}, {panel.WindowState}).");
                grid.CurrentCell = grid.Rows[0].Cells[3];
                grid.Rows[0].Cells[3].Value = "0";
                panel.WindowState = FormWindowState.Minimized;
                Application.DoEvents();
                Check(!panel.Visible && store.Load().Assets.Single().Interval == TimeSpan.FromMinutes(30),
                    "Minimizza nasconde anche con modifiche non valide.");
                first.ShowPanel();
                Check(Equals(grid.Rows[0].Cells[3].Value, "0")
                    && Descendants(panel).OfType<Label>().Any(l => l.Text.StartsWith("Riga 1:", StringComparison.Ordinal)),
                    "Riaprendo si ritrovano la modifica non salvata e il motivo.");
                panel.Close();
                Check(!panel.Visible && store.Load().Assets.Single().Interval == TimeSpan.FromMinutes(30),
                    "X nasconde anche con modifiche non valide.");
                int confirmations = 0;
                first.RequestExit(() => { confirmations++; return false; });
                Check(confirmations == 1 && !panel.Visible, "Rifiutare l'uscita senza salvare lascia la finestra nascosta.");
                first.ShowPanel();
                Application.DoEvents();
                grid.Rows[0].Cells[3].Value = "2";
                grid.Rows[0].Cells[4].Value = IntervalUnit.Ore;
                panel.Close();
                var savedInterval = store.Load().Assets.Single().Interval;
                Check(!panel.Visible && !panel.IsDisposed && savedInterval == TimeSpan.FromHours(2),
                    $"X salva la frequenza e nasconde senza chiudere l'app: Visible={panel.Visible},"
                    + $" Disposed={panel.IsDisposed}, intervallo={savedInterval}.");
                first.ShowPanel();
                grid.Rows[0].Cells[3].Value = "3";
                first.RequestExit(() => throw new InvalidOperationException("Una modifica valida non richiede conferma."));
                Check(store.Load().Assets.Single().Every == 3, "Esci salva prima di chiudere.");
            }
            notifications.Clear();
            using var next = new TrayApp(new SettingsStore(directory), feed, clock, CaptureNotification);
            Check(!Application.OpenForms.OfType<SettingsPanel>().Any(p => p.Visible), "Avvio successivo in tray.");
            WaitForCall(3);
            clock.Advance(TimeSpan.FromHours(3));
            WaitForCall(4);
            Check(notifications is [{ Title: "ENI.MI" }, { Title: "ENI.MI" }],
                "Il primo controllo e il controllo a scadenza producono una notifica ciascuno.");
            Check(!Application.OpenForms.OfType<SettingsPanel>().Any(p => p.Visible),
                "I controlli automatici non aprono il pannello.");
            next.ShowPanel();
            var reopened = Application.OpenForms.OfType<SettingsPanel>().Single();
            var reloaded = Descendants(reopened).OfType<DataGridView>().Single();
            Check(reloaded.Rows.Count == 1 && Equals(reloaded.Rows[0].Cells[1].Value, "ENI.MI")
                && Equals(reloaded.Rows[0].Cells[3].Value, "3") && Equals(reloaded.Rows[0].Cells[4].Value, IntervalUnit.Ore),
                "La lista e la frequenza personalizzata tornano al riavvio.");
            var automatic = reloaded.Rows[0].Cells[5].Value as string;
            string checkedAt = clock.GetLocalNow().ToString("dd/MM/yyyy HH:mm:ss", System.Globalization.CultureInfo.GetCultureInfo("it-IT"));
            Check(automatic?.StartsWith($"{checkedAt} · Notifica richiesta a Windows:", StringComparison.Ordinal) == true,
                "Il pannello mostra l'orario effettivo e l'esito del controllo automatico.");
            feed.LimitUntil = DateTimeOffset.MaxValue;
            Descendants(reopened).OfType<Button>().Single(b => b.Text == "Prova notifica").PerformClick();
            Check(feed.Calls[Source.Eodhd] == 5 && Equals(reloaded.Rows[0].Cells[5].Value, automatic),
                "La prova non sovrascrive l'esito automatico, anche quando fallisce.");
            bool exited = false;
            next.ThreadExit += (_, _) => exited = true;
            reloaded.Rows[0].Cells[3].Value = "0";
            next.RequestExit(() => true);
            Check(exited && store.Load().Assets.Single().Every == 3, "Uscire senza salvare conserva l'ultimo salvataggio.");

            void WaitForCall(int expected)
            {
                var elapsed = Stopwatch.StartNew();
                while (feed.Calls[Source.Eodhd] < expected && elapsed.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Check(feed.Calls[Source.Eodhd] == expected, "Il timer esegue il controllo previsto con il pannello nascosto.");
            }
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                File.Delete(Path.Combine(directory, "settings.json"));
                Directory.Delete(directory);
            }
        }
    }

    private static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));

    private static void Check(bool ok, string message)
    {
        if (!ok)
            throw new InvalidOperationException(message);
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan step) => now = now.Add(step);
    }

    private sealed class TestFeed(TestClock clock) : IQuoteFeed
    {
        public Dictionary<Source, int> Calls { get; } = [];
        public DateTimeOffset? LimitUntil { get; set; }
        public int BatchSize(Source source) => source == Source.Eodhd ? 1 : 50;

        public Task<QuoteResult[]> GetAsync(Source source, IReadOnlyList<Asset> assets, string key, CancellationToken token)
        {
            Calls[source] = Calls.GetValueOrDefault(source) + 1;
            if (source == Source.Eodhd && LimitUntil > clock.GetUtcNow())
                throw new FeedException("Quota", LimitUntil);
            return Task.FromResult(assets.Select(_ => new QuoteResult(new Quote(42m, clock.GetUtcNow()), null)).ToArray());
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
