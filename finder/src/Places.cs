using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Finder
{
    // What Finder asks Windows about a drive. Hooks, so the tests can say "this drive seeks" or "these two are one disk".
    public static class Drives
    {
        public static Func<string, bool?> Seeks = p => Native.HasSeekPenalty(p);     // true = hard disk, false = SSD, null = cannot tell
        public static Func<string, int> DiskOf = p => Native.DiskNumber(p);
        public static Func<string, uint> SerialOf = p => Native.VolumeSerial(p);
        public static Func<List<string>> Everywhere = () => Reader.FixedDrives();

        // cannot be told = a hard disk (few workers do no harm on an SSD; many workers make a hard disk seek)
        public static bool IsHdd(string place)
        {
            bool? s = null;
            try { s = Seeks(place); } catch { }
            return s != false;
        }

        public const int HddWorkers = 2;
        public static int SsdWorkers { get { return Math.Min(8, Math.Max(4, Environment.ProcessorCount / 2)); } }
    }

    // One drive (or the one chosen folder) of the place: what is searched now, and the reading that may be running.
    public sealed class Part
    {
        public string Place = "";
        public Store Store = new Store();           // what is searched now
        public Reader Reader;                       // a reading running now (null when none)
        public bool Waiting;                        // to be read, waiting for its disk (another part of the same hard disk is being read)
        public bool Replace;                        // an update: the old reading stays searchable until this one is complete
        public bool Hdd, Offline, Fresh;            // Fresh = read in this session
        public int Disk = -1;
        public uint Serial;
        public DateTime ReadAt = DateTime.MinValue; // local time of the reading being searched; MinValue = never read
        public string Note = "";                    // why a saved reading was not used (words, shown only)
        public bool NeverRead;                      // ... because there was none (what the code goes by)
        public int Batch;                           // which round of starting began its reading (tests)
        public bool Saving;
        public System.Threading.Tasks.Task SaveChain = System.Threading.Tasks.Task.CompletedTask;     // its saves, one after the other
        public long Denied;                         // folders Windows kept closed during its last reading
    }

    // The plain words of the status line and of the working line.
    public static class Words
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Age(DateTime readAt, DateTime now)
        {
            if (readAt == DateTime.MinValue) return Lang.T("never read");
            if (readAt.Date == now.Date) return Lang.F("read today {0}", readAt.ToString("HH:mm", Inv));
            if (readAt.Date == now.Date.AddDays(-1)) return Lang.F("read yesterday {0}", readAt.ToString("HH:mm", Inv));
            int days = (int)(now.Date - readAt.Date).TotalDays;
            if (days > 1 && days < 45) return Lang.N(days, "read {0} day ago", "read {0} days ago");
            return Lang.F("read on {0}", readAt.ToString("d MMM yyyy", Lang.Culture));
        }

        // units of time stay as they are in French too (s, min, h)
        public static string Elapsed(TimeSpan t)
        {
            if (t.TotalSeconds < 60) return Math.Max(0, (int)t.TotalSeconds) + " s";
            if (t.TotalMinutes < 60) return (int)t.TotalMinutes + " min";
            return (int)t.TotalHours + " h " + t.Minutes.ToString("00", Inv) + " min";
        }

        static bool IsDrive(string place) { return place.Length == 3 && place[1] == ':'; }

        static string Places(IEnumerable<Part> ps) { return string.Join(" ", ps.Select(p => IsDrive(p.Place) ? p.Place : Fmt.Middle(p.Place, 40))); }

        // how old what is searched is, and that "update" renews it
        public static string Status(IList<Part> parts, DateTime now)
        {
            var bits = new List<string>();
            var shown = parts.Where(p => !p.Offline && p.ReadAt != DateTime.MinValue && !(p.Reader != null && !p.Replace)).ToList();
            // the parts read at the same moment (the same words) are said together
            foreach (var g in shown.GroupBy(p => Age(p.ReadAt, now)))
            {
                var list = g.ToList();
                string age = Age(list[0].ReadAt, now);
                if (parts.Count == 1) bits.Add(age);
                else bits.Add(Places(list) + " " + age);
            }
            foreach (Part p in parts.Where(p => p.Offline))
                bits.Add((IsDrive(p.Place) ? Lang.F("{0} is not plugged in", p.Place) : Lang.F("{0} is not there", Fmt.Middle(p.Place, 40))) + (p.ReadAt != DateTime.MinValue ? " (" + Age(p.ReadAt, now) + ")" : ""));
            // (round 3) "update" is said by its own button and tooltip: the bottom line stays short and is never cut
            return string.Join("  ·  ", bits);
        }

        // where the reading is: which drive now, which are done, how many are left, the time so far
        public static string Work(IList<Part> parts, long things, TimeSpan elapsed)
        {
            var reading = parts.Where(p => p.Reader != null).ToList();
            int left = parts.Count(p => p.Waiting);
            if (reading.Count == 0 && left == 0) return "";
            var bits = new List<string>();
            if (reading.Count > 0)
                bits.Add(Lang.F("reading {0}", string.Join(", ", reading.Select(p => p.Hdd ? Lang.F("{0} (a slow drive)", IsDrive(p.Place) ? p.Place : Fmt.Middle(p.Place, 40)) : IsDrive(p.Place) ? p.Place : Fmt.Middle(p.Place, 40)))));
            var done = parts.Where(p => p.Fresh && p.Reader == null && !p.Waiting && !p.Offline).ToList();
            if (done.Count > 0 && parts.Count > 1) bits.Add(Fmt.Pl(done.Count, Lang.T("{0} done", "one"), Lang.T("{0} done"), Places(done)));
            if (left > 0) bits.Add(Fmt.Pl(left, Lang.T("{0} left", "one"), Lang.T("{0} left"), left));
            bits.Add(Fmt.Pl(things, Lang.T("{0} things", "one"), Lang.T("{0} things"), Fmt.N(things)));
            bits.Add(Elapsed(elapsed));
            return string.Join("  ·  ", bits);
        }
    }
}
