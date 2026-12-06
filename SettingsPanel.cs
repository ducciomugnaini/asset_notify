using System.Text.Json;

namespace AssetNotify;

internal sealed class SettingsPanel : Form
{
    private static readonly Color Canvas = Color.FromArgb(17, 24, 39);
    private static readonly Color Surface = Color.FromArgb(31, 41, 55);
    private static readonly Color Border = Color.FromArgb(71, 85, 105);
    private static readonly Color Ink = Color.FromArgb(241, 245, 249);
    private static readonly Color Muted = Color.FromArgb(176, 191, 209);
    private static readonly Color Accent = Color.FromArgb(125, 211, 252);
    private static readonly Color Alert = Color.FromArgb(253, 164, 175);
    private readonly bool dark = !SystemInformation.HighContrast;
    private readonly Font headingFont;
    private readonly Font sectionFont;
    private readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        MultiSelect = false
    };
    private readonly TextBox eodhd = new() { UseSystemPasswordChar = true, Dock = DockStyle.Fill };
    private readonly TextBox coinGecko = new() { UseSystemPasswordChar = true, Dock = DockStyle.Fill };
    private readonly Label message = new() { AutoSize = true, Dock = DockStyle.Fill };
    private readonly Dictionary<(Source, string, string), string> statuses = [];
    private readonly Action hidePanel;
    private readonly Func<Settings, bool> save;
    private CancellationTokenSource? isinRequest;
    private CancellationTokenSource? notificationTest;

    public SettingsPanel(Settings settings, Func<Settings, bool> save, Action hidePanel,
        Func<string, string, CancellationToken, Task<Listing[]>> findIsin,
        Func<Asset, string, CancellationToken, Task<QuoteResult>> testNotification)
    {
        this.hidePanel = hidePanel;
        this.save = save;
        headingFont = new Font(Font.FontFamily, 21, FontStyle.Bold);
        sectionFont = new Font(Font, FontStyle.Bold);
        Text = "Asset Notify — Impostazioni";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(840, 480);
        Size = new Size(1040, 600);
        Icon = SystemIcons.Information;
        MaximizeBox = false;
        if (dark)
        {
            BackColor = Canvas;
            ForeColor = Ink;
            StyleGrid();
        }

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8, Padding = new Padding(24, 16, 24, 16) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 5; i++)
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(layout);

        layout.Controls.Add(new Label { Text = "Asset Notify", AutoSize = true, Font = headingFont, Margin = new Padding(3, 0, 3, 0) }, 0, 0);
        layout.Controls.Add(new Label
        {
            Text = "Impostazioni delle quotazioni e delle notifiche",
            AutoSize = true,
            ForeColor = dark ? Muted : SystemColors.ControlText,
            Margin = new Padding(3, 0, 3, 14)
        }, 0, 1);
        var keys = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2,
            BackColor = dark ? Surface : SystemColors.Control, Padding = new Padding(10), Margin = new Padding(0, 0, 0, 10)
        };
        keys.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        keys.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddKeyField(keys, "Chiave EODHD", eodhd, 0);
        AddKeyField(keys, "Chiave CoinGecko Demo", coinGecko, 1);
        StyleInput(eodhd);
        StyleInput(coinGecko);
        eodhd.Text = settings.EodhdSecret ?? "";
        coinGecko.Text = settings.CoinGeckoSecret ?? "";
        layout.Controls.Add(keys, 0, 2);
        layout.Controls.Add(CreateIsinSearch(findIsin), 0, 3);
        layout.Controls.Add(new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Font = sectionFont,
            Margin = new Padding(3, 12, 3, 4),
            Text = "Asset monitorati"
        }, 0, 4);
        grid.AccessibleName = "Asset monitorati";
        grid.AccessibleDescription = "Azioni ed ETF: ticker con borsa e valuta, ad esempio ENI.MI ed EUR. Crypto: ID CoinGecko e valuta.";

        grid.Columns.Add(new DataGridViewComboBoxColumn
        {
            HeaderText = "Fonte",
            DataSource = new[]
            {
                new SourceChoice(Source.Eodhd, "EODHD (azioni/ETF)"),
                new SourceChoice(Source.CoinGecko, "CoinGecko (crypto)")
            },
            DisplayMember = nameof(SourceChoice.Label),
            ValueMember = nameof(SourceChoice.Source),
            FillWeight = 115,
            FlatStyle = FlatStyle.Flat
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Simbolo / ID", FillWeight = 92 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Valuta", FillWeight = 52 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Ogni", FillWeight = 49 });
        grid.Columns.Add(new DataGridViewComboBoxColumn
        {
            HeaderText = "Unità",
            DataSource = Enum.GetValues<IntervalUnit>().Select(unit => new UnitChoice(unit, unit.ToString())).ToArray(),
            DisplayMember = nameof(UnitChoice.Label),
            ValueMember = nameof(UnitChoice.Unit),
            FillWeight = 56,
            FlatStyle = FlatStyle.Flat
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Ultimo controllo automatico", FillWeight = 170, ReadOnly = true });
        grid.CellEndEdit += (_, e) => RefreshStatus(grid.Rows[e.RowIndex]);
        grid.DataError += (_, e) =>
        {
            ShowMessage("Valore non valido nella lista degli asset.", error: true);
            e.Cancel = true;
            e.ThrowException = false;
        };
        foreach (var a in settings.Assets)
            grid.Rows.Add(a.Source, a.Symbol, a.Currency, a.Every.ToString(), a.Unit);
        layout.Controls.Add(grid, 0, 5);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        AddButton(buttons, "Aggiungi asset", (_, _) =>
        {
            var row = grid.Rows[grid.Rows.Add(Source.Eodhd, "", "EUR", Asset.DefaultEvery.ToString(), Asset.DefaultUnit)];
            grid.CurrentCell = row.Cells[1];
            grid.BeginEdit(selectAll: true);
        });
        AddButton(buttons, "Rimuovi selezionato", (_, _) =>
        {
            if (grid.CurrentRow is { } row)
                grid.Rows.Remove(row);
        });
        var test = CreateButton("Prova notifica");
        test.Enabled = grid.CurrentRow is not null;
        grid.CurrentCellChanged += (_, _) => test.Enabled = notificationTest is null && grid.CurrentRow is not null;
        test.Click += async (_, _) =>
        {
            if (notificationTest is not null || !grid.EndEdit() || grid.CurrentRow is not { } row)
                return;
            using var request = new CancellationTokenSource();
            notificationTest = request;
            test.Enabled = false;
            try
            {
                if (row.Cells[0].Value is not Source source)
                    throw new FormatException("Scegli una fonte per l'asset.");
                var asset = Asset.Parse(source, CellText(row, 1), CellText(row, 2), "1", IntervalUnit.Minuti);
                var (field, name) = source == Source.Eodhd ? (eodhd, "EODHD") : (coinGecko, "CoinGecko");
                string key = ReadKey(field, name) ?? throw new FormatException($"Inserisci la chiave {name} per provare la notifica.");
                ShowMessage($"Prova in corso: {asset.Symbol}…");
                var result = await testNotification(asset, key, request.Token);
                request.Token.ThrowIfCancellationRequested();
                if (result.Quote is not null)
                    ShowMessage($"Notifica di prova richiesta a Windows per {asset.Symbol}.");
                else
                    ShowMessage($"{asset.Symbol}: {result.Error}", error: true);
            }
            catch (FormatException e)
            {
                ShowMessage(e.Message, error: true);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
            }
            finally
            {
                notificationTest = null;
                if (!IsDisposed && !Disposing)
                    test.Enabled = grid.CurrentRow is not null;
            }
        };
        buttons.Controls.Add(test);
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 8, 0, 4) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(buttons, 0, 0);
        var saveButton = CreateButton("Salva", primary: true);
        saveButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        saveButton.Click += (_, _) => TrySave();
        footer.Controls.Add(saveButton, 1, 0);
        layout.Controls.Add(footer, 0, 6);
        layout.Controls.Add(message, 0, 7);
        ShowMessage("Esempi: ENI.MI (azioni/ETF), bitcoin (crypto). EODHD Free: 20 chiamate al giorno.");
    }

    private TableLayoutPanel CreateIsinSearch(Func<string, string, CancellationToken, Task<Listing[]>> findIsin)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 5 };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var isin = new TextBox { Width = 130, Anchor = AnchorStyles.Left, AccessibleName = "ISIN", PlaceholderText = "IT0003132476" };
        var search = CreateButton("Cerca ISIN");
        var listings = new ComboBox
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            DropDownStyle = ComboBoxStyle.DropDownList,
            DropDownWidth = 560,
            DisplayMember = nameof(Listing.Display),
            AccessibleName = "Quotazioni trovate",
            Enabled = false
        };
        if (dark)
        {
            listings.BackColor = Surface;
            listings.ForeColor = Ink;
            listings.FlatStyle = FlatStyle.Flat;
        }
        StyleInput(isin);
        var add = CreateButton("Aggiungi quotazione");
        add.Enabled = false;
        row.Controls.Add(new Label { Text = "ISIN (azioni/ETF)", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        row.Controls.Add(isin, 1, 0);
        row.Controls.Add(search, 2, 0);
        row.Controls.Add(listings, 3, 0);
        row.Controls.Add(add, 4, 0);

        isin.TextChanged += (_, _) => ClearResults();
        listings.SelectedIndexChanged += (_, _) => add.Enabled = listings.SelectedItem is Listing;
        search.Click += async (_, _) =>
        {
            ClearResults();
            using var request = new CancellationTokenSource();
            isinRequest = request;
            search.Enabled = false;
            isin.ReadOnly = true;
            try
            {
                string key = ReadKey(eodhd, "EODHD") ?? throw new FormatException("Inserisci la chiave EODHD per cercare un ISIN.");
                ShowMessage("Ricerca ISIN in corso…");
                Listing[] matches = await findIsin(isin.Text, key, request.Token);
                request.Token.ThrowIfCancellationRequested();
                listings.Items.AddRange(matches);
                listings.Enabled = matches.Length > 0;
                listings.SelectedIndex = matches.Length == 1 ? 0 : -1;
                ShowMessage(matches.Length == 0 ? "Nessuna quotazione azionaria o ETF trovata per questo ISIN."
                    : "Scegli il ticker e la borsa, poi premi Aggiungi quotazione.");
            }
            catch (FormatException e)
            {
                ShowMessage(e.Message, error: true);
            }
            catch (FeedException e)
            {
                ShowMessage(e.Message, error: true);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
            }
            catch (OperationCanceledException)
            {
                ShowMessage("EODHD non ha risposto in tempo.", error: true);
            }
            catch (HttpRequestException)
            {
                ShowMessage("Impossibile contattare EODHD. Verifica la connessione.", error: true);
            }
            catch (IOException)
            {
                ShowMessage("Connessione interrotta durante la ricerca ISIN.", error: true);
            }
            catch (JsonException)
            {
                ShowMessage("Risposta non valida da EODHD durante la ricerca ISIN.", error: true);
            }
            finally
            {
                isinRequest = null;
                if (!IsDisposed)
                {
                    search.Enabled = true;
                    isin.ReadOnly = false;
                }
            }
        };
        add.Click += (_, _) =>
        {
            if (listings.SelectedItem is not Listing listing || !grid.EndEdit())
                return;
            var asset = listing.Asset;
            foreach (DataGridViewRow existing in grid.Rows)
            {
                if (existing.Cells[0].Value is Source.Eodhd
                    && string.Equals(CellText(existing, 1).Trim(), asset.Symbol, StringComparison.OrdinalIgnoreCase))
                {
                    grid.CurrentCell = existing.Cells[1];
                    ShowMessage("Questa quotazione è già presente nella lista.", error: true);
                    return;
                }
            }
            var added = grid.Rows[grid.Rows.Add(asset.Source, asset.Symbol, asset.Currency, asset.Every.ToString(), asset.Unit)];
            grid.CurrentCell = added.Cells[3];
            ShowMessage("Quotazione aggiunta. Puoi cambiare la frequenza prima di premere Salva.");
        };
        return row;

        void ClearResults()
        {
            listings.Items.Clear();
            listings.Enabled = false;
            add.Enabled = false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelNotificationTest();
            isinRequest?.Cancel();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            headingFont.Dispose();
            sectionFont.Dispose();
        }
    }

    internal void CancelNotificationTest() => notificationTest?.Cancel();

    public void ShowMessage(string text, bool error = false)
    {
        message.Text = text;
        message.ForeColor = dark ? (error ? Alert : Muted) : SystemColors.ControlText;
    }

    internal bool TrySave(Settings? previous = null)
    {
        try
        {
            if (!grid.EndEdit())
            {
                ShowMessage("Completa o correggi il valore in modifica prima di salvare.", error: true);
                return false;
            }

            var next = ReadSettings();
            return (previous is not null && next.Assets.SequenceEqual(previous.Assets)
                && next.EodhdSecret == previous.EodhdSecret && next.CoinGeckoSecret == previous.CoinGeckoSecret)
                || save(next);
        }
        catch (FormatException e)
        {
            ShowMessage(e.Message, error: true);
            return false;
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized)
            hidePanel?.Invoke();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            hidePanel();
        }
    }

    public void ResetStatuses(Settings previous, Settings next)
    {
        var retained = next.Assets.Select(a => a.Id).ToHashSet();
        foreach (var id in statuses.Keys.ToArray())
            if (!retained.Contains(id) || previous.Secret(id.Item1) != next.Secret(id.Item1))
                statuses.Remove(id);
        foreach (DataGridViewRow row in grid.Rows)
            RefreshStatus(row);
    }

    public void ReportStatus(Asset asset, string status)
    {
        statuses[asset.Id] = status;
        foreach (DataGridViewRow row in grid.Rows)
            RefreshStatus(row);
    }

    private void RefreshStatus(DataGridViewRow row)
    {
        string? status = null;
        if (row.Cells[0].Value is Source source)
        {
            var symbol = CellText(row, 1).Trim();
            symbol = source == Source.Eodhd ? symbol.ToUpperInvariant() : symbol.ToLowerInvariant();
            statuses.TryGetValue((source, symbol, CellText(row, 2).Trim().ToUpperInvariant()), out status);
        }
        row.Cells[5].Value = status;
        row.Cells[5].ToolTipText = status ?? "";
    }

    private Settings ReadSettings()
    {
        List<Asset> assets = [];
        HashSet<(Source, string, string)> ids = [];
        foreach (DataGridViewRow row in grid.Rows)
        {
            try
            {
                if (row.Cells[0].Value is not Source source || row.Cells[4].Value is not IntervalUnit unit)
                    throw new FormatException("Scegli fonte e unità.");
                var asset = Asset.Parse(source, CellText(row, 1), CellText(row, 2), CellText(row, 3), unit);
                if (!ids.Add(asset.Id))
                    throw new FormatException("Questo asset è già presente.");
                assets.Add(asset);
            }
            catch (FormatException e)
            {
                throw new FormatException($"Riga {row.Index + 1}: {e.Message}", e);
            }
        }

        return new Settings(assets.ToArray(), ReadKey(eodhd, "EODHD"), ReadKey(coinGecko, "CoinGecko"));
    }

    private static string CellText(DataGridViewRow row, int index) => row.Cells[index].Value?.ToString() ?? "";

    private static string? ReadKey(TextBox box, string name)
    {
        string key = box.Text.Trim();
        if (key.Any(c => c < '!' || c > '~'))
            throw new FormatException($"La chiave {name} non deve contenere spazi o caratteri non ASCII.");
        return key.Length == 0 ? null : key;
    }

    private static void AddKeyField(TableLayoutPanel table, string label, TextBox box, int row)
    {
        table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        box.AccessibleName = label;
        table.Controls.Add(box, 1, row);
    }

    private void StyleGrid()
    {
        grid.BackgroundColor = Surface;
        grid.GridColor = Border;
        grid.BorderStyle = BorderStyle.FixedSingle;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Surface;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
        grid.ColumnHeadersDefaultCellStyle.Font = sectionFont;
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(5, 6, 5, 6);
        grid.DefaultCellStyle.BackColor = Surface;
        grid.DefaultCellStyle.ForeColor = Ink;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(30, 64, 105);
        grid.DefaultCellStyle.SelectionForeColor = Ink;
        grid.DefaultCellStyle.Padding = new Padding(5, 0, 5, 0);
        grid.AlternatingRowsDefaultCellStyle.BackColor = Canvas;
        grid.RowTemplate.Height = 30;
    }

    private void StyleInput(TextBox input)
    {
        if (!dark)
            return;
        input.BackColor = Canvas;
        input.ForeColor = Ink;
        input.BorderStyle = BorderStyle.FixedSingle;
    }

    private Button CreateButton(string text, bool primary = false)
    {
        var button = new Button { Text = text, AutoSize = true, Padding = new Padding(9, 3, 9, 3) };
        if (primary)
            button.Font = sectionFont;
        if (dark)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.BackColor = primary ? Accent : Surface;
            button.ForeColor = primary ? Canvas : Ink;
            button.FlatAppearance.BorderColor = primary ? Accent : Border;
            button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(186, 230, 253) : Border;
        }
        return button;
    }

    private void AddButton(FlowLayoutPanel panel, string text, EventHandler click)
    {
        var button = CreateButton(text);
        button.Click += click;
        panel.Controls.Add(button);
    }

    private sealed record SourceChoice(Source Source, string Label);
    private sealed record UnitChoice(IntervalUnit Unit, string Label);
}
