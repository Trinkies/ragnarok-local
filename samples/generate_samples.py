"""Generates the demo PDFs in this folder. All content is fictional and self-written.

    pip install reportlab pillow
    python samples/generate_samples.py

- nordlicht-k3-handbuch.pdf     text PDF  -> exercised by Poppler (pdftotext)
- wartungsprotokoll-scan.pdf    image-only PDF, slightly rotated and noisy -> exercised by OCR
- gartenhaus-fjordblick.pdf     text PDF on an unrelated topic -> tests that answers stay on topic
- fjordhaven-rules.pdf          English board game rulebook with a table of contents -> German questions
                                about an English source, and a contents page full of keywords
- kronenfeld-regeln.pdf         German rulebook set in two columns, like most printed rulebooks -> text of the
                                left and right column must not be mixed line by line
- kronenfeld-mission-sturmkueste.pdf, kronenfeld-mission-sternenturm.pdf
                                two mission booklets of one series: the same boilerplate in both, a contents list
                                with dot leaders, and resource symbols that came out as "Gold>" like icon fonts do
                                -> near-duplicate hits, layout noise; scenario setups as labels ("Fraktion: …",
                                "FRAKTIONSANZAHL 2 Fraktionen") that are not the total of the game

    python samples/generate_samples.py fjordhaven-rules.pdf    # build only one file
"""

from __future__ import annotations

import random
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont
from reportlab.lib.pagesizes import A4
from reportlab.lib.styles import getSampleStyleSheet
from reportlab.lib.units import cm
from reportlab.pdfgen import canvas
from reportlab.platypus import BaseDocTemplate, Frame, PageBreak, PageTemplate, Paragraph, SimpleDocTemplate, Spacer, Table

HERE = Path(__file__).parent

MANUAL = [
    ("Nordlicht K3 – Bedienungsanleitung", None),
    ("1. Sicherheit", [
        "Der Nordlicht K3 ist ein fiktiver Kaffeevollautomat für den Haushalt. Stellen Sie das Gerät auf eine "
        "ebene, wasserfeste Fläche mit mindestens 10 cm Abstand zur Wand.",
        "Ziehen Sie vor jeder Reinigung den Netzstecker. Das Gerät darf nicht in Wasser getaucht werden.",
        "Kinder unter 8 Jahren dürfen das Gerät nicht bedienen.",
    ]),
    ("2. Technische Daten", "TABLE"),
    ("3. Inbetriebnahme", [
        "Füllen Sie den Wassertank bis zur Markierung MAX (1,8 Liter) mit frischem, kaltem Wasser.",
        "Füllen Sie den Bohnenbehälter mit höchstens 250 g Kaffeebohnen. Verwenden Sie keine karamellisierten "
        "oder aromatisierten Bohnen, da diese das Mahlwerk verkleben.",
        "Schalten Sie das Gerät mit der Taste EIN/AUS ein. Beim ersten Start spült der K3 das System etwa "
        "30 Sekunden lang. Stellen Sie ein Gefäß unter den Auslauf.",
        "Den Mahlgrad stellen Sie mit dem Drehregler im Bohnenbehälter in sieben Stufen ein. Stufe 1 ist am "
        "feinsten. Verstellen Sie den Mahlgrad nur bei laufendem Mahlwerk.",
    ]),
    ("4. Getränke zubereiten", [
        "Espresso: Taste mit einer Tasse, Standardmenge 40 ml. Kaffee: Taste mit großer Tasse, Standardmenge 120 ml.",
        "Die Getränkemenge ändern Sie, indem Sie die Taste drei Sekunden gedrückt halten, bis die gewünschte "
        "Menge erreicht ist. Der K3 speichert die neue Menge automatisch.",
        "Die Brühtemperatur hat drei Stufen: niedrig (88 °C), mittel (92 °C) und hoch (95 °C). Werkseinstellung ist mittel.",
    ]),
    ("5. Pflege und Entkalken", [
        "Leeren Sie die Tresterschale täglich. Das Display zeigt ‚Schale leeren‘ nach spätestens 12 Bezügen.",
        "Der K3 fordert das Entkalken nach 200 Bezügen oder spätestens alle drei Monate an. Bei sehr hartem "
        "Wasser (über 21 °dH) empfehlen wir, alle 120 Bezüge zu entkalken.",
        "Entkalken: Wassertank entnehmen, 0,5 Liter Wasser mit einer Packung Nordlicht-Entkalker mischen, Tank "
        "einsetzen und die Pflegetaste fünf Sekunden halten. Das Programm dauert etwa 25 Minuten.",
        "Die Brühgruppe kann entnommen werden. Spülen Sie sie einmal pro Woche unter fließendem Wasser ohne Spülmittel.",
    ]),
    ("6. Störungen", [
        "Fehler E1: Wassertank fehlt oder ist leer. Tank korrekt einsetzen und füllen.",
        "Fehler E4: Brühgruppe blockiert. Gerät ausschalten, Brühgruppe entnehmen, reinigen und wieder einsetzen.",
        "Fehler E7: Mahlwerk überlastet. Häufigste Ursache sind ölige Bohnen; Bohnenbehälter leeren und den "
        "Kundendienst kontaktieren.",
        "Kaffee zu dünn: Mahlgrad feiner stellen oder Getränkemenge verringern.",
    ]),
    ("7. Garantie", [
        "Die Garantie beträgt 24 Monate ab Kaufdatum. Verschleißteile wie Dichtungen und die Brühgruppe sind "
        "für 12 Monate abgedeckt. Schäden durch unterlassenes Entkalken sind von der Garantie ausgeschlossen.",
    ]),
]

