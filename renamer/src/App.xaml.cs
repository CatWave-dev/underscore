using System.Windows;

namespace Renamer
{
    // Renamer's own exe. All the start-up logic is in Entry.cs, so the hub (Underscore) can start Renamer the same way.
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            Lang.Start(null);           // the language: UNDERSCORE_LANG (tests), else Windows' own (inside the hub, the hub does this)
            base.OnStartup(e);
            Entry.Start(this, e.Args);
        }
    }
}
