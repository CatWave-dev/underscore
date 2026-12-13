using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Interop;
using Morpher;
using IOPath = System.IO.Path;

namespace Cutter
{
    // SAVE over a file, in an order where nothing can be lost (round 3, after his own first save ended with the old file
    // in the bin and the new one under a part name):
    //   1. the old file is RENAMED aside in its own folder: "name (old).ext" (a rename destroys nothing)
    //   2. the new one takes the name
    //   3. only then does the renamed old one go to the Recycle Bin
    // Any failure: the old one is renamed back. Every step is written to logs\save.txt BEFORE it is done, and every part
    // file is in a list (parts.txt) from before it is made until it has its real name: if Cutter dies in between, the next
    // start puts things right (RecoverLeftovers). Nothing here sleeps on the window's thread.
    public partial class MainWindow
    {
        // the tests: a step where "the program dies" (nothing after it runs), or a step that fails with this error text
        internal Func<string, bool> dieAt;
        internal Func<string, string> failAt;
        internal Func<string, bool> binHas;            // the tests: is this file in "the bin"
        internal sealed class Died : Exception { public Died(string at) : base("died at " + at) { } }

        void Hook(string step)
        {
            if (dieAt != null && dieAt(step)) throw new Died(step);
            string why = failAt != null ? failAt(step) : null;
            if (!string.IsNullOrEmpty(why)) throw new IOException(why);
        }

