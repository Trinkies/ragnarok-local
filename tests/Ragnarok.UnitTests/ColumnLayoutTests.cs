using Ragnarok.Application.Ingestion;

namespace Ragnarok.UnitTests;

public class ColumnLayoutTests
{
    /// <summary><c>pdftotext -layout</c> output of samples/kronenfeld-regeln.pdf (two columns, generated).</summary>
    private const string Kronenfeld = """
                                                           Prüft vor der ersten Partie, ob alle Teile
          Kronenfeld – Spielregel                          vorhanden sind. Fehlende Teile können beim
        Erfundenes Beispiel für ragnarok-local. Alle       Verlag nachbestellt werden.
        Regeln sind ausgedacht.
                                                           Spielaufbau
                                                           Legt den Spielplan in die Tischmitte. Mischt die
        Inhalt                                             Ressourcenkarten und legt sie als verdeckten
        Spielmaterial ........................... 2        Stapel neben den Spielplan.

        Spielaufbau ............................. 2        Jede Person wählt eine Fraktion, nimmt sich das
                                                           passende Fraktionstableau und erhält 3
        Fraktionen .............................. 3        Ressourcenkarten auf die Hand.
        Spielablauf ............................. 3        Wer zuletzt eine Burg besucht hat, erhält den
        Spielende ............................... 4        Startspielermarker. Bei Gleichstand beginnt die
                                                           jüngste Person.


        Willkommen                                         Fraktionen
        Kronenfeld erzählt von sechs Völkern, die um       Im Grundspiel gibt es vier Fraktionen.
        ein fruchtbares Tal streiten. Jede Partie dauert   Erweiterungen fügen zwei weitere hinzu,
        etwa 45 Minuten. Diese Regel erklärt zuerst das    insgesamt also sechs.
        Material, dann den Aufbau, die Fraktionen, den     Die Silbermark: ein Königreich der Händler, das
        Ablauf eines Zuges und das Spielende.              Ressourcen günstiger tauscht.
                                                           Der Moorbund: Kräutersammler aus den
                                                           Sümpfen, die verdeckte Karten ansehen dürfen.
                                                           Die Glutwacht: Schmiede aus dem
                                                           Vulkangebirge, die Burgen schneller bauen.
                                                           Die Nebelkrone: Seher aus dem Norden, die
                                                           einmal pro Runde neu würfeln.
                                                           Erweiterung Sturmküste: Die Salzfahrer,
                                                           Seeleute, die über Wasserfelder ziehen.
                                                           Erweiterung Sternenturm: Der Lichtorden,
                                                           Gelehrte, die zusätzliche Siegpunkte für
                                                           Bibliotheken erhalten.


                                                           Spielablauf
                                                           Gespielt wird im Uhrzeigersinn. In deinem Zug
                                                           ziehst du zuerst 1 Ressourcenkarte und führst
                                                           dann genau 2 Aktionen aus.
                                                           Mögliche Aktionen sind: eine Burg bauen, ein
                                                           Feld weiterziehen oder 2 Karten mit dem Vorrat
                                                           tauschen.
                                                           Eine Burg kostet 1 Stein, 1 Holz und 1 Gold.
                                                           Jede Burg ist am Spielende 3 Siegpunkte wert.
        Spielmaterial
        Kronenfeld ist ein erfundenes Strategiespiel für
                                                           Spielende
        2 bis 4 Personen. In der Schachtel befinden sich   Das Spiel endet, sobald eine Person ihre fünfte
        1 Spielplan, 60 Ressourcenkarten, 24               Burg gebaut hat. Die laufende Runde wird noch
        Burgplättchen, 4 Fraktionstableaus und 1           zu Ende gespielt.
        Startspielermarker aus Holz.
                                                           Es gewinnt, wer die meisten Siegpunkte hat. Bei
                                                           Gleichstand gewinnt, wer mehr
        Ressourcenkarten übrig hat.
        """;

