using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Sizer
{
    // The map: every sub-folder of the current folder is a block, as big as what it holds. Two levels deep.
    // Amber = ordinary, green = looks like it can go, red outline = be careful. Click a block to go in, right click for the menu.
    public sealed class TreemapView : FrameworkElement
    {
        sealed class Item { public Node N; public string Label; public long Size; }
        sealed class Box { public Rect R; public Node N; public string Label; public long Size; public int Depth; public bool Go, Warn; }

        Node current;
        readonly List<Box> boxes = new List<Box>();
        Box hot;
        static readonly Typeface Face = new Typeface(new FontFamily("Cascadia Mono, Cascadia Code, Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        static readonly Brush Back = Frozen(Color.FromRgb(0x06, 0x05, 0x03));
        static readonly Brush TextDark = Frozen(Color.FromRgb(0x14, 0x0F, 0x02));
        static readonly Brush TextLight = Frozen(Color.FromRgb(0xFF, 0xF3, 0xD0));
        static readonly Pen HotPen = FrozenPen(Color.FromRgb(0xFF, 0xF7, 0xE0), 2);
        static readonly Pen WarnPen = FrozenPen(Color.FromRgb(0xFF, 0x6B, 0x5E), 1.5);

        public event Action<Node> Picked;          // left click on a folder block
        public event Action<string> Hover;         // text for the status line

        static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        static Pen FrozenPen(Color c, double w) { var p = new Pen(Frozen(c), w); p.Freeze(); return p; }

        public void Show(Node n)
        {
            current = n;
            hot = null;
            InvalidateVisual();
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            InvalidateVisual();
        }

        static List<Item> ItemsOf(Node n, int max)
        {
            var list = new List<Item>();
            if (n.Children != null)
                foreach (Node c in n.Children)
                    if (c.TotalSize > 0) list.Add(new Item { N = c, Label = c.Name, Size = c.TotalSize });
            if (n.OwnSize > 0) list.Add(new Item { N = null, Label = Lang.T("(files here)"), Size = n.OwnSize });
            list.Sort((a, b) => b.Size.CompareTo(a.Size));
            if (list.Count > max)
            {
                long rest = 0;
                for (int i = max; i < list.Count; i++) rest += list[i].Size;
                int more = list.Count - max;
                list.RemoveRange(max, more);
                list.Add(new Item { N = null, Label = Lang.F("({0} smaller)", Lang.Count(more)), Size = rest });
            }
            return list;
        }

        // The classic "squarified" layout: rows of blocks that stay as close to squares as possible.
        static void Squarify(List<Item> items, Rect r, int depth, bool parentGo, List<Box> output)
        {
            double total = 0;
            foreach (Item it in items) total += it.Size;
            if (total <= 0 || r.Width < 2 || r.Height < 2) return;
            double scale = r.Width * r.Height / total;
            int i = 0;
            while (i < items.Count && r.Width >= 1 && r.Height >= 1)
            {
                double side = Math.Min(r.Width, r.Height);
                double sum = 0, min = double.MaxValue, max = 0, worst = double.MaxValue;
                int j = i;
                while (j < items.Count)
                {
                    double a = items[j].Size * scale;
                    double nsum = sum + a, nmin = Math.Min(min, a), nmax = Math.Max(max, a);
                    double w = Math.Max(side * side * nmax / (nsum * nsum), nsum * nsum / (side * side * Math.Max(nmin, 1e-9)));
                    if (j > i && w > worst) break;
                    sum = nsum; min = nmin; max = nmax; worst = w; j++;
                }
                double thick = sum / side;
                bool tall = r.Width >= r.Height;          // the row is a column on the left, else a strip on top
                double pos = tall ? r.Y : r.X;
                for (int k = i; k < j; k++)
                {
                    double len = items[k].Size * scale / thick;
                    Rect b = tall ? new Rect(r.X, pos, thick, len) : new Rect(pos, r.Y, len, thick);
                    pos += len;
                    Item it = items[k];
                    bool go = parentGo || (it.N != null && Kinds.CanGo(it.N.Kind) && !it.N.Unsure);
                    bool warn = it.N != null && Kinds.CanGo(it.N.Kind) && (it.N.Unsure || (it.N.HasRepo && it.N.Kind != Kind.Bin));
                    output.Add(new Box { R = b, N = it.N, Label = it.Label, Size = it.Size, Depth = depth, Go = go, Warn = warn });
                }
                r = tall ? new Rect(r.X + thick, r.Y, Math.Max(0, r.Width - thick), r.Height) : new Rect(r.X, r.Y + thick, r.Width, Math.Max(0, r.Height - thick));
                i = j;
            }
        }

        void Layout()
        {
            boxes.Clear();
            if (current == null || ActualWidth < 8 || ActualHeight < 8) return;
            var top = new List<Box>();
            Squarify(ItemsOf(current, 250), new Rect(0, 0, ActualWidth, ActualHeight), 0, false, top);
            foreach (Box b in top)
            {
                boxes.Add(b);
                // inside a big enough folder block: its own sub-folders, under a one-line title
                if (b.N == null || b.R.Width < 46 || b.R.Height < 40) continue;
                var inner = new Rect(b.R.X + 3, b.R.Y + 17, b.R.Width - 6, b.R.Height - 20);
                if (inner.Width < 12 || inner.Height < 12) continue;
                Squarify(ItemsOf(b.N, 60), inner, 1, b.Go, boxes);
            }
        }

        static Brush Fill(Box b, int index)
        {
            // a few shades so that neighbours differ; deeper blocks are lighter
            double t = ((index * 37) % 5) / 4.0;
            double aR, aG, aB, gR, gG, gB;
            if (b.Depth == 0) { aR = 62 + 22 * t; aG = 46 + 16 * t; aB = 14 + 6 * t; gR = 14 + 8 * t; gG = 70 + 30 * t; gB = 42 + 18 * t; }
            else { aR = 150 + 80 * t; aG = 112 + 62 * t; aB = 34 + 30 * t; gR = 30 + 25 * t; gG = 150 + 70 * t; gB = 88 + 40 * t; }
            // from amber to green by how much of the folder looks like it can go
            double f = b.Go ? 1 : b.N != null && b.N.TotalSize > 0 ? (double)b.N.GoSize / b.N.TotalSize : 0;
            if (f < 0.03) f = 0;
            return Frozen(Color.FromRgb((byte)(aR + (gR - aR) * f), (byte)(aG + (gG - aG) * f), (byte)(aB + (gB - aB) * f)));
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Back, null, new Rect(0, 0, ActualWidth, ActualHeight));
            Layout();
            double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            for (int i = 0; i < boxes.Count; i++)
            {
                Box b = boxes[i];
                if (b.R.Width < 1.5 || b.R.Height < 1.5) continue;
                var r = new Rect(b.R.X + 0.5, b.R.Y + 0.5, Math.Max(0.5, b.R.Width - 1), Math.Max(0.5, b.R.Height - 1));
                dc.DrawRectangle(Fill(b, i), b.Warn ? WarnPen : null, r);
                bool title = b.Depth == 0;
                if (r.Width < 44 || r.Height < 15) continue;
                if (!title && r.Height < 26) continue;
                string text = title || r.Height < 30 ? b.Label + "  " + Fmt.Size(b.Size) : b.Label;
                var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 11, title ? TextLight : TextDark, dip);
                ft.MaxTextWidth = Math.Max(1, r.Width - 6);
                ft.MaxLineCount = 1;
                ft.Trimming = TextTrimming.CharacterEllipsis;
                dc.PushClip(new RectangleGeometry(r));
                dc.DrawText(ft, new Point(r.X + 4, r.Y + 2));
                if (!title && r.Height >= 30)
                {
                    var size = new FormattedText(Fmt.Size(b.Size), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 10, TextDark, dip);
                    size.MaxTextWidth = Math.Max(1, r.Width - 6);
                    size.MaxLineCount = 1;
                    dc.DrawText(size, new Point(r.X + 4, r.Y + 15));
                }
                dc.Pop();
            }
            if (hot != null) dc.DrawRectangle(null, HotPen, new Rect(hot.R.X + 1, hot.R.Y + 1, Math.Max(1, hot.R.Width - 2), Math.Max(1, hot.R.Height - 2)));
        }

        Box Find(Point p)
        {
            Box best = null;
            foreach (Box b in boxes) if (b.R.Contains(p) && (best == null || b.Depth >= best.Depth)) best = b;
            return best;
        }

        // the top-level block under a point (inner blocks belong to it)
        Box FindTop(Point p)
        {
            foreach (Box b in boxes) if (b.Depth == 0 && b.R.Contains(p)) return b;
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Point p = e.GetPosition(this);
            Box b = Find(p);
            if (b == hot) return;
            hot = b;
            InvalidateVisual();
            if (Hover == null) return;
            if (b == null) { Hover(""); return; }
            Box top = FindTop(p);
            string where = top != null && top != b && top.N != null ? top.Label + "\\" + b.Label : b.Label;
            string kind = b.N != null && Kinds.CanGo(b.N.Kind) ? "   [" + Kinds.Tag(b.N.Kind) + (b.N.Unsure ? "?" : "") + "]" : "";
            Hover(where + "   " + Fmt.Size(b.Size) + (b.N != null ? "   " + Fmt.Files(b.N.TotalFiles) : "") + kind);
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (hot != null) { hot = null; InvalidateVisual(); }
            if (Hover != null) Hover("");
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            Box b = FindTop(e.GetPosition(this));
            if (b != null && b.N != null && Picked != null) Picked(b.N);
        }

        // the folder of the top-level block under this point (null on "files here" and on empty space)
        public Node NodeAt(Point p)
        {
            Box b = FindTop(p);
            return b != null ? b.N : null;
        }
    }
}
