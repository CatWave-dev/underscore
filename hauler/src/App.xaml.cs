using System.Windows;

namespace Hauler
{
    // Hauler's own exe. All the start-up logic is in Entry.cs, so the hub (Underscore) can start Hauler the same way.
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            Lang.Start(null);           // the language first (inside the hub, the hub does this)
            Entry.Start(this, e.Args);
        }
    }
}