SPECS = [
    ["Merkmal", "Wert"],
    ["Nennleistung", "1450 W"],
    ["Pumpendruck", "15 bar"],
    ["Wassertank", "1,8 l"],
    ["Bohnenbehälter", "250 g"],
    ["Gewicht", "8,2 kg"],
    ["Maße (B × H × T)", "24 × 36 × 43 cm"],
]

SCAN_PAGES = [
    [
        "WARTUNGSPROTOKOLL – Nordlicht K3",
        "Gerätenummer: K3-0815-DEMO",
        "",
        "14.03.2026  Entkalkung durchgeführt (Programm 25 min).",
        "            Härtegrad gemessen: 18 °dH.",
        "02.05.2026  Dichtung der Brühgruppe getauscht.",
        "            Ursache: Undichtigkeit, Wasser in der Tresterschale.",
        "17.06.2026  Fehler E7 nach Wechsel auf ölige Bohnen.",
        "            Mahlwerk gereinigt, Kunde informiert.",
        "",
        "Techniker: M. Beispiel",
    ],
    [
        "WARTUNGSPROTOKOLL – Seite 2",
        "",
        "09.09.2026  Entkalkung durchgeführt.",
        "            Nächste Entkalkung spätestens im Dezember 2026.",
        "21.10.2026  Mahlgrad von Stufe 5 auf Stufe 3 gestellt,",
        "            Kunde fand den Kaffee zu dünn.",
        "",
        "Empfehlung: Wasserfilter einsetzen, da das Wasser",
        "mit 18 °dH als hart gilt.",
    ],
]


def build_manual(path: Path) -> None:
    styles = getSampleStyleSheet()
    story = []
    for title, body in MANUAL:
        if body is None:
            story += [Paragraph(title, styles["Title"]), Spacer(1, 0.5 * cm),
                      Paragraph("Fiktives Demodokument für ragnarok-local. Alle Angaben sind erfunden.", styles["Italic"]),
                      PageBreak()]
            continue
        story.append(Paragraph(title, styles["Heading1"]))
        if body == "TABLE":
            story.append(Table(SPECS, hAlign="LEFT"))
        else:
            story += [Paragraph(p, styles["BodyText"]) for p in body]
        story.append(Spacer(1, 0.6 * cm))
        if title.startswith(("2.", "4.")):
            story.append(PageBreak())
    SimpleDocTemplate(str(path), pagesize=A4, title="Nordlicht K3 – Bedienungsanleitung",
                      author="ragnarok-local demo").build(story)


def render_scan_page(lines: list[str], seed: int) -> Image.Image:
    rnd = random.Random(seed)
    width, height = 1654, 2339  # A4 at 200 dpi
    img = Image.new("L", (width, height), 245)
    draw = ImageDraw.Draw(img)
    font = ImageFont.truetype("/usr/share/fonts/truetype/dejavu/DejaVuSansMono.ttf", 34)
    y = 180
    for line in lines:
        draw.text((140, y), line, fill=25, font=font)
        y += 62
    for _ in range(4000):  # scanner dust
        x, yy = rnd.randrange(width), rnd.randrange(height)
        draw.point((x, yy), fill=rnd.randrange(80, 200))
    img = img.rotate(rnd.uniform(-1.2, 1.2), fillcolor=245, resample=Image.BICUBIC)
    return img.filter(ImageFilter.GaussianBlur(0.6))


