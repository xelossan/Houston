using Houston.Native;
using Houston.Services;

namespace Houston;

internal static class Program {
    [STAThread]
    public static int Main(string[] args)
    {
        // started as SYSTEM by Houston itself to ask an Apollo process to quit (see SystemLauncher.Close)
        if (args.Length == 2 && args[0] == SystemLauncher.CloseArgument && int.TryParse(args[1], out var pid)) {
            return SystemLauncher.PostQuit(pid) ? 0 : 2;
        }

        if (!Elevation.IsElevated) return Elevation.HandOver(args) ? 0 : 1;

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
