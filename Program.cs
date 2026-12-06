namespace AssetNotify;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var instance = new Mutex(true, @"Local\AssetNotify", out bool isNew);
        if (!isNew)
        {
            MessageBox.Show("Asset Notify è già attivo nell'area di notifica.", "Asset Notify");
            return;
        }

        ApplicationConfiguration.Initialize();
        if (!SystemInformation.HighContrast)
            Application.SetColorMode(SystemColorMode.Dark);
        using var app = new TrayApp(new SettingsStore());
        Application.Run(app);
    }
}
