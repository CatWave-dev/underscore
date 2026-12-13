using System.Windows;

namespace Caster
{
    // Caster's own exe. All the start-up logic is in Entry.cs, so the hub (Underscore) can start Caster the same way.
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            Lang.Start(null);           // the language first (inside the hub, the hub does this)
            base.OnStartup(e);
            Entry.Start(this, e.Args);
        }
    }
}
