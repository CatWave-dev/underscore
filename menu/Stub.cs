// UnderscoreMenu.exe: the small helper behind "Underscore" in Explorer's right-click menu.
//
// Why it exists: when several files are selected, Explorer starts the chosen command once for EACH file, all at the
// same moment. The big program would then open as many windows as there are files. This helper is tiny (it starts in
// a blink), and all the copies that Explorer starts talk to each other: the first one gathers the paths the others
// hand over, then opens ONE Underscore tool with all of them.
//
//   UnderscoreMenu.exe <tool> "<path>"        tool = renamer, squeezer, morpher, cutter, hauler, sizer, finder
//
// How a path is handed over: the copy that gathers listens on a pipe only this Windows user may open (several doors
// at once, so hundreds of copies are served quickly). A copy that hands its path over first checks that the listener
// really is this same program, sends the path, and waits for an answer ("k" = taken). No answer = not taken: it tries
// again, for as long as it takes (two minutes at most), and when nobody gathers any more it gathers itself.
// The gatherer writes every path it takes into a small list of its own (in the temporary folder) BEFORE it answers,
// and removes that list once the tool is opened. If it dies in between (killed, a crash), its paths are taken over
// only inside the SAME burst: by a gatherer of the same tool that starts within 5 seconds of the list's last write.
// Later, nothing ever opens them (a later right-click is another selection: it must never get old files merged in):
// they are written in the log, one line each with the time, and the list is removed. A copy whose path was taken ends at once (copies that waited would each hold
// 13 MB: a thousand files would be 13 GB). So a path can end up in a second window in rare cases, but it is never lost
// without a word: what cannot be opened is written in the log.
//
// Who gathers: the copy that HOLDS the gate (a mutex it really owns). The gate is asked for with WaitOne, never with
// "was it new": with hundreds of copies opening it all the time the gate is never new again, and then nobody would
// take over after the first gatherer had finished (seen with 500 files on a very busy PC: hundreds of windows).
//
// Who it waits for: only copies of the SAME tool that are still handing over (each says so with a sign of its own
// name), and copies so new that they have not said anything yet. A big selection for one tool never delays a single
// file for another (round 3, hub review 2).
//
// It only ever starts Underscore.exe, which sits in the same folder. It reads nothing, changes nothing, has no network.
// For tests: with UNDERSCORE_MENU_DRY set to a file, it writes there what it WOULD start, starts nothing, and uses
// names of its own (so a real right-click during a test never mixes with it).
// Built by build.ps1 with the C# compiler that is part of Windows (.NET Framework, C# 5: keep the code plain).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

static class Stub
{
    const int IdleMs = 450;             // one file: nobody else reports for this long
    const int IdleManyMs = 1200;        // several files: under load Explorer can pause between two copies
    const int BusyMs = 20000;           // other copies are still around (a very busy PC starts them slowly): wait this long for them
    const int MaxGatherMs = 180000;
    const int MaxWaitMs = 120000;       // a copy keeps trying to hand its path over this long before it opens the tool alone
    const int ConnectMs = 1500, TalkMs = 8000;
    const int NewMs = 3000;             // a copy this young that has said nothing yet is still starting
    const int Doors = 6;                // pipe instances that listen at the same time
    const int LineMax = 30000;          // what fits on one command line (Windows takes 32767 characters)

