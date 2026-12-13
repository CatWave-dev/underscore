using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Caster
{
    // Caster.exe --selftest <work folder> <result file>
    // The layout maths with made-up screens, the settings, and the REAL capture of this PC's screens (pictures stay on the
    // graphics card; a test reads a few pixels back into memory to see that they are not all black, nothing more).
    public static class SelfTest
    {
        static readonly List<string> lines = new List<string>();
        static int bad;

        static void Check(string name, bool ok, string detail = "")
        {
            if (!ok) bad++;
            lines.Add((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "   [" + detail + "]" : ""));
        }

        static void Skip(string name, string why) { lines.Add("SKIP  " + name + "   [" + why + "]"); }
        static void Info(string text) { lines.Add("INFO  " + text); }

        static Screen S(string dev, int x, int y, int w, int h, bool main = false) { return new Screen { Device = dev, X = x, Y = y, W = w, H = h, Main = main }; }

        // made-up desks: 1, 2, 3, 4 (the owner's shapes) and 6 screens of mixed shapes
        static List<List<Screen>> Desks()
        {
            return new List<List<Screen>>
            {
                Layout.Number(new[] { S("a", 0, 0, 3440, 1440, true) }),
                Layout.Number(new[] { S("a", 0, 0, 2560, 1440, true), S("b", 2560, -560, 1440, 2560) }),
                Layout.Number(new[] { S("a", 0, 0, 1920, 1080, true), S("b", -1920, 0, 1920, 1080), S("c", 1920, -300, 1080, 1920) }),
                Layout.Number(new[] { S("a", 0, 0, 3440, 1440, true), S("b", 926, -1440, 3440, 1440), S("c", 3440, 0, 2560, 1440), S("d", -1440, -936, 1440, 2560) }),
                Layout.Number(new[] { S("a", 0, 0, 1920, 1080, true), S("b", 1920, 0, 1920, 1080), S("c", 3840, 0, 1080, 1920), S("d", 0, 1080, 1280, 1024), S("e", 1280, 1080, 3440, 1440), S("f", -1600, 0, 1600, 1200) }),
            };
        }

        static bool Shape(Spot p) { return p.A.H > 0 && Math.Abs(p.A.W / p.A.H - p.S.Aspect) < 0.01 * p.S.Aspect; }

        static bool Apart(IList<Spot> s)
        {
            var on = s.Where(p => p.Shown && !p.A.Empty).ToList();
            for (int i = 0; i < on.Count; i++)
                for (int j = i + 1; j < on.Count; j++)
                {
                    Area a = on[i].A, b = on[j].A;
                    if (a.X < b.Right - 0.5 && b.X < a.Right - 0.5 && a.Y < b.Bottom - 0.5 && b.Y < a.Bottom - 0.5) return false;
                }
            return true;
        }

        public static int Run(string dir, string resultFile)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                string W = Path.GetFullPath(dir);
                TestFolder.Fresh(W);
                AppPaths.Use(Path.Combine(W, "data"));
                List<string> words = Lang.Check();
                Check("the language tables: Lang.Check() finds nothing wrong (places, brackets, capitals, …, clashes)", words.Count == 0, string.Join(" | ", words.Take(8)));
                LayoutTests();
                SettingsTests();
                CaptureTests();
            }
            catch (Exception ex)
            {
                bad++;
                lines.Add("FAIL  the test itself stopped: " + ex.GetType().Name + ": " + ex.Message + "   [" + (ex.StackTrace ?? "").Split('\n').FirstOrDefault() + "]");
            }
            lines.Add(bad == 0 ? "SELFTEST PASS (" + lines.Count(l => l.StartsWith("PASS")) + " checks, " + lines.Count(l => l.StartsWith("SKIP")) + " skipped, " + (int)watch.Elapsed.TotalSeconds + " s)"
                               : "SELFTEST FAIL (" + bad + " failed, " + lines.Count(l => l.StartsWith("PASS")) + " passed)");
            try { File.WriteAllLines(Path.GetFullPath(resultFile.Trim('"')), lines, new UTF8Encoding(false)); } catch { }
            return bad == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------------------------------------------ the maths

        static void LayoutTests()
        {
            var stages = new[] { new Area(0, 0, 1280, 640), new Area(0, 0, 800, 800), new Area(0, 0, 1920, 1040), new Area(0, 0, 640, 300) };
            var desks = Desks();
            List<Screen> his = desks[3];
            Check("the screens are numbered left to right: the portrait one on the far left is 1, the main one 2 (\"2 · main\")",
                his[0].Device == "d" && his[1].Device == "a" && his[1].Label == "2 · main" && his[2].Device == "b" && his[3].Device == "c", string.Join(" ", his.Select(s => s.Device + s.Number)));
            Check("without its monitor path a screen is known by its device name; its size and place are kept apart (Geo)", his[1].Id == "a" && his[1].Geo == "a|3440x1440@0,0");

            foreach (List<Screen> d in desks)
            {
                string n = d.Count + " screen" + (d.Count > 1 ? "s" : "");
                bool allIn = true, allShape = true, allApart = true, oneOk = true, bigOk = true, mineSame = true;
                string why = "";
                foreach (Area st in stages)
                {
                    List<Spot> all = Layout.Make(d, st, Views.All, "", null);
                    allIn &= all.All(p => p.Shown && p.A.Inside(st));
                    allShape &= all.All(Shape);
                    allApart &= Apart(all);
                    foreach (Screen c in d)
                    {
                        List<Spot> one = Layout.Make(d, st, Views.One, c.Id, null);
                        Spot me = one.First(p => p.S == c);
                        bool fills = Math.Abs(me.A.W - st.W) < 0.5 || Math.Abs(me.A.H - st.H) < 0.5;
                        if (!(me.Shown && me.A.Inside(st) && Shape(me) && fills && one.Count(p => p.Shown) == 1)) { oneOk = false; why = "one " + c.Label + " " + me.A + " in " + st; }
                        List<Spot> big = Layout.Make(d, st, Views.Big, c.Id, null);
                        Spot b = big.First(p => p.S == c);
                        bool biggest = big.Where(p => p != b).All(p => p.A.W * p.A.H < b.A.W * b.A.H);
                        if (!(big.All(p => p.Shown && p.A.Inside(st) && Shape(p)) && Apart(big) && biggest)) { bigOk = false; why = "big " + c.Label + " in " + st + ": " + string.Join(" ", big.Select(p => p.A)); }
                    }
                    MyLayout m = Layout.From(all, st);
                    List<Spot> mine = Layout.Make(d, st, Views.Mine, "", m);
                    for (int i = 0; i < d.Count; i++) mineSame &= Math.Abs(mine[i].A.X - all[i].A.X) < 0.01 && Math.Abs(mine[i].A.W - all[i].A.W) < 0.01;
                }
                Check(n + ", \"all\": every tile inside the stage, in its own shape, none over another (4 stage shapes)", allIn && allShape && allApart);
                Check(n + ", \"one\": the chosen screen fills the stage in its shape, the others are not shown", oneOk, why);
                Check(n + ", \"one big\": the chosen one is the biggest, the others small beside it, all inside, none over another", bigOk, why);
                Check(n + ", \"my layout\" made from \"all\" shows the same picture", mineSame);
            }

            // "all" = the desk packed tight (his own arrangement, 2026-12-12): with his four screens, in a stage of exactly
            // the size he measured, the tiles must come out as he measured them: 1 = 375x665, 3 and 2 = 798x333, 4 = 592x333
            Func<Screen, Area> placeOf = null;
            Area hisStage = new Area(0, 0, 1765, 666);
            List<Spot> hisAll = Layout.Make(his, hisStage, Views.All, "", null);
            placeOf = x => hisAll.First(p => p.S == x).A;
            Screen s1 = his.First(x => x.Device == "d"), s2 = his.First(x => x.Device == "a"), s3 = his.First(x => x.Device == "b"), s4 = his.First(x => x.Device == "c");
            Func<Area, double, double, bool> about = (x, w, h) => Math.Abs(x.W - w) <= 3 && Math.Abs(x.H - h) <= 3;
            Func<double, double, bool> same = (p, q) => Math.Abs(p - q) < 0.6;
            bool sizes = about(placeOf(s1), 375, 665) && about(placeOf(s3), 798, 333) && about(placeOf(s2), 798, 333) && about(placeOf(s4), 592, 333);
            bool places = same(placeOf(s1).Right, placeOf(s3).X) && same(placeOf(s3).X, placeOf(s2).X) && same(placeOf(s3).Bottom, placeOf(s2).Y) && same(placeOf(s3).Right, placeOf(s4).X)
                && same(placeOf(s1).Y, placeOf(s3).Y) && same(placeOf(s1).Bottom, placeOf(s2).Bottom) && same(placeOf(s4).Y + placeOf(s4).H / 2, placeOf(s1).Y + placeOf(s1).H / 2);
            Check("\"all\" for his 4 screens = his own arrangement: 1 (portrait) left over the full height, 3 on 2 in the middle, 4 right as tall as one and centred; touching, one scale for 3, 2 and 4, the portrait one stretched to line up",
                sizes && places, string.Join("  ", his.Select(x => x.Label + " " + placeOf(x))));
            Info("his 4 screens, \"all\" in his measured stage 1765x666: " + string.Join("  ", his.Select(x => x.Number + ": " + placeOf(x))) + "; " + (Layout.Coverage(hisAll.Select(p => p.A), hisStage) * 100).ToString("0") + " % of the stage");
            var hide1 = new HashSet<string> { s1.Id };
            Area st169 = new Area(0, 0, 1920, 1080);
            List<Spot> no1 = Layout.Make(his, st169, Views.All, "", null, hide1);
            List<Spot> only3 = Layout.Make(his.Where(x => x != s1).ToList(), st169, Views.All, "", null);
            bool sameAsWithout = his.Where(x => x != s1).All(x => no1.First(p => p.S == x).A.ToString() == only3.First(p => p.S == x).A.ToString());
            Check("screen 1 hidden: it takes no room, the others are the same arrangement without it (closed up)", !no1.First(p => p.S == s1).Shown && no1.Count(p => p.Shown) == 3 && sameAsWithout,
                string.Join("  ", no1.Where(p => p.Shown).Select(p => p.S.Number + ": " + p.A)));
            foreach (int[] pic in new[] { new[] { 1920, 1080 }, new[] { 2560, 1440 } })
            {
                Area ps = new Area(0, 0, pic[0], pic[1]);
                List<Spot> v3 = Layout.Make(his, ps, Views.All, "", null, hide1);
                List<Spot> v4 = Layout.Make(his, ps, Views.All, "", null);
                Info("the stream at " + pic[0] + " x " + pic[1] + ", screen 1 hidden: covers " + (Layout.Coverage(v3.Where(p => p.Shown).Select(p => p.A), ps) * 100).ToString("0") + " %: "
                    + string.Join("  ", v3.Where(p => p.Shown).Select(p => p.S.Number + ": " + (int)p.A.W + "x" + (int)p.A.H + " (smaller copy " + (p.S.W >> Layout.Level(p.S.W, p.S.H, (int)Math.Round(p.A.W), (int)Math.Round(p.A.H))) + "x" + (p.S.H >> Layout.Level(p.S.W, p.S.H, (int)Math.Round(p.A.W), (int)Math.Round(p.A.H))) + ")"))
                    + "; all 4: " + (Layout.Coverage(v4.Select(p => p.A), ps) * 100).ToString("0") + " %");
                bool noUp = v4.Concat(v3).Where(p => p.Shown).All(p =>
                {
                    int tw = (int)Math.Round(p.A.W), th = (int)Math.Round(p.A.H), k = Layout.Level(p.S.W, p.S.H, tw, th);
                    return k == 0 ? true : (p.S.W >> k) >= tw && (p.S.H >> k) >= th;
                });
                Check("at " + pic[0] + " x " + pic[1] + ": the smaller copy used for each tile is never smaller than the tile (no stretching up)", noUp);
            }
            // (the 70 % rule of the area-maximising packing went with it: he chose his desk arrangement instead)
            List<Screen> pair = Layout.Number(new[] { S("a", 0, 0, 1920, 1080, true), S("b", 1920, 0, 1920, 1080) });
            List<Spot> pr = Layout.Make(pair, st169, Views.All, "", null);
            Check("two screens side by side: one row, touching, as wide as the stream", same(pr[0].A.Right, pr[1].A.X) && same(pr[0].A.Y, pr[1].A.Y) && same(pr[1].A.Right - pr[0].A.X, 1920), pr[0].A + " " + pr[1].A);
            List<Spot> single = Layout.Make(desks[0], st169, Views.All, "", null);
            Check("one screen: it fills the stream in its shape", same(single[0].A.W, 1920) && Shape(single[0]));
            List<Spot> all1 = Layout.Make(his, st169, Views.One, s1.Id, null, hide1);
            Check("\"one\" with the chosen screen hidden: the next visible one is shown instead", all1.Count(p => p.Shown) == 1 && all1.First(p => p.Shown).S == s2 && Layout.Alone(his, s1.Id, hide1) == s2);
            List<Spot> big1 = Layout.Make(his, st169, Views.Big, s2.Id, null, hide1);
            MyLayout m1 = Layout.From(Layout.Make(his, st169, Views.All, "", null), st169);
            List<Spot> mine1 = Layout.Make(his, st169, Views.Mine, "", m1, hide1);
            Check("a hidden screen is left out of \"one big\" and \"my layout\" too (its place in his layout is kept)", big1.Count(p => p.Shown) == 3 && !big1.First(p => p.S == s1).Shown
                && !mine1.First(p => p.S == s1).Shown && mine1.Count(p => p.Shown) == 3 && m1.Places.Any(p => p.Id == s1.Id));

            // follow: a rest of 0.15 s before it changes, never a hidden screen
            bool onH;
            string f0 = Layout.FollowStep("A", "B", 0.1, null, out onH);
            string f1 = Layout.FollowStep("A", "B", 0.16, null, out onH);
            string f2 = Layout.FollowStep("A", "H", 5, new HashSet<string> { "H" }, out onH);
            Check("\"follow\": a quick trip over another screen changes nothing (0.1 s), a rest of 0.15 s does; the pointer on a hidden screen never shows it",
                f0 == "A" && f1 == "B" && f2 == "A" && onH);

            // the preview in the control window: its point -> the stream's point
            double sx, sy;
            bool c0 = Layout.ToStage(100, 0, 1000, 400, 1920, 1080, out sx, out sy);        // 1000x400 preview, picture 711x400 in the middle
            Area pf = Layout.PreviewFit(1000, 400, 1920, 1080);
            bool tl = Layout.ToStage(pf.X, pf.Y, 1000, 400, 1920, 1080, out sx, out sy) && same(sx, 0) && same(sy, 0);
            bool br = Layout.ToStage(pf.Right, pf.Bottom, 1000, 400, 1920, 1080, out sx, out sy) && same(sx, 1920) && same(sy, 1080);
            bool mid = Layout.ToStage(500, 200, 1000, 400, 1920, 1080, out sx, out sy) && same(sx, 960) && same(sy, 540);
            Check("the preview: its corners are the stream's corners, its middle the middle, a click in the black beside the picture does nothing", tl && br && mid && !c0, pf.ToString());

            // his layout: moving, snapping, limits
            Area stage = new Area(0, 0, 1200, 700);
            var a1 = new Area(100, 100, 300, 125);   // 2.4 : 1
            var b1 = new Area(600, 100, 300, 125);
            Area moved = Layout.Move(a1, 50, 20, new[] { b1 }, stage, 2.4);
            Check("a dragged tile follows the pointer", Math.Abs(moved.X - 150) < 0.01 && Math.Abs(moved.Y - 120) < 0.01, moved.ToString());
            Area snapped = Layout.Move(a1, 193, 4, new[] { b1 }, stage, 2.4);
            Check("a tile dragged near another sticks to it (its right edge meets the other's left edge, the tops line up)", Math.Abs(snapped.Right - b1.X) < 0.01 && Math.Abs(snapped.Y - b1.Y) < 0.01, snapped.ToString());
            Area edge = Layout.Move(a1, -92, 0, new Area[0], stage, 2.4);
            Check("a tile dragged near the stage's edge sticks to it", Math.Abs(edge.X) < 0.01, edge.ToString());
            Area outside = Layout.Move(a1, 5000, -5000, new[] { b1 }, stage, 2.4);
            Check("a tile can never leave the stage", outside.Inside(stage) && Math.Abs(outside.W - 300) < 0.01, outside.ToString());
            Area grown = Layout.Resize(a1, 2, 120, 0, new Area[0], stage, 2.4);
            Check("pulling the bottom right corner makes it bigger in its own shape, the top left corner stays", Math.Abs(grown.W - 420) < 0.01 && Math.Abs(grown.W / grown.H - 2.4) < 0.001 && grown.X == 100 && grown.Y == 100, grown.ToString());
            Area huge = Layout.Resize(a1, 2, 5000, 5000, new Area[0], stage, 2.4);
            Check("a corner pulled far: the tile grows only until the stage's edge", huge.Inside(stage) && Math.Abs(huge.W / huge.H - 2.4) < 0.001 && (Math.Abs(huge.Right - stage.Right) < 0.01 || Math.Abs(huge.Bottom - stage.Bottom) < 0.01), huge.ToString());
            Area tiny = Layout.Resize(a1, 0, 5000, 5000, new Area[0], stage, 2.4);
            Check("a corner pushed in: never smaller than " + Layout.MinW + " wide", Math.Abs(tiny.W - Layout.MinW) < 0.01 && Math.Abs(tiny.Right - a1.Right) < 0.01 && Math.Abs(tiny.Bottom - a1.Bottom) < 0.01, tiny.ToString());
            Area stick = Layout.Resize(a1, 2, 193, 0, new[] { b1 }, stage, 2.4);
            Check("a corner pulled near another tile's edge sticks to it", Math.Abs(stick.Right - b1.X) < 0.01, stick.ToString());
            Check("the corners are found under the pointer (and the middle is not a corner)",
                Layout.Corner(a1, 102, 102) == 0 && Layout.Corner(a1, 398, 102) == 1 && Layout.Corner(a1, 398, 223) == 2 && Layout.Corner(a1, 102, 223) == 3 && Layout.Corner(a1, 250, 160) == -1 && Layout.Corner(a1, 50, 50) == -1);

            // a remembered layout that no longer fits the screens
            MyLayout m4 = Layout.From(Layout.Make(his, stage, Views.All, "", null), stage);
            Check("his layout fits the screens it was made for", Layout.Fits(m4, his));
            var three = his.Take(3).ToList();
            var moved4 = his.Select(s => S(s.Device, s.X + (s.Device == "c" ? 100 : 0), s.Y, s.W, s.H, s.Main)).ToList();
            var bigger = his.Select(s => S(s.Device, s.X, s.Y, s.Device == "a" ? 2560 : s.W, s.Device == "a" ? 1080 : s.H, s.Main)).ToList();
            var plusOne = his.Concat(new[] { S("e", 6000, 0, 1920, 1080) }).ToList();
            Check("his layout still fits when a screen moved on the desk or changed its size (the same screens); it no longer fits when one is gone or a new one came",
                Layout.Fits(m4, moved4) && Layout.Fits(m4, bigger) && !Layout.Fits(m4, three) && !Layout.Fits(m4, Layout.Number(plusOne)) && !Layout.Fits(null, his));
            List<Spot> fallback = Layout.Make(three, stage, Views.Mine, "", m4);
            List<Spot> allThree = Layout.Make(three, stage, Views.All, "", null);
            Check("... then \"my layout\" shows \"all\" instead", fallback.Select(p => p.A.ToString()).SequenceEqual(allThree.Select(p => p.A.ToString())));
            // the layout follows the stage's size (same shape, scaled)
            MyLayout m2 = Layout.From(Layout.Make(his, stage, Views.All, "", null), stage);
            Layout.Put(m2, his[0].Id, new Area(10, 10, 200, 200 / his[0].Aspect), stage);
            List<Spot> half = Layout.Mine(his, new Area(0, 0, 600, 350), m2);
            Check("his layout follows the window's size: half the stage, half the size, same places", Math.Abs(half[0].A.X - 5) < 0.01 && Math.Abs(half[0].A.W - 100) < 0.01 && half.All(p => p.A.Inside(new Area(0, 0, 600, 350))), half[0].A.ToString());
            Layout.Order(m2, his[2].Id, true);
            Layout.Order(m2, his[1].Id, false);
            Check("to the front / to the back", m2.Places.First(p => p.Id == his[2].Id).Z == 3 && m2.Places.First(p => p.Id == his[1].Id).Z == 0);

            // ---------------------------------------------------------------- which screen is which (privacy: a hidden screen stays hidden)
            Func<string, string, int, int, int, int, bool, Screen> K = (key, dev, x, y, w, h, main) => new Screen { Key = key, Device = dev, X = x, Y = y, W = w, H = h, Main = main };
            List<Screen> deskK = Layout.Number(new[] { K("MONITOR#MON1#1", "DISPLAY1", 0, 0, 3440, 1440, true), K("MONITOR#MON2#2", "DISPLAY5", 926, -1440, 3440, 1440, false),
                                                       K("MONITOR#MON3#3", "DISPLAY6", 3440, 0, 2560, 1440, false), K("MONITOR#MON4#4", "DISPLAY7", -1440, -936, 1440, 2560, false) });
            var hidden = new List<string> { "MONITOR#MON3#3" };
            List<Screen> resized = deskK.Select(x => K(x.Key, x.Device, x.X, x.Y, x.Key.EndsWith("#3") ? 1920 : x.W, x.Key.EndsWith("#3") ? 1080 : x.H, x.Main)).ToList();
            List<Screen> movedD = deskK.Select(x => K(x.Key, x.Device, x.Key.EndsWith("#3") ? 6000 : x.X, x.Y, x.W, x.H, x.Main)).ToList();
            List<Screen> turned = deskK.Select(x => K(x.Key, x.Device, x.X, x.Y, x.Key.EndsWith("#3") ? x.H : x.W, x.Key.EndsWith("#3") ? x.W : x.H, x.Main)).ToList();
            List<Screen> renumbered = deskK.Select((x, i) => K(x.Key, "DISPLAY" + (20 + i), x.X, x.Y, x.W, x.H, x.Main)).ToList();
            Func<List<Screen>, bool> stillHidden = list => Layout.Adopt(hidden, list).Contains(list.First(x => x.Key.EndsWith("#3")).Id) && Layout.Strangers(hidden, deskK.Select(x => x.Id).ToList(), list).Count == 0;
            Check("a hidden screen stays hidden when a game changes its resolution, when it is moved on the desk, turned, or the DISPLAY numbers are dealt again",
                stillHidden(resized) && stillHidden(movedD) && stillHidden(turned) && stillHidden(renumbered));
            var known = deskK.Select(x => x.Id).ToList();
            List<Screen> swapped = deskK.Select(x => x.Key.EndsWith("#3") ? K("MONITOR#NEWMON#9", "DISPLAY6", x.X, x.Y, x.W, x.H, false) : x).ToList();
            List<Screen> strangers = Layout.Strangers(hidden, known, Layout.Number(swapped));
            Check("FAIL CLOSED: the hidden screen cannot be found and a screen nobody knows is here: that one starts hidden (never the other way round)",
                strangers.Count == 1 && strangers[0].Key.EndsWith("#9"));
            List<Screen> added = Layout.Number(deskK.Concat(new[] { K("MONITOR#NEWMON#9", "DISPLAY9", 6000, 0, 1920, 1080, false) }));
            Check("... but a new screen while the hidden one is still here is not hidden (nothing is missing)", Layout.Strangers(hidden, known, added).Count == 0);
            var oldHidden = new List<string> { "DISPLAY6|2560x1440@3440,0" };
            List<string> adopted = Layout.Adopt(oldHidden, deskK);
            var oldOther = new List<string> { "DISPLAY6|1920x1080@0,0" };      // same device name, other size and place
            Check("an older settings file (names were device + size + place) still hides what it hid, also after a size change (device name alone)",
                adopted.SequenceEqual(new[] { "MONITOR#MON3#3" }) && Layout.Adopt(oldOther, deskK).SequenceEqual(new[] { "MONITOR#MON3#3" }), string.Join(" ", adopted));
            MyLayout ml = Layout.From(Layout.Make(deskK, new Area(0, 0, 1200, 600), Views.All, "", null), new Area(0, 0, 1200, 600));
            Layout.Put(ml, deskK[0].Id, new Area(10, 10, 300, 300 / deskK[0].Aspect), new Area(0, 0, 1200, 600));
            List<Screen> lessOne = deskK.Where(x => !x.Key.EndsWith("#2")).ToList();
            List<Spot> back = Layout.Make(deskK, new Area(0, 0, 1200, 600), Views.Mine, "", ml);
            Check("his layout survives a screen going and coming back (all meanwhile, then his places again)",
                !Layout.Fits(ml, lessOne) && Layout.Fits(ml, deskK) && Math.Abs(back.First(p => p.S == deskK[0]).A.X - 10) < 0.01 && Math.Abs(back.First(p => p.S == deskK[0]).A.W - 300) < 0.01);

            // round 3: a screen known only by its DISPLAY number is a stranger whenever a hidden screen is missing
            {
                Screen keyless = new Screen { Key = "", Device = @"\\.\DISPLAY6", X = 3440, Y = 0, W = 2560, H = 1440 };
                Screen k1 = new Screen { Key = "MONITOR#A#1", Device = @"\\.\DISPLAY1", X = 0, Y = 0, W = 3440, H = 1440, Main = true };
                Screen k2 = new Screen { Key = "MONITOR#B#2", Device = @"\\.\DISPLAY5", X = 926, Y = -1440, W = 3440, H = 1440 };
                List<Screen> lst = Layout.Number(new[] { k1, k2, keyless });
                var knownOld = new List<string> { k1.Id, k2.Id, @"\\.\DISPLAY6" };          // an older Caster kept the DISPLAY number
                var hiddenMissing = new List<string> { "MONITOR#GONE#1" };
                Check("a screen known only by its DISPLAY number (no monitor path) starts hidden when a hidden screen is missing, even if that number was seen before; a DISPLAY number never counts as seen before",
                    Layout.Strangers(hiddenMissing, knownOld, lst).SequenceEqual(new[] { keyless }) && Layout.IsDeviceName(@"\\.\DISPLAY6") && !Layout.IsDeviceName("MONITOR#X"));
            }

            // the picture behind each tile
            Check("a big screen in a small tile uses the smaller copy just above the tile's size (3440x1440 in 800x335: 860x360)",
                Layout.Level(3440, 1440, 800, 335) == 2 && Layout.Level(3440, 1440, 3440, 1440) == 0 && Layout.Level(3440, 1440, 1800, 700) == 0 && Layout.Level(1440, 2560, 300, 533) == 2 && Layout.Levels(3440, 1440) == 12);
            int cx, cy, cw, ch;
            bool c1 = Layout.Cover(100, 200, 900, 700, his[1], 3440, 1440, out cx, out cy, out cw, out ch) && cx == 100 && cy == 200 && cw == 800 && ch == 500;
            bool c2 = Layout.Cover(-500, -100, 300, 400, his[1], 3440, 1440, out cx, out cy, out cw, out ch) && cx == 0 && cy == 0 && cw == 300 && ch == 400;
            bool c3 = !Layout.Cover(-30000, -30000, -29000, -29000, his[1], 3440, 1440, out cx, out cy, out cw, out ch);
            bool c4 = Layout.Cover(3000, 1000, 3600, 1500, his[3], 1280, 720, out cx, out cy, out cw, out ch) && cx == 0 && cy == 500 && cw == 80 && ch == 220;   // screen c at 3440,0 2560x1440, picture at half size
            Check("caster's own window on a screen: the box to cover in that screen's picture (inside, across the edge, not on it, a picture of another size)", c1 && c2 && c3 && c4, cx + "," + cy + " " + cw + "x" + ch);
        }

        // ------------------------------------------------------------------------------------------------ settings

        static void SettingsTests()
        {
            var his = Desks()[3];
            Settings s0 = Settings.Load();
            Check("no settings file yet: all screens, keys everywhere on, the big one does not follow, viewers get 1920 x 1080, the stream off every screen, nothing hidden",
                s0.View == Views.All && s0.Keys && !s0.Follow && s0.Picture == "1920x1080" && s0.StreamPlace == "away" && s0.Hidden.Count == 0 && s0.Mine == null);
            var s = new Settings
            {
                View = Views.Mine, Chosen = his[2].Id, Keys = false, Follow = true, Picture = "2560x1440", StreamPlace = "behind",
                Hidden = new List<string> { his[0].Id }, WinLeft = 120, WinTop = 80, WinWidth = 1300, WinHeight = 760,
                Mine = Layout.From(Layout.Make(his, new Area(0, 0, 1200, 600), Views.All, "", null), new Area(0, 0, 1200, 600))
            };
            s.Save();
            Settings r = Settings.Load();
            Check("settings written and read back: view, chosen screen, hidden screens, his layout, both switches, the picture size, the window place",
                r.View == Views.Mine && r.Chosen == his[2].Id && !r.Keys && r.Follow && r.Picture == "2560x1440" && r.StreamPlace == "behind" && r.Hidden.SequenceEqual(s.Hidden)
                && r.WinLeft == 120 && r.WinWidth == 1300 && Layout.Fits(r.Mine, his) && r.Mine.Places.Select(p => p.X + "," + p.Y + "," + p.W).SequenceEqual(s.Mine.Places.Select(p => p.X + "," + p.Y + "," + p.W)));
            File.WriteAllText(Settings.FilePath, "{ this is not json");
            Settings broken = Settings.Load();
            File.WriteAllText(Settings.FilePath, "{\"View\":\"sideways\",\"Picture\":\"9x9\"}");
            Settings odd = Settings.Load();
            Check("a broken or odd settings file: the defaults, no crash", broken.View == Views.All && odd.View == Views.All && odd.Picture == "1920x1080");
            File.WriteAllText(Settings.FilePath, "{\"View\":\"follow\",\"Picture\":\"window\",\"WinLeft\":-5600,\"WinTop\":-1440,\"WinWidth\":1920,\"WinHeight\":1080,\"Taught\":true}");
            Settings old = Settings.Load();
            Check("an older settings file: as the window is becomes 1920 x 1080, follow is remembered, its old out-of-sight window place is not used again (it fits no screen)",
                old.Picture == "1920x1080" && old.View == Views.Follow && !Native.FitsAScreen(-5600, -1440, -5600 + 1920, -1440 + 1080));
            File.Delete(Settings.FilePath);
        }

        // ------------------------------------------------------------------------------------------------ the real capture

        static void Wait(Func<bool> until, double seconds)
        {
            var w = Stopwatch.StartNew();
            while (!until() && w.Elapsed.TotalSeconds < seconds) Thread.Sleep(50);
        }

        static long PrivateBytes() { using (Process p = Process.GetCurrentProcess()) { p.Refresh(); return p.PrivateMemorySize64; } }

        static void CaptureTests()
        {
            List<Screen> screens = Layout.Number(Native.Monitors().Select(m => new Screen { Device = m.Device, Key = m.Key, X = m.X, Y = m.Y, W = m.W, H = m.H, Main = m.Main, Handle = m.Handle }));
            Info("this PC: " + screens.Count + " screens: " + string.Join("  ", screens.Select(s => s.Label + " " + s.W + "x" + s.H + " at " + s.X + "," + s.Y + (s.Key.Length > 0 ? " (own monitor path)" : " (NO monitor path: device name used)"))));
            Check("every screen of this PC has its own monitor path (the name that survives size, place and renumbering) and no two share one", screens.All(s => s.Key.Length > 0) && screens.Select(s => s.Key).Distinct().Count() == screens.Count);
            if (screens.Count == 0) { Skip("the real capture", "Windows lists no screen (a session without screens)"); return; }

            var e = new Engine { Headless = true };
            e.SetScreens(screens);
            e.Start();
            Wait(() => e.State.Length == screens.Count && e.State.All(f => f.Frames > 0) || e.GpuProblem.Length > 0, 8);
            if (e.GpuProblem.Length > 0 && e.State.All(f => f.Frames == 0)) { e.Dispose(); Skip("the real capture", "no picture at all: " + e.GpuProblem); return; }
            FeedState[] st = e.State;
            Check("every screen of this PC gives pictures within a few seconds", st.Length == screens.Count && st.All(f => f.Frames > 0), string.Join(" ", st.Select(f => f.Frames)));
            Check("... each of its own size (the portrait one portrait)", st.All(f => { Screen s = screens.First(x => x.Id == f.Id); return f.Fw == s.W && f.Fh == s.H; }),
                string.Join(" ", st.Select(f => f.Fw + "x" + f.Fh)));
            Check("... kept with their smaller copies (no shimmer when shown small)", st.All(f => f.Mips));
            Info("the first picture after a capture starts came after: " + string.Join("  ", screens.Select(x => x.Label + ": " + e.State.First(f => f.Id == x.Id).FirstFrameMs.ToString("0") + " ms")) + " (still screens too: Windows hands one picture over at the start)");
            Check("every screen, also a still one, gives its first picture at once when its capture starts (under 250 ms)", st.All(f => f.FirstFrameMs >= 0 && f.FirstFrameMs < 250), string.Join(" ", st.Select(f => f.FirstFrameMs.ToString("0"))));

            // the rate: count for 3 seconds
            long ticks0 = e.Ticks;
            var f0 = e.State.ToDictionary(f => f.Id, f => f.Frames);
            var clock = Stopwatch.StartNew();
            Thread.Sleep(3000);
            double secs = clock.Elapsed.TotalSeconds;
            var f1 = e.State.ToDictionary(f => f.Id, f => f.Frames);
            double tickRate = (e.Ticks - ticks0) / secs;
            var rates = screens.Select(s => (f1[s.Id] - f0[s.Id]) / secs).ToList();
            Info("pictures a second per screen (they come only when something changes): " + string.Join("  ", screens.Select((s, i) => s.Label + ": " + rates[i].ToString("0.0"))) + "; the picture thread turns " + tickRate.ToString("0.0") + " times a second");
            Check("a sane rate: the picture thread turns about 60 times a second (not hundreds), no screen gives more than that", tickRate > 40 && tickRate < 66 && rates.All(r => r < 66), tickRate.ToString("0.0"));

            // a few pixels, in memory only
            int lit = 0;
            foreach (Screen s in screens)
            {
                byte[] px = e.Sample(s.Id).Wait(3000) ? e.Sample(s.Id).Result : null;
                if (px != null && px.Where((b, i) => i % 4 != 3).Any(b => b > 16)) lit++;
            }
            Check("a few pixels read back in memory are not all black (on at least one screen)", lit > 0, lit + " of " + screens.Count + " screens show something");

            // a screen goes away under it: closed capture
            Screen gone = screens[0];
            long othersBefore = screens.Skip(1).Sum(s => e.State.First(f => f.Id == s.Id).Frames);
            e.SimulateGone(gone.Id);
            bool sawBreak = false;
            Wait(() => { sawBreak |= e.State.First(f => f.Id == gone.Id).Broken; return sawBreak; }, 3);
            Wait(() => { FeedState f = e.State.First(x => x.Id == gone.Id); return sawBreak && f.Started && !f.Broken; }, 6);
            FeedState back = e.State.First(f => f.Id == gone.Id);
            Check("the error path: a capture whose pool is closed under it (TryGetNextFrame fails) is noticed, the others go on, it is made again by itself", sawBreak && back.Started && !back.Broken && e.State.Length == screens.Count,
                "broke " + sawBreak + ", back " + (back.Started && !back.Broken));
            if (screens.Count > 1)
            {
                long othersAfter = screens.Skip(1).Sum(s => e.State.First(f => f.Id == s.Id).Frames);
                Info("the other screens gave " + (othersAfter - othersBefore) + " pictures meanwhile");
            }

            // Windows' own "closed" event of each capture item
            Check("Windows' \"closed\" event is listened to on every screen's capture (add_Closed accepted)", e.State.All(f => f.Hooked), string.Join(" ", e.State.Select(f => f.Hooked)));
            Screen cl = screens[screens.Count - 1];
            int starts0 = e.State.First(f => f.Id == cl.Id).Starts;
            e.FireClosed(cl.Id);
            Wait(() => { FeedState f = e.State.First(x => x.Id == cl.Id); return f.ClosedSeen > 0 && f.Starts > starts0 && f.Started; }, 4);
            FeedState fc = e.State.First(x => x.Id == cl.Id);
            Check("that event (called through the handler Windows holds) makes the capture again at once, with no error first", fc.ClosedSeen > 0 && fc.Starts > starts0 && fc.Started && !fc.Broken, fc.ClosedSeen + " / " + starts0 + " -> " + fc.Starts);
            // the monitor handle changed (Windows made the screen again with the same size and place): made again
            if (screens.Count > 1)
            {
                int s0 = e.State.First(f => f.Id == screens[0].Id).Starts;
                var again = screens.Select(x => new Screen { Key = x.Key, Device = x.Device, X = x.X, Y = x.Y, W = x.W, H = x.H, Main = x.Main, Handle = x.Handle, Number = x.Number }).ToList();
                again[0].Handle = Native.Monitors().First(m => m.Device == screens[0].Device).Handle;       // a fresh handle from Windows (the same screen)
                e.SetScreens(again);
                Wait(() => e.State.First(f => f.Id == screens[0].Id).Starts > s0 || again[0].Handle == screens[0].Handle, 2);
                bool same = again[0].Handle == screens[0].Handle;
                if (same)
                {
                    // Windows gave the same handle: make one that differs to see the rebuild (the real handle of another screen)
                    again[0].Handle = screens[1].Handle;
                    e.SetScreens(again);
                    Wait(() => e.State.First(f => f.Id == screens[0].Id).Starts > s0, 3);
                }
                FeedState fh = e.State.First(f => f.Id == screens[0].Id);
                Check("a screen whose monitor handle changed is not left on its old capture: it starts again, or (when the new handle leads to another monitor) it waits for the screens", fh.Starts > s0 || fh.WaitScreens,
                    fh.Starts + " starts, waiting " + fh.WaitScreens);
                e.SetScreens(screens);
                Wait(() => e.State.All(f => f.Started && f.Fw > 0), 4);
            }

            // round 3: a capture never starts on a monitor handle that no longer leads to its screen
            if (screens.Count > 1 && screens.All(x => x.Key.Length > 0))
            {
                var wrong = screens.Select(x => new Screen { Key = x.Key, Device = x.Device, X = x.X, Y = x.Y, W = x.W, H = x.H, Main = x.Main, Handle = x.Handle, Number = x.Number }).ToList();
                wrong[0].Handle = screens[1].Handle;                      // Windows dealt the handles again: screen 1's old handle now leads to screen 2
                e.SetScreens(wrong);
                Wait(() => e.State.First(f => f.Id == screens[0].Id).WaitScreens, 3);
                FeedState fWait = e.State.First(f => f.Id == screens[0].Id);
                bool waited = fWait.WaitScreens && !fWait.Started;
                e.SetScreens(screens);
                Wait(() => e.State.First(f => f.Id == screens[0].Id).Started, 3);
                Check("a screen whose monitor handle now leads to another monitor (maybe a hidden one) is NOT captured: it waits for the screens to be read again, then starts", waited && e.State.First(f => f.Id == screens[0].Id).Started,
                    waited + " / " + e.State.First(f => f.Id == screens[0].Id).Started);
            }
            else Skip("a capture never starts on a handle that leads to another monitor", "this PC has one screen or a screen without its own monitor path");

            // round 3: only one Caster runs
            {
                string name = "Local\\CasterTest" + Process.GetCurrentProcess().Id;
                bool first = Entry.TakeOnly(name), second = Entry.TakeOnly(name);
                Check("a second Caster is refused (the first one's settings window is brought to the front instead)", first && !second);
                Entry.LetGoOnly();
            }

            // the graphics device lost: everything is made again
            int resets = e.Resets;
            long before = e.State.Sum(f => f.Frames);
            e.RebuildAll();
            Wait(() => e.Resets > resets && e.State.All(f => f.Started && f.Fw > 0), 8);
            Check("everything made again through Reset (the path a lost device takes; the lost-device DETECTION itself is not provoked): every screen gives pictures again", e.Resets > resets && e.State.All(f => f.Started && f.Fw > 0 && !f.Broken),
                string.Join(" ", e.State.Select(f => f.Started + "/" + f.Fw)));
            e.Dispose();
            Check("stopping lets go of every capture (the thread ends, nothing left)", e.State.Length == 0);

            // start / stop / start: nothing piles up
            uint h0 = 0;
            long m0 = 0, g0 = 0;
            for (int round = 0; round < 6; round++)
            {
                if (round == 2)
                {
                    // the first rounds warm up (Windows and the graphics driver keep a few things for the process): counted from here
                    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                    h0 = Native.Handles();
                    m0 = PrivateBytes();
                    g0 = GC.GetTotalMemory(true);
                }
                var e2 = new Engine { Headless = true };
                e2.SetScreens(screens);
                e2.Start();
                Wait(() => e2.State.Length == screens.Count && e2.State.All(f => f.Frames > 0), 6);
                Thread.Sleep(500);
                e2.Dispose();
            }
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            Thread.Sleep(300);
            uint h1 = Native.Handles();
            long m1 = PrivateBytes(), g1 = GC.GetTotalMemory(true);
            // a leak shows as handles and managed memory that grow; private memory (the graphics driver's share swings by
            // 100 MB and more, measured) only counts for a big jump
            Check("start / stop six times more: no pile-up of handles or memory over the last four", (int)h1 - (int)h0 < 60 && g1 - g0 < 20L * 1024 * 1024 && m1 - m0 < 300L * 1024 * 1024,
                "handles " + h0 + " -> " + h1 + ", managed memory " + (g0 >> 20) + " -> " + (g1 >> 20) + " MB, private memory " + (m0 >> 20) + " -> " + (m1 >> 20) + " MB");
        }
    }
}
