using System.Runtime.CompilerServices;

namespace Caster
{
    // French. Pairs: the English exactly as the code or the layout has it, then the French.
    // Not translated (docs\FRENCH.md): the stream window's title "caster · stream" (he picks it in Discord's list), key
    // names (ctrl+alt+F1, Home, End, esc), the tool's name, test lines, the usage line.
    static class Fr
    {
        [ModuleInitializer] internal static void Load() { Lang.Add("fr", Words); }
        static readonly string[] Words =
        {
            // the window
            "caster · settings (not this one)", "caster · réglages (pas celle-ci)",
            "+ caster", "+ caster",
            "   all your screens in one picture", "   tous vos écrans en une seule image",              // vous
            "[ live ]", "[ en direct ]",
            "[ no picture ]", "[ pas d'image ]",
            "[x]", "[x]",
            "no screen found", "aucun écran trouvé",

            // the views
            "all", "tous",
            "one", "un seul",
            "follow", "suivre",
            "one big", "un grand",
            "my layout", "ma disposition",
            "arrange", "disposer",
            "done", "terminé",
            "every screen, as they stand on your desk (0 here, ctrl+alt+F10 in every program)", "tous les écrans, placés comme sur votre bureau (0 ici, ctrl+alt+F10 dans tous les programmes)",     // vous
            "the chosen screen alone: click a screen in the picture to choose it, double-click to show it alone (1, 2, 3… here, ctrl+alt+F1, F2, F3… in every program)", "l'écran choisi, seul : clic sur un écran de l'image pour le choisir, double-clic pour l'afficher seul (1, 2, 3… ici, ctrl+alt+F1, F2, F3… dans tous les programmes)",
            "the screen your mouse is on, alone (f here, ctrl+alt+End in every program). a hidden screen is never shown", "l'écran où se trouve votre souris, seul (f ici, ctrl+alt+End dans tous les programmes). un écran masqué n'est jamais affiché",     // vous
            "the chosen screen big, the others small (b here, ctrl+alt+F11 in every program)", "l'écran choisi en grand, les autres en petit (b ici, ctrl+alt+F11 dans tous les programmes)",
            "the screens where you put them", "les écrans là où vous les avez placés",                 // vous
            "move and size the screens by hand (esc or click again when done)", "déplacer et redimensionner les écrans à la main (esc ou un nouveau clic pour finir)",
            "the big one follows the mouse", "le grand suit la souris",
            "in \"one big\": the big screen is the one your mouse is on", "dans \"un grand\" : le grand écran est celui où se trouve votre souris",     // vous
            "all: every screen, as they stand on your desk", "tous : tous les écrans, placés comme sur votre bureau",     // vous
            "one: the chosen screen alone. click a screen to choose it, double-click to show it alone", "un seul : l'écran choisi, seul. clic sur un écran pour le choisir, double-clic pour l'afficher seul",
            "follow: shows the screen your mouse is on", "suivre : affiche l'écran où se trouve votre souris",     // vous
            "one big: the chosen screen big, the others small", "un grand : l'écran choisi en grand, les autres en petit",
            "my layout: drag to move, pull a corner to size, right-click for more", "ma disposition : glisser pour déplacer, tirer un coin pour redimensionner, clic droit : autres choix",
            "my layout: the screens where you put them  ·  arrange to change it", "ma disposition : les écrans là où vous les avez placés  ·  disposer pour la changer",     // vous
            "Windows 10 draws a yellow frame round each shared screen: Caster cannot turn it off there", "Windows 10 entoure chaque écran partagé d'un cadre jaune : Caster ne peut pas l'enlever sur ce système",

            // the screens' switches
            "show:", "afficher :",
            "tick a screen to show it, untick it to hide it (viewers then do not see it, and it is not even captured)", "cocher un écran pour l'afficher, le décocher pour le masquer (les spectateurs ne le voient plus, et il n'est même pas capturé)",
            "{0} hidden", "{0} masqué",
            "{0} · main", "{0} · principal",
            "{0} · chosen", "{0} · choisi",
            "screen {0}: hidden (viewers do not see it). click to show it", "écran {0} : masqué (les spectateurs ne le voient pas). clic pour l'afficher",
            "screen {0}: shown. click to hide it", "écran {0} : affiché. clic pour le masquer",
            "{0}  ·  the chosen one", "{0}  ·  l'écran choisi",
            "screen {0} is shown again", "l'écran {0} est de nouveau affiché",
            "screen {0} is hidden: viewers do not see it, the others close up", "l'écran {0} est masqué : les spectateurs ne le voient pas, les autres se resserrent",
            "screen {0} is new here: hidden until you show it", "l'écran {0} est nouveau ici : masqué tant qu'il n'est pas affiché",
            "screens {0} are new here: hidden until you show them", "les écrans {0} sont nouveaux ici : masqués tant qu'ils ne sont pas affichés",
            "screen {0} is hidden: showing screen {1}", "l'écran {0} est masqué : l'écran {1} est affiché",
            "the pointer is on a hidden screen: the picture stays where it was", "le pointeur est sur un écran masqué : l'image reste comme elle était",
            "your layout is for other screens: showing all of them until they are back", "votre disposition est faite pour d'autres écrans : tous sont affichés jusqu'à leur retour",     // vous
            "the screens changed: showing all of them until your layout fits again", "les écrans ont changé : tous sont affichés jusqu'à ce que votre disposition convienne de nouveau",     // vous

            // right-click on a tile
            "screen {0}", "écran {0}",
            "show only this one", "afficher seulement celui-ci",
            "show them all again", "les afficher tous de nouveau",
            "hide it (viewers do not see it)", "le masquer (les spectateurs ne le voient pas)",
            "to the front", "au premier plan",
            "to the back", "à l'arrière-plan",
            "put them all back as they stand", "les remettre tous comme ils sont posés",

            // the bottom line
            "in Discord: share → applications → caster · stream", "dans Discord : partager → applications → caster · stream",
            "in Discord: share → applications → caster · stream  ·  this window can be minimized: viewers only see the picture", "dans Discord : partager → applications → caster · stream  ·  cette fenêtre peut être réduite : les spectateurs ne voient que l'image",
            "quality: 1920 × 1080 ▾", "qualité : 1920 × 1080 ▾",
            "quality: {0} ▾", "qualité : {0} ▾",
            "quality (the picture viewers get)", "qualité (l'image que reçoivent les spectateurs)",
            "the size of the picture viewers get: click to choose", "la taille de l'image que reçoivent les spectateurs : clic pour choisir",
            "{0} picture a second", "{0} image par seconde",
            "{0} pictures a second", "{0} images par seconde",
            "the keys work in every program (hover to see them)", "les touches fonctionnent partout (survoler pour les voir)",
            "ctrl+alt+F1, F2, F3…  one screen    ctrl+alt+F10  all    ctrl+alt+End  follow    ctrl+alt+F11  one big    ctrl+alt+F12  hide the screen your mouse is on    ctrl+alt+Home  this window", "ctrl+alt+F1, F2, F3…  un seul écran    ctrl+alt+F10  tous    ctrl+alt+End  suivre    ctrl+alt+F11  un grand    ctrl+alt+F12  masquer l'écran où est votre souris    ctrl+alt+Home  cette fenêtre",     // vous
            "the keys work in every program now (hover the box to see them)", "les touches fonctionnent maintenant partout (survoler la case pour les voir)",
            "the keys work only while this window has the keyboard", "les touches ne fonctionnent que quand cette fenêtre a le clavier",
            "{0} is taken by another program: not set (the rest work)", "{0} est déjà pris par un autre programme : pas activé (les autres fonctionnent)",
            "{0} are taken by another program: not set (the rest work)", "{0} sont déjà pris par un autre programme : pas activés (les autres fonctionnent)",
            "closing ends the picture for viewers: press x on this window to quit  ·  minimize this window instead", "fermer coupe l'image des spectateurs : cliquer sur x dans cette fenêtre pour quitter  ·  réduire plutôt cette fenêtre",
            "closing ends the picture for viewers: press x again to quit · minimize this window instead, the picture goes on", "fermer coupe l'image des spectateurs : cliquer encore sur x pour quitter · réduire plutôt cette fenêtre, l'image continue",

            // what is wrong with the pictures
            "screen {0} gives no picture", "l'écran {0} ne donne pas d'image",
            "screen {0} gives no picture ({1})", "l'écran {0} ne donne pas d'image ({1})",
            "the graphics card gives no picture", "la carte graphique ne donne pas d'image",
            "the graphics card was reset: starting again", "la carte graphique a été réinitialisée : redémarrage",
            "this Windows cannot capture screens", "ce Windows ne peut pas capturer les écrans",

            // the icon near the clock
            "caster: double-click to show, right-click for more", "caster : double-clic pour afficher, clic droit : autres choix",
            "show caster", "afficher caster",
            "all screens", "tous les écrans",
            "follow the pointer", "suivre le pointeur",
            "screen {0} alone", "écran {0} seul",
            "quit", "quitter",
        };
    }
}
