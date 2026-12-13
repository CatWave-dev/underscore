using System.Windows;

namespace Morpher
{
    // Morpher's own exe. All the start-up logic is in Entry.cs, so the hub (Underscore) can start Morpher the same way.
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            Lang.Start(null);                // the language first (inside the hub, the hub does it)
            base.OnStartup(e);
            Entry.Start(this, e.Args);
        }
    }
}
