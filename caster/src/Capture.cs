using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Caster
{
    // What the window asks for one tile (all sizes in physical pixels)
    internal sealed class TileWish
    {
        public IntPtr Hwnd;
        public int W, H;
        public bool Hidden;
        public string Label = "";           // "1 · main": drawn in the top left corner while the bars are shown
        public string HiddenText = "";      // on a hidden screen's dark tile
        public int Outline;                 // 0 none, 1 a thin quiet frame, 2 the bright frame of the chosen screen (drawn inside the tile)
        public int Seq;                     // the window's count of wishes: TileReady says which one has been drawn
    }

    // A picture of a few words, drawn by the window (WPF) and handed to the picture thread
    internal sealed class Words { public string Key; public byte[] Bgra; public int W, H; }

    // What the window can read about one screen (copied out of the picture thread)
    internal sealed class FeedState
    {
        public string Id;
        public long Frames, Shown;          // pictures Windows gave, pictures put on the tile
        public int Fw, Fh;                  // size of the pictures
        public int Bw, Bh, Level;           // size of the tile's own picture, and which smaller copy it uses (0 = full)
        public bool Broken, Started, Mips, Hidden, Hooked;     // Hooked = Windows' "closed" event is listened to
        public int Starts, ClosedSeen;                         // captures started; closes Windows told us about
        public long Copied;                                    // pictures copied and kept
        public long ShownAt;                                   // Stopwatch time of the last picture put on its tile
        public long WishAt, FirstShownAt;
        public double ShowMs;
        public bool Pulse, HasSwap, WaitScreens;
        public IntPtr Hwnd;
        public long Interval;
        public int ReadySeq, Renewals;
        public string LastBreak = "";
        public double FirstFrameMs;                            // the first picture of the newest capture came after ... ms (-1: not yet)
        public string Problem = "";
    }

    // ONE screen: its capture by Windows.Graphics.Capture, the last picture it gave, and its tile's swap chain.
    // Lives on the picture thread only.
    internal sealed class Feed
    {
        public Screen S;
        public IntPtr Item, Pool, Session;
        public SizeInt32 PoolSize;
        public IntPtr Last, LastView;           // the newest picture (with its smaller copies when Mips)
        public int Lw, Lh;
        public bool Mips, MipsFailed, MipsStale;
        public IntPtr Swap, Hwnd;
        public int Sw, Sh;
        public TileWish Wish;
        public bool Dirty = true, Broken, Started, Pulse, PulseOn;
        public long Frames, Shown;
        public DateTime StartedAt, RetryAt;
        public int Fails;
        public string Problem = "";
        public int Level;
        public bool Hidden, Unseen = true, Restart;
        public ItemClosed Closed;           // Windows' "closed" event (a screen gone, a card reset): the capture is made again
        public IntPtr ClosedPtr;
        public long ClosedToken;
        public int Starts, ClosedSeen;
        public long Copied;
        public long ShownAt;                // Stopwatch time of the last picture put on its tile
        public string LastBreak = "";       // why it broke last (tests)
        public int StillDrawing;            // presents in a row that found the window still busy
        public int ReadySeq;                // the last wish whose picture went onto the tile
        public int Renewals;                // windows renewed for this screen (they back off)
        public DateTime RenewNotBefore;
        public bool WaitScreens;            // its monitor handle no longer leads to this screen: wait for the screens to be read again
        public DateTime NextPathCheck;
        public IntPtr Session5;             // to change how often Windows hands over a picture
        public long Interval;               // the current one (100 ns)
        public long WishAt;                 // Stopwatch time the picture thread took the tile's last wish
        public long FirstShownAt;           // ... and when the first picture after that wish went on the tile
        public double ShowMs;               // how long putting the last picture on the tile took
        public double FirstFrameMs = -1;    // how long Windows took for the first picture of this capture
    }

    // The picture thread: one Direct3D 11 device, one capture per screen, about 60 pictures a second at most.
    // Everything Direct3D happens here. The window talks to it only through Post (a queue) and reads a copy of its state.
    internal sealed class Engine : IDisposable
    {
        public const double Tick = 1000.0 / 60;
        const int Dark = 1024, AccentSize = 128;

        readonly ConcurrentQueue<Action> todo = new ConcurrentQueue<Action>();
        readonly List<Feed> feeds = new List<Feed>();
        readonly Dictionary<string, IntPtr> words = new Dictionary<string, IntPtr>();
        readonly Dictionary<string, Words> wordSizes = new Dictionary<string, Words>();
        readonly HashSet<string> asked = new HashSet<string>();
        Thread thread;
        volatile bool stop;
        Gpu gpu;
        IntPtr itemFactory, poolFactory, dark, accent, pulseB, faint;
        IntPtr timer;
        DateTime gpuRetry;
        int gpuFails;

        public volatile string GpuProblem = "";
        public volatile int Resets;
        volatile Native.Rect32[] cover = new Native.Rect32[0];
        volatile FeedState[] state = new FeedState[0];
        public long Ticks;

        public FeedState[] State { get { return state; } }
        public volatile float MaxStepMsF;
        public double MaxStepMs { get { return MaxStepMsF; } set { MaxStepMsF = (float)value; } }       // the longest turn of the picture thread
        public void ResetStep() { MaxStepMsF = 0; }

        public void Start()
        {
            if (thread != null) return;
            stop = false;
            thread = new Thread(Run) { IsBackground = true, Name = "caster pictures", Priority = ThreadPriority.AboveNormal };      // a live picture: not behind everything else
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }

        public void Post(Action a) { todo.Enqueue(a); }

        // ---- what the window asks (safe from any thread)

        // Headless (the self-test): every picture is kept, there are no tiles
        public bool Headless;

        // the screens there are, and which are hidden (a hidden screen is not captured at all)
        public void SetScreens(IList<Screen> screens, IEnumerable<string> hidden = null)
        {
            var copy = screens.ToList();
            var hide = new HashSet<string>(hidden ?? new string[0]);
            Post(() =>
            {
                foreach (Feed f in feeds.Where(f => !copy.Any(s => s.Id == f.S.Id)).ToList()) { Drop(f, false); Spend(f); feeds.Remove(f); }
                foreach (Screen s in copy)
                {
                    Feed f = feeds.FirstOrDefault(x => x.S.Id == s.Id);
                    if (f == null) { feeds.Add(new Feed { S = s, Hidden = hide.Contains(s.Id), Pulse = pulseOn && (pulseId == null || pulseId == s.Id) }); continue; }
                    // the same screen with another size, place or monitor handle: its capture is made again
                    if (f.S.Geo != s.Geo || f.S.Handle != s.Handle) { Drop(f, false); f.Broken = false; f.Fails = 0; }
                    f.S = s;
                    f.WaitScreens = false;
                    if (hide.Contains(s.Id) && !f.Hidden) HideNow(f);
                    f.Hidden = hide.Contains(s.Id);
                    f.Dirty = true;
                }
                Publish();
            });
        }

        public void SetHidden(string id, bool hidden)
        {
            Post(() =>
            {
                Feed f = feeds.FirstOrDefault(x => x.S.Id == id);
                if (f == null) return;
                if (hidden && !f.Hidden) HideNow(f);
                f.Hidden = hidden;
                f.Dirty = true;
            });
        }

        // tests: what Windows does when it closes a capture item by itself (calls the handler through its COM pointer)
        public void FireClosed(string id)
        {
            Post(() =>
            {
                Feed f = feeds.FirstOrDefault(x => x.S.Id == id);
                if (f != null && f.ClosedPtr != IntPtr.Zero) Com.Fn<D.Invoke2>(f.ClosedPtr, 3)(f.ClosedPtr, f.Item, IntPtr.Zero);
            });
        }

        public void SetTile(string id, TileWish w)
        {
            Post(() =>
            {
                Feed f = feeds.FirstOrDefault(x => x.S.Id == id);
                if (f == null) return;
                if (w.Hwnd != IntPtr.Zero && spent.Contains(w.Hwnd)) return;     // a wish for a window already given back (posted before the new one came)
                if (w.Hidden && !f.Hidden) { HideNow(f); return; }
                if (f.Hwnd != w.Hwnd) DropSwap(f);
                f.Hwnd = w.Hwnd;
                f.Wish = w;
                f.WishAt = Stopwatch.GetTimestamp();
                f.Hidden = w.Hidden;
                // hidden: the last picture of that screen is let go at once (not only when it next changes)
                if (w.Hidden && f.Last != IntPtr.Zero) { Com.Release(ref f.LastView); Com.Release(ref f.Last); f.Lw = f.Lh = 0; }
                f.Dirty = true;
            });
        }

        // the window gives a tile's child window back: the swap chain goes first (call before the window is destroyed)
        public Task Release(string id)
        {
            var done = new TaskCompletionSource<bool>();
            Post(() =>
            {
                Feed f = feeds.FirstOrDefault(x => x.S.Id == id);
                if (f != null) { DropSwap(f); f.Hwnd = IntPtr.Zero; f.Wish = null; }
                done.TrySetResult(true);
            });
            return done.Task;
        }

        // Caster's own window on the desk (physical pixels): that part of a screen's picture is covered with dark
        public void SetCover(Native.Rect32[] rects)
        {
            cover = rects ?? new Native.Rect32[0];
            Post(() => { foreach (Feed f in feeds) f.Dirty = true; });
        }

        public void Refresh() { Post(() => { foreach (Feed f in feeds) f.Dirty = true; }); }

        // tests: a screen "goes away" (its capture is closed under it)
        public void SimulateGone(string id)
        {
            Post(() =>
            {
                Feed f = feeds.FirstOrDefault(x => x.S.Id == id);
                if (f == null || f.Pool == IntPtr.Zero) return;
                Close(f.Session);
                Close(f.Pool);
            });
        }

        // tests: a tile that changes its colour every picture (to see that a window capture of Caster gets new pictures)
        // tests only: test colours instead of the screens' pictures. Remembered, so that a screen whose capture is made
        // anew while the test colours are on (shown again, a changed handle) gets them too, never its real picture.
        bool pulseOn;
        string pulseId;
        public void SetPulse(string id, bool on) { Post(() => { pulseOn = on; pulseId = id; foreach (Feed f in feeds) f.Pulse = on && (id == null || f.S.Id == id); }); }

        // what a lost graphics card does: everything is made again
        public void RebuildAll() { Post(() => Reset("asked")); }

        // a few pixels of a screen's newest picture, in memory only (tests)
        public Task<byte[]> Sample(string id)
        {
            var t = new TaskCompletionSource<byte[]>();
            Post(() =>
            {
                Feed f = feeds.FirstOrDefault(x => x.S.Id == id);
                try { t.TrySetResult(f == null || f.Last == IntPtr.Zero ? null : gpu.Sample(f.Last, f.Lw, f.Lh, 8)); }
                catch { t.TrySetResult(null); }
            });
            return t.Task;
        }

        public void Dispose()
        {
            stop = true;
            Thread t = thread;
            if (t != null && t != Thread.CurrentThread) t.Join(5000);
            thread = null;
        }

        // ------------------------------------------------------------------------------------------------ the thread

        void Run()
        {
            Com.Mta();
            timer = Native.NewTimer();
            var clock = Stopwatch.StartNew();
            double next = clock.Elapsed.TotalMilliseconds;
            try
            {
                while (!stop)
                {
                    Action a;
                    int n = 0;
                    while (n++ < 200 && todo.TryDequeue(out a)) { try { a(); } catch (Exception ex) { Note(ex); } }
                    long stepFrom = Stopwatch.GetTimestamp();
                    try { Step(); }
                    catch (Exception ex) { Note(ex); }
                    double stepMs = (Stopwatch.GetTimestamp() - stepFrom) * 1000.0 / Stopwatch.Frequency;
                    if (stepMs > MaxStepMs) MaxStepMs = stepMs;
                    Ticks++;
                    Publish();
                    next += Tick;
                    double now = clock.Elapsed.TotalMilliseconds;
                    if (next < now - 2 * Tick) next = now;       // fell behind (the PC was busy): do not run to catch up
                    Native.Wait(timer, next - now);
                }
            }
            finally
            {
                Action a;
                while (todo.TryDequeue(out a)) { try { a(); } catch { } }
                foreach (Feed f in feeds) Drop(f, true);
                feeds.Clear();
                DropGpu();
                if (timer != IntPtr.Zero) Native.CloseHandle(timer);
                timer = IntPtr.Zero;
                Publish();
            }
        }

        void Note(Exception ex)
        {
            var cf = ex as ComFail;
            if (cf != null && IsLost(cf.Hr)) Reset("lost");
        }

        static bool IsLost(int hr) { return hr == unchecked((int)0x887A0005) || hr == unchecked((int)0x887A0007) || hr == unchecked((int)0x887A0020); }

        void Step()
        {
            if (gpu == null)
            {
                if (DateTime.UtcNow < gpuRetry) return;
                try
                {
                    gpu = Gpu.Make();
                    itemFactory = Com.Factory("Windows.Graphics.Capture.GraphicsCaptureItem", Iid.ItemInterop);
                    poolFactory = Com.Factory("Windows.Graphics.Capture.Direct3D11CaptureFramePool", Iid.PoolStatics2);
                    dark = gpu.Solid(Dark, Dark, 0x12, 0x0D, 0x0A);
                    accent = gpu.Solid(AccentSize, AccentSize, 0xFF, 0xA8, 0x6B);
                    faint = gpu.Solid(AccentSize, AccentSize, 0x6A, 0x56, 0x47);
                    pulseB = gpu.Solid(AccentSize, AccentSize, 0x3C, 0xC8, 0xFF);
                    GpuProblem = "";
                    gpuFails = 0;
                }
                catch (Exception ex)
                {
                    DropGpu();
                    gpuFails++;
                    gpuRetry = DateTime.UtcNow.AddSeconds(Math.Min(10, 1 + gpuFails));
                    GpuProblem = ex is DllNotFoundException || ex is EntryPointNotFoundException ? Lang.T("this Windows cannot capture screens") : Lang.T("the graphics card gives no picture");
                    return;
                }
            }
            if (gpu.Removed() != 0) { Reset("lost"); return; }
            foreach (Feed f in feeds)
            {
                try { Pump(f); }
                catch (ComFail ex) when (IsLost(ex.Hr)) { Reset("lost"); return; }
                catch (Exception ex) { Break(f, ex.Message); }
            }
        }

        void Reset(string why)
        {
            foreach (Feed f in feeds) { Drop(f, false); Spend(f); f.Broken = false; f.Fails = 0; f.Dirty = true; }
            DropGpu();
            Resets++;
            gpuRetry = DateTime.UtcNow.AddMilliseconds(why == "asked" ? 0 : 500);
            if (why != "asked") GpuProblem = Lang.T("the graphics card was reset: starting again");
        }

        void DropGpu()
        {
            foreach (string k in words.Keys.ToList()) { IntPtr t = words[k]; Com.Release(ref t); }
            words.Clear(); wordSizes.Clear(); asked.Clear();
            Com.Release(ref dark); Com.Release(ref accent); Com.Release(ref pulseB); Com.Release(ref faint);
            Com.Release(ref itemFactory); Com.Release(ref poolFactory);
            if (gpu != null) { gpu.Dispose(); gpu = null; }
        }

        void Break(Feed f, string why)
        {
            Drop(f, false);
            f.Broken = true;
            f.Fails++;
            f.RetryAt = DateTime.UtcNow.AddMilliseconds(Math.Min(5000, 500 * f.Fails));
            // shown in the bottom line: in English the engine's own words, as always; in another language a plain sentence
            // first, the engine's (English) words in brackets
            f.Problem = Lang.IsEnglish ? why : Lang.F("screen {0} gives no picture ({1})", f.S.Number, why);
            f.LastBreak = why;
            f.Dirty = true;
        }

        // ---- one screen's capture

        // How often Windows may hand over a picture: every 8 ms while the screen is on a tile (smooth, and it never beats
        // against our 60 a second), every 66 ms while it is not shown (its newest picture is still kept, so a switch shows it
        // at once; a still screen keeps its one picture).
        public const long ShownInterval = 80000, UnseenInterval = 660000;

        void Pace(Feed f)
        {
            if (f.Session5 == IntPtr.Zero) return;
            bool seen = Headless || (f.Wish != null && f.Hwnd != IntPtr.Zero && f.Wish.W > 0 && f.Wish.H > 0);
            long want = seen ? ShownInterval : UnseenInterval;
            if (f.Interval == want) return;
            try { if (Com.Fn<D.Long>(f.Session5, 7)(f.Session5, want) >= 0) f.Interval = want; } catch { f.Interval = want; }
        }

        // false: the monitor handle no longer leads to this screen (Windows dealt the handles again): nothing is captured
        // until the screens are read again (SetScreens), so another screen (maybe a hidden one) is never captured by mistake
        bool HandleIsMine(Feed f)
        {
            if (string.IsNullOrEmpty(f.S.Key) || f.S.Handle == IntPtr.Zero) return true;
            return Native.PathOfMonitor(f.S.Handle) == f.S.Key;
        }

        void Begin(Feed f)
        {
            Guid iid = Iid.Item;
            Com.Check(Com.Fn<D.PtrGuidOut>(itemFactory, 4)(itemFactory, f.S.Handle, ref iid, out f.Item), "capturing screen " + f.S.Number);  // CreateForMonitor
            SizeInt32 size;
            Com.Check(Com.Fn<D.Size>(f.Item, 7)(f.Item, out size), "the size of screen " + f.S.Number);                                     // get_Size
            if (size.Width <= 0 || size.Height <= 0) size = new SizeInt32 { Width = Math.Max(1, f.S.W), Height = Math.Max(1, f.S.H) };
            Com.Check(Com.Fn<D.PoolMake>(poolFactory, 6)(poolFactory, gpu.Rt, Gpu.Bgra, 2, size, out f.Pool), "a picture pool");              // CreateFreeThreaded
            f.PoolSize = size;
            Com.Check(Com.Fn<D.PtrOut>(f.Pool, 10)(f.Pool, f.Item, out f.Session), "a capture session");                                    // CreateCaptureSession
            IntPtr s3 = Com.QI(f.Session, Iid.Session3);
            if (s3 != IntPtr.Zero) { try { Com.Fn<D.Byte>(s3, 7)(s3, 0); } catch { } Com.Release(ref s3); }                                  // put_IsBorderRequired(false): no yellow frame
            f.Session5 = Com.QI(f.Session, Iid.Session5);
            Pace(f);
            // Windows' own "closed" event of the item (add_Closed, slot 8): a screen gone, its card reset, a re-plug
            try
            {
                f.Closed = new ItemClosed();
                f.ClosedPtr = System.Runtime.InteropServices.Marshal.GetComInterfaceForObject(f.Closed, typeof(IItemClosed));
                if (Com.Fn<D.AddEvent>(f.Item, 8)(f.Item, f.ClosedPtr, out f.ClosedToken) < 0) { Com.Release(ref f.ClosedPtr); f.Closed = null; f.ClosedToken = 0; }
            }
            catch { Com.Release(ref f.ClosedPtr); f.Closed = null; }
            Com.Check(Com.Fn<D.Hr>(f.Session, 6)(f.Session), "starting the capture of screen " + f.S.Number);                              // StartCapture
            f.Starts++;
            f.FirstFrameMs = -1;
            f.Started = true;
            f.StartedAt = DateTime.UtcNow;
            f.Broken = false;
            f.Problem = "";
        }

        static void Close(IntPtr obj)
        {
            if (obj == IntPtr.Zero) return;
            IntPtr c = Com.QI(obj, Iid.Closable);
            if (c == IntPtr.Zero) return;
            try { Com.Fn<D.Hr>(c, 6)(c); } catch { }
            Com.Release(ref c);
        }

        // A child window whose swap chain had to go is never given a second one: a new flip-model swap chain on the same
        // window was seen to present nothing (every present "still drawing"), so the old picture stayed on it. The window
        // goes back to the control window, which destroys it and gives the tile a new one (WindowSpent).
        public Action<string, IntPtr> WindowSpent;

        readonly HashSet<IntPtr> spent = new HashSet<IntPtr>();
        public Action<string, IntPtr, int> TileReady;     // (screen, window, wish): the picture for that wish is on the window: it may be shown

        // hidden: the old picture is gone at once: no kept picture, and the window that showed it is given back (never shown again)
        void HideNow(Feed f)
        {
            f.Hidden = true;
            if (f.Started || f.Last != IntPtr.Zero) Drop(f, false);
            Spend(f);
        }

        // tests: a window given back by hand (to see that a late wish for it is refused)
        public Task<IntPtr> SpendForTest(string id)
        {
            var t = new TaskCompletionSource<IntPtr>();
            Post(() => { Feed f = feeds.FirstOrDefault(x => x.S.Id == id); IntPtr h = f != null ? f.Hwnd : IntPtr.Zero; if (f != null) Spend(f); t.TrySetResult(h); });
            return t.Task;
        }

        void Spend(Feed f)
        {
            IntPtr h = f.Hwnd;
            if (h != IntPtr.Zero) spent.Add(h);
            Com.Release(ref f.Swap);
            f.Sw = f.Sh = 0;
            f.StillDrawing = 0;
            f.Hwnd = IntPtr.Zero;
            f.Wish = null;
            f.Dirty = true;
            if (gpu != null) gpu.Flush();
            if (h != IntPtr.Zero && WindowSpent != null) WindowSpent(f.S.Id, h);
        }

        void DropSwap(Feed f)
        {
            Com.Release(ref f.Swap);
            f.Sw = f.Sh = 0;
            f.Dirty = true;
        }

        void Drop(Feed f, bool withTile)
        {
            if (f.Item != IntPtr.Zero && f.ClosedToken != 0) { try { Com.Fn<D.Long>(f.Item, 9)(f.Item, f.ClosedToken); } catch { } }    // remove_Closed
            f.ClosedToken = 0;
            Com.Release(ref f.ClosedPtr);
            f.Closed = null;
            Close(f.Session); Close(f.Pool);
            Com.Release(ref f.Session5); f.Interval = 0;
            Com.Release(ref f.Session); Com.Release(ref f.Pool); Com.Release(ref f.Item);
            Com.Release(ref f.LastView); Com.Release(ref f.Last);
            f.Lw = f.Lh = 0;
            f.Mips = false;
            f.Started = false;
            if (withTile) DropSwap(f);
        }

        // the newest picture of this screen (the older ones are given back at once)
        IntPtr Newest(Feed f)
        {
            IntPtr newest = IntPtr.Zero;
            for (int i = 0; i < 16; i++)
            {
                IntPtr fr;
                int hr = Com.Fn<D.Out>(f.Pool, 7)(f.Pool, out fr);                 // TryGetNextFrame
                if (hr < 0) { if (newest != IntPtr.Zero) { Close(newest); Com.Release(ref newest); } throw new ComFail(hr, "screen " + f.S.Number + " gives no picture"); }
                if (fr == IntPtr.Zero) break;
                if (newest != IntPtr.Zero) { Close(newest); Com.Release(ref newest); }
                newest = fr;
            }
            return newest;
        }

        void Pump(Feed f)
        {
            // a hidden screen is not captured at all: no session, no pictures
            if (f.Hidden && !Headless)
            {
                if (f.Started || f.Last != IntPtr.Zero) Drop(f, false);
                f.Problem = "";
                f.Broken = false;
                if (f.Dirty) Show(f);
                return;
            }
            // Windows closed the item by itself, or the tile came into view: start again
            if (f.Started && (f.Restart || (f.Closed != null && f.Closed.Fired)))
            {
                if (f.Closed != null && f.Closed.Fired) f.ClosedSeen++;
                Drop(f, false);
            }
            f.Restart = false;
            if (!f.Started)
            {
                if (f.Broken && DateTime.UtcNow < f.RetryAt) { if (f.Dirty) Show(f); return; }
                if (f.WaitScreens && DateTime.UtcNow < f.NextPathCheck) { if (f.Dirty) Show(f); return; }
                if (!HandleIsMine(f)) { f.WaitScreens = true; f.NextPathCheck = DateTime.UtcNow.AddSeconds(1); if (f.Dirty) Show(f); return; }
                f.WaitScreens = false;
                Begin(f);
            }
            Pace(f);
            IntPtr frame = Newest(f);
            if (frame != IntPtr.Zero)
            {
                IntPtr surface = IntPtr.Zero, access = IntPtr.Zero, tex = IntPtr.Zero;
                try
                {
                    SizeInt32 cs;
                    Com.Check(Com.Fn<D.Size>(frame, 8)(frame, out cs), "picture size");                            // get_ContentSize
                    Com.Check(Com.Fn<D.Out>(frame, 6)(frame, out surface), "picture");                              // get_Surface
                    access = Com.QI(surface, Iid.DxgiAccess);
                    Guid t2 = Iid.Texture2D;
                    Com.Check(Com.Fn<D.GuidOut>(access, 3)(access, ref t2, out tex), "picture texture");          // GetInterface
                    f.Frames++;
                    if (f.FirstFrameMs < 0) f.FirstFrameMs = (DateTime.UtcNow - f.StartedAt).TotalMilliseconds;
                    f.Fails = 0;
                    TexDesc d = Gpu.DescOf(tex);
                    int w = Math.Min((int)d.Width, Math.Max(1, cs.Width)), h = Math.Min((int)d.Height, Math.Max(1, cs.Height));
                    f.Problem = "";
                    bool hidden = f.Hidden;
                    // every screen that is not hidden: its newest picture is always copied and kept, shown or not, so a
                    // switch shows it in the very next turn (only the smaller copies and the present wait for a tile)
                    if (!hidden)
                    {
                        f.Copied++;
                        Keep(f, w, h);
                        gpu.Copy(f.Last, 0, 0, 0, tex, 0, 0, 0, w, h);
                        CoverSelf(f);
                        f.MipsStale = f.Mips;
                        f.Dirty = true;
                    }
                    else if (f.Last != IntPtr.Zero) { Com.Release(ref f.LastView); Com.Release(ref f.Last); f.Lw = f.Lh = 0; }     // a hidden screen keeps no picture at all
                    if (cs.Width > 0 && cs.Height > 0 && (cs.Width != f.PoolSize.Width || cs.Height != f.PoolSize.Height))
                    {
                        // the screen changed its size: the pool follows
                        Com.Check(Com.Fn<D.PoolRecreate>(f.Pool, 6)(f.Pool, gpu.Rt, Gpu.Bgra, 2, cs), "a new picture pool");
                        f.PoolSize = cs;
                    }
                }
                finally
                {
                    Com.Release(ref tex); Com.Release(ref access); Com.Release(ref surface);
                    Close(frame);
                    Com.Release(ref frame);
                }
            }
            else if (f.Frames == 0 && (DateTime.UtcNow - f.StartedAt).TotalSeconds > 5) f.Problem = Lang.F("screen {0} gives no picture", f.S.Number);
            if (f.Pulse) { f.Dirty = true; f.PulseOn = !f.PulseOn; }
            if (f.Dirty) Show(f);
        }

        // the copy of the newest picture: with smaller copies (mip levels) so a big screen in a small tile does not shimmer
        void Keep(Feed f, int w, int h)
        {
            if (f.Last != IntPtr.Zero && f.Lw == w && f.Lh == h) return;
            Com.Release(ref f.LastView); Com.Release(ref f.Last);
            f.Mips = false;
            if (!f.MipsFailed)
            {
                try
                {
                    f.Last = gpu.Texture(w, h, Layout.Levels(w, h), 0x8 | 0x20, 0x1);       // shader resource + render target, GENERATE_MIPS
                    f.LastView = gpu.View(f.Last);
                    f.Mips = true;
                }
                catch (ComFail ex) when (!IsLost(ex.Hr))
                {
                    Com.Release(ref f.LastView); Com.Release(ref f.Last);
                    f.MipsFailed = true;            // the simple way from now on: the full picture, stretched by the card
                }
            }
            if (f.Last == IntPtr.Zero) f.Last = gpu.Texture(w, h, 1, 0x8, 0);
            f.Lw = w; f.Lh = h;
        }

        // Caster's own window seen on this screen: covered with a plain dark box (no Caster inside Caster)
        void CoverSelf(Feed f)
        {
            foreach (Native.Rect32 r in cover)
            {
                int x, y, w, h;
                if (Layout.Cover(r.Left, r.Top, r.Right, r.Bottom, f.S, f.Lw, f.Lh, out x, out y, out w, out h)) Fill(f.Last, 0, x, y, w, h, dark, Dark);
            }
        }

        // a box filled from a plain picture (copied in pieces)
        void Fill(IntPtr dst, uint sub, int x, int y, int w, int h, IntPtr src, int srcSize)
        {
            for (int yy = 0; yy < h; yy += srcSize)
                for (int xx = 0; xx < w; xx += srcSize)
                    gpu.Copy(dst, sub, x + xx, y + yy, src, 0, 0, 0, Math.Min(srcSize, w - xx), Math.Min(srcSize, h - yy));
        }

        // puts this screen's picture on its tile
        void Show(Feed f)
        {
            TileWish w = f.Wish;
            if (w == null || f.Hwnd == IntPtr.Zero || w.W <= 0 || w.H <= 0) return;
            long showFrom = Stopwatch.GetTimestamp();
            f.Dirty = false;
            bool hidden = w.Hidden || f.Hidden;
            int bw, bh, level = 0;
            if (hidden || f.Last == IntPtr.Zero) { bw = Math.Min(w.W, 3840); bh = Math.Min(w.H, 3840); }
            else if (f.Mips)
            {
                level = Layout.Level(f.Lw, f.Lh, w.W, w.H);
                bw = Math.Max(1, f.Lw >> level); bh = Math.Max(1, f.Lh >> level);
            }
            else { bw = f.Lw; bh = f.Lh; }
            if (f.Swap == IntPtr.Zero)
            {
                gpu.Flush();        // an older swap chain on the same child window is really gone first
                try { f.Swap = gpu.SwapChain(f.Hwnd, bw, bh); }
                catch (ComFail ex) when (!IsLost(ex.Hr)) { Spend(f); return; }      // that window will not take one: a new window
                f.Sw = bw; f.Sh = bh;
            }
            else if (f.Sw != bw || f.Sh != bh)
            {
                int hr = Gpu.Resize(f.Swap, bw, bh);
                if (hr < 0) { if (IsLost(hr)) throw new ComFail(hr, "resize"); Spend(f); return; }
                f.Sw = bw; f.Sh = bh;
            }
            f.Level = level;
            if (f.Mips && f.MipsStale && !hidden) { gpu.Mips(f.LastView); f.MipsStale = false; }
            IntPtr bb = Gpu.BackBuffer(f.Swap);
            try
            {
                // ONLY the screen's picture goes into the stream: no names, no frames, no handles, no words (his rule, 2026-12-12).
                // A hidden screen or one without a picture yet is plain dark.
                if (hidden || f.Last == IntPtr.Zero) Fill(bb, 0, 0, 0, bw, bh, dark, Dark);
                else gpu.Copy(bb, 0, 0, 0, f.Last, (uint)level, 0, 0, bw, bh);
                if (f.Pulse) Fill(bb, 0, 0, 0, bw, bh, f.PulseOn ? accent : pulseB, AccentSize);      // tests only: changing test colours
            }
            finally { Com.Release(ref bb); }
            int p = Gpu.Present(f.Swap);
            if (p == Gpu.StillDrawing)
            {
                // its window is still busy: this tile tries again next turn; busy for 2 s = stuck: a new window
                f.Dirty = true;
                if (++f.StillDrawing > 120 && DateTime.UtcNow >= f.RenewNotBefore)
                {
                    f.Renewals++;
                    f.RenewNotBefore = DateTime.UtcNow.AddSeconds(Math.Min(60, 1 << Math.Min(6, f.Renewals)));    // 2, 4, 8 ... 60 s
                    Spend(f);
                }
                return;
            }
            f.StillDrawing = 0;
            if (p < 0)
            {
                if (IsLost(p)) throw new ComFail(p, "present");
                Spend(f);           // the tile's window went away under us: a new window, a new swap chain
                return;
            }
            f.Shown++;
            f.ShownAt = Stopwatch.GetTimestamp();
            f.ShowMs = (f.ShownAt - showFrom) * 1000.0 / Stopwatch.Frequency;
            if (f.FirstShownAt < f.WishAt) f.FirstShownAt = f.ShownAt;      // the first picture put on the tile after its last wish
            if (w.Seq > f.ReadySeq) { f.ReadySeq = w.Seq; if (TileReady != null) TileReady(f.S.Id, f.Hwnd, w.Seq); }
        }

        void Publish()
        {
            state = feeds.Select(f => new FeedState
            {
                Id = f.S.Id, Frames = f.Frames, Shown = f.Shown, Fw = f.Lw, Fh = f.Lh, Bw = f.Sw, Bh = f.Sh, Level = f.Level,
                Broken = f.Broken, Started = f.Started, Mips = f.Mips, Hidden = f.Hidden, Hooked = f.ClosedToken != 0, Starts = f.Starts, ClosedSeen = f.ClosedSeen, Copied = f.Copied, ShownAt = f.ShownAt, Hwnd = f.Hwnd, WaitScreens = f.WaitScreens, Interval = f.Interval, ReadySeq = f.ReadySeq, Renewals = f.Renewals, Pulse = f.Pulse, HasSwap = f.Swap != IntPtr.Zero, LastBreak = f.LastBreak, WishAt = f.WishAt, FirstShownAt = f.FirstShownAt, ShowMs = f.ShowMs, FirstFrameMs = f.FirstFrameMs, Problem = f.Broken ? "screen " + f.S.Number + " gives no picture" : f.Problem
            }).ToArray();
        }
    }

    // THE STREAM: the window to share in Discord ("caster · stream"). A plain Win32 window (no WPF in it, so nothing can
    // be left behind on it), black by its own class brush, always exactly the picture size in real pixels, off every
    // screen (or, by a setting, behind every window on the main screen). It holds only the tiles' child windows.
    // Activating it (its taskbar button, alt-tab) brings the control window instead.
    internal sealed class StreamWindow : IDisposable
    {
        public IntPtr Hwnd;
        public int W, H;
        public string Where = "away";       // "away" = off every screen, "behind" = behind every window on the main screen
        public Action Activated, CloseAsked;
        public int DpiAsked, MinimizeRefused;                // tests: how many times Windows asked it to change its size for another scale
        static string cls;
        static Native.WndProc clsProc;
        static readonly Dictionary<IntPtr, StreamWindow> all = new Dictionary<IntPtr, StreamWindow>();

        public const string Title = "caster \u00B7 stream";

        StreamWindow() { }

        static IntPtr Route(IntPtr h, int msg, IntPtr w, IntPtr l)
        {
            StreamWindow me;
            lock (all) all.TryGetValue(h, out me);
            if (me != null)
            {
                if (msg == 0x0006 && ((int)w & 0xFFFF) != 0 && me.Activated != null) me.Activated();     // WM_ACTIVATE (active or click-active)
                if (msg == 0x0010) { if (me.CloseAsked != null) me.CloseAsked(); return IntPtr.Zero; }      // WM_CLOSE: the control window decides
                if (msg == 0x02E0) { me.DpiAsked++; return IntPtr.Zero; }
                if (msg == 0x0112 && ((int)w & 0xFFF0) == 0xF020) { me.MinimizeRefused++; return IntPtr.Zero; }       // SC_MINIMIZE: a minimized window gives no picture                                  // WM_DPICHANGED: its size never changes
                if (msg == 0x0024)                                                                          // WM_GETMINMAXINFO: any size allowed
                {
                    Marshal.WriteInt32(l, 32, 16384); Marshal.WriteInt32(l, 36, 16384);
                    return IntPtr.Zero;
                }
            }
            return Native.DefWindowProc(h, msg, w, l);
        }

        public static StreamWindow Make(int w, int h, string where, IntPtr icon)
        {
            if (cls == null)
            {
                clsProc = Route;
                cls = Native.StreamClass(clsProc);
            }
            var s = new StreamWindow { W = w, H = h, Where = where == "behind" ? "behind" : "away" };
            // WS_POPUP | WS_CLIPCHILDREN, WS_EX_APPWINDOW (a taskbar button, so Discord lists it) | WS_EX_NOACTIVATE is NOT set (alt-tab finds it)
            s.Hwnd = Native.CreateWindowEx(0x00040000, cls, Title, unchecked((int)0x80000000) | 0x02000000, -32000, -32000, w, h, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (s.Hwnd == IntPtr.Zero) throw new InvalidOperationException("the stream window could not be made");
            lock (all) all[s.Hwnd] = s;
            if (icon != IntPtr.Zero) { Native.SendMessage(s.Hwnd, 0x0080, new IntPtr(0), icon); Native.SendMessage(s.Hwnd, 0x0080, new IntPtr(1), icon); }
            s.Size(w, h);
            Native.ShowWindow(s.Hwnd, 4);      // SW_SHOWNOACTIVATE
            return s;
        }

        // exactly w x h real pixels, at its place
        public void Size(int w, int h)
        {
            W = w; H = h;
            int x, y;
            IntPtr after = Native.Bottom;
            List<Native.Mon> m = Native.Monitors();
            if (Where == "behind" && m.Count > 0)
            {
                Native.Mon main = m.FirstOrDefault(q => q.Main) ?? m[0];
                x = main.X; y = main.Y;
            }
            else
            {
                int minX = m.Count > 0 ? m.Min(q => q.X) : 0, minY = m.Count > 0 ? m.Min(q => q.Y) : 0;
                x = minX - w - 400; y = minY;
            }
            for (int i = 0; i < 2; i++)
            {
                Native.SetWindowPos(Hwnd, after, x, y, w, h, Native.NoActivate | Native.NoOwnerZ);
                Native.Rect32 c;
                Native.GetClientRect(Hwnd, out c);
                if (c.Right - c.Left == w && c.Bottom - c.Top == h) break;
            }
        }

        public Native.Rect32 Client() { Native.Rect32 c; Native.GetClientRect(Hwnd, out c); return c; }

        // a tile: a child window the picture thread draws into
        public IntPtr NewTile()
        {
            return Native.CreateWindowEx(0, Native.TileClass(), "", 0x40000000 | 0x04000000 | 0x02000000, 0, 0, 1, 1, Hwnd, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        }

        public static void Put(IntPtr tile, int x, int y, int w, int h, bool shown)
        {
            if (!shown || w <= 0 || h <= 0) { Native.ShowWindow(tile, 0); return; }
            Native.SetWindowPos(tile, IntPtr.Zero, x, y, w, h, Native.NoActivate | Native.NoZOrder);
            Native.ShowWindow(tile, 8);         // SW_SHOWNA
        }

        public void Dispose()
        {
            if (Hwnd == IntPtr.Zero) return;
            lock (all) all.Remove(Hwnd);
            Native.DestroyWindow(Hwnd);
            Hwnd = IntPtr.Zero;
        }
    }

    // THE OVERLAY: what he needs while setting up (frames, names, handles, "gives no picture"), drawn over the preview
    // in the control window only. A layered, click-through window owned by the control window: it never takes the mouse
    // or the keyboard, hides with its owner, and is never part of the stream.
    internal sealed class OverlayWindow : IDisposable
    {
        public IntPtr Hwnd;
        public int X, Y, W, H;
        public List<Area> Drawn = new List<Area>();     // the tiles' rectangles drawn last (overlay pixels)
        static string cls;

        public static OverlayWindow Make(IntPtr owner)
        {
            if (cls == null) cls = Native.OverlayClass();
            var o = new OverlayWindow();
            // WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, WS_POPUP; the owner = the control window
            o.Hwnd = Native.CreateWindowEx(0x00080000 | 0x20 | 0x08000000 | 0x80, cls, "", unchecked((int)0x80000000), 0, 0, 1, 1, owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            return o;
        }

        public void Put(int x, int y, int w, int h, byte[] premultiplied)
        {
            if (Hwnd == IntPtr.Zero || w <= 0 || h <= 0) { Hide(); return; }
            X = x; Y = y; W = w; H = h;
            Native.Layered(Hwnd, x, y, w, h, premultiplied);
            if (!Native.Visible(Hwnd)) Native.ShowWindow(Hwnd, 8);        // SW_SHOWNA
        }

        public void Hide() { if (Hwnd != IntPtr.Zero && Native.Visible(Hwnd)) Native.ShowWindow(Hwnd, 0); }

        public void Dispose()
        {
            if (Hwnd != IntPtr.Zero) Native.DestroyWindow(Hwnd);
            Hwnd = IntPtr.Zero;
        }
    }

    // A capture of ONE WINDOW, the way Discord shares a window (Windows.Graphics.Capture on a window).
    // Tests only: it counts the pictures it gets and how many of them differ. Nothing is kept.
    internal sealed class WindowGrab
    {
        public int Frames, Different, Changes, Width, Height;     // Changes = pictures that differ from the one before
        public double MaxGapMs, Seconds;                          // the longest time between two pictures (Windows' own time stamps)
        public string Problem = "";
        public byte[] Pixels;           // Snap: the last picture, bgra, in memory only (tests: is the stage outside the tiles black?)
        public int PixW, PixH;
        bool keep, light;
        public int ProbeX = -1, ProbeY = -1;            // a pixel read from every picture (tests)
        public List<int> Probed = new List<int>();
        public volatile bool StopNow;     // light: only count the pictures and their times (no reading back: the measure itself must not drop pictures)
        IntPtr copy;

        // the newest picture of the window after a moment, read back into memory (tests only)
        public static WindowGrab Snap(IntPtr hwnd, double seconds)
        {
            var g = new WindowGrab { keep = true };
            var t = new Thread(() => g.Run(hwnd, seconds)) { IsBackground = true, Name = "caster window test" };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
            t.Join(TimeSpan.FromSeconds(seconds + 10));
            return g;
        }

        // reads one pixel of every picture until StopNow (tests); start it on a thread of its own
        public static WindowGrab Watch(IntPtr hwnd, int x, int y, double seconds)
        {
            var g = new WindowGrab { light = true, ProbeX = x, ProbeY = y };
            var t = new Thread(() => g.Run(hwnd, seconds)) { IsBackground = true, Name = "caster window test" };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
            g.thread = t;
            return g;
        }
        Thread thread;
        public void Finish() { StopNow = true; if (thread != null) thread.Join(5000); }

        public static WindowGrab Measure(IntPtr hwnd, double seconds, bool lightOnly = false)
        {
            var g = new WindowGrab { light = lightOnly };
            var t = new Thread(() => g.Run(hwnd, seconds)) { IsBackground = true, Name = "caster window test" };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
            t.Join(TimeSpan.FromSeconds(seconds + 10));
            return g;
        }

        void Run(IntPtr hwnd, double seconds)
        {
            Com.Mta();
            Gpu gpu = null;
            IntPtr fac = IntPtr.Zero, pf = IntPtr.Zero, item = IntPtr.Zero, pool = IntPtr.Zero, session = IntPtr.Zero;
            try
            {
                gpu = Gpu.Make();
                fac = Com.Factory("Windows.Graphics.Capture.GraphicsCaptureItem", Iid.ItemInterop);
                pf = Com.Factory("Windows.Graphics.Capture.Direct3D11CaptureFramePool", Iid.PoolStatics2);
                Guid iid = Iid.Item;
                Com.Check(Com.Fn<D.PtrGuidOut>(fac, 3)(fac, hwnd, ref iid, out item), "capturing the window");     // CreateForWindow
                SizeInt32 size;
                Com.Check(Com.Fn<D.Size>(item, 7)(item, out size), "window size");
                Width = size.Width; Height = size.Height;
                Com.Check(Com.Fn<D.PoolMake>(pf, 6)(pf, gpu.Rt, Gpu.Bgra, 3, size, out pool), "pool");     // 3: the measure must not drop pictures itself
                Com.Check(Com.Fn<D.PtrOut>(pool, 10)(pool, item, out session), "session");
                IntPtr s3 = Com.QI(session, Iid.Session3);
                if (s3 != IntPtr.Zero) { try { Com.Fn<D.Byte>(s3, 7)(s3, 0); } catch { } Com.Release(ref s3); }
                // no limit of its own (Windows' default would beat against our 60 a second): the measure sees what the window shows
                IntPtr s5 = Com.QI(session, Iid.Session5);
                if (s5 != IntPtr.Zero) { try { Com.Fn<D.Long>(s5, 7)(s5, 10000); } catch { } Com.Release(ref s5); }
                Com.Check(Com.Fn<D.Hr>(session, 6)(session), "start");
                var seen = new HashSet<string>();
                string last = "";
                long prevStamp = 0, firstStamp = 0, lastStamp = 0;
                IntPtr waiter = Native.NewTimer();
                var clock = Stopwatch.StartNew();
                while (clock.Elapsed.TotalSeconds < seconds && !StopNow)
                {
                    IntPtr fr;
                    Com.Check(Com.Fn<D.Out>(pool, 7)(pool, out fr), "frame");
                    if (fr == IntPtr.Zero) { Native.Wait(waiter, 1); continue; }
                    long stamp;
                    if (Com.Fn<D.OutLong>(fr, 7)(fr, out stamp) == 0)      // get_SystemRelativeTime (100 ns)
                    {
                        if (prevStamp != 0) MaxGapMs = Math.Max(MaxGapMs, (stamp - prevStamp) / 10000.0);
                        if (firstStamp == 0) firstStamp = stamp;
                        prevStamp = lastStamp = stamp;
                    }
                    IntPtr surface = IntPtr.Zero, access = IntPtr.Zero, tex = IntPtr.Zero;
                    try
                    {
                        Com.Check(Com.Fn<D.Out>(fr, 6)(fr, out surface), "surface");
                        access = Com.QI(surface, Iid.DxgiAccess);
                        Guid t2 = Iid.Texture2D;
                        Com.Check(Com.Fn<D.GuidOut>(access, 3)(access, ref t2, out tex), "texture");
                        TexDesc d = Gpu.DescOf(tex);
                        byte[] px = light ? new byte[0] : gpu.Sample(tex, (int)d.Width, (int)d.Height, 8);
                        if (ProbeX >= 0 && ProbeX < d.Width && ProbeY >= 0 && ProbeY < d.Height) Probed.Add(gpu.Pixel(tex, ProbeX, ProbeY));
                        if (keep)
                        {
                            if (copy == IntPtr.Zero || PixW != (int)d.Width || PixH != (int)d.Height) { Com.Release(ref copy); copy = gpu.Texture((int)d.Width, (int)d.Height, 1, 0, 0); PixW = (int)d.Width; PixH = (int)d.Height; }
                            gpu.Copy(copy, 0, 0, 0, tex, 0, 0, 0, PixW, PixH);
                        }
                        Frames++;
                        string key = Convert.ToBase64String(px);
                        if (seen.Add(key)) Different++;
                        if (key != last) Changes++;
                        last = key;
                    }
                    finally
                    {
                        Com.Release(ref tex); Com.Release(ref access); Com.Release(ref surface);
                        IntPtr c = Com.QI(fr, Iid.Closable);
                        if (c != IntPtr.Zero) { Com.Fn<D.Hr>(c, 6)(c); Com.Release(ref c); }
                        Com.Release(ref fr);
                    }
                }
                if (keep && copy != IntPtr.Zero) Pixels = gpu.ReadAll(copy, PixW, PixH);
                Seconds = clock.Elapsed.TotalSeconds;
                if (waiter != IntPtr.Zero) Native.CloseHandle(waiter);
            }
            catch (Exception ex) { Problem = ex.Message; }
            finally
            {
                Com.Release(ref copy);
                foreach (IntPtr o in new[] { session, pool })
                {
                    if (o == IntPtr.Zero) continue;
                    IntPtr c = Com.QI(o, Iid.Closable);
                    if (c != IntPtr.Zero) { try { Com.Fn<D.Hr>(c, 6)(c); } catch { } Com.Release(ref c); }
                }
                Com.Release(ref session); Com.Release(ref pool); Com.Release(ref item); Com.Release(ref pf); Com.Release(ref fac);
                if (gpu != null) gpu.Dispose();
            }
        }
    }
}
