using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Squeezer
{
    // 7-Zip's small console engine (7zr.exe: the .7z format only). It travels INSIDE the program; the first time it is
    // needed on a PC it is unpacked into the engines folder and checked against the hash of the file that was
    // downloaded from the author's repository and verified.
    internal static class SevenZip
    {
        public const string Version = "26.06";
        public const long Size = 600064;
        public const string Sha256 = "E80DB2DAD715A6C5ADABE292D31ED54E11F4E9B99CA349827B50573B175891BC";

        static string found;
        static readonly object gate = new object();

        public sealed class Result
        {
            public int ExitCode = -1;
            public string Errors = "";
            public List<string> Lines = new List<string>();      // what it printed, when asked to keep it
        }

        public static string Folder { get { return Path.Combine(Morpher.AppPaths.Engines, "7zr-" + Version); } }

        static bool Good(string exe)
        {
            try { var f = new FileInfo(exe); return f.Exists && f.Length == Size; }
            catch { return false; }
        }

        public static string Find()
        {
            lock (gate)
            {
                if (found != null && File.Exists(found)) return found;
                string exe = Path.Combine(Folder, "7zr.exe");
                if (!Good(exe)) UnpackTo(Folder);
                if (!Good(exe)) throw new Exception(Lang.F("the packer (7-Zip) could not be unpacked into {0}", Folder));
                return found = exe;
            }
        }

        public static void UnpackTo(string dir)
        {
            Directory.CreateDirectory(dir);
            string exe = Path.Combine(dir, "7zr.exe");
            string tmp = Path.Combine(dir, "7zr." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".part");
            try
            {
                using (Stream s = typeof(SevenZip).Assembly.GetManifestResourceStream("7zr.exe"))
                {
                    if (s == null) throw new Exception(Lang.T("the packer (7-Zip) is missing from the program"));
                    byte[] all;
                    using (var m = new MemoryStream()) { s.CopyTo(m); all = m.ToArray(); }
                    if (!string.Equals(Convert.ToHexString(SHA256.HashData(all)), Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new Exception(Lang.T("the packer (7-Zip) inside the program is damaged (its hash is wrong)"));
                    File.WriteAllBytes(tmp, all);
                }
                try
                {
                    if (File.Exists(exe) && !Good(exe)) File.Delete(exe);
                    File.Move(tmp, exe, false);
                }
                catch (IOException) { }                 // another copy unpacked it first
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        // Runs 7zr. 'started' gets the process (to pause or stop it), 'progress' the percent it prints.
        public static Result Run(IList<string> args, Action<Process> started = null, Action<int> progress = null, bool keep = false)
        {
            var r = new Result();
            var errors = new StringBuilder();
            var psi = new ProcessStartInfo(Find())
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true,
                StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-sccUTF-8");
            foreach (string a in args) psi.ArgumentList.Add(a);
            using (Process p = Process.Start(psi))
            {
                Morpher.Native.TieToUs(p);
                try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                try { p.StandardInput.Close(); } catch { }          // a question (a password...) gets "no answer" at once instead of waiting for ever
                p.ErrorDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) lock (errors) { if (errors.Length < 20000) errors.AppendLine(e.Data.Trim()); } };
                p.BeginErrorReadLine();
                started?.Invoke(p);
                // progress comes as " 42% ..." rewritten in place: split on every kind of line end
                var line = new StringBuilder();
                var buf = new char[512];
                int n;
                while ((n = p.StandardOutput.Read(buf, 0, buf.Length)) > 0)
                {
                    for (int i = 0; i < n; i++)
                    {
                        char c = buf[i];
                        if (c != '\r' && c != '\n' && c != '\b') { line.Append(c); continue; }
                        if (line.Length == 0) continue;
                        string text = line.ToString();
                        line.Clear();
                        string t = text.TrimStart();
                        int pct = t.IndexOf('%');
                        int value;
                        if (pct > 0 && pct <= 3 && int.TryParse(t.Substring(0, pct), out value)) progress?.Invoke(Math.Max(0, Math.Min(100, value)));
                        else if (keep) r.Lines.Add(text);
                    }
                }
                if (keep && line.Length > 0) r.Lines.Add(line.ToString());
                p.WaitForExit();
                r.ExitCode = p.ExitCode;
            }
            lock (errors) r.Errors = errors.ToString();
            return r;
        }
    }
}