    [Fact]
    public void Reorder_ReadsTheLeftColumnBeforeTheRightOne()
    {
        var text = ColumnLayout.Reorder(Kronenfeld);

        // The faction list runs down the right column and must stay in one piece.
        var factions = new[] { "Im Grundspiel gibt es vier Fraktionen.", "Die Silbermark", "Der Moorbund", "Die Glutwacht", "Die Nebelkrone", "Die Salzfahrer", "Der Lichtorden" };
        var positions = factions.Select(f => text.IndexOf(f, StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(-1, positions);
        Assert.Equal(positions.Order(), positions);

        // Left column first: material and contents come before the rules of the right column.
        Assert.True(text.IndexOf("Startspielermarker aus Holz.", StringComparison.Ordinal) < text.IndexOf("Prüft vor der ersten Partie", StringComparison.Ordinal));
        Assert.True(text.IndexOf("Spielende ......", StringComparison.Ordinal) < text.IndexOf("Legt den Spielplan", StringComparison.Ordinal));

        // No line mixes both columns any more.
        Assert.DoesNotContain(text.Split('\n'), l => l.Contains("Willkommen", StringComparison.Ordinal) && l.Contains("Fraktionen", StringComparison.Ordinal));
        Assert.Contains("Kronenfeld ist ein erfundenes Strategiespiel für\n2 bis 4 Personen.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Reorder_KeepsVerticalSpaceOfOneColumn_AsABlankLine()
    {
        // Real case (shape only, text made up): a heading in the left column with space above it, while the right
        // column ran on. Joined without a gap, the heading looked like a label inside the list above it.
        const string page = """
                • Die Karte zeigt die Felder des          Jede Runde beginnt mit dem Würfeln
                  Szenarios.                              der Ereignisse. Danach zieht jede
                                                          Person in Zugreihenfolge und baut
                                                          eine Burg, wenn sie genug Gold hat.
                   KAMPAGNE
                • Jede Kampagne hat drei Kapitel.         Am Ende der Runde wird gewertet.
                • Ein Kapitel dauert eine Partie.         Gleichstand gewinnt der Startspieler.
                  Ende der Kampagne nach Kapitel drei.    Danach beginnt die nächste Runde.
            """;

        var lines = ColumnLayout.Reorder(page).Split('\n').Select(l => l.Trim()).ToList();

        var heading = lines.IndexOf("KAMPAGNE");
        Assert.Equal(string.Empty, lines[heading - 1]);
        Assert.Equal("Szenarios.", lines[heading - 2]);

        // One empty line beside text is no space: the paragraph of the right column stays in one piece.
        var right = lines.IndexOf("Am Ende der Runde wird gewertet.");
        Assert.Equal("eine Burg, wenn sie genug Gold hat.", lines[right - 1]);
    }

    [Fact]
    public void Reorder_SplitsNarrowBoxesSideBySide()
    {
        // Real case (shape only, text made up): an overview page with one narrow box per expansion, four in a row.
        // With a minimum column width of 20 the boxes were read across, mixing two factions on every line.
        const string page = """
            ERWEITERUNGEN MIT NEUEN FRAKTIONEN

            Sturmküste             Sternenturm            Glutberg               Nebeltal
            Enthält die Fraktion   Enthält die Fraktion   Enthält die Fraktion   Enthält die Fraktion
            Salzfahrer: Seeleute,  Lichtorden: Gelehrte   Aschenwacht: Schmiede  Moorgeister: Seher
            die über Wasser        mit Bibliotheken und   aus dem Vulkan, die    aus dem Nebel, die
            ziehen. Neu: Schiffe   Sternkarten. Neu:      Burgen härten. Neu:    verdeckt ziehen. Neu:
            und Häfen.             Türme und Zauber.      Lavafelder.            Nebelmarker.
            """;

        var text = ColumnLayout.Reorder(page);

        Assert.Contains("Sturmküste\nEnthält die Fraktion\nSalzfahrer: Seeleute,\ndie über Wasser\nziehen. Neu: Schiffe\nund Häfen.", text, StringComparison.Ordinal);
        Assert.Contains("Nebeltal\nEnthält die Fraktion\nMoorgeister: Seher\naus dem Nebel, die", text, StringComparison.Ordinal);
        var order = new[] { "Salzfahrer", "Lichtorden", "Aschenwacht", "Moorgeister" }.Select(f => text.IndexOf(f, StringComparison.Ordinal)).ToList();
        Assert.Equal(order.Order(), order);
    }

    [Fact]
    public void Reorder_SplitsSetupStepsFromTheMaterialListBesideThem()
    {
        const string page = """
            2. Wählt eure Fraktionen aus den verfügbaren          c) 7 Gebäudeplättchen
            aus. Könnt ihr euch nicht einigen, werft jeweils      d) 1 Stadttableau
            einen Würfel. Wer die höchste Zahl wirft, darf        e) 1 Heldentableau
            zuerst wählen. Im Grundspiel stehen drei              f) 2 Startheldenkarten
            Fraktionen zur Verfügung.                             g) 1 Fraktionswürfel
            3. Jede Fraktion nimmt sich ihr Material.             h) 3 Einheitenkarten
            """;

        var lines = ColumnLayout.Reorder(page).Split('\n').Where(l => l.Length > 0).ToList();

        Assert.Equal("2. Wählt eure Fraktionen aus den verfügbaren", lines[0]);
        Assert.Equal("aus. Könnt ihr euch nicht einigen, werft jeweils", lines[1]);
        Assert.Equal("c) 7 Gebäudeplättchen", lines[6]);
    }

    [Fact]
    public void Reorder_LeavesNumberTablesAlone()
    {
        const string table = """
            Nennleistung             1450 W        230 V
            Pumpendruck              15 bar        1,5 MPa
            Wassertank               1,8 l         60 oz
            Bohnenbehälter           250 g         8,8 oz
            Gewicht                  8,2 kg        18 lb
            Maße                     24 × 36 cm    9 × 14 in
            """;

        Assert.Equal(table, ColumnLayout.Reorder(table));
    }

    [Fact]
    public void Reorder_KeepsSingleColumnTextUnchanged()
    {
        const string page = """
            Spielende
            Das Spiel endet, sobald eine Person ihre fünfte Burg gebaut hat.
            Die laufende Runde wird noch zu Ende gespielt.
            Es gewinnt, wer die meisten Siegpunkte hat.
            Bei Gleichstand gewinnt, wer mehr Ressourcenkarten übrig hat.
            Danach wird alles wieder in die Schachtel gelegt.
            """;

        Assert.Equal(page, ColumnLayout.Reorder(page));
    }

    [Fact]
    public void Reorder_LeavesTablesWithShortCellsAlone()
    {
        const string table = """
            Gebäude                    Kosten        Punkte
            Burg                       3 Gold        3
            Turm                       2 Stein       2
            Mauer                      1 Stein       1
            Hafen                      2 Holz        2
            Markt                      4 Gold        4
            """;

        Assert.Equal(table, ColumnLayout.Reorder(table));
    }

    [Fact]
    public void Reorder_SplitsBlocksAtFullWidthLines()
    {
        const string page = """
            Linke Spalte erste Zeile mit Text      Rechte Spalte erste Zeile mit Text
            Linke Spalte zweite Zeile mit Text     Rechte Spalte zweite Zeile mit Text
            Linke Spalte dritte Zeile mit Text     Rechte Spalte dritte Zeile mit Text
            EINE ÜBERSCHRIFT, DIE ÜBER DIE GANZE SEITE GEHT UND DIE LÜCKE FÜLLT
            Unten links erste Zeile mit Text       Unten rechts erste Zeile mit Text
            Unten links zweite Zeile mit Text      Unten rechts zweite Zeile mit Text
            Unten links dritte Zeile mit Text      Unten rechts dritte Zeile mit Text
            """;

        var lines = ColumnLayout.Reorder(page).Split('\n').Where(l => l.Length > 0).ToList();

        Assert.Equal(
            [
                "Linke Spalte erste Zeile mit Text", "Linke Spalte zweite Zeile mit Text", "Linke Spalte dritte Zeile mit Text",
                "Rechte Spalte erste Zeile mit Text", "Rechte Spalte zweite Zeile mit Text", "Rechte Spalte dritte Zeile mit Text",
                "EINE ÜBERSCHRIFT, DIE ÜBER DIE GANZE SEITE GEHT UND DIE LÜCKE FÜLLT",
                "Unten links erste Zeile mit Text", "Unten links zweite Zeile mit Text", "Unten links dritte Zeile mit Text",
                "Unten rechts erste Zeile mit Text", "Unten rechts zweite Zeile mit Text", "Unten rechts dritte Zeile mit Text",
            ],
            lines);
    }

    [Fact]
    public void Reorder_JustifiedLineReachingIntoTheGutter_StillSplits()
    {
        // Real case (shape only, text made up): a justified box line ("und        feuer-assoziierte") ends two characters
        // further right than the rest of its column. It counted as a line across both columns, so the boxes below it
        // were read across and two expansions were mixed in one sentence.
        const string page = """
            Sturmküste-Erweiterung                   Sternenturm-Erweiterung
                  Enthält    die    Sturm-                  Enthält die Sternen-
                  küsten-Fraktion: Wilde                    turm-Fraktion: Gelehrte
                  und       salzbewässerte                  mit Büchern und Karten
                  Seeleute unter dem Kom-                   unter der Führung von
                  mando von Kapitänen.                      Astronomen.
            Neue Spielelemente: Schiffe und           Neue Spielelemente: Türme
            Häfen an jeder Küste.                     und Sternkarten.
            Glutberg-Erweiterung                      Nebeltal-Erweiterung
                  Enthält die Glutberg-                     Enthält die Nebeltal-
                  Fraktion: Schmiede aus                    Fraktion: Seher aus dem
                  dem Vulkan, die Burgen                    Nebel, die verdeckt
                  härten.                                   ziehen.
            """;

        var text = ColumnLayout.Reorder(page);

        Assert.DoesNotContain(text.Split('\n'), l => l.Contains("salzbewässerte", StringComparison.Ordinal) && l.Contains("Büchern", StringComparison.Ordinal));
        Assert.Contains("und       salzbewässerte\n", text, StringComparison.Ordinal);
        Assert.Contains("Seeleute unter dem Kom-\n", text, StringComparison.Ordinal);
        Assert.True(text.IndexOf("Häfen an jeder Küste.", StringComparison.Ordinal) < text.IndexOf("Sternenturm-Erweiterung", StringComparison.Ordinal));
    }

    [Fact]
    public void Reorder_LongStepListBesideAShortParagraph_IsTwoColumns()
    {
        // Real case (shape only, text made up): the setup steps run down the right column, the left column holds a
        // short paragraph and the base factions below a picture. Only a few lines have text on both sides, which
        // was too few for the whole page although it is plenty for the short column.
        const string page = """
            Diese Seite führt euch durch den Aufbau           3. Bestimmt einen eurer Helden zu eurem
            einer Partie aus dem Szenarioheft.                   Haupthelden.
                1. Wählt ein Szenario aus dem Heft.           4. Nehmt euch das folgende Material
                   Für die erste Partie empfehlen wir            eurer Fraktion:
                   das Szenario „Grünes Tal“.                     a) 1 Heldentableau
                                                                  b) 2 Heldenfiguren
                2. Wählt eure Fraktionen aus den              c) 7 Gebäudeplättchen
                   verfügbaren aus. Im Grundspiel gibt es      d) 1 Stadttableau
                   drei Fraktionen.                               e) 7 Einheitenkarten
                                                              5. Legt einen Marker auf das erste
                                                                 Feld eures Heldentableaus.
                                                              6. Baut das Spiel entsprechend der
                                                                 Anzahl der Fraktionen auf.
                                                              7. Legt euer Stadttableau vor euch
                                                                 und die Gebäudeplättchen daneben.
                                                              8. Stellt euer Starteinkommen ein,
                                                                 wie es das Szenario vorgibt.
                                                              9. Legt die Ressourcen als Vorrat
                                                                 in die Mitte des Tisches.
            """;

        var text = string.Join('\n', ColumnLayout.Reorder(page).Split('\n').Select(l => l.Trim()));

        Assert.Contains("2. Wählt eure Fraktionen aus den\nverfügbaren aus. Im Grundspiel gibt es\ndrei Fraktionen.", text, StringComparison.Ordinal);
        Assert.True(text.IndexOf("drei Fraktionen.", StringComparison.Ordinal) < text.IndexOf("3. Bestimmt", StringComparison.Ordinal));
    }

    [Fact]
    public void Reorder_GapBetweenBulletAndText_IsNoGutter()
    {
        // Real case (shape only, text made up): the right column holds bullet lists ("•   2 Einheiten …"). The gap
        // after the bullets is blank on every line, which made it look like a gutter: bullets and text came apart.
        const string page = """
            Endlich sind die Wächter auf ihre Inseln          STARTEINHEITEN
            zurückgedrängt. Als einer der Fürsten, die        Jede Fraktion beginnt mit diesen Einheiten:
            jetzt frei sind, wollt ihr diese Länder               •   2 Einheiten mit den höchsten Kosten
            unter eurer Herrschaft vereinen.                          auf der schwachen Seite
            FRAKTIONSANZAHL                                   ZUSÄTZLICHE REGELN
            2 Fraktionen                                          •   Anstatt den Zauberstapel zweimal zu
                                                                      durchsuchen, durchsucht ihr ihn
            SZENARIOLÄNGE                                             nur einmal.
            7 Runden                                              •   Ihr könnt keinen Nebenhelden rekrutieren.
            """;

        var text = ColumnLayout.Reorder(page);

        Assert.Contains("•   2 Einheiten mit den höchsten Kosten", text, StringComparison.Ordinal);
        Assert.Contains("•   Ihr könnt keinen Nebenhelden rekrutieren.", text, StringComparison.Ordinal);
        Assert.True(text.IndexOf("7 Runden", StringComparison.Ordinal) < text.IndexOf("STARTEINHEITEN", StringComparison.Ordinal));
    }

    [Fact]
    public void Reorder_ColumnsThatAlmostTouch_SplitWhereTheFewestLinesCross()
    {
        // Real case (shape only, text made up): a few left lines end one or two characters before the right column,
        // one right line starts a character early and the page number sits between the columns. No stretch of two
        // positions was blank on the most lines, so the gutter fell back to a wide stretch that those lines crossed:
        // they stayed whole and mixed both columns ("… Trolls get to Throw      realm of Jotunheim …").
        var lines = new List<string>
        {
            "DIE GEGNER DIESER ERWEITERUNG UND IHRE BESONDEREN FÄHIGKEITEN IM KAMPF",
            "Jeder Gegner hat eigene Werte und Fähigkeiten, die hier für alle Gegnertypen erklärt werden.",
        };
        for (var i = 1; i <= 38; i++)
        {
            var left = i % 2 == 1 ? $"Links {i:00}: Regeln über Trolle und Kobolde" : $"Links {i:00}: Text über Trolle und Kobolde";
            if (i is 6 or 20)
            {
                left += " und"; // ends right before the right column
            }

            lines.Add(left.PadRight(i == 12 ? 44 : 45) + $"Rechts {i:00}: Text über Frostriesen");
        }

        lines.Add(string.Empty);
        lines.Add(new string(' ', 43) + "30");

        var text = ColumnLayout.Reorder(string.Join('\n', lines)).Split('\n').Select(l => l.Trim()).ToArray();

        Assert.DoesNotContain(text, l => l.Contains("Links", StringComparison.Ordinal) && l.Contains("Rechts", StringComparison.Ordinal));
        Assert.Contains("Links 06: Text über Trolle und Kobolde und", text);
        Assert.Contains("Rechts 12: Text über Frostriesen", text);
        Assert.True(Array.IndexOf(text, "Links 38: Text über Trolle und Kobolde") < Array.IndexOf(text, "Rechts 01: Text über Frostriesen"));
    }
}
