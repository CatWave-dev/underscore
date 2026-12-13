using System.Windows;

namespace Finder
{
    // Finder's own exe. All the start-up logic is in Entry.cs, so the hub (Underscore) can start Finder the same way.
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            Lang.Start(null);           // the language: a test's UNDERSCORE_LANG, else Windows' own (inside the hub, the hub does it)
            Entry.Start(this, e.Args);
        }
    }
}
