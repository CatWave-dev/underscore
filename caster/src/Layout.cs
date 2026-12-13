using System;
using System.Collections.Generic;
using System.Linq;

namespace Caster
{
    // Pure maths: where each screen's tile goes in the stage, for each view. No Windows calls: everything here is
    // tested by the self-test with made-up screens.

    public struct Area
    {
        public double X, Y, W, H;
        public Area(double x, double y, double w, double h) { X = x; Y = y; W = w; H = h; }
        public double Right { get { return X + W; } }
        public double Bottom { get { return Y + H; } }
        public bool Empty { get { return W <= 0 || H <= 0; } }
        public bool Has(double px, double py) { return px >= X && px < X + W && py >= Y && py < Y + H; }
        public bool Inside(Area o, double slack = 0.01) { return X >= o.X - slack && Y >= o.Y - slack && Right <= o.Right + slack && Bottom <= o.Bottom + slack; }
        public Area Shrink(double by) { return W > 2 * by && H > 2 * by ? new Area(X + by, Y + by, W - 2 * by, H - 2 * by) : this; }
        public override string ToString() { return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.#},{1:0.#} {2:0.#}x{3:0.#}", X, Y, W, H); }
    }

    // one screen as Windows sees it (physical pixels) and the name Caster gives it
    public sealed class Screen
    {
        public string Device = "";              // Windows' adapter name (\\.\DISPLAY5): can change with a driver update
        public string Key = "";                 // the monitor's own device path: stays the same when its size, place,
                                                // turn or DISPLAY number changes (empty: the device name is used)
        public int X, Y, W, H;
        public bool Main;
        public int Number;                      // 1, 2, 3 ... left to right, then top to bottom
        public IntPtr Handle;                   // Windows' monitor handle (not part of the maths)
        public double Aspect { get { return H > 0 ? W / (double)H : 1; } }
        public string Id { get { return string.IsNullOrEmpty(Key) ? Device : Key; } }          // what is remembered (hidden, chosen, his layout)
        public string Geo { get { return Device + "|" + W + "x" + H + "@" + X + "," + Y; } }    // where and how big it is now (the older name too)
        public string Label { get { return Number + (Main ? " · main" : ""); } }
        public override string ToString() { return Label + " " + Id; }
    }

    // a tile: where one screen is drawn, and in which order (higher Z = in front)
    public sealed class Spot
    {
        public Screen S;
        public Area A;
        public int Z;
        public bool Shown = true;
    }

    // his own arrangement, in the units of the stage it was made in (RefW x RefH); a tile's height follows its shape
    public sealed class Place
    {
        public string Id { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double W { get; set; }
        public int Z { get; set; }
    }

    public sealed class MyLayout
    {
        public double RefW { get; set; }
        public double RefH { get; set; }
        public List<Place> Places { get; set; } = new List<Place>();
    }

    public static class Views
    {
        public const string All = "all", One = "one", Follow = "follow", Big = "big", Mine = "mine";
        public static readonly string[] List = { All, One, Follow, Big, Mine };
        public static bool Known(string v) { return Array.IndexOf(List, v) >= 0; }
    }

    public static class Layout
    {
        public const double Gap = 8;            // between tiles, in the stage's units
        public const double Snap = 12;          // how near an edge must come to stick to it
        public const double MinW = 80;          // a tile is never made smaller than this (width)
        public const double Grab = 18;          // how near a corner the pointer must be to pull it

        // numbers: left to right, then top to bottom (screens that start at the same left edge: the higher one first)
        public static List<Screen> Number(IEnumerable<Screen> screens)
        {
            var l = screens.OrderBy(s => s.X).ThenBy(s => s.Y).ToList();
            for (int i = 0; i < l.Count; i++) l[i].Number = i + 1;
            return l;
        }

        // the biggest area of this shape that fits the box, in its middle
        public static Area Fit(double aspect, Area box)
        {
            if (box.Empty || aspect <= 0) return new Area(box.X, box.Y, 0, 0);
            double w = box.W, h = w / aspect;
            if (h > box.H) { h = box.H; w = h * aspect; }
            return new Area(box.X + (box.W - w) / 2, box.Y + (box.H - h) / 2, w, h);
        }

        static double Sum(IEnumerable<Area> a) { return a.Sum(x => x.W * x.H); }