        // Puts a finished result in its place (see the top of this file). Returns the name the result has in the end and
        // what happened, in plain words ("" = all as it should be).
        internal async Task<(string final, string note)> LandAsync(string part, string target)
        {
            if (!File.Exists(part)) throw new IOException(Lang.K("the finished file is gone"));
            string dir = IOPath.GetDirectoryName(target), stem = IOPath.GetFileNameWithoutExtension(target), ext = Formats.ExtOf(target);
            string what = IOPath.GetFileName(target);
            if (!File.Exists(target))
            {
                Log("save: " + part + " takes the free name " + target);
                Hook("free name");
                await MoveAsync(part, target);
                Journal.Done(part);
                return (target, "");
            }
            // the new one and the old one must both be free (a scanner, Explorer's small picture, Cutter's own player a
            // moment after it was closed): up to 5 s, without blocking the window
            for (int i = 0; i < 20 && !(Alone(part) && Alone(target)); i++)
            {
                if (stopSave) throw new OperationCanceledException();
                await Task.Delay(250);
            }
            if (!Alone(part)) throw new IOException(Lang.K("the new file is held by another program"));
            if ((File.GetAttributes(target) & FileAttributes.ReadOnly) != 0)
            {
                string kept = await AsideAsync(part, dir, stem, ext);
                return (kept, Lang.F("{0} is read-only, so it was not replaced: the edit is saved next to it as {1}. the original is untouched", what, IOPath.GetFileName(kept)));
            }
            if (!Alone(target))
            {
                string kept = await AsideAsync(part, dir, stem, ext);
                return (kept, Lang.F("{0} is open in another program, so it was not replaced: the edit is saved next to it as {1}. the original is untouched", what, IOPath.GetFileName(kept)));
            }
            long oldSize = 0;
            try { oldSize = new FileInfo(target).Length; } catch { }

            // 1. the old one aside, in its own folder
            string old = Unique(dir, stem + " (old)", ext);
            Journal.Old(part, old);
            Log("save step 1: " + target + " is renamed " + old);
            try { Hook("1"); File.Move(target, old, false); }
            catch (Died) { throw; }
            catch (Exception ex)
            {
                Journal.Old(part, "");
                string kept = await AsideAsync(part, dir, stem, ext);
                Log("save step 1 failed: " + ex.Message + " | the edit is kept as " + kept);
                return (kept, Lang.F("{0} could not be replaced ({1}): the edit is saved next to it as {2}. the original is untouched", what, Plain(ex), IOPath.GetFileName(kept)));
            }

            // 2. the new one takes the name
            Log("save step 2: " + part + " takes the name " + target);
            try
            {
                Hook("2");
                await MoveAsync(part, target);
            }
            catch (Died) { throw; }
            catch (Exception ex)
            {
                // the old one goes back to its name; the new one gets a real name next to it
                Log("save step 2 failed: " + ex.Message + " | " + old + " is renamed back " + target);
                bool back = false;
                for (int i = 0; i < 12 && !back; i++)
                {
                    try { File.Move(old, target, false); back = true; }
                    catch { await Task.Delay(250); }
                }
                Journal.Old(part, back ? "" : old);
                string kept = await AsideAsync(part, dir, stem, ext);
                Log("save step 2: old back " + back + " | the edit is kept as " + kept);
                return (kept, back ? Lang.F("the edit could not take the place of {0}: it is saved next to it as {1}. the original is untouched", what, IOPath.GetFileName(kept))
                                   : Lang.F("the edit could not take the place of {0}: it is saved as {1}, and the original is safe as {2}", what, IOPath.GetFileName(kept), IOPath.GetFileName(old)));
            }
            Journal.Moved(part, target);

            // 3. only now the renamed old one goes to the Recycle Bin, if the bin can really take it
            string room = binRoom != null ? binRoom(old, oldSize) : recycle != null ? Bin.PathFits(old) : Bin.Room(old, oldSize);
            if (room.Length > 0)
            {
                Log("save step 3 not done: " + room + " | the old one stays as " + old);
                Journal.Done(part);
                // the bin's reason, said about the old version ("the original is too big..." -> "it is too big...")
                string reason = room == Lang.K("the original is too big for this drive's Recycle Bin") ? Lang.K("it is too big for this drive's Recycle Bin") : room.Replace("the original is ", "it is ");
                return (target, Lang.F("the old version is kept next to it as {0} ({1})", IOPath.GetFileName(old), Why(reason)));
            }
            Log("save step 3: " + old + " goes to the Recycle Bin");
            DateTime sentAt = DateTime.UtcNow;
            string why;
            try { Hook("3"); why = recycle != null ? recycle(old) : Bin.Send(old, new WindowInteropHelper(this).Handle); }
            catch (Died) { throw; }
            catch (Exception ex) { why = PlainEn(ex); }          // for the save log: English
            Journal.Done(part);
            if (File.Exists(old))
            {
                Log("save step 3 failed: " + why + " | the old one stays as " + old);
                return (target, Lang.F("the old version is kept next to it as {0} (it could not go to the Recycle Bin)", IOPath.GetFileName(old)));
            }
            bool inBin = binHas != null ? binHas(old) : recycle != null ? true : Bin.InBin(old, sentAt, oldSize);
            if (!inBin)
            {
                Log("save step 3: " + old + " is gone but the Recycle Bin has no note of it (" + oldSize + " bytes)");
                return (target, Lang.T("the old version is NOT in the Recycle Bin and may be gone for good"));
            }
            Log("save done: " + target + " | the old one is in the Recycle Bin as " + IOPath.GetFileName(old));
            return (target, Lang.F("the old version is in the Recycle Bin, as {0}", IOPath.GetFileName(old)));
        }

        // a move that does not give up at the first "in use" (something may look at the new file for a moment): 14 tries,
        // a quarter of a second apart, awaited (the window stays alive)
        async Task MoveAsync(string from, string to)
        {
            Exception last = null;
            for (int i = 0; i < 14; i++)
            {
                try
                {
                    if (moveInto != null) moveInto(from, to); else File.Move(from, to, false);
                    return;
                }
                catch (Exception ex) { last = ex; await Task.Delay(250); }
            }
            throw last ?? new IOException(Lang.K("could not move it"));
        }

        // A finished result that cannot take its place gets a REAL name next to it ("name (edited).ext"). If even that
        // cannot be done, it keeps its part name and stays in the parts list: the next start deals with it.
        internal async Task<string> AsideAsync(string part, string dir, string stem, string ext)
        {
            for (int i = 0; i < 13; i++)
            {
                string aside = Unique(dir, stem + " (edited)", ext);
                try
                {
                    Log("save: " + part + " is kept as " + aside);
                    File.Move(part, aside, false);
                    Journal.Done(part);
                    return aside;
                }
                catch { await Task.Delay(250); }
            }
            return part;
        }

