using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using FfmpegPack;

namespace Morpher
{
    // The engine. ffmpeg.exe travels INSIDE the program (assembly FfmpegPack); the first time it is needed on a PC it is
    // unpacked into the engines folder and checked against the hash of the build that was downloaded and verified.
    internal static class Ffmpeg
    {
        public const string Version = Pack.Version;           // constants: no load of the big assembly
        static string found;
        static readonly object gate = new object();

        public sealed class Result
        {
            public int ExitCode = -1;
            public string Errors = "";       // what ffmpeg wrote on its error stream (the end of it)
        }

        public static string Folder { get { return Path.Combine(AppPaths.Engines, "ffmpeg-" + Version); } }

        static bool Good(string exe)
        {
            try { var f = new FileInfo(exe); return f.Exists && f.Length == Pack.Size; }
            catch { return false; }
        }

        // the path of a working ffmpeg.exe; unpacks it when it is not there yet ('say' is told so: it takes a second)
        public static string Find(Action<string> say = null)
        {
            lock (gate)
            {
                if (found != null && File.Exists(found)) return found;
                string exe = Path.Combine(Folder, "ffmpeg.exe");
                if (!Good(exe))
                {
                    say?.Invoke(Lang.F("unpacking the converter, one time only (ffmpeg {0})", Version));
                    UnpackTo(Folder);
                }
                if (!Good(exe)) throw new Exception(Lang.F("the converter (ffmpeg) could not be unpacked into {0}", Folder));
                return found = exe;
            }
        }

        // writes ffmpeg.exe and its licence into dir. The copy is hashed while it is written.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void UnpackTo(string dir)
        {
            Directory.CreateDirectory(dir);
            string exe = Path.Combine(dir, "ffmpeg.exe");
            string tmp = Path.Combine(dir, "ffmpeg." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".part");
            try
            {
                using (Stream s = Pack.Open("ffmpeg.exe"))
                {
                    if (s == null) throw new Exception(Lang.T("the converter is missing from the program"));
                    using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
                    using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                    {
                        byte[] buf = new byte[1 << 20];
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0)
                        {
                            f.Write(buf, 0, n);
                            sha.AppendData(buf, 0, n);
                        }
                        if (!string.Equals(Convert.ToHexString(sha.GetHashAndReset()), Pack.Sha256, StringComparison.OrdinalIgnoreCase))
                            throw new Exception(Lang.T("the converter inside the program is damaged (its hash is wrong)"));
                    }
                }
                try
                {
                    if (File.Exists(exe) && !Good(exe)) File.Delete(exe);       // a half-written one from before
                    File.Move(tmp, exe, false);
                }
                catch (IOException) { }                                         // another Morpher unpacked it first
                try
                {
                    using (Stream s = Pack.Open("ffmpeg-LICENSE.txt"))
                    using (var f = File.Create(Path.Combine(dir, "ffmpeg-LICENSE.txt"))) s.CopyTo(f);
                }
                catch { }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        static Process Start(IList<string> args, bool wantOutput, string workDir = null)
        {
            var psi = new ProcessStartInfo(Find())
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = false,
                StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8
            };
            foreach (string a in args) psi.ArgumentList.Add(a);
            if (!string.IsNullOrEmpty(workDir)) psi.WorkingDirectory = workDir;
            Process p = Process.Start(psi);
            Native.TieToUs(p);
            return p;
        }

        public const string TooLong = "it took too long to answer";

        // Runs ffmpeg and returns everything it wrote on its error stream (that is where "ffmpeg -i" describes a file).
        public static Result Capture(IList<string> args, int timeoutMs = 30000)
        {
            var r = new Result();
            var text = new StringBuilder();
            using (Process p = Start(args, false))
            {
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (text) { if (text.Length < 400000) text.AppendLine(e.Data); } };
                p.OutputDataReceived += (s, e) => { };
                p.BeginErrorReadLine();
                p.BeginOutputReadLine();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(true); } catch { }
                    r.Errors = TooLong;
                    return r;
                }
                p.WaitForExit();                    // lets the last lines arrive
                r.ExitCode = p.ExitCode;
            }
            lock (text) r.Errors = text.ToString();
            return r;
        }

        // Runs a conversion. 'started' gets the process (to pause or stop it); 'progress' gets the seconds of media
        // written so far, the size of the output so far, and the speed (1.0 = as fast as it plays).
        public static Result Run(IList<string> args, Action<Process> started, Action<double, long, double> progress, string workDir = null)
        {
            var r = new Result();
            var tail = new Queue<string>();
            var full = new List<string> { "-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-progress", "pipe:1", "-nostats", "-stats_period", "0.25" };
            full.AddRange(args);
            using (Process p = Start(full, true, workDir))
            {
                try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }      // the PC stays usable
                p.ErrorDataReceived += (s, e) =>
                {
                    if (string.IsNullOrWhiteSpace(e.Data)) return;
                    lock (tail) { tail.Enqueue(e.Data.Trim()); while (tail.Count > 25) tail.Dequeue(); }
                };
                p.BeginErrorReadLine();
                started?.Invoke(p);
                double seconds = 0, speed = 0;
                long size = 0;
                string line;
                while ((line = p.StandardOutput.ReadLine()) != null)
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq), val = line.Substring(eq + 1).Trim();
                    if (key == "out_time_us") { long us; if (long.TryParse(val, out us) && us > 0) seconds = us / 1e6; }
                    else if (key == "total_size") { long b; if (long.TryParse(val, out b)) size = b; }
                    else if (key == "speed") { double x; if (double.TryParse(val.TrimEnd('x'), NumberStyles.Float, CultureInfo.InvariantCulture, out x)) speed = x; }
                    else if (key == "progress") progress?.Invoke(seconds, size, speed);
                }
                p.WaitForExit();
                r.ExitCode = p.ExitCode;
            }
            lock (tail) r.Errors = string.Join("\n", tail);
            return r;
        }
    }
}