def build_scan(path: Path) -> None:
    c = canvas.Canvas(str(path), pagesize=A4)
    c.setTitle("Wartungsprotokoll (Scan)")
    for i, lines in enumerate(SCAN_PAGES):
        tmp = HERE / f"_scan_{i}.png"
        render_scan_page(lines, seed=i).save(tmp)
        c.drawImage(str(tmp), 0, 0, width=A4[0], height=A4[1])
        c.showPage()
        tmp.unlink()
    c.save()


GARDEN = [
    ("Gartenhaus Fjordblick 2 – Aufbauanleitung", None),
    ("1. Lieferumfang und Werkzeug", [
        "Das Gartenhaus Fjordblick 2 ist ein fiktives Blockbohlenhaus aus nordischer Fichte mit einer "
        "Grundfläche von 2,4 × 2,4 Metern. Die Wandbohlen sind 28 mm stark.",
        "Sie benötigen einen Akkuschrauber, eine Wasserwaage, einen Gummihammer und eine Leiter. "
        "Für den Aufbau sind zwei Personen und etwa acht Stunden einzuplanen.",
    ]),
    ("2. Fundament", [
        "Das Gartenhaus braucht ein ebenes, tragfähiges Fundament. Empfohlen wird eine Betonplatte mit "
        "12 cm Stärke, die an jeder Seite 5 cm über die Grundfläche hinausragt.",
        "Alternativ ist ein Punktfundament aus neun Betonsteinen möglich. Die Steine müssen exakt in der "
        "Waage liegen, sonst klemmen später Tür und Fenster.",
    ]),
    ("3. Wände und Dach", [
        "Legen Sie die Grundbalken auf eine Feuchtigkeitssperre und setzen Sie die Wandbohlen Lage für Lage "
        "mit der Nut nach unten ein. Nach jeder vierten Lage die Diagonalen prüfen.",
        "Die Dachneigung beträgt 18 Grad. Die Dachpappe wird von unten nach oben mit 10 cm Überlappung "
        "verlegt und alle 5 cm mit Pappnägeln befestigt.",
    ]),
    ("4. Pflege und Garantie", [
        "Streichen Sie das Holz direkt nach dem Aufbau mit einer Holzschutzlasur und erneuern Sie den "
        "Anstrich alle drei Jahre. Unbehandeltes Holz vergraut und kann reißen.",
        "Die Garantie auf das Holz beträgt 5 Jahre ab Kaufdatum. Schäden durch fehlenden Holzschutz oder "
        "ein unebenes Fundament sind ausgeschlossen.",
    ]),
]


def build_garden(path: Path) -> None:
    styles = getSampleStyleSheet()
    story = []
    for title, body in GARDEN:
        if body is None:
            story += [Paragraph(title, styles["Title"]), Spacer(1, 0.5 * cm),
                      Paragraph("Fiktives Demodokument für ragnarok-local. Alle Angaben sind erfunden.", styles["Italic"]),
                      Spacer(1, 1 * cm)]
            continue
        story.append(Paragraph(title, styles["Heading1"]))
        story += [Paragraph(p, styles["BodyText"]) for p in body]
        story.append(Spacer(1, 0.6 * cm))
        if title.startswith("2."):
            story.append(PageBreak())
    SimpleDocTemplate(str(path), pagesize=A4, title="Gartenhaus Fjordblick 2 – Aufbauanleitung",
                      author="ragnarok-local demo").build(story)


RULES_TITLE = "Fjordhaven Traders – Rules of Play"

# Unnumbered entries with dot leaders, as in many rulebooks: not headings, but a page full of keywords.
RULES_CONTENTS = [
    ("Overview and Components", 2),
    ("Setup", 2),
    ("Playing a Round", 3),
    ("Action Phase", 3),
    ("Storm Phase", 3),
    ("Actions", 3),
    ("The Market", 4),
    ("End of the Game and Scoring", 4),
    ("Rules Clarifications", 4),
]

