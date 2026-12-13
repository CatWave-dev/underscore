using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;

namespace Underscore
{
    // One tool of the family. To add a tool: give it an Entry.cs, add its files to Underscore.csproj, add it here.
    public sealed class ToolInfo
    {
        public string Id;          // "hauler": used on the command line, for file names, for its data folder
        public string Name;        // "Hauler"
        public string Glyph;       // the character before the "_" in its icon
        public string Color;       // its colour
        public string Tagline;     // English (Lang.K): shown through Lang.T
        public string About;       // English (Lang.K): shown through Lang.T
        // application, its arguments, its data folder, the path of this exe -> the window (or null)
        public Func<Application, string[], string, string, Window> Start;
    }

    public static class Tools
    {
        public static readonly List<ToolInfo> All = new List<ToolInfo>
        {
            new ToolInfo
            {
                Id = "hauler", Name = "Hauler", Glyph = ">", Color = "#37F58B", Tagline = Lang.K("copy and move, fast"),
                About = Lang.K("Files and folders, each to its own place. Many files at once, a real time estimate, pause, stop. A move keeps the original until the copy is checked."),
                Start = (app, args, data, exe) => { Hauler.AppPaths.Use(data); return Hauler.Entry.Start(app, args); }
            },
            new ToolInfo
            {
                Id = "sizer", Name = "Sizer", Glyph = "%", Color = "#FFC857", Tagline = Lang.K("what fills the drive"),
                About = Lang.K("Scans a drive fast, shows what takes the space and what looks like junk. Hands it to Hauler to move it, or deletes to the Recycle Bin."),
                Start = (app, args, data, exe) =>
                {
                    Sizer.AppPaths.Use(data);
                    Sizer.HubLink.Exe = exe;
                    Sizer.HubLink.Prefix = new[] { "--tool", "hauler" };
                    return Sizer.Entry.Start(app, args);
                }
            },
            new ToolInfo
            {
                Id = "morpher", Name = "Morpher", Glyph = "~", Color = "#B48CFF", Tagline = Lang.K("turn any file into another"),
                About = Lang.K("Video, sound, pictures, gifs, subtitles: drop files, pick what they become. Copied as it is when it fits, the graphics card for video, never overwrites."),
                Start = (app, args, data, exe) =>
                {
                    // settings in the tool's own data folder; the unpacked engine next to the data of all tools
                    string root = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(data)) ?? data;
                    Morpher.AppPaths.Use(data, System.IO.Path.Combine(root, "engines"));
                    return Morpher.Entry.Start(app, args);
                }
            },
            new ToolInfo
            {
                Id = "squeezer", Name = "Squeezer", Glyph = "<", Color = "#FF8A4C", Tagline = Lang.K("make files and folders smaller"),
                About = Lang.K("Folders into .7z or .zip, archives back into folders, and pictures, gifs, video and sound down to the size you need. Checked, never overwrites."),
                Start = (app, args, data, exe) =>
                {
                    // its own settings; the engines (7-Zip, and Morpher's ffmpeg for media) in the family's engines folder
                    string root = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(data)) ?? data;
                    Squeezer.AppPaths.Use(data);
                    Morpher.AppPaths.Use(System.IO.Path.Combine(root, "data", "morpher"), System.IO.Path.Combine(root, "engines"));
                    return Squeezer.Entry.Start(app, args);
                }
            },
            new ToolInfo
            {
                Id = "cutter", Name = "Cutter", Glyph = "/", Color = "#4DD8FF", Tagline = Lang.K("cut, join and fix"),
                About = Lang.K("A simple editor: cut, move and join clips, add words, pictures on top, sound and effects. Also crops and resizes pictures."),
                Start = (app, args, data, exe) =>
                {
                    string root = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(data)) ?? data;
                    Cutter.AppPaths.Use(data);
                    Morpher.AppPaths.Use(System.IO.Path.Combine(root, "data", "morpher"), System.IO.Path.Combine(root, "engines"));
                    return Cutter.Entry.Start(app, args);
                }
            },
            new ToolInfo
            {
                Id = "renamer", Name = "Renamer", Glyph = "#", Color = "#FF7AD9", Tagline = Lang.K("rename many files at once"),
                About = Lang.K("Type the new name once: a number, the old name, the date or random letters do the rest. Every name is shown first, nothing is replaced, undo puts it back."),
                Start = (app, args, data, exe) => { Renamer.AppPaths.Use(data); return Renamer.Entry.Start(app, args); }
            },
            new ToolInfo
            {
                Id = "finder", Name = "Finder", Glyph = "?", Color = "#5EEAD4", Tagline = Lang.K("find a file by its name"),
                About = Lang.K("Reads a drive or a folder once, then finds as you type: any words of the name, in any order. Also lists duplicates, and proves the ones you pick."),
                Start = (app, args, data, exe) =>
                {
                    Finder.AppPaths.Use(data);
                    Finder.HubLink.Exe = exe;
                    return Finder.Entry.Start(app, args);
                }
            },
            new ToolInfo
            {
                Id = "caster", Name = "Caster", Glyph = "+", Color = "#6BA8FF", Tagline = Lang.K("all your screens in one picture"),
                About = Lang.K("Every screen live in one picture for Discord: all, one, the one your pointer is on, or your own layout. You share \"caster \u00B7 stream\"; this window is its remote."),
                Start = (app, args, data, exe) => { Caster.AppPaths.Use(data); return Caster.Entry.Start(app, args); }
            }
        };

        public static ToolInfo Find(string id)
        {
            foreach (ToolInfo t in All) if (string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) return t;
            return null;
        }
    }

    internal static class Native
    {
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

        // Gives this process its own button on the taskbar (otherwise every tool would pile up under the hub's).
        public static void SetAppId(string id)
        {
            try { SetCurrentProcessExplicitAppUserModelID(id); } catch { }
        }

        // a few words for whoever started us from a console (the program itself has no console window)
        [DllImport("kernel32.dll")]
        static extern bool AttachConsole(int processId);

        public static void TellConsole(string text)
        {
            try
            {
                if (!AttachConsole(-1)) return;
                using (var err = new System.IO.StreamWriter(Console.OpenStandardError()) { AutoFlush = true }) err.WriteLine(Environment.NewLine + text);
            }
            catch { }
        }
    }
}
