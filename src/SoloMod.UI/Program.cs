namespace SoloMod.UI;

internal static class Program
{
    /// <summary>
    /// Only this starts the program. WPF calls OnStartup for every <see cref="App"/> that is created, also for the one that
    /// the tests need for its resources.
    /// </summary>
    [STAThread]
    public static int Main()
    {
        var app = new App();
        app.InitializeComponent();
        app.Startup += app.OnProgramStart;
        return app.Run();
    }
}
