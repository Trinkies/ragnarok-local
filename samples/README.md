# Demo-Dokumente

Alle PDFs sind **fiktiv und selbst erzeugt** (`python samples/generate_samples.py`):

| Datei | Typ | zeigt |
|---|---|---|
| `nordlicht-k3-handbuch.pdf` | Text-PDF, 4 Seiten | Extraktion mit Poppler, Seitenzitate |
| `wartungsprotokoll-scan.pdf` | reines Bild-PDF, leicht schief und verrauscht | OCR mit PaddleOCR bzw. Tesseract |
| `gartenhaus-fjordblick.pdf` | Text-PDF, 2 Seiten, anderes Thema | Themenreinheit: Fragen zum Gartenhaus dürfen keine Kaffeemaschinen-Quellen ziehen und umgekehrt (beide haben z. B. eine „Garantie“) |
| `fjordhaven-rules.pdf` | englisches Regelbuch mit Inhaltsverzeichnis | deutsche Fragen zu englischer Quelle, Inhaltsverzeichnis-Filter |
| `kronenfeld-regeln.pdf` | deutsches Regelheft in zwei Spalten | Spalten werden nacheinander gelesen statt Zeile für Zeile vermischt; die Fraktionsliste läuft über beide Spalten |
| `kronenfeld-mission-sturmkueste.pdf`, `kronenfeld-mission-sternenturm.pdf` | zwei Missionshefte einer Reihe | gleiche Standardtexte in beiden Heften (Beinahe-Duplikate), Punktlinien, Ressourcensymbole als „Gold>“ wie bei Symbol-Schriften |

Beispielfragen: „Wie oft muss ich entkalken?“, „Was bedeutet Fehler E7 und ist er schon einmal aufgetreten?“, „Welcher Wasserhärtegrad wurde gemessen?“
