// The words of the Underscore family, in more than one language.
//
// ONE file for every tool: each tool's project links it (see its .csproj), the hub compiles it once.
// How to use it, the French style and the family's word list: F:\underscore\docs\FRENCH.md
//
//   Lang.T("copy")                        the words in the current language; the English itself when there are none
//   Lang.T("open", "verb")                one English word with two meanings: the table then holds "open##verb"
//   Lang.F("{0} of {1} done", a, b)       words with places for values
//   Lang.N(n, "{0} file", "{0} files")    one or many, by the language's own rule (French: 0 and 1 are "one")
//   Lang.N(n, "{0} renamed", "{0} renamed")  the same English twice: the table may hold "...##one" and "...##many"
//   Lang.K("copy")                        gives "copy" back as it is: marks a text that is translated later with T(...)
//   Lang.Apply(window)                    right after InitializeComponent(): every fixed text of the layout
//   {w:T 'words'}                         in a layout, for text inside a template or a style (Apply does not reach it)
//
// English is the key and stays in the code. Every other language is a table of pairs (the English exactly as the
// code has it, then the words), added by a file of the tool itself (Fr.cs) with Lang.Add("fr", ...).
//
// Rules that keep it safe:
//   - Only FIXED text goes through here. A file name, a path, anything the user typed or a disk holds is never
//     looked up: Apply runs once, before any data is on screen, and T / F / N are only called with text from the code.
//   - What is shown is never used as a key by the program (no `if (button.Content == "pause")`, nothing shown is
//     stored in a settings file): the same code must behave the same in every language.
//   - Words that fail (a table with a wrong {place}) fall back to the English: a translation can never break a tool.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Markup;

public static class Lang
{
    // the languages there are words for, English first
    public static readonly string[] All = { "en", "fr" };
    public const string EnvName = "UNDERSCORE_LANG";          // a test says which language it wants: en or fr
    public const string FileName = "language.txt";            // the stored choice: one word, in the data folder of all tools

    public static string NameOf(string code) { return Clean(code) == "fr" ? "Français" : "English"; }

    static readonly object gate = new object();
    static readonly Dictionary<string, Dictionary<string, string>> tables = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
    static Dictionary<string, string> now;                    // the table of the current language; null = English
    static string current = "en";
    static CultureInfo culture;

    // for tests
    public static bool Watch;                                 // remember every text asked for that has no words
    public static readonly HashSet<string> Misses = new HashSet<string>(StringComparer.Ordinal);
    public static readonly List<string> Clashes = new List<string>();     // one English text given two different words

    public static string Current { get { return current; } }
    public static bool IsEnglish { get { return now == null; } }

    // "fr-CH" -> "fr", "FR" -> "fr"; a language there are no words for -> null
    public static string Clean(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        string c = code.Trim().ToLowerInvariant();
        int cut = c.IndexOfAny(new[] { '-', '_' });
        if (cut > 0) c = c.Substring(0, cut);
        foreach (string a in All) if (a == c) return a;
        return null;
    }

    public static void Set(string code)
    {
        string c = Clean(code) ?? "en";
        lock (gate)
        {
            current = c;
            Dictionary<string, string> t = null;
            if (c != "en") tables.TryGetValue(c, out t);
            now = t;
            culture = null;
        }
    }

    // the display language of this Windows, when there are words for it; English otherwise
    public static string FromWindows()
    {
        try { return Clean(CultureInfo.CurrentUICulture.Name) ?? Clean(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) ?? "en"; }
        catch { return "en"; }
    }

    // Which language a start uses: what a test asks for (the environment), else the stored choice, else Windows' own.
    // `file` may be null (a tool started on its own has no stored choice).
    public static string Start(string file)
    {
        string c = null;
        try { c = Clean(Environment.GetEnvironmentVariable(EnvName)); } catch { }
        if (c == null) c = Read(file);
        if (c == null) c = FromWindows();
        Set(c);
        return c;
    }

    // the stored choice, or null when there is none (or it cannot be read)
    public static string Read(string file)
    {
        try { if (!string.IsNullOrEmpty(file) && File.Exists(file)) return Clean(File.ReadAllText(file)); } catch { }
        return null;
    }