RULES = [
    ("1. Overview and Components", [
        "Fjordhaven Traders is a fictional trading game for 2 to 4 players aged 10 and up. "
        "A game takes about 45 minutes. Players run small harbours, load goods and buy ships.",
        "Components: 1 game board, 4 harbour boards, 60 goods cubes in four colours (fish, timber, wool and amber), "
        "40 coins, 24 ship cards and 1 storm die.",
    ]),
    ("2. Setup", [
        "Each player takes a harbour board, 3 coins and one goods cube of each colour.",
        "Shuffle the ship cards and place four of them face up next to the board as the market row. "
        "The youngest player becomes the start player.",
    ]),
    ("3. Playing a Round", [
        "A round consists of three phases: the action phase, the market phase and the storm phase.",
        "In the action phase each player, beginning with the start player, takes exactly two actions. "
        "The same action may be taken twice in one turn.",
        "In the storm phase the start player rolls the storm die. On a storm symbol every player must discard "
        "one goods cube of their choice, unless their harbour is repaired.",
    ]),
    ("4. Actions", [
        "Load: take two goods cubes of one colour from the supply.",
        "Sail: deliver goods to a ship card you own and receive the coins shown on the card.",
        "Buy a ship: pay the cost printed on a ship card from the market row and place it in front of you.",
        "Repair: pay 1 coin to protect your harbour from the next storm.",
    ]),
    ("5. The Market", [
        "At the end of each round discard the leftmost ship card of the market row and refill the row to four cards. "
        "If the ship deck is empty, shuffle the discarded ship cards to form a new deck.",
    ]),
    ("6. End of the Game and Scoring", [
        "The game ends after the round in which a player owns five ship cards, or after round 12 at the latest.",
        "Each coin is worth 1 point, each ship card 3 points and each set of four different goods 5 points. "
        "The player with the most points wins. In case of a tie, the player with more coins wins.",
    ]),
    ("7. Rules Clarifications", [
        "Coins are not limited; if they run out, use any substitute.",
        "A player may hold at most 12 goods cubes. Excess cubes must be discarded at the end of the action phase.",
    ]),
]


def build_rules(path: Path) -> None:
    styles = getSampleStyleSheet()
    story = [Paragraph(RULES_TITLE, styles["Title"]), Spacer(1, 0.3 * cm),
             Paragraph("Fictional demo document for ragnarok-local. All rules are made up.", styles["Italic"]),
             Spacer(1, 0.8 * cm), Paragraph("Contents", styles["Heading2"])]
    for entry, page in RULES_CONTENTS:
        story.append(Paragraph(f"{entry} {'.' * (70 - len(entry))} {page}", styles["BodyText"]))
    story.append(PageBreak())
    for title, body in RULES:
        story.append(Paragraph(title, styles["Heading1"]))
        story += [Paragraph(p, styles["BodyText"]) for p in body]
        story.append(Spacer(1, 0.6 * cm))
        if title.startswith(("2.", "4.")):
            story.append(PageBreak())
    SimpleDocTemplate(str(path), pagesize=A4, title=RULES_TITLE, author="ragnarok-local demo").build(story)


KRONENFELD_TITLE = "Kronenfeld – Spielregel"

KRONENFELD_CONTENTS = [("Spielmaterial", 2), ("Spielaufbau", 2), ("Fraktionen", 3), ("Spielablauf", 3), ("Spielende", 4)]

