using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace AssetNotify;

internal sealed class TrayApp : ApplicationContext
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");
    private readonly SettingsStore store;
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 1024 * 1024
    };
    private readonly ContextMenuStrip menu = new();
    private readonly Icon trayIcon = TrayIcon.Create(SystemInformation.SmallIconSize);
    private readonly NotifyIcon tray;
    private readonly System.Windows.Forms.Timer tick = new() { Interval = 500 };
    private readonly SettingsPanel panel;
    private readonly QuoteSchedule schedule;
    private readonly TimeProvider clock;
    private readonly Action<string, string> notify;
    private CancellationTokenSource? active;
    private Settings settings = Settings.Empty;
    private bool stopping;

    public TrayApp(SettingsStore store, IQuoteFeed? feed = null, TimeProvider? clock = null,
        Action<string, string>? notify = null)
    {
        this.store = store;
        this.clock = clock ?? TimeProvider.System;
        var quoteFeeds = new QuoteFeeds(http, this.clock);
        schedule = new QuoteSchedule(feed ?? quoteFeeds, this.clock);
        string? loadError = null;
        bool showPanel = !store.Exists;
        try
        {
            settings = store.Load();
        }
        catch (Exception e) when (IsSettingsError(e))
        {
            loadError = "Impossibile leggere la configurazione: " + e.Message;
            showPanel = true;
        }

        panel = new SettingsPanel(settings, Save, HidePanel, quoteFeeds.FindIsinAsync, TestNotificationAsync);
        if (loadError is not null)
            panel.ShowMessage(loadError, error: true);
        menu.Items.Add("Impostazioni", null, (_, _) => ShowPanel());
        menu.Items.Add("Esci", null, (_, _) => RequestExit(ConfirmExitWithoutSaving));
        tray = new NotifyIcon { Icon = trayIcon, Text = "Asset Notify", ContextMenuStrip = menu, Visible = true };
        this.notify = notify ?? ((title, text) => tray.ShowBalloonTip(5000, title, text, ToolTipIcon.None));
        tray.DoubleClick += (_, _) => ShowPanel();
        tray.BalloonTipClicked += (_, _) => ShowPanel();
        schedule.Apply(settings);
        tick.Tick += async (_, _) => await PollAsync();
        tick.Start();
        if (showPanel)
            ShowPanel();
    }

    internal void ShowPanel()
    {
        panel.Show();
        panel.WindowState = FormWindowState.Normal;
        panel.Activate();
    }

    private void HidePanel()
    {
        panel.TrySave(settings);
        panel.Hide();
    }

    internal void RequestExit(Func<bool> confirmExitWithoutSaving)
    {
        if (panel.TrySave(settings) || confirmExitWithoutSaving())
            ExitThread();
    }

    private bool ConfirmExitWithoutSaving()
    {
        return MessageBox.Show(panel.Visible ? panel : null,
            "Non è stato possibile salvare le modifiche. Vuoi uscire senza salvarle?\n\n"
            + "Scegli No per continuare a usare l'app e correggere l'errore nelle impostazioni.",
            "Asset Notify", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
            == DialogResult.Yes;
    }

    private bool Save(Settings next)
    {
        try
        {
            store.Save(next);
        }
        catch (Exception e) when (IsSettingsError(e))
        {
            panel.ShowMessage($"Impossibile salvare in {store.FilePath}: {e.Message}", error: true);
            return false;
        }

        active?.Cancel();
        panel.ResetStatuses(settings, next);
        schedule.Apply(next);
        settings = next;
        panel.ShowMessage($"Impostazioni salvate in {store.FilePath}");
        return true;
    }

    private async Task PollAsync()
    {
        if (stopping || active is not null)
            return;
        using var run = new CancellationTokenSource();
        active = run;
        try
        {
            await schedule.ProcessAsync(ReportScheduled, run.Token);
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
            // A saved configuration invalidates in-flight results.
        }
        finally
        {
            active = null;
        }
    }

    private void ReportScheduled(Update update)
    {
        string checkedAt = clock.GetLocalNow().ToString("dd/MM/yyyy HH:mm:ss", Italian);
        string outcome;
        if (update.Result.Quote is { } quote)
        {
            string detail = QuoteDetail(update.Asset, quote);
            ShowNotification(update.Asset, detail);
            outcome = $"Notifica richiesta a Windows: {detail}";
        }
        else
            outcome = update.Result.Error!;
        panel.ReportStatus(update.Asset, $"{checkedAt} · {outcome}");
    }

    private static string QuoteDetail(Asset asset, Quote quote)
    {
        string price = quote.Price.ToString("0.############################", Italian);
        string asOf = quote.AsOf.ToLocalTime().ToString("dd/MM/yyyy HH:mm", Italian);
        return $"{price} {asset.Currency} · {asOf}";
    }

    private void ShowNotification(Asset asset, string detail)
    {
        string source = asset.Source == Source.Eodhd ? "EODHD (dato ritardato)" : "CoinGecko";
        notify(asset.Symbol, $"{detail}\nFonte: {source}");
    }

    private async Task<QuoteResult> TestNotificationAsync(Asset asset, string key, CancellationToken token)
    {
        var update = await schedule.TestAsync(asset, key, token);
        token.ThrowIfCancellationRequested();
        if (!stopping && update.Result.Quote is { } quote)
            ShowNotification(asset, QuoteDetail(asset, quote));
        return update.Result;
    }

    protected override void ExitThreadCore()
    {
        stopping = true;
        tick.Stop();
        active?.Cancel();
        panel.CancelNotificationTest();
        tray.Visible = false;
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            tick.Dispose();
            tray.Dispose();
            trayIcon.Dispose();
            menu.Dispose();
            panel.Dispose();
            http.Dispose();
        }
        base.Dispose(disposing);
    }

    private static bool IsSettingsError(Exception e) =>
        e is IOException or UnauthorizedAccessException or JsonException or CryptographicException or FormatException;
}