    public static bool Write(string file, string code)
    {
        try
        {
            string folder = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            File.WriteAllText(file, Clean(code) ?? "en");
            return true;
        }
        catch { return false; }
    }

    // ---- tables ----------------------------------------------------------------------------------------------

    // pairs: English, words, English, words, ... The same English twice with the same words is fine; with other
    // words it is a clash (the first stays, a test reports it).
    public static void Add(string code, params string[] pairs)
    {
        string c = Clean(code);
        if (c == null || c == "en" || pairs == null) return;
        lock (gate)
        {
            Dictionary<string, string> t;
            if (!tables.TryGetValue(c, out t)) tables[c] = t = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                string en = pairs[i], w = pairs[i + 1];
                if (en == null || w == null) continue;
                w = Tidy(c, w);
                string old;
                if (t.TryGetValue(en, out old))
                {
                    if (old != w) Clashes.Add(c + ": \"" + en + "\" is \"" + old + "\" in one table and \"" + w + "\" in another");
                    continue;
                }
                t[en] = w;
            }
            if (pairs.Length % 2 != 0) Clashes.Add(c + ": a table with an odd number of texts (the last one: \"" + pairs[pairs.Length - 1] + "\")");
            if (c == current) now = t;
        }
    }

    // French puts a space before : ; ! ? % and inside « »: it must never be where a line breaks, so it is made
    // a no-break space here. The tables are written with ordinary spaces.
    static string Tidy(string code, string w)
    {
        if (code != "fr" || w.IndexOf(' ') < 0) return w;
        var b = new StringBuilder(w);
        for (int i = 0; i + 1 < b.Length; i++)
        {
            if (b[i] != ' ') continue;
            char next = b[i + 1];
            bool endsHere = i + 2 >= b.Length || b[i + 2] == ' ' || b[i + 2] == '\n' || b[i + 2] == ')' || b[i + 2] == ']';
            if (next == '»' || ((next == ':' || next == ';' || next == '!' || next == '?' || next == '%') && endsHere)) b[i] = '\u00A0';
            else if (i > 0 && b[i - 1] == '«') b[i] = '\u00A0';
        }
        return b.ToString();
    }

    public static bool Has(string english)
    {
        var t = now;
        return t == null || (english != null && t.ContainsKey(english));
    }

    // every pair of a language (for tests)
    public static List<KeyValuePair<string, string>> Table(string code)
    {
        var all = new List<KeyValuePair<string, string>>();
        lock (gate)
        {
            Dictionary<string, string> t;
            if (tables.TryGetValue(Clean(code) ?? "", out t)) all.AddRange(t);
        }
        return all;
    }

    // ---- words -----------------------------------------------------------------------------------------------

    public static string K(string english) { return english; }

    public static string T(string english)
    {
        var t = now;
        if (t == null || english == null) return english;
        string w;
        if (t.TryGetValue(english, out w)) return w;
        Miss(english);
        return english;
    }

    public static string T(string english, string meaning)
    {
        var t = now;
        if (t == null || english == null) return english;
        string w;
        if (t.TryGetValue(english + "##" + meaning, out w) || t.TryGetValue(english, out w)) return w;
        Miss(english + "##" + meaning);
        return english;
    }

    // values are put in as they are given (numbers the invariant way): format a number first, with Num or Count,
    // when it should read the language's way
    public static string F(string english, params object[] values)
    {
        string w = T(english);
        try { return string.Format(CultureInfo.InvariantCulture, w, values); }
        catch (FormatException)
        {
            try { return string.Format(CultureInfo.InvariantCulture, english, values); } catch { return english; }
        }
    }

    // one or many. {0} is the number itself unless values are given (then they are used as they are).
    // When the English is the same for both ("{0} renamed"), a table may still hold two forms:
    // "{0} renamed##one" and "{0} renamed##many" (plain "{0} renamed" is used when it holds neither).
    public static string N(long n, string one, string many, params object[] values)
    {
        bool single = current == "fr" ? (n >= -1 && n <= 1) : (n == 1 || n == -1);
        object[] v = (values == null || values.Length == 0) ? new object[] { n } : values;
        if (one != many) return F(single ? one : many, v);
        string w = T(one, single ? "one" : "many");
        try { return string.Format(CultureInfo.InvariantCulture, w, v); }
        catch (FormatException)
        {
            try { return string.Format(CultureInfo.InvariantCulture, one, v); } catch { return one; }
        }
    }

    static void Miss(string english)
    {
        if (!Watch || !HasLetter(english)) return;
        lock (Misses) Misses.Add(english);
    }

    static bool HasLetter(string s)
    {
        if (s == null) return false;
        foreach (char ch in s) if (char.IsLetter(ch)) return true;
        return false;
    }

    // ---- numbers, sizes, dates -------------------------------------------------------------------------------

    public static string Dec { get { return current == "fr" ? "," : "."; } }              // 1.5 / 1,5
    public static string Sep { get { return current == "fr" ? "\u00A0" : ","; } }          // 1,234 / 1 234

    // month and day NAMES in the language. Not for whole dates: keep the tool's own way of writing a date.
    public static CultureInfo Culture
    {
        get
        {
            var c = culture;
            if (c == null) culture = c = CultureInfo.GetCultureInfo(current == "fr" ? "fr-FR" : "en-US");
            return c;
        }
    }

    public static string Num(double v, int decimals)
    {
        string s = v.ToString("N" + Math.Max(0, decimals), CultureInfo.InvariantCulture);
        if (current != "fr") return s;
        return s.Replace(',', '\u0001').Replace('.', ',').Replace('\u0001', '\u00A0');
    }

    public static string Count(long n) { return Num(n, 0); }

    // "MB" -> "Mo", "GB/s" -> "Go/s", "B" -> "o" in French; anything else stays as it is
    public static string Unit(string unit)
    {
        if (current != "fr" || string.IsNullOrEmpty(unit)) return unit;
        int b = unit.IndexOf('B');
        if (b < 0 || b > 1) return unit;
        if (b == 1 && "KMGTkmgt".IndexOf(unit[0]) < 0) return unit;
        if (b + 1 < unit.Length && char.IsLetter(unit[b + 1])) return unit;                // "Bps", "Mbps" are not bytes
        return unit.Substring(0, b) + "o" + unit.Substring(b + 1);
    }

    // "42" -> "42%" / "42 %"
    public static string Pct(string number) { return number + (current == "fr" ? "\u00A0%" : "%"); }

    // what somebody typed as a number, in either way of writing: "1.5", "1,5", "1 500", "1'500", "1,500.5"
    public static bool TryNumber(string typed, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(typed)) return false;
        var b = new StringBuilder();
        foreach (char ch in typed.Trim()) if (ch != ' ' && ch != '\u00A0' && ch != '\u202F' && ch != '\'' && ch != '’') b.Append(ch);
        string s = b.ToString();
        int comma = s.LastIndexOf(','), dot = s.LastIndexOf('.');
        if (comma >= 0 && dot >= 0)
        {
            // both: the last one is the decimal sign, the other one groups
            if (comma > dot) s = s.Replace(".", "").Replace(',', '.'); else s = s.Replace(",", "");
        }
        else if (comma >= 0)
        {
            // one comma with exactly three digits behind it and digits before it groups in English ("1,500")
            bool groups = current != "fr" && s.IndexOf(',') == comma && s.Length - comma - 1 == 3 && comma > 0;
            s = groups ? s.Replace(",", "") : s.Replace(',', '.');
        }
        else if (dot >= 0 && current == "fr")
        {
            // French: "1.500" groups, "1.5" is a decimal
            bool groups = s.IndexOf('.') == dot && s.Length - dot - 1 == 3 && dot > 0;
            if (groups) s = s.Replace(".", "");
        }
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    // a size unit somebody typed, in either language: "mo" -> "MB", "Go" -> "GB", "kb" -> "KB"; null when it is none
    public static string ReadUnit(string typed)
    {
        if (string.IsNullOrWhiteSpace(typed)) return null;
        string u = typed.Trim().ToLowerInvariant();
        switch (u)
        {
            case "b": case "o": return "B";
            case "kb": case "ko": case "k": return "KB";
            case "mb": case "mo": case "m": return "MB";
            case "gb": case "go": case "g": return "GB";
            case "tb": case "to": case "t": return "TB";
        }
        return null;
    }

    // ---- a layout --------------------------------------------------------------------------------------------

    // Call it once, right after InitializeComponent() and before anything is put on screen from the code: every
    // fixed text the layout holds (texts, button words, tool tips, headers, menu lines, the window's title) gets the
    // language's words. Text that comes from a binding is left alone. Text inside a template or a style is not
    // reached: write {w:T 'words'} there. In English it does nothing.
    public static void Apply(DependencyObject root)
    {
        if (root == null || now == null) return;
        Walk(root, new HashSet<object>());
    }

    static string Fixed(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        var t = now;
        string w;
        if (t != null && t.TryGetValue(s, out w)) return w;
        Miss(s);
        return s;
    }

    static void Walk(object o, HashSet<object> seen)
    {
        var d = o as DependencyObject;
        if (d == null || !seen.Add(d)) return;

        var win = d as Window;
        if (win != null && !BindingOperations.IsDataBound(win, Window.TitleProperty)) win.Title = Fixed(win.Title);

        var fe = d as FrameworkElement;
        if (fe != null)
        {
            Tip(fe, FrameworkElement.ToolTipProperty, seen);
            if (fe.ContextMenu != null) Walk(fe.ContextMenu, seen);
        }
        var fce = d as FrameworkContentElement;
        if (fce != null)
        {
            Tip(fce, FrameworkContentElement.ToolTipProperty, seen);
            if (fce.ContextMenu != null) Walk(fce.ContextMenu, seen);
        }

        // a text block with plain text gives that text as its only child; one made of runs gives the runs
        bool children = false;
        foreach (object c in LogicalTreeHelper.GetChildren(d)) if (c is DependencyObject) { children = true; break; }

        var tb = d as TextBlock;
        if (tb != null && !children && !BindingOperations.IsDataBound(tb, TextBlock.TextProperty)) tb.Text = Fixed(tb.Text);
        var run = d as Run;
        if (run != null && !BindingOperations.IsDataBound(run, Run.TextProperty)) run.Text = Fixed(run.Text);

        var cc = d as ContentControl;
        if (cc != null && cc.Content is string && !BindingOperations.IsDataBound(cc, ContentControl.ContentProperty)) cc.Content = Fixed((string)cc.Content);
        var hcc = d as HeaderedContentControl;
        if (hcc != null && hcc.Header is string && !BindingOperations.IsDataBound(hcc, HeaderedContentControl.HeaderProperty)) hcc.Header = Fixed((string)hcc.Header);
        var hic = d as HeaderedItemsControl;
        if (hic != null && hic.Header is string && !BindingOperations.IsDataBound(hic, HeaderedItemsControl.HeaderProperty)) hic.Header = Fixed((string)hic.Header);

        var lv = d as ListView;
        if (lv != null)
        {
            var gv = lv.View as GridView;
            if (gv != null)
                foreach (GridViewColumn col in gv.Columns)
                {
                    if (col.Header is string) col.Header = Fixed((string)col.Header);
                    else Walk(col.Header, seen);
                }
        }
        var dg = d as DataGrid;
        if (dg != null)
            foreach (DataGridColumn col in dg.Columns)
            {
                if (col.Header is string) col.Header = Fixed((string)col.Header);
                else Walk(col.Header, seen);
            }

        if (!children) return;
        var next = new List<object>();
        foreach (object c in LogicalTreeHelper.GetChildren(d)) next.Add(c);
        foreach (object c in next) Walk(c, seen);
    }

    static void Tip(DependencyObject d, DependencyProperty p, HashSet<object> seen)
    {
        if (BindingOperations.IsDataBound(d, p)) return;
        object tip = d.ReadLocalValue(p);
        if (tip is string) d.SetValue(p, Fixed((string)tip));
        else if (tip is DependencyObject) Walk(tip, seen);
    }

    // ---- for tests -------------------------------------------------------------------------------------------

    // What is wrong with the tables themselves. Empty = fine. (Whether every text of the code HAS words is checked
    // from the sources, by tools\words.ps1.)
    public static List<string> Check()
    {
        var bad = new List<string>();
        lock (gate)
        {
            bad.AddRange(Clashes);
            foreach (var lang in tables)
                foreach (var p in lang.Value)
                {
                    string en = p.Key, w = p.Value;
                    int mark = en.IndexOf("##", StringComparison.Ordinal);
                    if (mark >= 0) en = en.Substring(0, mark);
                    string where = lang.Key + ": \"" + Show(p.Key) + "\" -> \"" + Show(w) + "\": ";
                    if (en.Trim().Length > 0 && w.Trim().Length == 0) { bad.Add(where + "no words"); continue; }
                    if (Places(en) != Places(w)) bad.Add(where + "the {places} differ (" + Places(en) + " / " + Places(w) + ")");
                    if (Edge(en, true) != Edge(w, true)) bad.Add(where + "the spaces in front differ");
                    if (Edge(en, false) != Edge(w, false)) bad.Add(where + "the spaces at the end differ");
                    if (w.Contains("...")) bad.Add(where + "three dots: use …");
                    string e = en.Trim(), f = w.Trim();
                    if (e.EndsWith("…") != f.EndsWith("…")) bad.Add(where + "… at the end in one only");
                    if (e.EndsWith(">") != f.EndsWith(">")) bad.Add(where + "> at the end in one only");
                    if (e.EndsWith(":") != f.EndsWith(":")) bad.Add(where + ": at the end in one only");
                    if ((e.StartsWith("[ ") && e.EndsWith(" ]")) != (f.StartsWith("[ ") && f.EndsWith(" ]"))) bad.Add(where + "[ ] round one only");
                    if (Lines(en) != Lines(w) && Lines(en) == 0) bad.Add(where + "a line break the English does not have");
                    if (Shout(e) != Shout(f)) bad.Add(where + "capitals in one only");
                }
        }
        return bad;
    }

    static string Show(string s) { return s.Replace("\n", "\\n").Replace("\u00A0", "·"); }

    static int Lines(string s) { int n = 0; foreach (char ch in s) if (ch == '\n') n++; return n; }

    // leading or trailing white space, told apart only as "none", "space", "line break"
    static string Edge(string s, bool front)
    {
        if (s.Length == 0) return "";
        char ch = front ? s[0] : s[s.Length - 1];
        if (ch == '\n' || ch == '\r') return "break";
        return char.IsWhiteSpace(ch) ? "space" : "";
    }

    // "[ STOP ]", "YES, TO THE RECYCLE BIN": all capitals (at least three letters, none lower case)
    static bool Shout(string s)
    {
        int letters = 0;
        bool braces = false;
        foreach (char ch in s)
        {
            if (ch == '{') braces = true; else if (ch == '}') braces = false;
            if (braces || !char.IsLetter(ch)) continue;
            if (char.IsLower(ch)) return false;
            letters++;
        }
        return letters >= 3;
    }

    // the {0} {1:0.0} of a text, sorted: two texts fit when these are the same
    static string Places(string s)
    {
        var found = new List<string>();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '{') continue;
            if (i + 1 < s.Length && s[i + 1] == '{') { i++; continue; }
            int end = s.IndexOf('}', i);
            if (end < 0) { found.Add("{?"); break; }
            found.Add(s.Substring(i, end - i + 1));
            i = end;
        }
        found.Sort(StringComparer.Ordinal);
        return string.Join("", found);
    }
}

namespace Words
{
    // {w:T 'words'} in a layout, with xmlns:w="clr-namespace:Words" on the window
    [MarkupExtensionReturnType(typeof(string))]
    public sealed class T : MarkupExtension
    {
        [ConstructorArgument("english")] public string English { get; set; }
        public T() { }
        public T(string english) { English = english; }
        public override object ProvideValue(IServiceProvider serviceProvider) { return Lang.T(English); }
    }
}