# Every faction sits in its own paragraph; the list is only complete if both columns are read in order.
KRONENFELD = [
    ("Spielmaterial", [
        "Kronenfeld ist ein erfundenes Strategiespiel für 2 bis 4 Personen. In der Schachtel befinden sich 1 Spielplan, "
        "60 Ressourcenkarten, 24 Burgplättchen, 4 Fraktionstableaus und 1 Startspielermarker aus Holz.",
        "Prüft vor der ersten Partie, ob alle Teile vorhanden sind. Fehlende Teile können beim Verlag nachbestellt werden.",
    ]),
    ("Spielaufbau", [
        "Legt den Spielplan in die Tischmitte. Mischt die Ressourcenkarten und legt sie als verdeckten Stapel neben den Spielplan.",
        "Jede Person wählt eine Fraktion, nimmt sich das passende Fraktionstableau und erhält 3 Ressourcenkarten auf die Hand.",
        "Wer zuletzt eine Burg besucht hat, erhält den Startspielermarker. Bei Gleichstand beginnt die jüngste Person.",
    ]),
    ("Fraktionen", [
        "Im Grundspiel gibt es vier Fraktionen. Erweiterungen fügen zwei weitere hinzu, insgesamt also sechs.",
        "Die Silbermark: ein Königreich der Händler, das Ressourcen günstiger tauscht.",
        "Der Moorbund: Kräutersammler aus den Sümpfen, die verdeckte Karten ansehen dürfen.",
        "Die Glutwacht: Schmiede aus dem Vulkangebirge, die Burgen schneller bauen.",
        "Die Nebelkrone: Seher aus dem Norden, die einmal pro Runde neu würfeln.",
        "Erweiterung Sturmküste: Die Salzfahrer, Seeleute, die über Wasserfelder ziehen.",
        "Erweiterung Sternenturm: Der Lichtorden, Gelehrte, die zusätzliche Siegpunkte für Bibliotheken erhalten.",
    ]),
    ("Spielablauf", [
        "Gespielt wird im Uhrzeigersinn. In deinem Zug ziehst du zuerst 1 Ressourcenkarte und führst dann genau 2 Aktionen aus.",
        "Mögliche Aktionen sind: eine Burg bauen, ein Feld weiterziehen oder 2 Karten mit dem Vorrat tauschen.",
        "Eine Burg kostet 1 Stein, 1 Holz und 1 Gold. Jede Burg ist am Spielende 3 Siegpunkte wert.",
    ]),
    ("Spielende", [
        "Das Spiel endet, sobald eine Person ihre fünfte Burg gebaut hat. Die laufende Runde wird noch zu Ende gespielt.",
        "Es gewinnt, wer die meisten Siegpunkte hat. Bei Gleichstand gewinnt, wer mehr Ressourcenkarten übrig hat.",
    ]),
]


def build_kronenfeld(path: Path) -> None:
    styles = getSampleStyleSheet()
    width, height = A4
    margin, gutter = 2 * cm, 1 * cm
    column = (width - 2 * margin - gutter) / 2
    frames = [Frame(margin, margin, column, height - 2 * margin, id="left"),
              Frame(margin + column + gutter, margin, column, height - 2 * margin, id="right")]
    doc = BaseDocTemplate(str(path), pagesize=A4, title=KRONENFELD_TITLE, author="ragnarok-local demo",
                          pageTemplates=[PageTemplate(id="two-columns", frames=frames)])
    story = [Paragraph(KRONENFELD_TITLE, styles["Title"]),
             Paragraph("Erfundenes Beispiel für ragnarok-local. Alle Regeln sind ausgedacht.", styles["Italic"]),
             Spacer(1, 0.5 * cm), Paragraph("Inhalt", styles["Heading2"])]
    for entry, page in KRONENFELD_CONTENTS:
        story.append(Paragraph(f"{entry} {'.' * (40 - len(entry))} {page}", styles["BodyText"]))
    story += [Spacer(1, 0.5 * cm), Paragraph("Willkommen", styles["Heading2"]),
              Paragraph("Kronenfeld erzählt von sechs Völkern, die um ein fruchtbares Tal streiten. Jede Partie dauert "
                        "etwa 45 Minuten. Diese Regel erklärt zuerst das Material, dann den Aufbau, die Fraktionen, "
                        "den Ablauf eines Zuges und das Spielende.", styles["BodyText"]),
              Spacer(1, 11 * cm)]  # pushes the rules down, so the faction list runs from the left into the right column
    for title, body in KRONENFELD:
        story.append(Paragraph(title, styles["Heading1"]))
        story += [Paragraph(p, styles["BodyText"]) for p in body]
        story.append(Spacer(1, 0.4 * cm))
    doc.build(story)


# The same boilerplate in every booklet of the series, as in real mission books.
MISSION_BOILERPLATE = [
    ("ALLIANZMODUS", "Dieser Modus erfordert mindestens eine Erweiterung und 4 Fraktionen, um jeweils eine Allianz "
                     "von 2 Fraktionen gegen die anderen 2 Fraktionen zu bilden."),
    ("SOLOMODUS", "Im Solomodus spielst du gegen die neutralen Burgen. Sie ziehen nie und bauen nie, verteidigen sich "
                  "aber mit 2 Würfeln."),
]

