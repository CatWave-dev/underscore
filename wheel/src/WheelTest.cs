using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Morpher;

namespace Wheel
{
    // Underscore.exe --wheel-test <folder> <resultFile>     everything of the wheel that can be checked without a hand on the mouse
    // Underscore.exe --wheel-shot <png> <state>             pictures of the ring and of the small result window
    public static class WheelTest
    {
        static readonly List<string> lines = new List<string>();
        static int failed;

        static void Check(string name, bool ok, string detail = "")
        {
            if (!ok) failed++;
            lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : ""));
        }

        static bool Make(params string[] args)
        {
            var full = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error" };
            full.AddRange(args);
            return Ffmpeg.Capture(full, 120000).ExitCode == 0;
        }

        static string Labels(List<Slice> s) { return string.Join(",", s.Select(x => x.Label)); }

        // stays on one slice until its wait is over
        static void Stay(WheelLogic w, int slice, ref double now)
        {
            double from, to;
            w.Angles(slice, out from, out to);
            double a = (from + to) / 2 * Math.PI / 180, r = (WheelLogic.Inner + WheelLogic.Outer) / 2;
            double x = r * Math.Sin(a), y = -r * Math.Cos(a);
            w.Point(x, y, now);
            now += w.DwellSeconds / 2;
            w.Point(x, y, now);
            now += w.DwellSeconds / 2 + 0.05;
            w.Point(x, y, now);
        }

        static QuickRun Do(string id, string hold, params string[] paths)
        {
            var run = new QuickRun { What = new Slice { Id = id, Label = id, Tool = "", Color = Menu.Squeezer }, Paths = paths, Hold = hold, Exe = "" };
            run.Work();
            return run;
        }

        public static int Run(string dir, string resultFile, string exe)
        {
            try
            {
                string W = Path.GetFullPath(dir);
                Cutter.TestFolder.Fresh(W);
                Func<string, string> P = n => Path.Combine(W, n);
                // the engines and the settings of Morpher and Squeezer stay inside the test's folder (hub review 7: run
                // from the one-file program they went to the real %LOCALAPPDATA%\Underscore)
                Morpher.AppPaths.Use(Path.Combine(W, "data", "morpher"), Path.Combine(W, "engines"));
                Squeezer.AppPaths.Use(Path.Combine(W, "data", "squeezer"));
                Check("Morpher's and Squeezer's settings and engines are inside the test's own folder", Morpher.AppPaths.Data.StartsWith(W + "\\", StringComparison.OrdinalIgnoreCase)
                    && Morpher.AppPaths.Engines.StartsWith(W + "\\", StringComparison.OrdinalIgnoreCase) && Squeezer.AppPaths.Data.StartsWith(W + "\\", StringComparison.OrdinalIgnoreCase),
                    Morpher.AppPaths.Data + " | " + Morpher.AppPaths.Engines + " | " + Squeezer.AppPaths.Data);

                // ---- what is offered
                Directory.CreateDirectory(P("trip"));
                Dragged pic = Dragged.Of(new[] { @"C:\x\a.png" }), pics = Dragged.Of(new[] { @"C:\x\a.png", @"C:\x\b.jpg", @"C:\x\c.webp" }), song = Dragged.Of(new[] { @"C:\x\s.mp3" });
                Dragged film = Dragged.Of(new[] { @"C:\x\v.mp4" }), folder = Dragged.Of(new[] { P("trip") }), packed = Dragged.Of(new[] { @"C:\x\z.7z" }), mixed = Dragged.Of(new[] { P("trip"), @"C:\x\notes.txt", @"C:\x\a.png" });
                Check("the first ring says what can be done, not the names of the programs: a picture -> edit, smaller, convert, rename, copy", Labels(Menu.First(pic)) == "edit,smaller,convert,rename,copy" && pics.Words == "3 pictures" && pic.Words == "1 picture" && packed.Words == "1 archive" && folder.Words == "1 folder", Labels(Menu.First(pic)));
                Check("a folder -> pack, size, find, rename, copy; an archive -> unpack, rename, copy; a mix of things -> pack, rename, copy", Labels(Menu.First(folder)) == "pack,size,find,rename,copy" && Labels(Menu.First(packed)) == "unpack,rename,copy"
                    && Labels(Menu.First(mixed)) == "pack,rename,copy" && mixed.Words == "1 folder, 2 files", Labels(Menu.First(folder)) + " | " + Labels(Menu.First(packed)) + " | " + Labels(Menu.First(mixed)));
                Dragged songs = Dragged.Of(new[] { @"C:\x\a.mp3", @"C:\x\b.wav", @"C:\x\c.flac" }), mixedMedia = Dragged.Of(new[] { @"C:\x\a.png", @"C:\x\v.mp4", @"C:\x\s.mp3" });
                Check("several things of one kind get that kind's choices; a mix of kinds only gets what fits anything: pack into an archive, rename, copy",
                    Labels(Menu.First(songs)) == "edit,smaller,convert,rename,copy" && songs.Words == "3 sounds" && Labels(Menu.Second("morpher", songs)) == "open,mp3,m4a,flac,wav"
                    && Labels(Menu.First(mixedMedia)) == "pack,rename,copy" && Labels(Menu.Second("squeezer", mixedMedia)) == "open,7z,zip" && Labels(Menu.Second("squeezer", mixed)) == "open,7z,zip" && mixedMedia.Words == "3 files",
                    Labels(Menu.First(songs)) + " | " + Labels(Menu.First(mixedMedia)) + " | " + Labels(Menu.Second("squeezer", mixedMedia)));
                List<Slice> sq = Menu.Second("squeezer", pic), mo = Menu.Second("morpher", song), ha = Menu.Second("hauler", folder), mv = Menu.Second("morpher", film);
                Check("a second ring starts at the top with the slice that opens the program (darker), then the quick ones: smaller -> 10 / 25 / 50 MB, half, 7z, zip", sq[0].Id == "open:squeezer" && sq[0].Dark && sq.Skip(1).All(s => !s.Dark)
                    && Labels(sq) == "open,10 MB,25 MB,50 MB,half,7z,zip", Labels(sq));
                Check("convert a sound -> mp3, m4a, flac, wav; a video -> mp4, gif, mp3; move -> the folders of Windows", Labels(mo) == "open,mp3,m4a,flac,wav" && Labels(mv) == "open,mp4,gif,mp3"
                    && Labels(ha) == "open,Documents,Pictures,Videos,Music,Downloads,Desktop" && Menu.Second("cutter", pic).Count == 1
                    && Menu.Second("renamer", mixed).Count == 1 && Menu.Second("renamer", mixed)[0].Sub == "renamer" && Menu.Second("finder", folder).Count == 1 && Menu.Second("finder", folder)[0].Id == "open:finder", Labels(mo) + " | " + Labels(mv) + " | " + Labels(ha));

                // ---- staying on a slice
                var w = new WheelLogic();
                w.Start(pic);
                double now = 10;
                double f0, t0;
                w.Angles(0, out f0, out t0);
                bool top = w.Hit(0, -120) == 0 && w.Hit(0, 0) == -2 && w.Hit(0, -400) == -1 && w.Hit(120, 0) == 1 && Math.Abs(f0 + 36) < 0.001 && Math.Abs(t0 - 36) < 0.001;
                w.Point(120, 0, now);
                w.Point(120, 0, now + w.DwellSeconds / 2);
                bool half = w.Hover == 1 && Math.Abs(w.Dwell - 0.5) < 0.02 && w.Ring == "first";
                w.Point(70.5, 97.1, now + w.DwellSeconds * 0.6);     // moved to another slice (the third): the wait starts again
                bool again = w.Hover == 2 && w.Dwell == 0;
                now += 2;
                Stay(w, 1, ref now);
                Check("the slice under the pointer fills while it stays there (1 s); moving to another starts again; when it is full, the second ring of that slice opens",
                    top && half && again && w.Ring == "second" && w.Tool == "squeezer" && w.Slices.Count == 7 && w.Picked == null, top + " " + half + " " + again + " " + w.Ring + " " + w.Tool);
                now += 1;
                w.Point(0, 0, now);
                w.Point(0, 0, now + w.DwellSeconds + 0.1);
                bool backAgain = w.Ring == "first" && w.Slices.Count == 5;
                now += 5;
                Stay(w, 1, ref now);
                now += 1;
                Stay(w, 1, ref now);
                Check("the middle of a second ring leads back; staying on a quick slice chooses it", backAgain && w.Picked != null && w.Picked.Id == "shrink:10", backAgain + " " + (w.Picked == null ? "-" : w.Picked.Id));
                var w2 = new WheelLogic();
                w2.Start(pic);
                w2.Release(0, -120);
                bool direct = w2.Picked != null && w2.Picked.Id == "open:cutter";
                var w3 = new WheelLogic();
                w3.Start(pic);
                w3.Release(0, -500);
                var w4 = new WheelLogic();
                w4.Start(pic);
                w4.Release(120, 0);
                w4.Release(0, -120);
                Check("letting go on a slice chooses it at once; a program without quick actions opens directly; letting go beside the wheel closes it", direct && w3.Cancelled && w3.Picked == null && w4.Picked != null && w4.Picked.Id == "open:squeezer", "");

                // ---- when the wheel opens
                var watch = new Watcher();
                Func<string> explorer = () => "explorer", game = () => "eldenring";
                bool none = !watch.Tick(false, false, 0, 0, explorer) && !watch.Tick(true, false, 100, 100, explorer) && !watch.Tick(true, false, 140, 100, explorer);
                bool opens = watch.Tick(true, true, 150, 100, explorer), once = !watch.Tick(true, true, 160, 100, explorer);
                watch.Tick(false, false, 160, 100, explorer);
                watch.Tick(false, true, 10, 10, explorer);
                bool held = !watch.Tick(true, true, 10, 10, explorer) && !watch.Tick(true, true, 60, 10, explorer);       // Shift was already down (choosing several files): not the wheel
                bool pressedAgain = !watch.Tick(true, false, 70, 10, explorer) && watch.Tick(true, true, 80, 10, explorer);
                watch.Tick(false, false, 0, 0, explorer);
                bool inGame = !watch.Tick(true, false, 5, 5, game) && !watch.Tick(true, false, 90, 5, game) && !watch.Tick(true, true, 95, 5, game);
                watch.Tick(false, false, 0, 0, explorer);
                bool still = !watch.Tick(true, false, 5, 5, explorer) && !watch.Tick(true, true, 6, 5, explorer) && watch.Tick(true, true, 40, 5, explorer);
                Check("the wheel opens when Shift is pressed while something is dragged from a file window: once, not when Shift was down before, never from another program (a game)",
                    none && opens && once && held && pressedAgain && inGame && still && Watcher.FileWindow("Explorer") && !Watcher.FileWindow("chrome"), none + " " + opens + " " + once + " " + held + " " + pressedAgain + " " + inGame + " " + still);

                // ---- the quick actions, for real
                bool ok = Make("-f", "lavfi", "-i", "testsrc2=size=1600x1200", "-frames:v", "1", P("photo.png"));
                ok &= Make("-f", "lavfi", "-i", "sine=frequency=440:duration=3", "-c:a", "libmp3lame", P("song.mp3"));
                File.WriteAllText(Path.Combine(P("trip"), "a.txt"), new string('a', 20000));
                File.WriteAllText(Path.Combine(P("trip"), "b.txt"), "b");
                Check("test files made", ok);
                string hold = Path.Combine(W, "data", "hold");
                long photo = new FileInfo(P("photo.png")).Length;
                QuickRun toJpg = Do("convert:jpg", Path.Combine(hold, "1"), P("photo.png"));
                Check("convert: a picture becomes a jpg in the wheel's own holding place; the original is where it was", toJpg.Error == "" && toJpg.Results.Count == 1 && toJpg.Results[0].EndsWith(".jpg") && File.Exists(toJpg.Results[0])
                    && toJpg.Results[0].StartsWith(hold) && new FileInfo(P("photo.png")).Length == photo && toJpg.Done, toJpg.Error + " " + string.Join(",", toJpg.Results));
                QuickRun toFlac = Do("convert:flac", Path.Combine(hold, "2"), P("song.mp3"));
                Check("convert: a sound becomes a flac", toFlac.Error == "" && toFlac.Results.Count == 1 && Prober.Read(toFlac.Results[0]).AudioCodec == "flac", toFlac.Error);
                File.Copy(P("song.mp3"), P("second song.mp3"));
                QuickRun album = Do("convert:flac", Path.Combine(hold, "2b"), P("song.mp3"), P("second song.mp3"));
                bool oneFolder = album.Error == "" && album.Results.Count == 1 && Directory.Exists(album.Results[0]) && Path.GetFileName(album.Results[0]) == "2 sounds as flac"
                    && Directory.GetFiles(album.Results[0], "*.flac").Length == 2 && album.Said.StartsWith("2 of 2 in one folder");
                var albumWindow = new ResultWindow(album, "convert to flac") { Left = -30000, Top = -30000 };
                albumWindow.Show();
                albumWindow.Refresh();
                albumWindow.Close();
                for (int i = 0; i < 50 && Directory.Exists(album.Hold); i++) Thread.Sleep(100);
                Check("several files converted at once come as ONE folder with all of them in it (and closing the small window throws that folder away)", oneFolder && !Directory.Exists(album.Hold), album.Error + " " + album.Said + " " + string.Join(",", album.Results));
                QuickRun smaller = Do("shrink:half", Path.Combine(hold, "3"), P("photo.png"));
                Check("smaller, half the size: the same kind of file, at most half as big", smaller.Error == "" && smaller.Results.Count == 1 && new FileInfo(smaller.Results[0]).Length <= photo / 2 && smaller.Results[0].EndsWith(" (smaller).png"),
                    smaller.Error + " " + (smaller.Results.Count > 0 ? new FileInfo(smaller.Results[0]).Length + " of " + photo : ""));
                QuickRun zipped = Do("pack:7z", Path.Combine(hold, "4"), P("trip"));
                Check("pack a folder into a 7z", zipped.Error == "" && zipped.Results.Count == 1 && zipped.Results[0].EndsWith(".7z") && new FileInfo(zipped.Results[0]).Length > 0, zipped.Error);
                QuickRun opened = zipped.Results.Count == 1 ? Do("unpack", Path.Combine(hold, "5"), zipped.Results[0]) : new QuickRun { Error = "no archive" };
                Check("unpack: the archive becomes a folder with what was in it", opened.Error == "" && opened.Results.Count == 1 && Directory.Exists(opened.Results[0])
                    && Directory.GetFiles(opened.Results[0], "a.txt", SearchOption.AllDirectories).Length == 1, opened.Error);
                Directory.CreateDirectory(P("there"));
                QuickRun copied = Do("copy:" + P("there"), Path.Combine(hold, "6"), P("photo.png"), P("trip"));
                Check("move: a copy goes into the folder; nothing to drag out; the originals stay", copied.Error == "" && copied.Copied && File.Exists(Path.Combine(P("there"), "photo.png"))
                    && File.Exists(Path.Combine(P("there"), "trip", "a.txt")) && File.Exists(P("photo.png")) && Directory.Exists(P("trip")), copied.Error);
                QuickRun sameSpot = Do("copy:" + P("there"), Path.Combine(hold, "6b"), Path.Combine(P("there"), "photo.png"));
                Check("a copy into the folder the file is already in is NOT called done: it says why", sameSpot.Error.Length > 0 && !sameSpot.Copied, sameSpot.Error + " / " + sameSpot.Said);
                QuickRun bad = Do("convert:mp3", Path.Combine(hold, "7"), P("trip\\a.txt"));
                Check("something that cannot be done says so, and makes nothing", bad.Error.Length > 0 && bad.Results.Count == 0, bad.Error);
                Check("every Windows folder of the 'copy' ring is found; Downloads is the one Windows itself names (it may have been moved)", new[] { "Documents", "Pictures", "Videos", "Music", "Downloads", "Desktop" }.All(n => Directory.Exists(QuickRun.KnownFolder(n)))
                    && QuickRun.KnownFolder("Downloads") == QuickRun.Downloads(), QuickRun.KnownFolder("Downloads"));
                Check("a left-handed mouse (buttons swapped in Windows): the wheel follows the button that drags, the physical right one", Win.PrimaryButton(true) == Win.VK_RBUTTON && Win.PrimaryButton(false) == Win.VK_LBUTTON, "");

                // ---- the small window with what was made
                var app = Application.Current;
                var rw = new ResultWindow(toJpg, Host.Title(new Slice { Id = "convert:jpg", Label = "jpg" })) { Left = -30000, Top = -30000 };
                rw.Show();
                rw.Refresh();
                string made = toJpg.Results[0];
                rw.AfterDrag();                                     // a drag that was called off: it is all still here
                string stillHint = rw.Hint;
                bool stillOpen = rw.IsVisible;
                File.Move(made, P("taken.jpg"));                    // as if it had been dragged into a folder
                bool closedItself = false;
                rw.Closed += (s, e) => closedItself = true;
                rw.AfterDrag();
                for (int i = 0; i < 50 && Directory.Exists(toJpg.Hold); i++) Thread.Sleep(100);
                Check("when what was made is dragged out, the small window closes; the file is where it was put; a drag called off leaves the card saying the file is still there",
                    closedItself && File.Exists(P("taken.jpg")) && !Directory.Exists(toJpg.Hold) && stillOpen && stillHint.StartsWith("it is still here"),
                    closedItself + " " + File.Exists(P("taken.jpg")) + " " + !Directory.Exists(toJpg.Hold) + " " + stillOpen + " | " + stillHint);
                var rw2 = new ResultWindow(smaller, "smaller: half the size") { Left = -30000, Top = -30000 };
                rw2.Show();
                rw2.Refresh();
                // closed with its x, as a hand does: a press on the x, then letting go
                var xDown = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.Input.Mouse.MouseDownEvent };
                bool xClosed = false;
                rw2.Closed += (s, e) => xClosed = true;
                rw2.CloseX.RaiseEvent(xDown);
                bool early = xClosed;
                rw2.CloseX.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.Input.Mouse.MouseUpEvent });
                Check("the x closes the small window: its press is its own (it does not start moving the window) and letting go closes", xDown.Handled && !early && xClosed, xDown.Handled + " " + early + " " + xClosed);
                Check("the wait on a slice is one second", new WheelLogic().DwellSeconds == 1.0, "");
                for (int i = 0; i < 50 && Directory.Exists(smaller.Hold); i++) Thread.Sleep(100);
                Check("closing the small window throws away what was not taken (and nothing else)", !Directory.Exists(smaller.Hold) && File.Exists(P("photo.png")) && Directory.Exists(Path.Combine(hold, "2")), "");
                // a quick action that is closed while it still works is stopped, and what it had made goes too
                Make("-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30:duration=40", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", P("long.mp4"));
                var slow = new QuickRun { What = new Slice { Id = "convert:gif", Label = "gif", Color = Menu.Morpher }, Paths = new[] { P("long.mp4") }, Hold = Path.Combine(hold, "9") };
                slow.Start();
                Thread.Sleep(1200);
                var rw3 = new ResultWindow(slow, "convert to gif") { Left = -30000, Top = -30000 };
                rw3.Show();
                bool wasWorking = !slow.Done;
                rw3.Close();
                for (int i = 0; i < 150 && (!slow.Done || Directory.Exists(slow.Hold)); i++) Thread.Sleep(100);
                Check("closing the small window while it still works stops the work and leaves nothing", wasWorking && slow.Done && slow.Results.Count == 0 && !Directory.Exists(slow.Hold) && File.Exists(P("long.mp4")), wasWorking + " " + slow.Done + " " + slow.Error);
                string trayOpened = "";
                Action<string> realStarter = Host.starter;
                Host.starter = path => trayOpened = path;
                Host.OpenUnderscore(@"C:\somewhere\Underscore.exe");
                Host.starter = realStarter;
                Check("a double-click on the icon near the clock opens Underscore itself (the program the wheel runs from, with nothing after it)", trayOpened == @"C:\somewhere\Underscore.exe", trayOpened);
                var stray = new QuickRun { Hold = P("trip") };
                stray.Discard();
                Check("only a folder inside the wheel's own holding place can be thrown away", Directory.Exists(P("trip")), "");
                Check("titles say what was done (the family's words: pack, smaller)", Host.Title(new Slice { Id = "shrink:10" }) == "smaller: 10 MB or less" && Host.Title(new Slice { Id = "copy:Pictures" }) == "copy to Pictures"
                    && Host.Title(new Slice { Id = "pack:zip" }) == "pack into a zip" && Host.ValidName(Host.DefaultName) && Host.ValidName(Host.DefaultName + ".Test.ab12")
                    && !Host.ValidName("Underscore.Wheel.Other") && !Host.ValidName(Host.DefaultName + ".Test.") && !Host.ValidName(Host.DefaultName + ".Test.a b"), "");

                // ---- one copy in the background, and a way to stop it
                string name = "Underscore.Wheel.Test." + Guid.NewGuid().ToString("N").Substring(0, 8);
                bool wasOff = !Host.Running(name);
                Host.Launch(exe, name, true);
                bool on = false;
                for (int i = 0; i < 80 && !(on = Host.Running(name)); i++) Thread.Sleep(100);
                Host.Launch(exe, name, true);               // a second one ends at once
                Thread.Sleep(600);
                Host.Stop(name, 6000);
                Check("the background part: one copy at a time, and it ends when asked", wasOff && on && !Host.Running(name), wasOff + " " + on + " " + Host.Running(name));

                try { Directory.Delete(W, true); } catch { }
            }
            catch (Exception ex) { Check("wheel test ran", false, ex.ToString()); }
            lines.Add("");
            lines.Add(failed == 0 ? "WHEELTEST PASS (" + lines.Count(l => l.StartsWith("PASS")) + " checks)" : "WHEELTEST FAIL (" + failed + " failed)");
            if (!WriteNew(resultFile, lines)) return 1;
            return failed == 0 ? 0 : 1;
        }

        // ---- a real Windows drag, started by the test itself (no hand on the mouse: the "hand" below never lets go by itself)

        [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("00000121-0000-0000-C000-000000000046"), System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
        interface IDropSource
        {
            [System.Runtime.InteropServices.PreserveSig] int QueryContinueDrag([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] bool escape, int keys);
            [System.Runtime.InteropServices.PreserveSig] int GiveFeedback(int effect);
        }

        sealed class Hand : IDropSource
        {
            public Func<int> Decide;
            public int QueryContinueDrag(bool escape, int keys) { return Decide(); }
            public int GiveFeedback(int effect) { return 0x00040102; }          // the usual pointers
        }

        [System.Runtime.InteropServices.DllImport("ole32.dll")]
        static extern int OleInitialize(IntPtr reserved);

        [System.Runtime.InteropServices.DllImport("ole32.dll")]
        static extern int DoDragDrop(System.Runtime.InteropServices.ComTypes.IDataObject data, IDropSource source, int effects, out int effect);

        // a result is always a NEW file: one that is already there is never written over (family rule F8)
        static bool WriteNew(string file, List<string> text)
        {
            try
            {
                using (var f = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
                using (var w = new StreamWriter(f, new System.Text.UTF8Encoding(false)))
                    foreach (string l in text) w.WriteLine(l);
                return true;
            }
            catch { return false; }
        }

        // Underscore.exe --wheel-dragtest <test folder> <resultFile>
        // Proves the one thing nothing else can: a wheel put under the pointer WHILE files are being dragged gets those files
        // from Windows, follows the pointer, opens its second ring, chooses, and lets the files go without touching them.
        // It holds the mouse for a few seconds (leave it alone meanwhile); that is why it is not part of the usual check.
        public static void DragTry(Application app, string folder, string resultFile)
        {
            string temp = Path.Combine(Path.GetFullPath(folder), "drag");
            try
            {
                Directory.CreateDirectory(temp);
                string file = Path.Combine(temp, "holiday.png");
                Make("-f", "lavfi", "-i", "testsrc2=size=640x480", "-frames:v", "1", file);
                long size = new FileInfo(file).Length;
                var wheel = new WheelWindow { NoHand = true };
                Slice picked = null;
                bool gone = false;
                wheel.Chosen += (s, paths) => picked = s;
                wheel.Gone += () => gone = true;
                Win.POINT p;
                Win.GetCursorPos(out p);
                wheel.ShowAt(p.X - 130, p.Y);                  // the pointer is then on the slice at the right
                var clock = System.Diagnostics.Stopwatch.StartNew();
                bool entered = false;
                double enteredAt = 0;
                string firstRing = "";
                var hand = new Hand();
                hand.Decide = () =>
                {
                    if (!entered && wheel.Logic.What.Paths.Length > 0) { entered = true; enteredAt = clock.Elapsed.TotalSeconds; firstRing = Labels(wheel.Logic.Slices); }
                    if (entered && clock.Elapsed.TotalSeconds - enteredAt > 0.5) return 0x00040101;       // the drag is called off (as Esc does)
                    return clock.Elapsed.TotalSeconds > 9 ? 0x00040101 : 0;                               // give up after 9 s, else go on
                };
                int effect;
                DoDragDrop(new DataObject(DataFormats.FileDrop, new[] { file }), hand, 1 | 2, out effect);
                bool shown = entered && wheel.IsVisible;
                for (int i = 0; i < 25 && wheel.IsVisible; i++) { wheel.Pump(); System.Windows.Forms.Application.DoEvents(); Thread.Sleep(60); }
                Check("the wheel, put under the pointer during a real drag, is given the files by Windows and shows its ring", entered && shown && firstRing == "edit,smaller,convert,rename,copy", firstRing);
                Check("when the drag is called off the wheel goes away, and nothing happened to the file", !wheel.IsVisible && picked == null && !gone && effect == 0 && File.Exists(file) && new FileInfo(file).Length == size, "effect " + effect);
                try { wheel.Close(); } catch { }
            }
            catch (Exception ex) { Check("drag test ran", false, ex.ToString()); }
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            lines.Add("");
            lines.Add(failed == 0 ? "DRAGTEST PASS (" + lines.Count(l => l.StartsWith("PASS")) + " checks)" : "DRAGTEST FAIL (" + failed + " failed)");
            WriteNew(resultFile, lines);
            app.Shutdown(failed == 0 ? 0 : 1);
        }

        static void Save(FrameworkElement what, string png)
        {
            what.UpdateLayout();
            const double scale = 1.25;
            var bmp = new RenderTargetBitmap((int)(what.ActualWidth * scale), (int)(what.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bmp.Render(what);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = new FileStream(png, FileMode.CreateNew, FileAccess.Write)) enc.Save(fs);
        }

        // states: first, second, convert, move, result, working, failed
        public static void Shot(Application app, string png, string state)
        {
            int code = 0;
            string temp = Path.Combine(Path.GetTempPath(), "wheel-shot-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            try
            {
                Directory.CreateDirectory(Path.Combine(temp, "hold", "x"));
                if (state == "result" || state == "working" || state == "failed")
                {
                    string file = Path.Combine(temp, "hold", "x", "holiday (smaller).png");
                    Make("-f", "lavfi", "-i", "testsrc2=size=640x480", "-frames:v", "1", file);
                    var run = new QuickRun { What = new Slice { Id = "shrink:10", Label = "10 MB", Color = Menu.Squeezer }, Hold = Path.Combine(temp, "hold", "x") };
                    if (state == "working") run.Progress = 0.43f;
                    else if (state == "failed") { run.Error = "holiday.png: the file could not be read"; run.Done = true; }
                    else { run.Results.Add(file); run.Said = "was 8.4 MB, now " + Fmt.Size(new FileInfo(file).Length); run.Done = true; }      // what the card says is what it holds
                    var rw = new ResultWindow(run, Host.Title(run.What)) { Left = -30000, Top = -30000 };
                    rw.Show();
                    rw.Refresh();
                    Save((FrameworkElement)rw.Content, png);
                }
                else
                {
                    var ww = new WheelWindow { Left = -30000, Top = -30000 };
                    ww.Show();
                    string[] paths = state == "convert" ? new[] { @"C:\music\song.mp3" } : state == "move" ? new[] { temp } : new[] { @"C:\pictures\holiday.png", @"C:\pictures\beach.jpg", @"C:\pictures\dog.png" };
                    ww.Feed(paths);
                    double now = 1;
                    if (state == "first") { ww.Logic.Point(120, 0, now); ww.Logic.Point(120, 0, now + 0.55); }
                    else
                    {
                        int ring = state == "convert" ? 2 : state == "move" ? ww.Logic.Slices.Count - 1 : 1;
                        Stay(ww.Logic, ring, ref now);
                        now += 1;
                        ww.Logic.Point(150, -40, now);
                        ww.Logic.Point(150, -40, now + 0.9);
                    }
                    ww.Paint();
                    Save((FrameworkElement)ww.Content, png);
                }
            }
            catch (Exception ex)
            {
                code = 1;
                try { File.WriteAllText(png + ".error.txt", ex.ToString()); } catch { }
            }
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            app.Shutdown(code);
        }
    }
}
