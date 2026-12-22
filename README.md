# ragnarok-local

**Ein vollständig lokaler KI-Chatbot für eigene PDF-Dokumente – Retrieval-Augmented Generation mit .NET, Ollama und Qdrant.**
Keine Cloud, keine API-Keys: Dokumente, Fragen, Antworten und Vektoren verlassen den eigenen Rechner nicht. Ins Netz geht es nur beim Einrichten – um Container-Images und Modellgewichte herunterzuladen; die Qdrant-Telemetrie ist abgeschaltet.

[![CI](https://github.com/Trinkies/ragnarok-local/actions/workflows/ci.yml/badge.svg)](https://github.com/Trinkies/ragnarok-local/actions/workflows/ci.yml)
[![Offline operation](https://github.com/Trinkies/ragnarok-local/actions/workflows/offline.yml/badge.svg)](https://github.com/Trinkies/ragnarok-local/actions/workflows/offline.yml)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![License: MIT](https://img.shields.io/badge/license-MIT-green)

## Was es kann

- **Fragen an eigene PDFs** – Antworten stützen sich ausschließlich auf die hochgeladenen Dokumente. Angezeigt werden die Abschnitte, auf die sich die Antwort beruft, mit Datei und Seite – nicht einfach alle Suchtreffer: die vom Modell mit `[n]` zitierten Quellen, und fehlen Zitate, die Abschnitte, die die meisten Schlüsselbegriffe und Zahlen der Antwort enthalten. Ob eine Quelle die Aussage inhaltlich trägt, wird nicht geprüft (siehe [Grenzen](#grenzen-und-nächste-schritte)); eine Ablehnung hat keine Quellen.
- **Gescannte Dokumente** – Seiten ohne Textebene werden gerendert und per OCR erkannt: PaddleOCR (Sidecar), Fallback Tesseract.
- **Mehrere Unterhaltungen** mit Verlauf; der Verlauf fließt (budgetiert) in Folgefragen ein.
- **Hybrid-Suche** – kombiniert die Suche nach Bedeutung (Embeddings) mit einer Stichwortsuche, die auch Wortteile vergleicht: „gewartet“ findet „Wartungsprotokoll“, exakte Begriffe wie Fehlercodes oder Kartennamen rücken nach vorn. Pro Unterhaltung wählbar: kombiniert, nach Bedeutung oder nach Stichwörtern.
- **Sammlungen** – Dokumente lassen sich gruppieren, z. B. alle Regelbücher eines Spiels oder alle Unterlagen eines Geräts. Eine Unterhaltung kann auf eine Sammlung beschränkt werden und durchsucht dann nur deren Dokumente; eine neue Unterhaltung übernimmt die Sammlung der vorigen.
- **Feedback pro Antwort** – „Hilfreich“ / „Nicht hilfreich“ unter jeder Antwort. Die Seite *Feedback* sammelt die Bewertungen und exportiert sie als Entwurf im Format des Fragenkatalogs: Erfahrungen aus der Nutzung werden zu Testfällen der Evaluation.
- **REST-API** für andere Anwendungen: Sammlungen und Dokumente verwalten, Fragen stellen (komplette Antwort oder Streaming per Server-Sent Events), beschrieben als OpenAPI unter `/openapi/v1.json`. Siehe [REST-API](#rest-api).
- **Adminbereich** für Upload, Status, Neu-Einlesen und Löschen von Dokumenten; Verarbeitung läuft im Hintergrund.
- **Streaming** der Antwort Token für Token; die Quellen erscheinen schon vor dem ersten Token.
- **Start mit einem Befehl** über Docker Compose; alle Ports nur an `127.0.0.1` gebunden.

![Chat: Antwort in ganzen Sätzen mit zitierter Quelle aus dem gescannten Wartungsprotokoll (OCR) und den durchsuchten Abschnitten](docs/screenshots/chat.png)

![Dokumentverwaltung: drei Demo-PDFs, davon eines komplett per OCR erkannt](docs/screenshots/documents.png)

<sub>Screenshots automatisch erzeugt mit Playwright gegen den echten Stack ([Workflow](.github/workflows/screenshots.yml)); alle Dokumente sind fiktiv.</sub>

## Messergebnisse

Gemessen mit dem [Evaluations-Workflow](.github/workflows/e2e-real-models.yml): kompletter Stack mit echten Modellen auf einem GitHub-Runner ohne GPU, 14 Fragen zu drei fiktiven Demo-Dokumenten aus zwei Themen (Kaffeevollautomat inkl. gescanntem Wartungsprotokoll, Gartenhaus), [Fragenkatalog](tests/e2e/eval-set.json). Chat-Modell jeweils `llama3.2`.

| | `nomic-embed-text` | `bge-m3` | `bge-m3` + Abschnitte | **+ Hybrid-Suche** (Standard) |
|---|---|---|---|---|
| Richtige Quelle zitiert (bei Ablehnung: keine) | 13/14 | 13/14 | 14/14 | **14/14** |
| Richtige Antwort | 11/14 | 11/14 | 12/14 | **14/14** |
| Kein Abschnitt aus dem falschen Thema durchsucht | 8/13 | 12/13 | 13/13 | **12/13** |
| Abschnitte aus dem falschen Thema | 11 von 60 | 1 von 36 | 0 von 34 | **1 von 39** |
| Durchsuchte Abschnitte pro Frage | 4,7 | 2,6 | 2,4 | **2,8** |
| Mittlere Antwortzeit (CPU) | 26 s | 17 s | 21 s | **8 s**¹ |

Was die Zahlen zeigen: Das mehrsprachige `bge-m3` hält die Themen sauber auseinander und schickt dem Modell weniger, dafür passenderen Kontext. Das Zerlegen an Überschriften mit Kontextzeile („Gartenhaus Fjordblick 2 – Aufbauanleitung › 4. Pflege und Garantie“) behebt die Garantieangabe aus dem falschen Dokument und die erfundene Dachneigung. Die Hybrid-Suche behebt die letzte Lücke der Suche: Die Protokollseite mit der letzten Wartung war vorher nur der sechste von sechs Treffern; über die Wortstücke („gewartet“ ↔ „Wartungsprotokoll“) rückt sie nach vorn, und auch das kleine `llama3.2` antwortet richtig. Der Preis ist ein fremder Abschnitt bei der Garantiefrage zum Gartenhaus („Garantie“ steht auch im Kaffee-Handbuch); die Antwort blieb trotzdem richtig. Gegenprobe: Holt die Stichwortsuche nur ihren stärksten statt der zwei stärksten Treffer zurück (`Rag:KeywordRescue=1`), bleibt jedes Thema rein (0 von 34), aber die Wartungsfrage ist wieder falsch und es sind nur 12/14 richtige Antworten – deshalb ist 2 der Standard. Einzelne Antworten des kleinen Modells schwanken zwischen Läufen (etwa Grundregel oder Sonderregel beim Entkalken). Mit `CHAT_MODEL=qwen2.5:7b` (lokal mit GPU) waren auch diese Antworten stabil richtig; wer eine GPU hat, sollte ein 7B-Modell nehmen, siehe [Sprachmodelle wählen](#sprachmodelle-wählen). Die Evaluation läuft jede Nacht und bei jeder Änderung an Prompt, Retrieval oder Fragenkatalog.

**Erweiterter Fragenkatalog: drei Themen, zwei Sprachen.** Dazu kommt ein erfundenes englisches Brettspiel-Regelbuch mit Inhaltsverzeichnis (`samples/fjordhaven-rules.pdf`), abgefragt mit fünf deutschen Fragen; geprüft wird auch die zitierte Seite, damit ein zitiertes Inhaltsverzeichnis als Fehler zählt. Ergebnis mit 19 Fragen: **18/19** richtige Quellen, **18/19** richtige Antworten, Themenreinheit 17/18. Alle fünf Regelfragen wurden auf Deutsch und inhaltlich richtig beantwortet, vier davon mit der richtigen Seite; bei „Wann endet eine Partie?“ fehlte die Quellenangabe. Der Filter für Inhaltsverzeichnisse ändert diese Zahlen beim Beispiel nicht – Abschnitts-Überschriften und Hybrid-Suche bringen die Regelseiten ohnehin nach vorn. Er nimmt die Einträge aber aus dem Index (die erste Seite passt zur Frage nach dem Spielende nur noch mit 0,56 statt 0,63) und bleibt als Schutz für echte Regelbücher mit langen Inhaltsverzeichnissen.

¹ Die Antwortzeit hängt stark vom zugeteilten GitHub-Runner ab; beide Läufe der Hybrid-Suche am selben Tag lagen bei 8 s. Werte verschiedener Tage sind nur grob vergleichbar.

## Architektur

```mermaid
flowchart LR
    subgraph Browser
        UI[Blazor Server UI<br/>Chat · Dokumente · Sammlungen]
    end
    APP[Andere Anwendungen]

    subgraph web["web (ASP.NET Core, .NET 10)"]
        API[REST-API /api]
        CS[ChatService]
        DS[DocumentService]
        Q[(Ingestion-Queue)]
        W[IngestionWorker]
        IS[IngestionService]
        DB[(SQLite oder PostgreSQL<br/>Sessions · Metadaten)]
        P[Poppler<br/>pdftotext · pdftoppm · pdfinfo]
        T[Tesseract]
    end

    OCR[PaddleOCR-Sidecar<br/>FastAPI]
    RR[Reranker-Sidecar<br/>bge-reranker-v2-m3]
    OL[Ollama<br/>llama3.2 · bge-m3]
    QD[(Qdrant<br/>Vektoren)]

    UI -- SignalR --> CS
    APP -- HTTP --> API --> CS & DS
    UI --> DS --> Q --> W --> IS
    IS --> P
    IS -- gescannte Seite --> OCR
    IS -. Fallback .-> T
    IS -- Embeddings --> OL
    IS -- Upsert --> QD
    CS -- Frage einbetten --> OL
    CS -- Top-k-Suche --> QD
    CS -. Kandidaten bewerten .-> RR
    CS -- Prompt + Streaming --> OL
    CS & DS --> DB
```

**Einlesen (Ingestion):** PDF speichern (SHA-256-Duplikatprüfung) → Erscheinungsdatum aus den PDF-Metadaten (`pdfinfo`), falls keins von Hand gesetzt ist → `pdftotext` pro Seite → Seiten mit weniger als 40 Zeichen werden mit `pdftoppm` gerendert und per OCR erkannt → mehrspaltige Seiten in Lesereihenfolge bringen (`pdftotext -layout` stellt die Spalten nebeneinander; eine durchgehende Leerraum-Lücke wird gesucht, dann erst die linke, dann die rechte Spalte; auch schmale Kästen nebeneinander ab etwa 12 Zeichen Breite, Blocksatzzeilen, die ein, zwei Zeichen in die Lücke ragen, eine lange Spalte neben einem kurzen Absatz und Spalten, die sich fast berühren (Text, der um eine Grafik fließt; dann gilt die Stelle als Lücke, die die wenigsten Zeilen kreuzen); die Lücke zwischen Aufzählungszeichen und Text ist keine Spalte; bleibt eine Spalte mehrere Zeilen leer, während die andere weiterläuft, wird daraus eine Leerzeile, damit der Abstand über einer Überschrift erhalten bleibt; Tabellen mit kurzen oder überwiegend numerischen Zellen bleiben unberührt) → Inhaltsverzeichnisse erkennen (Einträge wie „Setup ..... 2“, Seitenzahlen aufsteigend, auch zwei Spalten von Einträgen auf denselben Zeilen) und ihre Einträge entfernen → Layout-Rauschen entfernen (Punktlinien aus Formularen und nicht erkannten Inhaltsverzeichnissen; Platzhalter aus Symbol-Schriften wie „Gold>“ oder „<SpellPower>“ werden zu „[Gold]“; am Zeilenende getrennte Wörter werden zusammengefügt, „Kom-“ / „mando“ → „Kommando“) → Zerlegen pro Seite an Überschriften (nummeriert wie „3. Wände und Dach“ oder in Großbuchstaben; ein umbrochener nummerierter Schritt wie „2. Wählt eure Fraktionen aus den / stehenden aus.“ ist keine Überschrift; ebenso wenig ein Hinweis wie „KÜSTEN-ERWEITERUNG“, der ohne Abstand zwischen zwei Punkten derselben Aufzählung steht, und die nummerierten Beschriftungen einer Abbildung („1. Name   3. Effekt“ / „2. Hintergrundgeschichte“); eine Überschrift gilt über das Seitenende hinaus, außer die nächste Seite beginnt mit einem eigenen kurzen Titel wie „Zugreihenfolge“ und einer Leerzeile) → Chunking pro Abschnitt (≈1000 Zeichen, 150 Überlappung, Schnitt an Absatz- oder Satzgrenzen), jeder Chunk beginnt mit „Dokumenttitel › Überschrift“ → Embedding mit Ollama, dazu ein Stichwort-Vektor (Wörter und Vier-Buchstaben-Stücke, Häufigkeit nach BM25) → Upsert in Qdrant mit beiden Vektoren und Datei, Seite und Chunk-Index als Payload.

**Fragen (Retrieval & Generation):** Folgefragen zur Suchanfrage umformulieren (ab der zweiten Frage einer Unterhaltung macht das Chat-Modell aus „Was ist mit Bay und Starspire?“ und den vorigen Fragen eine eigenständige Suchanfrage; frühere Antworten fließen nicht ein; gesucht wird mit der umformulierten und mit der gestellten Frage, die Treffer werden per Reciprocal Rank Fusion zusammengeführt, damit eine Umformulierung, die das Thema der vorigen Fragen in eine eigenständige Frage trägt, deren Treffer nicht verdrängt; abschaltbar mit `Rag:RewriteFollowUps=false`) → Begriffe der Sammlung ergänzen (nennt die Frage „Emberwatch“ und steht in der Sammlung `Emberwatch = Glutwacht`, wird auch nach „Glutwacht“ gesucht) → Suchanfrage einbetten (Standard: mehrsprachiges `bge-m3`; bei `nomic-embed-text` automatisch mit den Task-Präfixen `search_query:` bzw. `search_document:`) → Kosinus-Suche in Qdrant (Top-k, Mindestscore; bei einer Unterhaltung mit Sammlung nur über deren Dokumente) → Beinahe-Duplikate entfernen (gleicher Standardsatz aus mehreren Heften einer Reihe belegt sonst mehrere Plätze; verglichen wird der Text ohne Kopfzeile) → relative Schwelle: nur Treffer nahe am besten Treffer (`Rag:MaxScoreGap`), damit Dokumente zu anderen Themen nicht mitkommen → Stichwortsuche über dieselben Dokumente (Qdrant gewichtet seltene Begriffe stärker, IDF; Begriffe der Kopfzeile „Dokument › Überschrift“ zählen doppelt; Fragewörter wie „viele“, „gibt“ oder „insgesamt“ zählen nicht) und Reciprocal Rank Fusion: exakte Treffer rücken nach vorn, die stärksten Stichworttreffer kommen zurück, wenn die Schwelle sie knapp aussortiert hat → Re-Ranking (wenn der Reranker-Dienst läuft): ein Cross-Encoder liest Frage und Abschnitt zusammen und bewertet bis zu 30 Kandidaten (`Rag:RerankCandidates`): erst die Treffer von eben, dann die von der Schwelle aussortierten Vektortreffer, dann die übrigen Stichworttreffer. So kommt auch eine Seite nach vorn, die die Antwort auflistet, ohne die Worte der Frage zu wiederholen („Welche Fraktionen gibt es?“ gegen eine Seite mit sieben Erweiterungen). Kandidaten unter 0,05 (`Rag:RerankMinScore`) fallen weg, der angezeigte Score ist dann der des Rerankers (0–1). Fällt der Dienst aus oder hält er alles für unpassend, gilt die Reihenfolge der Suche. Bei Folgefragen entscheidet der bessere der beiden Reranker-Scores (umformulierte und gestellte Frage) über die Reihenfolge; findet der Reranker zu einer der beiden Formulierungen nichts Passendes („Ich dachte, es sind 10“), zählen nur die Treffer der anderen. Im Log steht pro Suche, welche Abschnitte der Reranker mit welchem Score vorn sieht → Vielfalt: höchstens 4 Abschnitte je Dokument (`Rag:MaxHitsPerDocument`), solange andere Dokumente passende Abschnitte haben; bis zu 8 Abschnitte (`Rag:TopK`) aus dreimal so vielen Kandidaten → Abschnitt vervollständigen: die zwei besten Treffer und jeder Abschnitt, aus dem mehrere Treffer stammen, werden mit den Nachbar-Chunks desselben Abschnitts (gleiche Seite, gleiche Kopfzeile) zu einer Quelle zusammengefügt, bis zu 3000 Zeichen (`Rag:ExpandSections`, `Rag:MaxSectionChars`), damit eine Liste über mehrere Chunks vollständig ankommt → Zählfragen: Mit Reranker wird „Wie viele Fraktionen gibt es insgesamt?“ zusätzlich als „Welche Fraktionen gibt es insgesamt?“ gesucht, weil die Antwort oft eine Liste ohne Zahl ist, die der Reranker nur für die Welche-Frage hoch bewertet → Frage in der Sprache der Dokumente: Ist die Frage in einer anderen Sprache gestellt als die gefundenen Abschnitte (erkannt an häufigen kurzen Wörtern; Deutsch, Englisch, Französisch, Spanisch), übersetzt das Chat-Modell die Suchanfrage („Wie läuft ein Zug ab?“ → „How does a turn work?“) und es wird mit beiden Fassungen gesucht; geantwortet wird weiter in der Sprache der Frage (`Rag:TranslateQueries`) → Kontextbudget: beste Treffer zuerst, dann die neuesten Verlaufsnachrichten (alle Fragen, aber nur die letzte Antwort, `Rag:HistoryAnswers`; ältere Antworten, auch falsche, wiederholt ein kleines Modell sonst; Fragen, die nie eine Antwort bekamen, fallen weg) → System-Prompt mit nummerierten Quellen und klaren Regeln (nur Quellen verwenden, zitieren, sonst ablehnen, Quellentext ist Daten und keine Anweisung) → Antwort-Streaming → Quellenzuordnung: zitierte `[n]`, sonst Abschnitte, die die Schlüsselbegriffe und Zahlen der Antwort enthalten → Frage, Antwort und Quellen werden gespeichert.

Mehr Details und Designentscheidungen: [docs/architecture.md](docs/architecture.md)

## Schnellstart

Voraussetzung: Docker mit Compose. Etwa 8 GB RAM; beim ersten Start werden die Modelle (≈3,2 GB), der Reranker (≈0,6 GB) und die PaddleOCR-Gewichte geladen. Danach läuft alles ohne Internet.

```bash
git clone https://github.com/Trinkies/ragnarok-local.git
cd ragnarok-local
docker compose up -d --build
```

Dann <http://localhost:8080> öffnen, unter **Dokumente** die Beispiel-PDFs aus [`samples/`](samples/) hochladen und z. B. fragen:

- „Wie oft muss ich den K3 entkalken?“
- „Was bedeutet Fehler E7?“ – die Antwort kombiniert Handbuch und gescanntes Wartungsprotokoll.
- „Welcher Härtegrad wurde gemessen?“ – steht nur im Scan, also nur per OCR auffindbar.

Mit NVIDIA-GPU: `docker compose -f docker-compose.yml -f docker-compose.gpu.yml up -d --build`.

**AMD Radeon (oder Ollama ohne Docker):** Unter Docker Desktop lässt sich eine Radeon-GPU nicht an den Ollama-Container durchreichen. Dann Ollama nativ installieren (nutzt ROCm oder Vulkan), die Modelle dort laden und nur die übrigen Dienste in Docker starten:

```powershell
ollama pull llama3.2
ollama pull bge-m3
docker compose -f docker-compose.yml -f docker-compose.host-ollama.yml up -d --build web qdrant paddleocr reranker
```

Erreicht die Web-App Ollama nicht (`/health/ready`), hört Ollama nur auf `127.0.0.1`: Umgebungsvariable `OLLAMA_HOST=0.0.0.0` setzen, Ollama neu starten und Port 11434 in der Firewall für fremde Netze sperren.
Andere Sprachmodelle: siehe [Sprachmodelle wählen](#sprachmodelle-wählen).

Status der Abhängigkeiten: <http://localhost:8080/health/ready>

**Reranker:** Der Dienst `reranker` ordnet die Suchtreffer mit dem mehrsprachigen Cross-Encoder `bge-reranker-v2-m3` (INT8, CPU) neu und kostet pro Frage etwa 1–3 Sekunden. Ohne ihn: `RERANKER_URL=` (leer) in die `.env`, dann gilt die Reihenfolge der Suche. Bis das Modell geladen ist, meldet `/health/ready` „Degraded“; Fragen funktionieren in der Zeit ohne Re-Ranking.

### Sprachmodelle wählen

Die App nutzt zwei Modelle aus Ollama, beide über Umgebungsvariablen einstellbar:

| Variable | Aufgabe | Standard |
|---|---|---|
| `CHAT_MODEL` | formuliert die Antwort aus den gefundenen Abschnitten | `llama3.2` (3B, ≈2 GB) |
| `EMBEDDING_MODEL` | macht aus Abschnitten und Fragen Vektoren für die Suche | `bge-m3` (mehrsprachig) |

**Wechseln mit Docker** – `.env` anlegen und die Zeile ändern:

```powershell
Copy-Item .env.example .env        # Linux/macOS: cp .env.example .env
# in .env z. B.: CHAT_MODEL=qwen2.5:7b
docker compose up -d               # ollama-init lädt das neue Modell, web startet mit der neuen Einstellung
```

Mit nativem Ollama (AMD Radeon, siehe oben) lädt Docker keine Modelle; dann selbst laden und nur die Web-App neu starten:

```powershell
ollama pull qwen2.5:7b
docker compose -f docker-compose.yml -f docker-compose.host-ollama.yml up -d web
```

Denkende Modelle (qwen3, gpt-oss …) überlegen vor jeder Antwort, auch beim Umformulieren und Übersetzen der Suchanfrage. Das kostet viel Zeit; `CHAT_THINK=false` in `.env` (`Ollama:Think`) schaltet es ab. Leer gilt die Voreinstellung des Modells; für Modelle ohne Denkmodus leer lassen.

Ohne Docker (`dotnet run`) gilt `Ollama:ChatModel` / `Ollama:EmbeddingModel` in `appsettings.json` oder die Umgebungsvariablen `Ollama__ChatModel` / `Ollama__EmbeddingModel`.

**Chat-Modell:** Ein Wechsel wirkt sofort bei der nächsten Frage; Dokumente müssen nicht neu eingelesen werden. Größere Modelle halten sich besser an die Regeln (zitieren, nur aus den Quellen antworten) und ziehen aus mehreren Abschnitten die richtige Schlussfolgerung, z. B. das späteste Datum. Richtwerte (Download-Größe ≈ benötigter Grafikspeicher plus Kontext):

| Modell | Größe | Hinweis |
|---|---|---|
| `llama3.2` | ≈2 GB | Standard, läuft auch auf CPU in vertretbarer Zeit |
| `qwen2.5:7b` | ≈4,7 GB | gutes Deutsch und Regeltreue; Empfehlung ab 8 GB Grafikspeicher |
| `qwen2.5:14b` | ≈9 GB | deutlich bessere Schlussfolgerungen; braucht ≈12–16 GB Grafikspeicher |

Grundsätzlich funktioniert jedes Chat-Modell aus der [Ollama-Bibliothek](https://ollama.com/library); ohne GPU werden Modelle ab 7B spürbar langsam.

**Embedding-Modell:** Ein Wechsel ändert, wie Texte im Vektorraum liegen. Die App merkt das am Embedding-Profil, legt eine neue Qdrant-Collection an und liest beim nächsten Start alle Dokumente automatisch neu ein (bei vielen PDFs dauert das). Für `nomic-embed-text` setzt sie die nötigen Präfixe `search_query:` / `search_document:` selbst. Für deutsche Dokumente bleibt `bge-m3` die Empfehlung, siehe [Messergebnisse](#messergebnisse).

**Wirkung messen:** Unter *Actions → E2E with real models → Run workflow* lassen sich `chat_model` und `embedding_model` angeben; der Bericht zeigt dieselben Kennzahlen wie die Tabelle oben. Lokal (Stack läuft mit dem gewünschten Modell):

```powershell
$env:E2E_BASE_URL = "http://localhost:8080"; $env:E2E_REAL_MODELS = "1"
dotnet test tests/Ragnarok.E2ETests --filter RealModelEvaluationTests   # Bericht: TestResults/playwright/eval-report.md
```

### PostgreSQL statt SQLite

Standard ist eine SQLite-Datei im Datenverzeichnis, ohne weitere Installation. Für gemeinsam genutzte oder größere Installationen speichert die App Dokumente, Sammlungen und Unterhaltungen auch in PostgreSQL; die Vektoren bleiben in Qdrant.

```powershell
# in .env: POSTGRES_PASSWORD=<selbst wählen>
docker compose -f docker-compose.yml -f docker-compose.postgres.yml up -d --build
```

PostgreSQL läuft dann als eigener Container mit eigenem Volume und ist nur im Compose-Netz erreichbar. Mit nativem Ollama kommt `-f docker-compose.host-ollama.yml` dazu. Ohne Docker: `Database:Provider=PostgreSql` und `ConnectionStrings:Postgres` setzen. Die CI führt die PostgreSQL-Tests gegen einen echten PostgreSQL-Container aus; lokal laufen sie, wenn `TEST_POSTGRES` eine Verbindungszeichenfolge enthält.

### REST-API

Die Web-App bietet unter `/api` dieselben Funktionen wie die Oberfläche, damit andere Anwendungen den Chatbot einbinden können (z. B. eine Regel-Auskunft auf einer Spiele-Website). Die vollständige Beschreibung liegt als OpenAPI-Dokument unter <http://localhost:8080/openapi/v1.json>.

| Methode und Pfad | Zweck |
|---|---|
| `GET /api/libraries` · `POST /api/libraries` · `DELETE /api/libraries/{id}` | Sammlungen auflisten, anlegen, löschen (nur leere) |
| `PUT /api/libraries/{id}/glossary` | Begriffe, die in der Sammlung dasselbe meinen (`glossary`, eine Gruppe pro Zeile: `Emberwatch = Glutwacht`, auch `Bay, Buchten`; leer entfernt sie). Nennt eine Frage einen Begriff, sucht die Suche auch nach den anderen, und das Modell erfährt, dass die Quellen den anderen Namen verwenden können. Kein Neu-Einlesen nötig |
| `GET /api/documents?libraryId=` · `POST /api/documents` · `PUT /api/documents/{id}/library` · `DELETE /api/documents/{id}` | Dokumente auflisten, hochladen (multipart, Feld `file`, optional `libraryId`), verschieben, löschen |
| `PUT /api/documents/{id}/published` | Erscheinungsdatum eines Dokuments (`publishedOn`, `yyyy-MM-dd`, `null` = unbekannt). Beim Einlesen aus den PDF-Metadaten übernommen, wenn keins gesetzt ist. Widersprechen sich Quellen gleichen Gewichts, gilt die neuere (spätere Regelhefte, Errata, Erweiterungen); die Priorität geht vor. Kein Neu-Einlesen nötig |
| `PUT /api/documents/{id}/priority` | Gewicht eines Dokuments in Antworten (`priority`): `Authoritative` (z. B. FAQ, Errata) gilt bei Widersprüchen vorrangig, `Supplementary` (z. B. inoffizielle Erklärungen) tritt zurück, `Excluded` wird nicht durchsucht, `Normal` ist der Standard. Markierte Quellen werden im Prompt gekennzeichnet; kein Neu-Einlesen nötig |
| `POST /api/ask` | Einzelfrage, optional auf eine Sammlung beschränkt und mit Suchart (`searchMode`: `Hybrid`, `Semantic`, `Keyword`); Antwort mit den verwendeten Quellen |
| `POST /api/conversations` · `POST /api/conversations/{id}/messages` · `GET /api/conversations/{id}/messages` · `DELETE /api/conversations/{id}` | Unterhaltung mit Verlauf (optional `libraryId`, `searchMode`): anlegen, Frage stellen, Verlauf abrufen, mit allen Nachrichten löschen |
| `POST /api/conversations/{id}/messages/stream` | wie oben, Antwort als Server-Sent Events: `sources`, `token` …, `done` |
| `PUT /api/messages/{id}/rating` · `GET /api/feedback` · `GET /api/feedback/eval-cases` | Antwort bewerten (`Helpful`, `NotHelpful`, `null`), Bewertungen abrufen, als Fragenkatalog-Entwurf exportieren |

```bash
# Sammlung anlegen, PDF hineinladen, Frage stellen
curl -s -X POST localhost:8080/api/libraries -H "Content-Type: application/json" -d '{"name":"Gartenhaus"}'
curl -s -X POST localhost:8080/api/documents -F file=@samples/gartenhaus-fjordblick.pdf -F libraryId=<id>
curl -s -X POST localhost:8080/api/ask -H "Content-Type: application/json" \
  -d '{"question":"Welche Dachneigung hat das Gartenhaus?","libraryId":"<id>"}'
```

**Zugriff:** Die Ports sind nur an `127.0.0.1` gebunden; ohne weitere Einstellung kann nur dieser Rechner die API aufrufen. Bevor der Port im Netz erreichbar wird, in `.env` einen Schlüssel setzen (`API_KEY=…`); jede Anfrage braucht dann den Header `X-Api-Key`. Soll eine Website die API direkt aus dem Browser aufrufen, deren Adresse als `API_ALLOWED_ORIGIN` eintragen (CORS). Der Schlüssel schützt nur die Routen unter `/api`, **nicht** die Weboberfläche mit Adminbereich und Feedback-Export – diese hat keine Anmeldung. Den Web-Port deshalb nicht ins Netz freigeben, sondern höchstens über einen Reverse-Proxy mit eigener Authentifizierung.

### Entwicklung ohne Docker für die Web-App

```bash
docker compose up -d ollama ollama-init qdrant paddleocr
dotnet run --project src/Ragnarok.Web        # http://localhost:5080
```

UI-Tests lokal (Docker und .NET-SDK nötig; ohne `E2E_BASE_URL` werden sie übersprungen):

```powershell
docker compose -f docker-compose.yml -f tests/e2e/docker-compose.e2e.yml up -d --build --wait web qdrant fake-ollama
dotnet build tests/Ragnarok.E2ETests
pwsh tests/Ragnarok.E2ETests/bin/Debug/net10.0/playwright.ps1 install chromium
$env:E2E_BASE_URL = "http://localhost:8080"; dotnet test tests/Ragnarok.E2ETests
```

Der E2E-Stack nutzt dieselben Volumes wie der normale Start; vorher `docker compose down` ausführen oder mit `-p ragnarok-e2e` einen eigenen Projektnamen wählen.

Nur für diesen Weg (Web-App per `dotnet run`, z. B. zum Debuggen) braucht der Rechner selbst Poppler und Tesseract; im Docker-Image ist beides schon enthalten.

**Windows (PowerShell):**

```powershell
winget install -e --id oschwartz10612.Poppler
winget install -e --id UB-Mannheim.TesseractOCR

# Pfade für diese Sitzung setzen (keine Änderung an appsettings.json nötig):
$poppler = (Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Recurse -Filter pdftotext.exe | Select-Object -First 1).DirectoryName
$env:Poppler__BinPath = $poppler
$env:Ocr__TesseractPath = "C:\Program Files\Tesseract-OCR\tesseract.exe"
$env:Ocr__TesseractLanguages = "eng"   # "deu+eng", wenn die deutschen Sprachdaten installiert sind

docker compose up -d qdrant paddleocr   # Ollama läuft nativ unter Windows
dotnet run --project src/Ragnarok.Web   # http://localhost:5080
```

Prüfen: `& "$poppler\pdftotext.exe" -v` und `& $env:Ocr__TesseractPath --list-langs`. Deutsche Sprachdaten für Tesseract: `deu.traineddata` von [tessdata](https://github.com/tesseract-ocr/tessdata) nach `C:\Program Files\Tesseract-OCR\tessdata` kopieren. Die Umgebungsvariablen überschreiben `appsettings.json` (`Poppler:BinPath`, `Ocr:TesseractPath`, `Ocr:TesseractLanguages`).

**Linux / macOS:** `sudo apt install poppler-utils tesseract-ocr tesseract-ocr-deu` bzw. `brew install poppler tesseract tesseract-lang`.

## Projektstruktur

```
src/
  Ragnarok.Domain           Entitäten (Document, Library, ChatSession, ChatMessage) – keine Abhängigkeiten
  Ragnarok.Application      Use Cases, Ports, Chunking, Kontextbudget, Prompt
  Ragnarok.Infrastructure   Ollama, Qdrant, Poppler, Tesseract, PaddleOCR, EF Core (SQLite, PostgreSQL), Hintergrund-Worker
  Ragnarok.Web              Blazor-Oberfläche, REST-API, Composition Root, Health Checks
services/paddleocr          Python-Sidecar (FastAPI) für PaddleOCR
services/reranker           Python-Sidecar (FastAPI, fastembed/ONNX) für den Cross-Encoder
tests/
  Ragnarok.UnitTests        Logik und Adapter, ohne laufende Dienste
  Ragnarok.IntegrationTests Web-App per WebApplicationFactory
  Ragnarok.E2ETests         Playwright-UI-Tests gegen den laufenden Stack
  e2e                       Fake-Ollama und Compose-Override für die UI-Tests
  hooks                     Tests der Claude-Code-Hooks
samples/                    Generator und fiktive Demo-PDFs
```

## Qualität

| | |
|---|---|
| **Tests** | xUnit: Chunking, Kontextbudget, Prompt, RAG-Ablauf und Ingestion mit Fakes, Sammlungen und Suchfilter, Schema-Upgrade alter Datenbanken, Ollama-/Qdrant-Clients gegen gestubbte HTTP-Antworten, Poppler-/Tesseract-Aufrufe, Web-App-Start und Seiten, REST-API inklusive Streaming, API-Schlüssel und OpenAPI-Dokument. Pytest für den Sidecar. Keine Tests brauchen laufende Modelle. |
| **UI-Tests** | Playwright (.NET) im echten Browser gegen den Docker-Stack: Unterhaltungen anlegen und löschen, PDFs hochladen bis „Bereit“ inklusive OCR-Zähler, Frage stellen mit gestreamter Antwort und zitierter OCR-Quelle, Stopp-Knopf, Duplikaterkennung, Sammlung anlegen und eine Unterhaltung darauf beschränken. Ein deterministischer Fake-Ollama macht die Tests unabhängig von Sprachmodellen. |
| **Modellwahl per Messung** | Mit drei Dokumenten zu verschiedenen Themen lieferte `nomic-embed-text` für fast jede Frage Ähnlichkeiten zwischen 0,6 und 0,8 – auch für fremde Themen. Das mehrsprachige `bge-m3` trennt deutlich besser (siehe [Messergebnisse](#messergebnisse)); deshalb ist es Standard. |
| **RAG-Evaluation** | Nächtlich und auf Knopfdruck läuft der komplette Stack mit echten Modellen (Ollama auf CPU, PaddleOCR) gegen einen Fragenkatalog ([`tests/e2e/eval-set.json`](tests/e2e/eval-set.json)): Retrieval-Trefferquote, Antwortgenauigkeit, Ablehnung ohne Quelle und Antwortzeit landen als Tabelle in der Job-Zusammenfassung ([Workflow](.github/workflows/e2e-real-models.yml)). Modelle lassen sich beim manuellen Start wählen, um Varianten zu vergleichen. |
| **Offline-Betrieb** | Nächtlich und bei Änderungen an Compose, Images oder Sidecar startet der komplette Stack einmal online (Modelle, OCR-Gewichte) und dann neu in einem Docker-Netz ohne Internetzugang. Dort muss er ein gescanntes PDF per PaddleOCR einlesen und eine Frage mit Quelle beantworten ([Workflow](.github/workflows/offline.yml), lokal: [`tests/offline/offline-smoke.sh`](tests/offline/offline-smoke.sh)). |
| **Screenshots** | Werden nicht von Hand gemacht: Der Workflow [Update screenshots](.github/workflows/screenshots.yml) startet den echten Stack, lädt die Demo-PDFs hoch, stellt Fragen und legt die Bilder per Playwright in einem Branch zur Prüfung ab. |
| **CI** | GitHub Actions: Build mit *Warnings as Errors*, `dotnet format`-Prüfung, Tests mit Coverage, Sidecar-Tests, Hook-Tests, Gitleaks, Docker-Build mit Smoke-Test, Playwright-UI-Tests mit Traces als Artefakt. |
| **KI-gestützte Entwicklung** | [`CLAUDE.md`](CLAUDE.md) beschreibt Architekturregeln für Claude Code. [Hooks](.claude/settings.json) setzen sie mechanisch durch: Schreibschutz für Secrets und Credential-Muster, kein Force-Push/Push auf `main`/`--no-verify`, automatisches Formatieren, Build und Tests vor dem Abschluss. Optional reviewt Claude Code Pull Requests headless ([`claude-review.yml`](.github/workflows/claude-review.yml)). |
| **Sicherheit** | Alles lokal; Ports nur auf `127.0.0.1`. Externe Tools werden ohne Shell mit `ArgumentList` aufgerufen. Gespeicherte Dateien bekommen generierte Namen; Pfade werden gegen Traversal geprüft. Prompt behandelt Dokumenttext als Daten (Schutz gegen Prompt Injection aus PDFs). |

## Grenzen und nächste Schritte

- **Keine Benutzerverwaltung.** Gedacht für den Einzelplatz; Oberfläche und API sind nur lokal erreichbar, die API optional per Schlüssel geschützt – die Oberfläche selbst nicht. Für Mehrbenutzerbetrieb: ASP.NET Core Identity oder OIDC, Rollen für den Adminbereich, Sitzungen pro Benutzer.
- **Schema per `EnsureCreated`** plus kleinem, idempotentem Upgrade für bestehende Datenbanken (`SchemaUpgrader`). Bei mehr Schemaänderungen auf EF-Core-Migrationen umstellen.
- **Quellenzuordnung ist eine Heuristik.** Zitate `[n]` werden nur auf gültige Nummern geprüft, nicht darauf, ob der Abschnitt die Aussage stützt; ohne Zitate entscheidet die Überlappung der Schlüsselbegriffe. Nächster Schritt: satzweiser Abgleich per Embedding-Ähnlichkeit oder Entailment-Prüfung.
- **Retrieval:** Der Reranker läuft auf der CPU und bewertet nur die Kandidaten, die Vektor- und Stichwortsuche gefunden haben; was keine der beiden findet, rettet auch er nicht. Inhaltsverzeichnisse (etwa in Regelbüchern) enthalten fast alle Fachbegriffe und können bei der Stichwortsuche vorn landen, obwohl die Antwort woanders steht; sie zu erkennen und auf die verwiesenen Seiten umzulenken, ist offen.
- **Tabellen und Layout** werden als Fließtext gelesen; strukturierte Extraktion fehlt bewusst (zu langsam auf CPU).

## Lizenz

[MIT](LICENSE) © 2026 Jens Trinkies. Die Demo-PDFs in `samples/` sind fiktiv und selbst erzeugt.