        // ---------------------------------------------------------------- "all": the desk, packed tight (his choice, 2026-12-12)

        // Screens whose left-right ranges overlap by more than half of the narrower one are one column, stacked top to
        // bottom in their real order; the columns stand left to right. Returned: the columns, each top to bottom.
        public static List<List<Screen>> Columns(IList<Screen> s)
        {
            var cols = new List<List<Screen>>();
            foreach (Screen x in s.OrderBy(q => q.X).ThenBy(q => q.Y))
            {
                List<Screen> home = cols.FirstOrDefault(c => c.Any(m => Math.Min(m.X + m.W, x.X + x.W) - Math.Max(m.X, x.X) > Math.Min(m.W, x.W) / 2.0));
                if (home == null) cols.Add(home = new List<Screen>());
                home.Add(x);
            }
            foreach (List<Screen> c in cols) c.Sort((p, q) => p.Y.CompareTo(q.Y));
            return cols.OrderBy(c => c.Min(q => q.X + q.W / 2.0)).ToList();
        }

        public const double LineUp = 0.15;      // a column within 15 % of the tallest is stretched to its height

        // One common scale (a bigger screen gets a bigger tile), no gaps; a narrower screen is centred in its column;
        // columns are centred top to bottom against the tallest, and one within 15 % of it is stretched (its shape kept)
        // so the edges line up. The whole is scaled to fit the stage and centred.
        public static Area[] Desk(IList<Screen> s, Area stage)
        {
            var r = new Area[s.Count];
            if (s.Count == 0 || stage.Empty) return r;
            List<List<Screen>> cols = Columns(s);
            double tall = cols.Max(c => (double)c.Sum(q => q.H));
            var k = new double[cols.Count];            // each column's own stretch
            double width = 0;
            for (int i = 0; i < cols.Count; i++)
            {
                double h = cols[i].Sum(q => q.H);
                k[i] = h >= (1 - LineUp) * tall ? tall / h : 1;
                width += cols[i].Max(q => q.W) * k[i];
            }
            double f = Math.Min(stage.W / width, stage.H / tall);
            double x = stage.X + (stage.W - width * f) / 2, top = stage.Y + (stage.H - tall * f) / 2;
            for (int i = 0; i < cols.Count; i++)
            {
                double cw = cols[i].Max(q => q.W) * k[i] * f, ch = cols[i].Sum(q => q.H) * k[i] * f;
                double y = top + (tall * f - ch) / 2;
                foreach (Screen q in cols[i])
                {
                    double w = q.W * k[i] * f, h = q.H * k[i] * f;
                    r[s.IndexOf(q)] = new Area(x + (cw - w) / 2, y, w, h);
                    y += h;
                }
                x += cw;
            }
            return r;
        }

        // how much of the stage the pictures cover (0..1)
        public static double Coverage(IEnumerable<Area> a, Area stage) { return stage.Empty ? 0 : a.Sum(x => x.W * x.H) / (stage.W * stage.H); }

        // ---------------------------------------------------------------- "one", "one big, the others small"

        // which present screen a remembered name means: today's name, or an older one (name + size + place, or the
        // device name alone when only one screen has it). null: none of them.
        public static Screen Match(IList<Screen> s, string remembered)
        {
            if (string.IsNullOrEmpty(remembered) || s == null) return null;
            Screen m = s.FirstOrDefault(x => x.Id == remembered) ?? s.FirstOrDefault(x => x.Geo == remembered);
            if (m != null) return m;
            int bar = remembered.IndexOf('|');
            if (bar > 0)
            {
                string dev = remembered.Substring(0, bar);
                var same = s.Where(x => x.Device == dev).ToList();
                if (same.Count == 1) return same[0];
            }
            return null;
        }

        static bool Means(Screen x, string remembered) { return Match(new[] { x }, remembered) != null; }

        // remembered names turned into today's names (names of screens not here now are kept as they are)
        public static List<string> Adopt(IEnumerable<string> remembered, IList<Screen> s)
        {
            return (remembered ?? new string[0]).Where(r => !string.IsNullOrEmpty(r)).Select(r => { Screen m = Match(s, r); return m != null ? m.Id : r; }).Distinct().ToList();
        }

        public static void Adopt(MyLayout m, IList<Screen> s)
        {
            if (m == null || m.Places == null) return;
            foreach (Place p in m.Places) { Screen x = Match(s, p.Id); if (x != null) p.Id = x.Id; }
        }

