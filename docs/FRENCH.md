# Underscore in more than one language

The owner, 2026-12-13: "would it be possible to add in settings a switch to change the language french and english
for now, also on the install thing it ask you to choose and pick by default your windows language".

English stays in the code and is the key. Every other language is a table. French is the first one ("for now":
more may follow, so nothing here may assume there are only two).

## 1. How it works (shared\Lang.cs, linked into every project)

| In the code | What it gives |
|---|---|
| `Lang.T("copy")` | the words in the current language; the English itself when there are none |
| `Lang.T("open", "verb")` | one English text with two meanings: the table holds `"open##verb"` (and may hold plain `"open"`) |
| `Lang.F("{0} of {1} done", a, b)` | words with places. One whole sentence per text: never glue pieces together |
| `Lang.N(n, "{0} file", "{0} files")` | one or many by the language's rule (French: 0 and 1 are "one"). `{0}` is `n` unless you pass values |
| `Lang.N(n, "{0} renamed", "{0} renamed")` | the same English for one and many: the table may hold `"{0} renamed##one"` and `"{0} renamed##many"` ("renommé" / "renommés") |
| `Lang.K("copy")` | gives the English back unchanged: marks a text kept in a field or a list that is translated later with `Lang.T(x)` |
| `Lang.Num(v, 1)`, `Lang.Count(n)` | 1,234.5 / 1 234,5 |
| `Lang.Unit("MB")` | MB / Mo (KB Ko, GB Go, TB To, B o; "GB/s" works; bit rates such as kbps stay) |
| `Lang.Pct("42")` | 42% / 42 % |
| `Lang.TryNumber(typed, out v)`, `Lang.ReadUnit(typed)` | what somebody typed, in either way of writing ("1,5", "1.5", "mo", "MB") |
| `Lang.Culture` | month and day NAMES only; a tool's own way of writing a date stays |
| `Lang.Apply(this)` | in a window, right after `InitializeComponent()`: every fixed text of the layout gets its words |
| `{w:T 'words'}` | in a layout, for a text inside a template, a style or resources (`xmlns:w="clr-namespace:Words"`); `\'` for an apostrophe |

The table of a tool is `src\Fr.cs`, exactly this shape (the check reads it from the source):

```csharp
using System.Runtime.CompilerServices;

namespace Hauler
{
    // French. Pairs: the English exactly as the code or the layout has it, then the French.
    static class Fr
    {
        [ModuleInitializer] internal static void Load() { Lang.Add("fr", Words); }
        static readonly string[] Words =
        {
            "copy", "copier",
            "{0} file", "{0} fichier",
            "{0} files", "{0} fichiers",
        };
    }
}
```

Plain `"..."` texts only, one text per item: no `+`, no `@"..."`, no `$"..."`. A `// comment` at the end of a line is fine.
The hub compiles every tool's table into one: the same English must have the same French in every tool (a different
French is a "clash" and fails the check). When two tools need different French for the same English, give the
text a meaning: `Lang.T("open", "verb")`.

Which language a start uses (`Lang.Start(file)`): the environment variable `UNDERSCORE_LANG` (tests), else the stored
choice (`language.txt` in the data folder of all tools, written by the setup and by the settings switch), else the
display language of Windows, else English. A tool's own exe calls `Lang.Start(null)` first thing; inside the hub,
the hub has already done it.

## 2. Rules that keep it safe

1. Only FIXED text goes through Lang. A file name, a path, a format name, anything typed or read from a disk is
   never looked up. `Lang.Apply` runs once, before any data is on screen.
2. What is shown is never a key for the program. No `if ((string)button.Content == "pause")`, no shown text stored in a
   settings file, no list sorted or matched by its shown words when the order matters to the logic. Where the code
   does that today, give the thing a real state or id first. The same code must behave the same in every language.
3. Nothing written to disk changes: file and folder names the tools make ("name (old).mp4", " (2)", part files),
   settings, logs, undo lists, the saved lists of the Finder stay exactly as they are today. A file made in French
   must be found again by an English start, and the other way round.
4. Not translated: tool names (Hauler, Sizer, Morpher, Squeezer, Cutter, Renamer, Finder, Caster), "Underscore",
   key names (ctrl, shift, alt, del, esc, enter, tab, home, end, backspace, F5), format names (mp4, 7z, zip), log lines,
   the lines a test writes into its result file, the usage line a wrong command line gets, registry names, switches.
5. What somebody types is read in both languages (numbers with a comma or a dot, "mo" and "MB").
6. A translation can never break a tool: `Lang.F` falls back to the English when the French has a wrong place. Still,
   the check must be clean.

## 3. French style

- The same look as the English: lower case, short, no full stop where the English has none. `[ BUTTONS ]` that are
  in capitals stay in capitals, accents kept: `[ ARRÊTER ]`, `[ DÉPLACER ]`, `[ ENREGISTRER ]`.
- Actions are infinitives: "copier", "choisir un dossier", "déposer des fichiers ici", "retirer cette ligne".
- Say what happens without a pronoun wherever that reads naturally ("rien n'est remplacé", "le fichier n'est pas
  touché"). Where the English says "you / your" and French needs a person: **vous / votre / vos** (the owner's
  choice, 2026-12-13: asked "tu or vous", he answered "vous"). Never "tu", "ton", "tes", "toi", and no imperative
  in the "tu" form ("clique", "choisis"): an action is an infinitive, or the "vous" form when it must address
  somebody ("cliquez", "choisissez"). End every line of the table that addresses the user with the comment
  `// vous`, so all of them can be found and read together.
- A space before `: ; ! ? %` as French wants it, written as an ordinary space in the table (Lang makes it a
  no-break space). `…` is one character, never `...`. Straight quotes `"..."` and the straight apostrophe `'` as in
  the English. No « ».
