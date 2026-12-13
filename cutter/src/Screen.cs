using System;
using System.IO;
using System.Windows;

namespace Cutter
{
    public partial class MainWindow
    {
        // The first window is never bigger than the usable part of the screen (the work area, in scaled units): on a
        // laptop at 150 % that is about 1280 x 672. Shrunk, it is centred in it.
        internal void FitToWorkArea(Rect wa)
        {
            if (wa.Width <= 0 || wa.Height <= 0) return;
            bool shrunk = false;
            if (WindowState == WindowState.Maximized) return;
            if (Width > wa.Width) { Width = wa.Width; shrunk = true; }
            if (Height > wa.Height) { Height = wa.Height; shrunk = true; }
            bool outside = !double.IsNaN(Left) && !double.IsNaN(Top) && WindowStartupLocation == WindowStartupLocation.Manual
                           && (Left < wa.Left || Top < wa.Top || Left + Width > wa.Right || Top + Height > wa.Bottom);
            if (shrunk || outside)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = wa.Left + (wa.Width - Width) / 2;
                Top = wa.Top + (wa.Height - Height) / 2;
            }
        }

        // Windows' own player (Media Foundation) is missing on "N" editions without the Media Feature Pack: the preview
        // cannot work there. The tests can pretend.
        internal static Func<bool> pretendNoPlayer;
        internal static bool PlayerMissing()
        {
            if (pretendNoPlayer != null) return pretendNoPlayer();
            try
            {
                string sys = Environment.SystemDirectory;
                return !File.Exists(Path.Combine(sys, "mfplat.dll")) || !File.Exists(Path.Combine(sys, "wmp.dll"));
            }
            catch { return false; }
        }

        internal static string NoPlayerLine { get { return Lang.T("Windows' video player is not on this PC (an N edition of Windows): the preview needs the Media Feature Pack (Settings > Apps > Optional features). saving works"); } }
    }
}
