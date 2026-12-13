using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace LangTest
{
    static class Fr
    {
        [ModuleInitializer] internal static void Load() { Lang.Add("fr", Words); }
        static readonly string[] Words =
        {
            "the title", "le titre",
            "copy", "copier",
            "move", "déplacer",
            "one ", "un ",
            "two", "deux",
            "[ STOP ]", "[ ARRÊTER ]",
            "stop now (esc twice)", "arrêter maintenant (esc deux fois)",
            "check every copy", "vérifier chaque copie",
            "copies", "copies",
            "menu", "menu",
            "show in folder", "afficher dans le dossier",
            "name", "nom",
            "size", "taille",
            "options", "options",
            "results go:", "les résultats vont :",
            "x", "x",
            "{0} of {1} done", "{0} sur {1} terminé",
            "{0} file", "{0} fichier",
            "{0} files", "{0} fichiers",
            "open##verb", "ouvrir",
            "open", "ouvert",
            "really delete {0}?", "vraiment supprimer {0} ?",
            "{0}% done", "{0} % terminé",
            "{0} renamed##one", "{0} renommé",
            "{0} renamed##many", "{0} renommés",
            "{0} moved", "{0} déplacé(s)",
        };
    }

    public partial class Win : Window
    {
        public Win() { InitializeComponent(); Lang.Apply(this); }
    }

    class Row { public string Name { get; set; } }

    static class Program
    {
        static readonly List<string> lines = new List<string>();
        static int fails;

        static void Check(string what, bool ok, string seen = "")
        {
            if (!ok) fails++;
            lines.Add((ok ? "PASS  " : "FAIL  ") + what + (ok || seen.Length == 0 ? "" : "  [" + seen + "]"));
        }

        static void Eq(string what, string got, string want) { Check(what, got == want, "got \"" + got + "\" wanted \"" + want + "\""); }

        static T Find<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                var t = c as T;
                if (t != null) return t;
                var deeper = Find<T>(c);
                if (deeper != null) return deeper;
            }
            return null;
        }

        [STAThread]
        static int Main(string[] args)
        {
            string to = args.Length > 0 ? args[0] : "langtest.txt";
            try { Run(); }
            catch (Exception ex) { fails++; lines.Add("FAIL  crashed: " + ex); }
            lines.Add(fails == 0 ? "LANGTEST PASS (" + lines.Count + ")" : "LANGTEST FAIL (" + fails + " failed)");
            File.WriteAllLines(to, lines);
            return fails == 0 ? 0 : 1;
        }

        static void Run()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

            // ---- the module initializer ran before Main: the table is there
            Check("the table was added before Main", Lang.Table("fr").Count >= 20, Lang.Table("fr").Count.ToString());
            Eq("English by default", Lang.T("copy"), "copy");
            Check("English: IsEnglish", Lang.IsEnglish);

            // ---- codes
            Eq("fr-CH is fr", Lang.Clean("fr-CH"), "fr");
            Eq("FR is fr", Lang.Clean(" FR "), "fr");
            Check("de has no words", Lang.Clean("de-CH") == null);
            Eq("name of fr", Lang.NameOf("fr"), "Français");

            // ---- start: environment, file, Windows
            string dir = Path.Combine(Path.GetTempPath(), "langtest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "sub", Lang.FileName);
            Environment.SetEnvironmentVariable(Lang.EnvName, null);
            Check("no stored choice reads as none", Lang.Read(file) == null);
            Eq("no file, no wish: Windows' own", Lang.Start(file), Lang.FromWindows());
            Check("the choice is stored", Lang.Write(file, "fr-FR") && File.ReadAllText(file) == "fr");
            Eq("the stored choice is used", Lang.Start(file), "fr");
            Environment.SetEnvironmentVariable(Lang.EnvName, "en");
            Eq("a test's wish wins over the stored choice", Lang.Start(file), "en");
            Environment.SetEnvironmentVariable(Lang.EnvName, "klingon");
            Eq("a wish for a language without words is ignored", Lang.Start(file), "fr");
            Environment.SetEnvironmentVariable(Lang.EnvName, null);
            File.WriteAllText(file, "garbage");
            Eq("a damaged choice falls back to Windows' own", Lang.Start(file), Lang.FromWindows());
            Directory.Delete(dir, true);

            // ---- words
            Lang.Watch = true;
            Lang.Set("fr");
            Eq("T", Lang.T("copy"), "copier");
            Eq("T with a meaning", Lang.T("open", "verb"), "ouvrir");
            Eq("T without the meaning", Lang.T("open"), "ouvert");
            Eq("T with an unknown meaning takes the plain one", Lang.T("open", "noun"), "ouvert");
            Eq("K gives the English back", Lang.K("copy"), "copy");
            Eq("F", Lang.F("{0} of {1} done", 3, 7), "3 sur 7 terminé");
            Eq("N: 0 is one in French", Lang.N(0, "{0} file", "{0} files"), "0 fichier");
            Eq("N: 1", Lang.N(1, "{0} file", "{0} files"), "1 fichier");
            Eq("N: 2", Lang.N(2, "{0} file", "{0} files"), "2 fichiers");
            Eq("N with a value of its own", Lang.N(1234, "{0} file", "{0} files", Lang.Count(1234)), "1 234 fichiers");
            Eq("N, the same English twice: one", Lang.N(1, "{0} renamed", "{0} renamed"), "1 renommé");
            Eq("N, the same English twice: many", Lang.N(5, "{0} renamed", "{0} renamed"), "5 renommés");
            Eq("N, the same English twice, one line only", Lang.N(5, "{0} moved", "{0} moved"), "5 déplacé(s)");
            Check("and that is no miss", !Lang.Misses.Contains("{0} moved##many"));
            Eq("a missing text stays English", Lang.T("never translated"), "never translated");
            Check("and is remembered as missing", Lang.Misses.Contains("never translated"));
            Eq("space before ? cannot break", Lang.F("really delete {0}?", "a.txt"), "vraiment supprimer a.txt ?");
            Eq("space before % cannot break", Lang.F("{0}% done", 42), "42 % terminé");
            Eq("space before : cannot break", Lang.T("results go:"), "les résultats vont :");

            // ---- numbers
            Eq("Num fr", Lang.Num(1234.5, 1), "1 234,5");
            Eq("Count fr", Lang.Count(1234567), "1 234 567");
            Eq("Unit MB", Lang.Unit("MB"), "Mo");
            Eq("Unit GB/s", Lang.Unit("GB/s"), "Go/s");
            Eq("Unit B", Lang.Unit("B"), "o");
            Eq("Unit kbps stays", Lang.Unit("kbps"), "kbps");
            Eq("Unit Mbps stays", Lang.Unit("Mbps"), "Mbps");
            Eq("Pct fr", Lang.Pct("42"), "42 %");
            double v;
            Check("typed 1,5 (fr)", Lang.TryNumber("1,5", out v) && v == 1.5, v.ToString());
            Check("typed 1.5 (fr)", Lang.TryNumber("1.5", out v) && v == 1.5, v.ToString());
            Check("typed 1 500 (fr)", Lang.TryNumber("1 500", out v) && v == 1500, v.ToString());
            Check("typed 1.500 (fr) groups", Lang.TryNumber("1.500", out v) && v == 1500, v.ToString());
            Check("typed 1,500 (fr) is one and a half", Lang.TryNumber("1,500", out v) && v == 1.5, v.ToString());
            Check("typed words are no number", !Lang.TryNumber("abc", out v));
            Eq("unit typed mo", Lang.ReadUnit("Mo"), "MB");
            Eq("unit typed gb", Lang.ReadUnit("gb"), "GB");
            Check("unit typed nonsense", Lang.ReadUnit("xx") == null);
            Eq("month name", new DateTime(2026, 12, 13).ToString("MMMM", Lang.Culture), "décembre");

            // ---- a layout, in French
            var win = new Win();
            Eq("title", win.Title, "le titre");
            Eq("a text", win.A.Text, "copier");
            Eq("a run by name", win.B2.Text, "deux");
            Eq("the loose text in front of the run", ((Run)win.B.Inlines.FirstInline).Text, "un ");
            Eq("a button", (string)win.C.Content, "[ ARRÊTER ]");
            Eq("its tool tip", (string)win.C.ToolTip, "arrêter maintenant (esc deux fois)");
            Eq("a tick box", (string)win.D.Content, "vérifier chaque copie");
            Eq("a list item written in the layout", (string)((ComboBoxItem)win.F.Items[0]).Content, "copier");
            Eq("a menu line", (string)win.I2.Header, "afficher dans le dossier");
            Eq("a column header", (string)((GridView)win.J.View).Columns[1].Header, "taille");
            Eq("{w:T} outside a template", win.K.Text, "déplacer");
            Eq("a text inside a tool tip", win.L2.Text, "copier");
            Eq("a group's header", (string)win.M.Header, "options");
            Eq("a text inside the group", win.M2.Text, "les résultats vont :");
            Eq("a box somebody types in is left alone", win.N.Text, "copy");
            Eq("a text with no words stays", win.H.Text, "holiday.txt");
            Check("and is remembered as missing", Lang.Misses.Contains("holiday.txt"));

            // data put in AFTER Apply is never translated, even when it reads like a word of the table
            win.DataContext = new Row { Name = "copy" };
            win.G.Items.Add("move");
            win.Left = 0; win.Top = 0;
            win.Show();
            win.UpdateLayout();
            win.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
            Eq("a bound text that reads 'copy' stays 'copy'", win.E.Text, "copy");
            var item = (ListBoxItem)win.G.ItemContainerGenerator.ContainerFromIndex(0);
            var texts = new List<string>();
            if (item != null)
            {
                var panel = Find<StackPanel>(item);
                if (panel != null) foreach (var c in panel.Children) texts.Add(((TextBlock)c).Text);
            }
            Eq("inside a template: {w:T} is French, the data is not", string.Join("|", texts), "copies|move");
            win.Close();

            // ---- the same layout, in English
            Lang.Set("en");
            var en = new Win();
            Eq("English: title", en.Title, "the title");
            Eq("English: a text", en.A.Text, "copy");
            Eq("English: {w:T}", en.K.Text, "move");
            Eq("English: N: 0 is many", Lang.N(0, "{0} file", "{0} files"), "0 files");
            Eq("English: N, the same English twice", Lang.N(1, "{0} renamed", "{0} renamed"), "1 renamed");
            Eq("English: Num", Lang.Num(1234.5, 1), "1,234.5");
            Eq("English: Unit", Lang.Unit("MB"), "MB");
            Eq("English: Pct", Lang.Pct("42"), "42%");
            Check("English: typed 1,500 groups", Lang.TryNumber("1,500", out v) && v == 1500, v.ToString());
            Check("English: typed 1.5", Lang.TryNumber("1.5", out v) && v == 1.5, v.ToString());
            en.Close();

            // ---- the tables check themselves
            Check("a clean table has nothing to report", Lang.Check().Count == 0, string.Join(" / ", Lang.Check()));
            Lang.Add("fr", "copy", "copie",                                   // other words for the same English
                           "{0} left", "reste {1}",                            // a wrong place
                           "[ GONE ]", "parti",                                  // no brackets, no capitals
                           "more…", "plus...",                                 // three dots
                           "find>", "chercher");                               // the > is gone
            var bad = Lang.Check();
            Check("a clash is reported", bad.Any(b => b.Contains("\"copy\"") && b.Contains("another")), string.Join(" / ", bad));
            Check("a wrong place is reported", bad.Any(b => b.Contains("{places}")));
            Check("missing brackets are reported", bad.Any(b => b.Contains("[ ]")));
            Check("missing capitals are reported", bad.Any(b => b.Contains("capitals")));
            Check("three dots are reported", bad.Any(b => b.Contains("three dots")));
            Check("a lost > is reported", bad.Any(b => b.Contains("> at the end")));
            Lang.Set("fr");
            Eq("words with a wrong place fall back to English, no crash", Lang.F("{0} left", 5), "5 left");
            Eq("the first words stay after a clash", Lang.T("copy"), "copier");
            Lang.Set("en");
            app.Shutdown();
        }
    }
}