        // FAIL CLOSED: a hidden screen that cannot be found, and a screen nobody knows: that one starts hidden
        // (it may be the hidden one under a new name). Never the other way round.
        // A screen without its own monitor path (known only by its DISPLAY number, which Windows may deal again) is a
        // stranger then too, whatever was seen before: a DISPLAY number proves nothing.
        public static List<Screen> Strangers(IList<string> hidden, IList<string> known, IList<Screen> s)
        {
            var none = new List<Screen>();
            if (hidden == null || !hidden.Any(h => Match(s, h) == null)) return none;
            var real = (known ?? new string[0]).Where(k => !IsDeviceName(k)).ToList();
            return s.Where(x => !hidden.Any(h => Means(x, h)) && (string.IsNullOrEmpty(x.Key) || !real.Any(k => Means(x, k)))).ToList();
        }

        // "\\.\DISPLAY5": a name Windows may give to another screen tomorrow; never kept as "seen before"
        public static bool IsDeviceName(string id) { return id != null && id.StartsWith(@"\\.\", StringComparison.Ordinal); }

        public static int Index(IList<Screen> s, string chosen)
        {
            Screen c = Match(s, chosen);
            if (c != null) return s.IndexOf(c);
            for (int i = 0; i < s.Count; i++) if (s[i].Main) return i;
            return s.Count > 0 ? 0 : -1;
        }

        // the screen shown alone: the chosen one, or (if it is hidden) the next one that is not, in number order
        public static Screen Alone(IList<Screen> s, string chosen, ICollection<string> hidden)
        {
            var vis = s.Where(x => hidden == null || !hidden.Contains(x.Id)).OrderBy(x => x.Number).ToList();
            if (vis.Count == 0) return null;
            int c = Index(s, chosen);
            Screen want = c >= 0 ? s[c] : null;
            if (want != null && vis.Contains(want)) return want;
            int n = want != null ? want.Number : 0;
            return vis.FirstOrDefault(x => x.Number > n) ?? vis[0];
        }

        // where every tile goes. A hidden screen takes no room (Shown = false), in every view; "my layout" keeps its place.
        public static List<Spot> Make(IList<Screen> s, Area stage, string view, string chosen, MyLayout mine, ICollection<string> hidden = null)
        {
            var spots = s.Select(x => new Spot { S = x, Shown = false }).ToList();
            var vis = s.Where(x => hidden == null || !hidden.Contains(x.Id)).ToList();
            if (vis.Count == 0 || stage.Empty) return spots;
            Func<Screen, Spot> at = x => spots[s.IndexOf(x)];
            if (view == Views.One || view == Views.Follow)
            {
                Screen one = Alone(s, chosen, hidden);
                at(one).Shown = true;
                at(one).A = Fit(one.Aspect, stage);
                return spots;
            }
            if (view == Views.Big)
            {
                Screen big = Alone(s, chosen, hidden);
                List<Spot> b = Big(vis, stage, vis.IndexOf(big));
                foreach (Spot p in b) { Spot t = at(p.S); t.A = p.A; t.Z = p.Z; t.Shown = true; }
                return spots;
            }
            if (view == Views.Mine && Fits(mine, s))
            {
                foreach (Spot p in Mine(s, stage, mine)) { Spot t = at(p.S); t.A = p.A; t.Z = p.Z; t.Shown = vis.Contains(p.S); }
                return spots;
            }
            Area[] a = Desk(vis, stage);
            for (int i = 0; i < vis.Count; i++) { Spot t = at(vis[i]); t.A = a[i]; t.Shown = true; }
            return spots;
        }

        // ---------------------------------------------------------------- "follow": the screen the pointer is on

        public const double FollowRest = 0.15;   // seconds the pointer must stay on another screen before the picture changes

        // one step of "follow". shown = the screen shown now; under = the screen the pointer is on; since = when the pointer
        // came to that screen. Returns the screen to show. A hidden screen is never shown: the picture stays where it was.
        public static string FollowStep(string shown, string under, double since, ICollection<string> hidden, out bool onHidden)
        {
            onHidden = under != null && hidden != null && hidden.Contains(under);
            if (under == null || under == shown || onHidden) return shown;
            return since >= FollowRest ? under : shown;
        }

        // ---------------------------------------------------------------- the preview in the control window

        // the picture's place in the preview (its shape kept, black beside it)
        public static Area PreviewFit(double pw, double ph, double picW, double picH) { return Fit(picW / picH, new Area(0, 0, pw, ph)); }

        // a point of the preview -> the same point of the stream's stage; false when it is in the black beside the picture
        public static bool ToStage(double px, double py, double pw, double ph, double picW, double picH, out double sx, out double sy)
        {
            Area f = PreviewFit(pw, ph, picW, picH);
            sx = sy = 0;
            if (f.Empty || !(px >= f.X && px <= f.Right && py >= f.Y && py <= f.Bottom)) return false;
            sx = (px - f.X) / f.W * picW;
            sy = (py - f.Y) / f.H * picH;
            return true;
        }

        public static List<Spot> Big(IList<Screen> s, Area stage, int c)
        {
            var spots = s.Select(x => new Spot { S = x }).ToList();
            if (s.Count == 1) { spots[0].A = Fit(s[0].Aspect, stage); return spots; }
            var others = Enumerable.Range(0, s.Count).Where(i => i != c).ToList();
            // A: a column of small ones on the right
            double colW = Math.Min(stage.W * 0.24, (stage.H - Gap * (others.Count - 1)) / others.Sum(i => 1 / s[i].Aspect));
            Area bigA = Fit(s[c].Aspect, new Area(stage.X, stage.Y, stage.W - colW - Gap, stage.H));
            // B: a row of small ones at the bottom
            double rowH = Math.Min(stage.H * 0.24, (stage.W - Gap * (others.Count - 1)) / others.Sum(i => s[i].Aspect));
            Area bigB = Fit(s[c].Aspect, new Area(stage.X, stage.Y, stage.W, stage.H - rowH - Gap));
            bool column = bigA.W * bigA.H >= bigB.W * bigB.H;
            if (column)
            {
                double total = others.Sum(i => colW / s[i].Aspect) + Gap * (others.Count - 1);
                double y = stage.Y + (stage.H - total) / 2, x;
                // the big one and the column side by side, the pair in the middle of the stage
                double pair = bigA.W + Gap + colW, shift = (stage.W - pair) / 2;
                spots[c].A = new Area(stage.X + shift, bigA.Y, bigA.W, bigA.H);
                x = stage.X + shift + bigA.W + Gap;
                foreach (int i in others) { double h = colW / s[i].Aspect; spots[i].A = new Area(x, y, colW, h); y += h + Gap; }
            }
            else
            {
                double total = others.Sum(i => rowH * s[i].Aspect) + Gap * (others.Count - 1);
                double pair = bigB.H + Gap + rowH, shift = (stage.H - pair) / 2;
                spots[c].A = new Area(bigB.X, stage.Y + shift, bigB.W, bigB.H);
                double x = stage.X + (stage.W - total) / 2, y = stage.Y + shift + bigB.H + Gap;
                foreach (int i in others) { double w = rowH * s[i].Aspect; spots[i].A = new Area(x, y, w, rowH); x += w + Gap; }
            }
            spots[c].Z = 1;
            return spots;
        }

        // ---------------------------------------------------------------- "my layout"

        // a remembered layout is used only when it holds exactly the screens there are now
        public static bool Fits(MyLayout m, IList<Screen> s)
        {
            if (m == null || m.Places == null || m.RefW <= 0 || m.RefH <= 0 || m.Places.Count != s.Count) return false;
            var ids = new HashSet<string>(s.Select(x => x.Id));
            return m.Places.All(p => p != null && p.Id != null && ids.Contains(p.Id) && p.W > 0) && m.Places.Select(p => p.Id).Distinct().Count() == s.Count;
        }

        // the stage the layout was made in, scaled (same shape) into today's stage
        public static void Frame(MyLayout m, Area stage, out double k, out double ox, out double oy)
        {
            k = Math.Min(stage.W / m.RefW, stage.H / m.RefH);
            ox = stage.X + (stage.W - m.RefW * k) / 2;
            oy = stage.Y + (stage.H - m.RefH * k) / 2;
        }

        public static List<Spot> Mine(IList<Screen> s, Area stage, MyLayout m)
        {
            double k, ox, oy;
            Frame(m, stage, out k, out ox, out oy);
            var spots = new List<Spot>();
            foreach (Screen x in s)
            {
                Place p = m.Places.First(q => q.Id == x.Id);
                var a = new Area(ox + p.X * k, oy + p.Y * k, p.W * k, p.W * k / x.Aspect);
                spots.Add(new Spot { S = x, A = Keep(a, x.Aspect, stage), Z = p.Z });
            }
            return spots;
        }

        // a layout made from what the stage shows now (the first time he arranges)
        public static MyLayout From(IList<Spot> spots, Area stage)
        {
            var m = new MyLayout { RefW = stage.W, RefH = stage.H };
            int z = 0;
            foreach (Spot p in spots.OrderBy(x => x.Z))
            {
                Area a = p.Shown && !p.A.Empty ? p.A : Fit(p.S.Aspect, new Area(stage.X, stage.Y, stage.W / 4, stage.H / 4));
                m.Places.Add(new Place { Id = p.S.Id, X = a.X - stage.X, Y = a.Y - stage.Y, W = a.W, Z = z++ });
            }
            return m;
        }

        // a tile moved or sized in the stage, written back into the layout's own units
        public static void Put(MyLayout m, string id, Area a, Area stage)
        {
            double k, ox, oy;
            Frame(m, stage, out k, out ox, out oy);
            Place p = m.Places.FirstOrDefault(q => q.Id == id);
            if (p == null || k <= 0) return;
            p.X = (a.X - ox) / k; p.Y = (a.Y - oy) / k; p.W = a.W / k;
        }

        public static void Order(MyLayout m, string id, bool front)
        {
            Place p = m.Places.FirstOrDefault(q => q.Id == id);
            if (p == null) return;
            var rest = m.Places.Where(q => q != p).OrderBy(q => q.Z).ToList();
            if (front) rest.Add(p); else rest.Insert(0, p);
            for (int i = 0; i < rest.Count; i++) rest[i].Z = i;
        }

        // a tile always inside the stage, with its own shape (made smaller only if it cannot fit)
        public static Area Keep(Area a, double aspect, Area stage)
        {
            double w = Math.Min(a.W, stage.W);
            double h = w / aspect;
            if (h > stage.H) { h = stage.H; w = h * aspect; }
            double x = Math.Min(Math.Max(a.X, stage.X), stage.Right - w), y = Math.Min(Math.Max(a.Y, stage.Y), stage.Bottom - h);
            return new Area(x, y, w, h);
        }

        // the nearest edge within Snap: how far to shift so that one of mine meets one of theirs
        static double Nearest(double[] mine, IEnumerable<double> theirs)
        {
            double best = double.MaxValue;
            foreach (double m in mine)
                foreach (double t in theirs)
                {
                    double d = t - m;
                    if (Math.Abs(d) <= Snap && Math.Abs(d) < Math.Abs(best)) best = d;
                }
            return best == double.MaxValue ? 0 : best;
        }

        // dragging a tile: it follows the pointer, sticks to the stage's edges and to the other tiles, never leaves the stage
        public static Area Move(Area start, double dx, double dy, IEnumerable<Area> others, Area stage, double aspect)
        {
            var a = new Area(start.X + dx, start.Y + dy, start.W, start.H);
            var o = others.ToList();
            var xs = new List<double> { stage.X, stage.Right };
            var ys = new List<double> { stage.Y, stage.Bottom };
            foreach (Area b in o)
            {
                bool rowsMeet = a.Y < b.Bottom + Snap && a.Bottom > b.Y - Snap;
                bool colsMeet = a.X < b.Right + Snap && a.Right > b.X - Snap;
                if (rowsMeet) { xs.Add(b.X); xs.Add(b.Right); }
                if (colsMeet) { ys.Add(b.Y); ys.Add(b.Bottom); }
            }
            a.X += Nearest(new[] { a.X, a.Right }, xs);
            a.Y += Nearest(new[] { a.Y, a.Bottom }, ys);
            return Keep(a, aspect, stage);
        }

        // which corner the pointer is on: 0 top left, 1 top right, 2 bottom right, 3 bottom left, -1 none
        public static int Corner(Area a, double px, double py)
        {
            if (!new Area(a.X - 4, a.Y - 4, a.W + 8, a.H + 8).Has(px, py)) return -1;
            double g = Math.Min(Grab, Math.Min(a.W, a.H) / 3);
            bool l = px < a.X + g, r = px > a.Right - g, t = py < a.Y + g, b = py > a.Bottom - g;
            if (t && l) return 0;
            if (t && r) return 1;
            if (b && r) return 2;
            if (b && l) return 3;
            return -1;
        }

        // pulling a corner: the opposite corner stays, the shape stays, the moving edges stick, the stage is the limit
        public static Area Resize(Area start, int corner, double dx, double dy, IEnumerable<Area> others, Area stage, double aspect)
        {
            bool right = corner == 1 || corner == 2, bottom = corner == 2 || corner == 3;
            double ax = right ? start.X : start.Right, ay = bottom ? start.Y : start.Bottom;      // the corner that stays
            // the pull that changes the size most wins (sideways or up/down), so a corner can make it smaller too
            double byX = start.W + (right ? dx : -dx), byY = (start.H + (bottom ? dy : -dy)) * aspect;
            double w = Math.Abs(byX - start.W) >= Math.Abs(byY - start.W) ? byX : byY;
            // the room there is from the corner that stays
            double roomW = right ? stage.Right - ax : ax - stage.X, roomH = bottom ? stage.Bottom - ay : ay - stage.Y;
            double maxW = Math.Min(roomW, roomH * aspect);
            w = Math.Max(Math.Min(MinW, maxW), Math.Min(w, maxW));
            // stick the moving edges to nearby edges
            var o = others.ToList();
            var xs = new List<double> { stage.X, stage.Right };
            var ys = new List<double> { stage.Y, stage.Bottom };
            foreach (Area b in o) { xs.Add(b.X); xs.Add(b.Right); ys.Add(b.Y); ys.Add(b.Bottom); }
            double edgeX = right ? ax + w : ax - w, edgeY = bottom ? ay + w / aspect : ay - w / aspect;
            double sx = Nearest(new[] { edgeX }, xs), sy = Nearest(new[] { edgeY }, ys);
            double wx = Math.Abs(sx) > 0 ? w + (right ? sx : -sx) : double.NaN;
            double wy = Math.Abs(sy) > 0 ? w + (bottom ? sy : -sy) * aspect : double.NaN;
            double pick = double.NaN;
            if (!double.IsNaN(wx) && (double.IsNaN(wy) || Math.Abs(sx) <= Math.Abs(sy))) pick = wx;
            else if (!double.IsNaN(wy)) pick = wy;
            if (!double.IsNaN(pick) && pick >= Math.Min(MinW, maxW) - 0.01 && pick <= maxW + 0.01) w = pick;
            double h = w / aspect;
            return new Area(right ? ax : ax - w, bottom ? ay : ay - h, w, h);
        }

        // ---------------------------------------------------------------- the picture behind each tile

        // the mip level whose size is just above the tile (0 = the full picture)
        public static int Level(int fw, int fh, int tw, int th)
        {
            int k = 0;
            while (k < 12 && Math.Max(1, fw >> (k + 1)) >= tw && Math.Max(1, fh >> (k + 1)) >= th && (fw >> (k + 1)) > 0 && (fh >> (k + 1)) > 0) k++;
            return k;
        }

        public static int Levels(int fw, int fh)
        {
            int n = 1, m = Math.Max(fw, fh);
            while (m > 1) { m >>= 1; n++; }
            return n;
        }

        // Caster's own window over a screen: the part of that screen's picture to cover (in the picture's pixels)
        public static bool Cover(int winL, int winT, int winR, int winB, Screen s, int fw, int fh, out int x, out int y, out int w, out int h)
        {
            x = y = w = h = 0;
            int l = Math.Max(winL, s.X), t = Math.Max(winT, s.Y), r = Math.Min(winR, s.X + s.W), b = Math.Min(winB, s.Y + s.H);
            if (r <= l || b <= t || s.W <= 0 || s.H <= 0) return false;
            double kx = fw / (double)s.W, ky = fh / (double)s.H;
            x = (int)Math.Floor((l - s.X) * kx); y = (int)Math.Floor((t - s.Y) * ky);
            w = Math.Min(fw - x, (int)Math.Ceiling((r - s.X) * kx) - x); h = Math.Min(fh - y, (int)Math.Ceiling((b - s.Y) * ky) - y);
            return w > 0 && h > 0;
        }
    }
}