    static readonly string[] Tools = { "hauler", "sizer", "morpher", "squeezer", "cutter", "renamer", "finder" };

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    static string dry = "";

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args.Length < 2) return 2;
            string tool = Clean(args[0]), path = args[1];
            // "C:\a folder\" on a command line: the last backslash swallows the closing quote. Put it right.
            string end = path.TrimEnd(' ');
            if (end.EndsWith("\"", StringComparison.Ordinal)) path = end.TrimEnd('"') + "\\";
            if (Array.IndexOf(Tools, tool) < 0 || path.Length == 0 || path.IndexOf('\n') >= 0) return 2;
            int me = Process.GetCurrentProcess().Id;
            string session = Process.GetCurrentProcess().SessionId.ToString();
            dry = Environment.GetEnvironmentVariable("UNDERSCORE_MENU_DRY") ?? "";
            string name = "Underscore.Menu." + tool + "." + session + (dry.Length == 0 ? "" : ".test" + Mark(dry));

            // the two signs: "I am a helper and I can speak" (any tool), and "I am still handing a path over" (this tool)
            EventWaitHandle alive = Sign(AliveSign(me));
            EventWaitHandle waiting = Sign(WaitingSign(name, me));
            try
            {
                Slow(path);
                var patience = Stopwatch.StartNew();
                var chance = new Random(me);
                while (patience.ElapsedMilliseconds < MaxWaitMs)
                {
                    using (var gate = new Mutex(false, "Local\\" + name))
                    {
                        bool mine = false;
                        try { mine = gate.WaitOne(0); }
                        catch (AbandonedMutexException) { mine = true; }        // the copy that held it died: it is ours now
                        if (mine)
                        {
                            Drop(ref waiting);                                  // gathering is not waiting
                            try { Gather(tool, path, name); }
                            finally { try { gate.ReleaseMutex(); } catch { } }
                            return 0;
                        }
                    }
                    if (Hand(name, path)) return 0;                     // the gatherer answered: it has it (and has it written down)
                    Thread.Sleep(30 + chance.Next(90));             // it was busy or just closing: try again (and maybe gather ourselves)
                }
                Start(tool, new List<string> { path });     // nobody answered: at least this one is opened
                return 0;
            }
            finally
            {
                Drop(ref waiting);
                Drop(ref alive);
            }
        }
        catch { return 1; }
    }

    static string AliveSign(int processId) { return "Local\\Underscore.Menu.Alive." + processId; }
    static string WaitingSign(string name, int processId) { return "Local\\" + name + ".Waiting." + processId; }

    static EventWaitHandle Sign(string signName)
    {
        try { return new EventWaitHandle(false, EventResetMode.ManualReset, signName); }
        catch { return null; }
    }

    static void Drop(ref EventWaitHandle sign)
    {
        if (sign != null) { try { sign.Dispose(); } catch { } }
        sign = null;
    }

    static bool SignThere(string signName)
    {
        try
        {
            EventWaitHandle h;
            if (!EventWaitHandle.TryOpenExisting(signName, out h)) return false;
            h.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException) { return true; }
        catch { return false; }
    }

    // FOR TESTS ONLY (it needs UNDERSCORE_MENU_DRY): a path with "slow-<milliseconds>" in it makes this copy wait that
    // long before it does anything, as a copy does that a very busy PC starts late.
    static void Slow(string path)
    {
        if (dry.Length == 0) return;
        int at = path.IndexOf("slow-", StringComparison.Ordinal);
        if (at < 0) return;
        int ms = 0;
        for (int i = at + 5; i < path.Length && path[i] >= '0' && path[i] <= '9' && ms < 100000; i++) ms = ms * 10 + (path[i] - '0');
        if (ms > 0) Thread.Sleep(Math.Min(ms, 20000));
    }

    // Other copies of this helper in this Windows session that may still bring a path for THIS tool: those that say
    // they are still handing one over under this name, and those so new that they have not said anything yet.
    // Copies of other tools (and gatherers, and copies whose path was taken) are not waited for.
    static bool OthersAround(string name)
    {
        try
        {
            using (Process me = Process.GetCurrentProcess())
                foreach (Process p in Process.GetProcessesByName(me.ProcessName))
                {
                    try
                    {
                        if (p.Id == me.Id || p.SessionId != me.SessionId) continue;
                        if (SignThere(WaitingSign(name, p.Id))) return true;
                        if (SignThere(AliveSign(p.Id))) continue;
                        if ((DateTime.Now - p.StartTime).TotalMilliseconds < NewMs) return true;
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
        }
        catch { }
        return false;
    }

    static string Clean(string tool)
    {
        var b = new StringBuilder();
        foreach (char c in tool.ToLowerInvariant()) if (c >= 'a' && c <= 'z') b.Append(c);
        return b.ToString();
    }

    // the same few letters for the same text, in every copy (a test's names)
    static string Mark(string text)
    {
        uint h = 2166136261;
        foreach (char c in text.ToLowerInvariant()) { h ^= c; h *= 16777619; }
        return h.ToString("x8");
    }

    // Connects without spinning: the framework's own wait turns round without a pause while no door is open yet
    // (hundreds of copies would each burn a processor core: hub review 5). One try, then a short sleep.
    static bool Connect(NamedPipeClientStream pipe)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try { pipe.Connect(0); return true; }
            catch (TimeoutException) { }
            catch (IOException) { }
            if (clock.ElapsedMilliseconds >= ConnectMs) return false;
            Thread.Sleep(20);
        }
    }

    // One path handed to the copy that gathers. true ONLY when it answered that it has it.
    static bool Hand(string name, string path)
    {
        try
        {
            using (var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                if (!Connect(pipe)) return false;
                if (!OursListens(pipe)) return false;
                byte[] data = Encoding.UTF8.GetBytes(path + "\n");
                IAsyncResult w = pipe.BeginWrite(data, 0, data.Length, null, null);
                if (!w.AsyncWaitHandle.WaitOne(TalkMs)) return false;
                pipe.EndWrite(w);
                var answer = new byte[1];
                IAsyncResult r = pipe.BeginRead(answer, 0, 1, null, null);
                if (!r.AsyncWaitHandle.WaitOne(TalkMs)) return false;
                return pipe.EndRead(r) == 1 && answer[0] == (byte)'k';
            }
        }
        catch { return false; }
    }

    // the listener must be this very program (another program holding our pipe's name gets nothing)
    static bool OursListens(NamedPipeClientStream pipe)
    {
        try
        {
            uint id;
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out id)) return false;
            using (Process other = Process.GetProcessById((int)id))
                return string.Equals(other.MainModule.FileName, Process.GetCurrentProcess().MainModule.FileName, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    // The doors of the copy that gathers: each one listens, takes one caller's path, answers, and listens again.
    sealed class Doorman
    {
        public string Name;
        public PipeSecurity Mine;
        public readonly List<string> Paths = new List<string>();
        public readonly HashSet<string> Seen = new HashSet<string>(StringComparer.Ordinal);
        public Stopwatch Clock;
        public long Last;                   // when the last path arrived (milliseconds of Clock); under the lock on Paths
        public bool Sealed;                 // under the lock on Paths: no more paths are taken (and none is answered)
        public volatile bool Closing;
        public Journal Written;             // every path taken is written down here BEFORE it is answered
        readonly List<NamedPipeServerStream> idle = new List<NamedPipeServerStream>();     // doors nobody has come through yet
        readonly List<Thread> threads = new List<Thread>();

        public void Open(int doors)
        {
            for (int i = 0; i < doors; i++)
            {
                var t = new Thread(Listen) { IsBackground = true };
                threads.Add(t);
                t.Start();
            }
        }

        void Listen()
        {
            while (!Closing)
            {
                NamedPipeServerStream pipe = null;
                try
                {
                    pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, Doors, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 16, Mine);
                    lock (idle)
                    {
                        if (Closing) break;
                        idle.Add(pipe);
                    }
                    IAsyncResult wait = pipe.BeginWaitForConnection(null, null);
                    while (!Closing && !wait.AsyncWaitHandle.WaitOne(100)) { }
                    // a door somebody came through is no longer idle: closing leaves it alone until it has answered
                    lock (idle) { if (!idle.Remove(pipe)) break; }       // closing took it away already
                    pipe.EndWaitForConnection(wait);
                    string p = Line(pipe);
                    if (p == null) continue;
                    bool taken;
                    lock (Paths)
                    {
                        taken = !Sealed;
                        if (taken)
                        {
                            if (p.Length > 0 && Seen.Add(p)) { Paths.Add(p); if (Written != null) Written.Add(p); }
                            Last = Clock.ElapsedMilliseconds;
                        }
                    }
                    if (!taken) continue;               // too late: no answer, so the caller keeps its path and tries again
                    pipe.Write(new[] { (byte)'k' }, 0, 1);
                    pipe.Flush();
                    // the caller reads the answer and closes; hanging up earlier would throw the answer away
                    var rest = new byte[1];
                    IAsyncResult gone = pipe.BeginRead(rest, 0, 1, null, null);
                    if (gone.AsyncWaitHandle.WaitOne(TalkMs)) { try { pipe.EndRead(gone); } catch { } }
                }
                catch { if (!Closing) Thread.Sleep(25); }
                finally
                {
                    if (pipe != null)
                    {
                        lock (idle) idle.Remove(pipe);
                        try { pipe.Dispose(); } catch { }
                    }
                }
            }
        }

        public long Quiet()
        {
            lock (Paths) return Clock.ElapsedMilliseconds - Last;
        }

        // Only doors nobody is talking through are shut; a door that has taken a path still gives its answer (hub
        // review 4: shutting it took the "k" away, the caller tried again, and its path opened in a second window).
        public void Close()
        {
            Closing = true;
            lock (idle)
            {
                foreach (NamedPipeServerStream p in idle) { try { p.Dispose(); } catch { } }
                idle.Clear();
            }
            var clock = Stopwatch.StartNew();
            foreach (Thread t in threads)
            {
                int left = (int)Math.Max(0, TalkMs * 2 + 1000 - clock.ElapsedMilliseconds);
                try { t.Join(left); } catch { }
            }
        }
    }

    static void Gather(string tool, string own, string name)
    {
        var door = new Doorman { Name = name, Clock = Stopwatch.StartNew() };
        door.Paths.Add(own);
        door.Seen.Add(own);
        List<string> paths;
        // what an earlier gatherer of this tool took and never opened (it died): opened now, with ours
        foreach (string left in Journal.Leftovers(name)) if (door.Seen.Add(left)) door.Paths.Add(left);
        door.Written = Journal.Begin(name, door.Paths);
        try
        {
            door.Mine = new PipeSecurity();
            door.Mine.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
            door.Open(Doors);
            long looked = -100000;
            bool others = false;
            while (door.Clock.ElapsedMilliseconds < MaxGatherMs)
            {
                Thread.Sleep(40);
                long now = door.Clock.ElapsedMilliseconds, quiet = door.Quiet();
                int count;
                lock (door.Paths) count = door.Paths.Count;
                // Stop listening once it has been quiet long enough: a short while when nobody else is around; much
                // longer while other copies of the helper for THIS tool still are (a very busy PC starts them late:
                // closing now would give them a window of their own). Looking for them costs a little: twice a second.
                if (quiet < (count > 1 ? IdleManyMs : IdleMs)) continue;
                if (quiet < BusyMs)
                {
                    if (now - looked >= 500) { others = OthersAround(name); looked = now; }
                    if (others) continue;
                }
                break;
            }
        }
        catch { }
        lock (door.Paths) { door.Sealed = true; paths = new List<string>(door.Paths); }
        door.Close();
        Die(own);
        Start(tool, paths);
        if (door.Written != null) door.Written.Done();       // opened (or written in the log): the list goes
    }

    // The gatherer's list of what it took, in the temporary folder (a test's: beside its dry file).
    sealed class Journal
    {
        const double SameBurstSeconds = 5;
        string file;
        FileStream stream;

        static string Folder() { return dry.Length > 0 ? Path.GetDirectoryName(Path.GetFullPath(dry)) : Path.GetTempPath(); }
        static string Prefix(string name) { return "underscore-menu-" + name + "."; }

        public static Journal Begin(string name, List<string> first)
        {
            var j = new Journal();
            try
            {
                j.file = Path.Combine(Folder(), Prefix(name) + Process.GetCurrentProcess().Id + ".taken");
                j.stream = new FileStream(j.file, FileMode.Create, FileAccess.Write, FileShare.Read);
                foreach (string p in first) j.Add(p);
            }
            catch { j.stream = null; }
            return j;
        }

        public void Add(string path)
        {
            if (stream == null) return;
            try
            {
                byte[] b = Encoding.UTF8.GetBytes(path + "\n");
                stream.Write(b, 0, b.Length);
                stream.Flush(true);
            }
            catch { }
        }

        public void Done()
        {
            try { if (stream != null) stream.Dispose(); } catch { }
            try { if (file != null) File.Delete(file); } catch { }
        }

        // the lists of gatherers of this tool that are gone; each is read and removed
        public static List<string> Leftovers(string name)
        {
            var all = new List<string>();
            try
            {
                string me = Process.GetCurrentProcess().ProcessName;
                foreach (string f in Directory.GetFiles(Folder(), Prefix(name) + "*.taken"))
                {
                    try
                    {
                        string id = Path.GetFileNameWithoutExtension(f).Substring(Prefix(name).Length);
                        int pid;
                        if (!int.TryParse(id, out pid)) continue;
                        bool alive = false;
                        try { using (Process p = Process.GetProcessById(pid)) alive = p.ProcessName == me && !p.HasExited; } catch { }
                        if (alive) continue;                            // it is still at work
                        string[] lines = File.ReadAllLines(f, Encoding.UTF8);
                        DateTime when = File.GetLastWriteTime(f);
                        bool fresh = (DateTime.Now - when).TotalSeconds < SameBurstSeconds;
                        File.Delete(f);
                        var paths = new List<string>();
                        foreach (string l in lines) if (l.Length > 0) paths.Add(l);
                        if (fresh) { all.AddRange(paths); if (paths.Count > 0) Log(paths.Count + " path(s) that an earlier gatherer had taken and never opened are opened now"); }
                        else foreach (string l in paths) Log("not opened (its right-click at " + when.ToString("yyyy-MM-dd HH:mm:ss") + " ended before the tool started; a later selection never takes it over): " + l);
                    }
                    catch { }
                }
            }
            catch { }
            return all;
        }
    }

    // FOR TESTS ONLY (dry): a gatherer whose own path holds "die-gatherer" ends here, before it opens anything, as a
    // gatherer does that is killed or crashes.
    static void Die(string own)
    {
        if (dry.Length > 0 && own.IndexOf("die-gatherer", StringComparison.Ordinal) >= 0) Environment.Exit(3);
    }

    // what a caller sent, up to its line end; null = it sent no whole line in time
    static string Line(PipeStream pipe)
    {
        var all = new MemoryStream();
        var buf = new byte[4096];
        var clock = Stopwatch.StartNew();
        bool whole = false;
        while (!whole && clock.ElapsedMilliseconds < TalkMs)
        {
            IAsyncResult r = pipe.BeginRead(buf, 0, buf.Length, null, null);
            if (!r.AsyncWaitHandle.WaitOne(TalkMs)) return null;
            int n = pipe.EndRead(r);
            if (n <= 0) break;
            all.Write(buf, 0, n);
            whole = buf[n - 1] == (byte)'\n';
        }
        if (!whole) return null;
        string s = Encoding.UTF8.GetString(all.ToArray());
        return s.Substring(0, s.IndexOf('\n')).TrimEnd('\r');       // a name may END with a space: nothing else is cut
    }

    // A line in the helper's log: what could not be opened is never dropped without a word (hub review 3).
    static void Log(string text)
    {
        try
        {
            string file = dry.Length > 0 ? dry + ".log"
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Underscore", "menu-log.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            for (int i = 0; i < 20; i++)
            {
                try { File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + Environment.NewLine, new UTF8Encoding(false)); return; }
                catch (IOException) { Thread.Sleep(30); }
            }
        }
        catch { }
    }

    // Opens the tool once, with everything that was selected. If that cannot be done, the paths are opened in groups
    // that fit on a command line, and a group that cannot be opened is opened path by path; each failure is logged.
    static void Start(string tool, List<string> paths)
    {
        if (paths.Count == 1)
        {
            if (!Launch(tool, paths, null)) Log("could not be opened in " + tool + ": " + paths[0]);
            return;
        }
        // many paths do not fit on a command line: they travel in a small file that Underscore reads and removes
        string list = null;
        try { list = WriteList(paths); }
        catch (Exception ex) { Log("the list of " + paths.Count + " paths for " + tool + " could not be written (" + ex.Message + "): they are opened in groups"); }
        if (list != null)
        {
            if (Launch(tool, paths, list)) return;
            try { if (dry.Length == 0) File.Delete(list); } catch { }
            Log(tool + " did not start with its list of " + paths.Count + " paths: they are opened in groups");
        }
        var group = new List<string>();
        int used = 0;
        foreach (string p in paths)
        {
            if (group.Count > 0 && used + p.Length + 3 > LineMax) { Group(tool, group); group = new List<string>(); used = 0; }
            group.Add(p);
            used += p.Length + 3;
        }
        if (group.Count > 0) Group(tool, group);
    }

    static void Group(string tool, List<string> group)
    {
        if (Launch(tool, group, null)) return;
        if (group.Count > 1) Log(tool + " did not start with a group of " + group.Count + ": each path is opened on its own");
        foreach (string p in group)
            if (group.Count == 1 || !Launch(tool, new List<string> { p }, null)) Log("could not be opened in " + tool + ": " + p);
    }

    static string WriteList(List<string> paths)
    {
        if (dry.Length > 0)
        {
            foreach (string p in paths) if (p.IndexOf("fail-list", StringComparison.Ordinal) >= 0) throw new IOException("test: the list could not be written");
            return "(list)";
        }
        string list = Path.Combine(Path.GetTempPath(), "underscore-menu-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllLines(list, paths.ToArray(), new UTF8Encoding(false));
        return list;
    }

    // one start of Underscore: true when it was started
    static bool Launch(string tool, List<string> paths, string list)
    {
        try
        {
            if (dry.Length > 0)
            {
                // FOR TESTS ONLY: a path with "fail-start" in it makes the start that carries it fail
                foreach (string p in paths) if (p.IndexOf("fail-start", StringComparison.Ordinal) >= 0) throw new Exception("test: the start failed");
                var b = new StringBuilder();
                b.AppendLine("LAUNCH " + tool + " " + paths.Count);
                foreach (string p in paths) b.AppendLine(p);
                for (int i = 0; i < 50; i++)
                {
                    try { File.AppendAllText(dry, b.ToString(), new UTF8Encoding(false)); break; }
                    catch (IOException) { Thread.Sleep(40); }
                }
                return true;
            }
            string exe = Path.Combine(Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName) ?? "", "Underscore.exe");
            if (!File.Exists(exe)) throw new FileNotFoundException("Underscore.exe is not next to the helper", exe);
            var arguments = new StringBuilder("--tool " + tool);
            if (list != null) arguments.Append(' ').Append(Quote("@" + list));
            else foreach (string p in paths) arguments.Append(' ').Append(Quote(p));
            using (Process.Start(new ProcessStartInfo(exe, arguments.ToString()) { UseShellExecute = false })) { }
            return true;
        }
        catch (Exception ex)
        {
            Log("starting " + tool + " with " + paths.Count + " path(s) failed: " + ex.Message);
            return false;
        }
    }

    // a path as one argument (a folder path may end with a backslash, which would swallow the closing quote)
    static string Quote(string s)
    {
        int tail = 0;
        while (tail < s.Length && s[s.Length - 1 - tail] == '\\') tail++;
        return "\"" + s + new string('\\', tail) + "\"";
    }
}
