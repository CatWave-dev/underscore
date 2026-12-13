using System.Windows;

namespace Sizer
{
    // Sizer's own exe. All the start-up logic is in Entry.cs, so the hub (Underscore) can start Sizer the same way.
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            Lang.Start(null);          // the language: a test's UNDERSCORE_LANG, else Windows' own (inside the hub, the hub does this)
            base.OnStartup(e);
            Entry.Start(this, e.Args);
        }
    }
}