- Numbers the French way through `Lang.Num` / `Lang.Count` / `Lang.Unit` / `Lang.Pct`: `1 234,5 Mo`, `42 %`.
- Windows' own things carry the names a French Windows shows: la Corbeille, l'Explorateur, le Bureau, le menu
  Démarrer, la barre des tâches, le Gestionnaire des tâches, "Afficher plus d'options".
- Keys stay as printed on the keyboard (rule 4). Around them: click = clic, double-click = double-clic,
  right-click = clic droit, drag = glisser, drop = déposer, hover = survoler, the mouse wheel = la molette,
  space (the key) = espace, the arrow keys up / down / left / right = haut / bas / gauche / droite ("alt+haut").
- French runs about a fifth longer. Pick the shorter natural wording, never abbreviate with dots, and when a line
  no longer fits, fix the layout (the family rules F1 to F4 hold in French too): never cut the French to fit.
- Write French a French speaker would write, not word-for-word English. Read each sentence aloud.

## 4. The family's words

One English word, one French word, in every tool.

| English | French |
|---|---|
| file · folder · drive | fichier · dossier · disque |
| picture · video · sound · subtitles · archive | image · vidéo · son · sous-titres · archive |
| copy (to copy) · a copy · copies | copier · une copie · copies |
| move | déplacer |
| delete · delete for good | supprimer · supprimer définitivement |
| the Recycle Bin · to the Recycle Bin | la Corbeille · vers la Corbeille |
| take off the list / remove (a line) | retirer (de la liste) |
| rename · replace · skip · overwrite | renommer · remplacer · ignorer · écraser |
| keep both · newer wins · keep the original | garder les deux · le plus récent gagne · garder l'original |
| open · browse · paste · clear · pick · type | ouvrir · parcourir · coller · vider · choisir · taper |
| show in Explorer · show in folder | afficher dans l'Explorateur · afficher dans le dossier |
| tick · untick · selected / highlighted | cocher · décocher · sélectionné |
| list · line · result(s) · original | liste · ligne · résultat(s) · original |
| results go: · next to the original · one folder | les résultats vont : · à côté de l'original · un seul dossier |
| start · stop · pause · resume / carry on | démarrer · arrêter · pause · reprendre |
| `[ STOP ]` · `[ PAUSE ]` · `[ idle ]` | `[ STOP ]` · `[ PAUSE ]` · `[ au repos ]` |
| working · done · done, with problems · failed | en cours · terminé · terminé, avec des problèmes · échec |
| nothing running · status · log · speed · time left | rien en cours · état · journal · vitesse · temps restant |
| name · size · date · changed · ending (of a file name) | nom · taille · date · modifié · extension |
| yes · no · on · off | oui · non · activé · désactivé |
| undo · redo · undo list | annuler · rétablir · liste d'annulations |
| settings · tools · shortcuts · keys · language | réglages · outils · raccourcis · touches · langue |
| the wheel · right-click menu | la roue · menu du clic droit |
| install · update (the program) · uninstall | installer · mettre à jour · désinstaller |
| desktop · Start menu · start it with Windows | Bureau · menu Démarrer · démarrer avec Windows |
| program · app · window · clipboard · path | programme · application · fenêtre · presse-papiers · chemin |
| graphics card · processor · PC | carte graphique · processeur · PC |
| scan (Sizer) · map · junk · maybe junk · one folder up | analyser · carte · fichiers inutiles · peut-être inutile · remonter d'un dossier |
| find · update (read a drive again) · reading · everywhere | chercher · actualiser · lecture · partout |
| duplicates · verify · verified / proven · not proven yet · likely | doublons · vérifier · vérifié · pas encore vérifié · probable |
| convert · quality · limit | convertir · qualité · limite |
| squeeze · pack · unpack · make smaller | compresser · archiver · extraire · réduire |
| cut · split · join · reframe · turn | couper · diviser · assembler · recadrer · pivoter |
| timeline · clip · marker · play | timeline · clip · repère · lecture |
| SAVE · SAVE AS | ENREGISTRER · ENREGISTRER SOUS |
| old name · new name · preview · number · random | ancien nom · nouveau nom · aperçu · numéro · aléatoire |
| letters · digits · characters · upper / lower case | lettres · chiffres · caractères · majuscules / minuscules |
| screen · stream · viewers · hide · show | écran · stream · spectateurs · masquer · afficher |
| all · one · follow · one big · my layout · arrange | tous · un seul · suivre · un grand · ma disposition · disposer |

A word that is missing here: choose it, use it everywhere in your tool, and name it in your report so it can be
added. If another tool's table already has your exact English text, take its French (search the `Fr*.cs` files).

## 5. Tests

- Existing tests run in English: every check script sets `$env:UNDERSCORE_LANG = 'en'` before it starts a program.
- `tools\words.ps1 -Tool <tool>` (reads the sources, runs nothing): every text has words, no table line is unused,
  no clash, no layout text that Lang cannot reach. Part of each tool's `tools\check.ps1`.
- The tool's self-test has one check `Lang.Check()` is empty (places, brackets, capitals, …, clashes).
- The window test runs twice, `UNDERSCORE_LANG=en` and `=fr`, and passes both times: a text the test expects goes
  through `Lang` (`Lang.T("3 files")`-style), so the same steps prove the French window too, with the family rules
  F1 to F4 (header does not move, nothing cut, fits a small screen).
- Pictures: every `docs\shot-*.png` also as `docs\shot-*-fr.png`, drawn in French, for a reader to look at.
- `shared\test\check.ps1` tests Lang.cs itself (LANGTEST PASS).
