using System.Windows;

namespace SoloMod.UI;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e) => Shutdown(); // There is no window yet.
}