# "Gold>" and "Holz>" stand for resource symbols: icon fonts leave such names in the text layer.
MISSIONS = {
    "kronenfeld-mission-sturmkueste.pdf": ("Kronenfeld – Missionsheft Sturmküste", "Salzwind", [
        "Die Salzfahrer landen an der Küste des Tals. Wer die drei Leuchttürme hält, beherrscht den Seehandel.",
        "STARTRESSOURCEN Jede Fraktion erhält: 10 Gold> 3 Holz> 1 Stein>",
        "SZENARIOLÄNGE Das Szenario Salzwind dauert 9 Runden.",
        "FRAKTIONSANZAHL 2 Fraktionen",
        "FRAKTIONSVORBEREITUNG Fraktion: Salzfahrer Fraktionsheld: Brann Fraktionsarmee: 2 Matrosen, 1 Kanone",
        "SIEGBEDINGUNG Es gewinnt, wer am Ende der 9. Runde die meisten Leuchttürme hält.",
    ]),
    "kronenfeld-mission-sternenturm.pdf": ("Kronenfeld – Missionsheft Sternenturm", "Sternenfall", [
        "Ein Stern ist in das Tal gestürzt. Der Lichtorden will seine Splitter für die Bibliothek bergen.",
        "STARTRESSOURCEN Jede Fraktion erhält: 6 Gold> 5 Holz> 2 Stein>",
        "SZENARIOLÄNGE Das Szenario Sternenfall dauert 12 Runden.",
        "FRAKTIONSANZAHL 3 Fraktionen",
        "SIEGBEDINGUNG Es gewinnt, wer zuerst 4 Sternensplitter in eine eigene Burg bringt.",
    ]),
}


def build_mission(path: Path) -> None:
    title, scenario, scenario_text = MISSIONS[path.name]
    styles = getSampleStyleSheet()
    story = [Paragraph(title, styles["Title"]),
             Paragraph("Erfundenes Beispiel für ragnarok-local. Alle Regeln sind ausgedacht.", styles["Italic"]),
             Spacer(1, 0.5 * cm)]
    # Contents entries mixed with notes: not a contents page, but full of dot leaders.
    for entry, page in [("Spielmodi", 2), ("Allianzmodus", 2), ("Solomodus", 2), (f"Szenario {scenario}", 3)]:
        story.append(Paragraph(f"{entry} {'.' * (60 - len(entry))} {page}", styles["BodyText"]))
    story += [Spacer(1, 0.3 * cm),
              Paragraph("Dieses Heft ergänzt die Spielregel von Kronenfeld. Lies zuerst die Spielregel und dann das "
                        "Szenario, das ihr spielen wollt. Die Spielmodi gelten für alle Missionshefte. Jedes Szenario nennt "
                        "Startressourcen, Länge und Siegbedingung. Wo ein Szenario einer Regel widerspricht, gilt das "
                        "Szenario. Fehlt eine Angabe, gilt die Spielregel.", styles["BodyText"]),
              PageBreak(), Paragraph("SPIELMODI", styles["Heading1"])]
    for heading, text in MISSION_BOILERPLATE:
        story += [Paragraph(heading, styles["Heading2"]), Paragraph(text, styles["BodyText"])]
    story += [PageBreak(), Paragraph(f"SZENARIO {scenario.upper()}", styles["Heading1"])]
    story += [Paragraph(p, styles["BodyText"]) for p in scenario_text]
    SimpleDocTemplate(str(path), pagesize=A4, title=title, author="ragnarok-local demo").build(story)


BUILDERS = {
    "nordlicht-k3-handbuch.pdf": build_manual,
    "wartungsprotokoll-scan.pdf": build_scan,
    "gartenhaus-fjordblick.pdf": build_garden,
    "fjordhaven-rules.pdf": build_rules,
    "kronenfeld-regeln.pdf": build_kronenfeld,
    "kronenfeld-mission-sturmkueste.pdf": build_mission,
    "kronenfeld-mission-sternenturm.pdf": build_mission,
}

if __name__ == "__main__":
    for name in sys.argv[1:] or BUILDERS:
        BUILDERS[name](HERE / name)
        print(f"written {name}")
