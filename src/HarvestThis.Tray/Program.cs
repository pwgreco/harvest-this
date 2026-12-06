namespace HarvestThis.Tray;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(initiallyOwned: true, @"Local\HarvestThis.SingleInstance", out var isNew);
        if (!isNew)
        {
            return; // Already running.
        }

        ApplicationConfiguration.Initialize();
        using var context = new TrayContext();
        Application.Run(context);
    }
}