        // ---- names Windows quietly changes: "a.mp4 " and "a.mp4." are treated as "a.mp4" by much of Windows (the bin,
        // the check whether it is there), so SAVE over such a file asks where, like SAVE AS
        internal static bool OddName(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string p = path.StartsWith(@"\\?\") ? path.Substring(4) : path;
            foreach (string part in p.Split('\\', '/'))
            {
                if (part.Length == 0 || part.EndsWith(":")) continue;
                if (part.EndsWith(".") && part != "." && part != "..") return true;
                if (part.EndsWith(" ")) return true;
            }
            return false;
        }

        // an error in plain words, then what to do (never a raw Windows or engine text alone)
        internal static string Plain(Exception ex) { return PlainOf(ex, false); }

        // the same in English, for the save log (the log stays English in every language)
        internal static string PlainEn(Exception ex) { return PlainOf(ex, true); }

        static string PlainOf(Exception ex, bool en)
        {
            string w = null;
            if (ex is UnauthorizedAccessException) w = Lang.K("Windows did not allow it (no permission, or the file is read-only)");
            else if (ex is PathTooLongException) w = Lang.K("the name is too long for Windows");
            else if (ex is FileNotFoundException || ex is DirectoryNotFoundException) w = Lang.K("the file or its folder is not there any more");
            else if (ex is IOException io)
            {
                int code = io.HResult & 0xFFFF;
                if (code == 32 || code == 33) w = Lang.K("another program is using it");
                else if (code == 112 || code == 39) w = Lang.K("the drive is full");
                else if (code == 80 || code == 183) w = Lang.K("a file of that name is already there");
                else if (code == 21) w = Lang.K("the drive is not ready");
            }
            if (w != null) return en ? w : Lang.T(w);
            string m = (ex.Message ?? "").Trim().TrimEnd('.');
            if (m.Length == 0) return en ? "something went wrong" : Lang.T("something went wrong");
            if (en) return "Windows said: " + m;
            // Cutter's own texts (an IOException thrown here with words of its own) are said in the language
            return Lang.F("Windows said: {0}", !Lang.IsEnglish && Lang.Has(m) ? Lang.T(m) : m);
        }

        // a reason in English (from the bin, or from a step of the save) in the language of the window; any other text
        // as it is
        internal static string Why(string en)
        {
            if (Lang.IsEnglish || string.IsNullOrEmpty(en)) return en;
            const string refused = "Windows refused, code ";
            if (en.StartsWith(refused, StringComparison.Ordinal)) return Lang.F("Windows refused, code {0}", en.Substring(refused.Length));
            return Lang.Has(en) ? Lang.T(en) : en;
        }

        // ---- the parts list: every part file from before it is made until it has its real name (or is gone)

        internal static class Journal
        {
            static readonly object gate = new object();
            static string FilePath { get { return IOPath.Combine(AppPaths.Data, "parts.txt"); } }

            internal sealed class Entry { public int Pid; public string Part = "", Target = "", Old = "", State = ""; }

            internal static List<Entry> Read()
            {
                var list = new List<Entry>();
                try
                {
                    if (!File.Exists(FilePath)) return list;
                    foreach (string line in File.ReadAllLines(FilePath))
                    {
                        string[] f = line.Split('\t');
                        if (f.Length < 3) continue;
                        int pid;
                        if (!int.TryParse(f[0], out pid)) continue;
                        list.Add(new Entry { Pid = pid, Part = f[1], Target = f[2], Old = f.Length > 3 ? f[3] : "", State = f.Length > 4 ? f[4] : "" });
                    }
                }
                catch { }
                return list;
            }

            static void Write(List<Entry> list)
            {
                for (int i = 0; i < 8; i++)
                {
                    try
                    {
                        Directory.CreateDirectory(AppPaths.Data);
                        if (list.Count == 0) { if (File.Exists(FilePath)) File.Delete(FilePath); return; }
                        string tmp = FilePath + ".new";
                        File.WriteAllLines(tmp, list.Select(e => e.Pid + "\t" + e.Part + "\t" + e.Target + "\t" + e.Old + "\t" + e.State));
                        File.Move(tmp, FilePath, true);
                        return;
                    }
                    catch { System.Threading.Thread.Sleep(30); }
                }
            }

            static void Change(string part, Action<List<Entry>, Entry> how)
            {
                lock (gate)
                {
                    var list = Read();
                    Entry e = list.FirstOrDefault(x => string.Equals(x.Part, part, StringComparison.OrdinalIgnoreCase));
                    how(list, e);
                    Write(list);
                }
            }

            // a part file is about to be made for this target (written BEFORE it is made)
            internal static void Begin(string part, string target)
            {
                Log("save: making " + part + " for " + target);
                Change(part, (list, e) => { if (e == null) list.Add(new Entry { Pid = Environment.ProcessId, Part = part, Target = target }); });
            }

            internal static void Old(string part, string old) { Change(part, (list, e) => { if (e != null) e.Old = old; }); }
            internal static void Moved(string part, string target) { Change(part, (list, e) => { if (e != null) e.State = "moved"; }); }
            internal static void Done(string part) { Change(part, (list, e) => { if (e != null) list.Remove(e); }); }
        }

        static readonly Regex PartName = new Regex(@"\.cutter-part-[0-9a-f]{6}\.[a-z0-9]{2,5}$", RegexOptions.IgnoreCase);

        static bool CutterRuns(int pid)
        {
            if (pid == Environment.ProcessId) return true;
            try
            {
                using (Process p = Process.GetProcessById(pid))
                    return p.ProcessName.Equals("Cutter", StringComparison.OrdinalIgnoreCase) || p.ProcessName.StartsWith("Underscore", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        // At the start: a save that was cut short (Cutter ended hard) is put right. Only what is in the parts list is ever
        // touched, and only when the Cutter that wrote it no longer runs. The old version is renamed back if the new one
        // never took its name; a part file goes to the Recycle Bin (never deleted). One line says what was done.
        // asIfDead: the tests treat their own entries as left by a Cutter that died.
        internal string RecoverLeftovers(bool asIfDead = false)
        {
            var said = new List<string>();
            foreach (Journal.Entry e in Journal.Read())
            {
                if (!asIfDead && CutterRuns(e.Pid)) continue;
                if (asIfDead && e.Pid != Environment.ProcessId && CutterRuns(e.Pid)) continue;
                try
                {
                    Log("start: a save was cut short: " + e.Part + " -> " + e.Target + (e.Old.Length > 0 ? " (old: " + e.Old + ")" : "") + (e.State.Length > 0 ? " [" + e.State + "]" : ""));
                    bool partThere = File.Exists(e.Part) && PartName.IsMatch(IOPath.GetFileName(e.Part));
                    bool oldThere = e.Old.Length > 0 && File.Exists(e.Old);
                    if (oldThere && !File.Exists(e.Target))
                    {
                        // it died between step 1 and step 2: the original gets its name back
                        Log("start: " + e.Old + " is renamed back " + e.Target);
                        File.Move(e.Old, e.Target, false);
                        said.Add(Lang.F("{0} is back as it was", IOPath.GetFileName(e.Target)));
                        oldThere = false;
                    }
                    else if (oldThere)
                        said.Add(Lang.F("the old version of {0} is kept as {1}", IOPath.GetFileName(e.Target), IOPath.GetFileName(e.Old)));
                    if (partThere)
                    {
                        long size = new FileInfo(e.Part).Length;
                        string room = recycle != null ? Bin.PathFits(e.Part) : Bin.Room(e.Part, size);
                        string why = room;
                        if (why.Length == 0)
                        {
                            Log("start: the unfinished " + e.Part + " goes to the Recycle Bin");
                            why = recycle != null ? recycle(e.Part) : Bin.Send(e.Part, new WindowInteropHelper(this).Handle);
                        }
                        said.Add(File.Exists(e.Part) ? Lang.F("an unfinished save is left as {0} ({1})", IOPath.GetFileName(e.Part), Why(why))
                                                     : Lang.F("an unfinished save of {0} went to the Recycle Bin", IOPath.GetFileName(e.Target)));
                    }
                    if (!File.Exists(e.Part) || !partThere) Journal.Done(e.Part);
                }
                catch (Exception ex) { Log("start: could not put right " + e.Part + ": " + ex.Message); said.Add(Lang.T("a save that was cut short could not be put right: see logs\\save.txt")); }
            }
            return said.Count == 0 ? "" : Lang.F("last time a save was cut short: {0}", string.Join("  ·  ", said.Distinct()));
        }
    }
}
