"""Generates the demo PDFs in this folder. All content is fictional and self-written.

    pip install reportlab pillow
    python samples/generate_samples.py

- nordlicht-k3-handbuch.pdf     text PDF  -> exercised by Poppler (pdftotext)
- wartungsprotokoll-scan.pdf    image-only PDF, slightly rotated and noisy -> exercised by OCR
- gartenhaus-fjordblick.pdf     text PDF on an unrelated topic -> tests that answers stay on topic
"""

from __future__ import annotations

import random
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont
from reportlab.lib.pagesizes import A4
from reportlab.lib.styles import getSampleStyleSheet
from reportlab.lib.units import cm
from reportlab.pdfgen import canvas
from reportlab.platypus import PageBreak, Paragraph, SimpleDocTemplate, Spacer, Table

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


if __name__ == "__main__":
    build_manual(HERE / "nordlicht-k3-handbuch.pdf")
    build_scan(HERE / "wartungsprotokoll-scan.pdf")
    build_garden(HERE / "gartenhaus-fjordblick.pdf")
    print("samples written")
