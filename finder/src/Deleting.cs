using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Finder
{
    // Deleting copies in the duplicates view: the ONE place the Finder changes something on the disk, on his click,
    // asked first every time (user, 2026-12-12). Only files, one by one, never a folder, never anything recursive.
    // His rule: 100% right, or it refuses. So (after the review, 2026-12-12):
    //   - at least one copy of every file stays, and that copy must be ANOTHER PHYSICAL FILE: a second name of a doomed
    //     file (hard link, subst drive, junction, mapped path) is not a keeper. Counted by identity, not by line.
    //   - at the "yes", for each copy, read fresh: it is still the file that was proven (identity, size, "changed" time
    //     AND the NTFS change time), its quick look (the same places as the proof) still matches, and a keeper of its
    //     group passes the same checks and is not the same file as anything being deleted. Else it is skipped and named.
    //   - refused places (Sizer's rules): Windows, Program Files, System Volume Information, $RECYCLE.BIN, anything
    //     reached through a link, network places; for the bin also what the bin cannot take or would destroy, and names
    //     ending in a space or a dot (Windows would recycle the file without the space / dot instead).
    public static class DupDelete
    {
        // how a file goes to the Recycle Bin / is deleted for good: the window test puts recorders here
        public static Func<string, IntPtr, string> Recycler = (path, owner) => Native.Recycle(path, owner);
        public static Func<string, string> Eraser = EraseFile;

        public static readonly string Warning = Lang.K("programs, games and mods often need their own copy where it is");     // shown through Lang.T
        internal static int SlowDownMs;         // the window test makes the whole re-read slow (per 1 MB), to stop it

        // for good: the read-only mark off, then that one file deleted (the exact \\?\ path). "" = done
        public static string EraseFile(string path)
        {
            try
            {
                string l = Store.Long(path);
                if (Directory.Exists(l)) return Lang.T("it is a folder: only files are deleted here");
                FileAttributes a = File.GetAttributes(l);
                if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(l, a & ~FileAttributes.ReadOnly);
                File.Delete(l);
                return File.Exists(l) ? Lang.T("Windows did not let it go: close programs that use it") : "";
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) == 32 || (ex.HResult & 0xFFFF) == 33) { return Lang.T("in use by another program"); }
            catch (UnauthorizedAccessException) { return Lang.T("Windows refused (no right to delete it)"); }
            catch (Exception ex) { return Native.PlainError(ex); }
        }

        static string Folder(Environment.SpecialFolder f)
        {
            try { return Environment.GetFolderPath(f).TrimEnd('\\'); } catch { return ""; }
        }

        static bool Inside(string child, string parent)
        {
            return parent.Length > 0 && (string.Equals(child, parent, StringComparison.OrdinalIgnoreCase) || child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
        }

        static string WhereNot(string p)
        {
            string root = Path.GetPathRoot(p) ?? "";
            if (root.Length == 0 || root.StartsWith(@"\\", StringComparison.Ordinal)) return Lang.T("network places are not deleted here");
            foreach (string part in p.Split('\\'))
                if (part.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) || part.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase)) return Lang.T("Windows needs it");
            foreach (string t in new[] { Folder(Environment.SpecialFolder.Windows), Folder(Environment.SpecialFolder.ProgramFiles), Folder(Environment.SpecialFolder.ProgramFilesX86) })
                if (Inside(p, t)) return Lang.T("it belongs to Windows or to installed programs");
            return "";
        }

        // a reason for the bin, then that "for good" works there: one sentence with a place
        static string OnlyForGood(string why) { return Lang.F("{0}: only \"delete for good\" works there", why); }

        // "" = it may be deleted here; else why not, in plain words (shown only: the code goes by "" or not). size: for
        // the bin's own limit
        public static string WhyNotPlace(string path, bool forGood, long size = 0)
        {
            string p;
            try { p = Path.IsPathFullyQualified(path) ? path : Path.GetFullPath(path); }      // a full path stays exact (a trailing space or dot is kept)
            catch { return Lang.T("not a valid path"); }
            string why = WhereNot(p);
            if (why.Length > 0) return why;
            string l = Store.Long(p);
            if (Directory.Exists(l)) return Lang.T("it is a folder: only files are deleted here");
            if (!File.Exists(l)) return Lang.T("it is not there any more");
            // only in the cloud: deleting it there deletes it on every device, and checking it would download it
            if (Native.InCloud(p)) return Lang.T("it is only in the cloud (OneDrive or the like): not deleted here");
            try { if ((File.GetAttributes(l) & FileAttributes.ReparsePoint) != 0) return Lang.T("it is a link: links are not deleted here"); } catch { return Lang.T("cannot read it"); }
            string real = Native.FinalPath(p);
            if (real == null) return Lang.T("cannot tell where it really is");
            if (!string.Equals(real, p, StringComparison.OrdinalIgnoreCase)) return Lang.F("it is reached through a link: not deleted here ({0})", real);
            if (!forGood)
            {
                string root = Path.GetPathRoot(p) ?? "";
                if (p.Length > 259) return OnlyForGood(Lang.T("the path is too long for the Recycle Bin"));
                // the bin is given a plain path, and Windows cuts a trailing space or dot off a name: with "a" and "a "
                // side by side, recycling "a " would take "a"
                foreach (string part in p.Substring(root.Length).Split('\\'))
                    if (part.Length > 0 && (part.EndsWith(" ", StringComparison.Ordinal) || part.EndsWith(".", StringComparison.Ordinal)))
                        return OnlyForGood(Lang.T("its name (or a folder on the way) ends in a space or a dot, and the Recycle Bin could take another file"));
                if (!Native.HasRecycleBin(root)) return OnlyForGood(Lang.T("that drive has no Recycle Bin"));
                string bin = Native.BinRefuses(root, size);
                if (bin.Length > 0) return OnlyForGood(bin);
            }
            return "";
        }

        // who the file at this path is right now; null = it cannot be opened
        public static (uint, ulong)? FreshIdentity(string path)
        {
            try
            {
                using (var fs = new FileStream(Store.Long(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1))
                {
                    uint vol;
                    ulong idx;
                    long len;
                    DateTime w;
                    if (!Native.FileIdentity(fs.SafeFileHandle, out vol, out idx, out len, out w)) return null;
                    return (vol, idx);
                }
            }
            catch { return null; }
        }

        // still the very file that was proven (identity, size, "changed" time and NTFS change time)?
        public static bool StillProven(DupCopy c, long size)
        {
            try
            {
                using (var fs = new FileStream(Store.Long(c.Path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1))
                {
                    uint vol;
                    ulong idx;
                    long len, change;
                    DateTime w;
                    if (!Native.FileIdentity(fs.SafeFileHandle, out vol, out idx, out len, out w, out change)) return false;
                    return len == size && w.Ticks == c.Ticks && vol == c.Volume && idx == c.Index && change != 0 && change == c.ChangeTicks;
                }
            }
            catch { return false; }
        }

        // its content still looks as proven (the quick look read again, the same places)
        public static bool SameLook(DupGroup g, DupCopy c)
        {
            if (g.Quick == null) return false;
            byte[] now = DupChecker.QuickLook(c.Path, g.Size, g.Samples);
            return now != null && now.AsSpan().SequenceEqual(g.Quick);
        }

        // the selection, group by group: "" = it may be asked; else why the whole selection is refused.
        // Counted by physical file (identity), not by line: a second name of a file being deleted does not keep it.
        public static string WhyNotSelection(IList<KeyValuePair<DupGroup, DupCopy>> chosen)
        {
            if (chosen.Count == 0) return Lang.T("select the copies to delete first");
            foreach (var g in chosen.GroupBy(x => x.Key))
            {
                var picked = new HashSet<DupCopy>(g.Select(x => x.Value));
                var doomedIds = new HashSet<(uint, ulong)>(picked.Select(c => (c.Volume, c.Index)));
                var rest = g.Key.Copies.Where(c => !picked.Contains(c)).ToList();
                if (rest.Count == 0)
                    return Lang.F("that would delete every copy of \"{0}\": unselect the one to keep", Path.GetFileName(g.Key.Copies[0].Path));
                if (!rest.Any(c => !doomedIds.Contains((c.Volume, c.Index))))
                {
                    DupCopy twin = rest[0];
                    DupCopy same = picked.First(c => c.Volume == twin.Volume && c.Index == twin.Index);
                    return Lang.F("\"{0}\" and \"{1}\" are the same file under two names: deleting one deletes the other. keep a copy that is another file", Path.GetFileName(same.Path), Path.GetFileName(twin.Path));
                }
            }
            return "";
        }

        // at the "yes", for one copy: "" = go; else why it is skipped. doomedIds = who every copy of this round is, read
        // fresh just now. lookChanged = its content is not what was proven (its group goes back to "not proven yet")
        // lookChanged = what was proven does not hold any more (a copy changed): the group goes back to "not proven yet",
        // in the list and in every sum at once. keeper = the copy that stays (for the whole-content check of "for good")
        public static string WhyNotNow(DupGroup g, DupCopy c, ICollection<DupCopy> doomed, ICollection<DupCopy> deletedAlready,
                                       ICollection<(uint, ulong)> doomedIds, bool forGood, out bool lookChanged, out DupCopy keeper)
        {
            lookChanged = false;
            keeper = null;
            string why = WhyNotPlace(c.Path, forGood, g.Size);
            if (why.Length > 0) return why;
            if (!StillProven(c, g.Size)) { lookChanged = Store.Exists(c.Path); return Lang.T("changed since it was checked: press update"); }
            if (!SameLook(g, c)) { lookChanged = true; return Lang.T("its content is not what was proven: verify it again"); }
            foreach (DupCopy k in g.Copies)
            {
                if (k == c || doomed.Contains(k) || deletedAlready.Contains(k)) continue;
                var id = FreshIdentity(k.Path);
                if (id == null || doomedIds.Contains(id.Value)) continue;       // the same file as one being deleted: not a keeper
                if (!StillProven(k, g.Size)) { if (Store.Exists(k.Path)) lookChanged = true; continue; }
                if (!SameLook(g, k)) { lookChanged = true; continue; }
                keeper = k;
                return "";
            }
            return Lang.T("the copy that was to stay is not there any more, changed, or is the same file: nothing of it deleted");
        }

        // the SHA-256 of the whole file, read once more ("delete for good" compares the copy and the one that stays
        // byte for byte this way). null = it could not be read; the stop answers between pieces
        public static byte[] WholeHash(string path, long size, System.Threading.CancellationToken ct, Action<long> read)
        {
            try
            {
                using (var fs = new FileStream(Store.Long(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan))
                using (var h = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256))
                {
                    if (fs.Length != size) return null;
                    var buf = new byte[1 << 20];
                    long at = 0;
                    while (at < size)
                    {
                        if (SlowDownMs > 0) ct.WaitHandle.WaitOne(SlowDownMs);
                        ct.ThrowIfCancellationRequested();
                        int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, size - at));
                        if (n <= 0) return null;
                        h.AppendData(buf, 0, n);
                        at += n;
                        read?.Invoke(n);
                    }
                    return h.GetHashAndReset();
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { return null; }
        }
    }
}
