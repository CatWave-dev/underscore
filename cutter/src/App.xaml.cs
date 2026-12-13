using System.Windows;

namespace Cutter
{
    // Cutter's own exe. All the start-up logic is in Entry.cs, so the hub (Underscore) can start Cutter the same way.
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            Lang.Start(null);           // the language: a test's UNDERSCORE_LANG, else Windows' own (the hub does this itself)
            Entry.Start(this, e.Args);
        }
    }
}
