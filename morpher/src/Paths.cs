using System;
using System.IO;

namespace Morpher
{
    // A name that ends with a dot or a space is legal on the disk, but Windows' usual path handling (and .NET's, and
    // ffmpeg's) cuts that end off and then finds nothing. Such a path is kept EXACTLY as it came, and is opened through
    // the "\\?\" form, which Windows takes as it is.
    public static class ExactPath
    {
        const string Long = @"\\?\";

        // a part of the path (the file, or a folder on the way) ends with a dot or a space
        public static bool Odd(string p)
        {
            if (string.IsNullOrEmpty(p)) return false;
            foreach (string part in Strip(p).Split('\\', '/'))
            {
                if (part.Length == 0 || part == "." || part == "..") continue;
                char c = part[part.Length - 1];
                if (c == '.' || c == ' ') return true;
            }
            return false;
        }

        // the plain spelling of a "\\?\" path ("\\?\C:\a." -> "C:\a.", "\\?\UNC\pc\share" -> "\\pc\share"); others as they are
        public static string Strip(string p)
        {
            if (string.IsNullOrEmpty(p) || !p.StartsWith(Long, StringComparison.Ordinal)) return p ?? "";
            string rest = p.Substring(Long.Length);
            if (rest.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + rest.Substring(4);
            return rest.Length >= 2 && rest[1] == ':' ? rest : p;
        }

        // the path to open the file with: the "\\?\" form when a part of it ends with a dot or a space, else the path itself
        public static string Io(string p)
        {
            if (string.IsNullOrEmpty(p) || p.StartsWith(Long, StringComparison.Ordinal) || !Odd(p) || !Path.IsPathFullyQualified(p)) return p;
            return p.StartsWith(@"\\", StringComparison.Ordinal) ? Long + @"UNC\" + p.Substring(2) : Long + p.Replace('/', '\\');
        }

        // the absolute path in its plain spelling, WITHOUT cutting a trailing dot or space off any part (GetFullPath would)
        public static string Full(string p)
        {
            p = Strip(p);
            if (!Odd(p)) return Path.GetFullPath(p);
            if (Path.IsPathFullyQualified(p)) return p.Replace('/', '\\');
            return Path.Combine(Environment.CurrentDirectory, p.Replace('/', '\\'));
        }

        // the last part of the path (file or folder) ends with a dot or a space
        public static bool OddEnd(string p)
        {
            p = (p ?? "").TrimEnd('\\', '/');
            return p.Length > 0 && (p[p.Length - 1] == '.' || p[p.Length - 1] == ' ') && !p.EndsWith(@"\.", StringComparison.Ordinal) && p != ".";
        }

        // the name a result gets from it: what Windows itself shows as the name, without the dots and spaces at its end
        public static string Plain(string fileName) { return (fileName ?? "").TrimEnd('.', ' '); }
    }

    // Where things live.
    //   Data:    settings.json and logs\  -> next to the exe for the project build, %LOCALAPPDATA%\Morpher for a one-file exe
    //   Engines: the unpacked engines     -> next to the exe for the project build, %LOCALAPPDATA%\Underscore\engines otherwise
    // The hub (Underscore) points both at its own folders with Use(). Squeezer uses the same engines folder.
    internal static class AppPaths
    {
        static string data, engines;

        static bool OneFile { get { return string.IsNullOrEmpty(typeof(AppPaths).Assembly.Location); } }

        public static string Data { get { return data ?? (data = Make(OneFile ? Path.Combine(Local, "Morpher") : AppContext.BaseDirectory)); } }
        public static string Engines { get { return engines ?? (engines = OneFile ? Path.Combine(Local, "Underscore", "engines") : Path.Combine(AppContext.BaseDirectory, "engines")); } }

        static string Local { get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } }

        static string Make(string dir)
        {
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }

        public static void Use(string dataDir, string enginesDir)
        {
            data = Make(dataDir);
            engines = enginesDir;
        }
    }
}
