using System.Windows;

namespace Squeezer
{
    // Squeezer's own exe. All the start-up logic is in Entry.cs, so the hub (Underscore) can start Squeezer the same way.
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            Lang.Start(null);           // the language: a test's UNDERSCORE_LANG, else Windows' own (the hub does this itself)
            base.OnStartup(e);
            Entry.Start(this, e.Args);
        }
    }
}
