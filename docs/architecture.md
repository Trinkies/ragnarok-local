# Architektur und Designentscheidungen

## Schichten

```mermaid
flowchart TB
    Web[Ragnarok.Web<br/>Blazor · REST-API · Composition Root] --> App[Ragnarok.Application<br/>Use Cases · Ports]
    Web --> Infra[Ragnarok.Infrastructure<br/>Adapter]
    Infra --> App
    App --> Domain[Ragnarok.Domain<br/>Entitäten]
```

Die Application-Schicht kennt nur Ports (`IChatModel`, `IEmbeddingModel`, `IVectorStore`, `IPdfTextExtractor`, `IOcrEngine`, …).
Dadurch lässt sich der komplette RAG-Ablauf mit Fakes testen, und ein Wechsel etwa von Qdrant zu pgvector betrifft nur einen Adapter.

## Ablauf einer Frage

```mermaid
sequenceDiagram
    participant U as Browser
    participant C as ChatService
    participant O as Ollama
    participant Q as Qdrant
    participant D as SQLite / PostgreSQL
    U->>C: Frage
    C->>D: Frage speichern, Verlauf und Sammlung laden
    C->>O: Embedding der Frage
    C->>Q: Top-k Suche (Kosinus, Mindestscore, ggf. nur Dokumente der Sammlung)
    C-->>U: Quellen (vor dem ersten Token)
    C->>O: System-Prompt + Verlauf + Frage (stream)
    O-->>C: Tokens
    C-->>U: Tokens
    C->>D: Antwort + verwendete Quellen speichern
```

## Entscheidungen

| Thema | Entscheidung | Begründung |
|---|---|---|
| LLM-Laufzeit | Ollama über REST | Einfache Modellverwaltung, CPU und GPU, kein Cloud-Zugriff. |
| Vektordatenbank | Qdrant über REST | Payload-Filter (Löschen pro Dokument), Score-Threshold, eigener Container. REST statt gRPC-SDK hält die Abhängigkeiten klein und ist gut stubbar. |
| Metadaten | SQLite + EF Core, wahlweise PostgreSQL | SQLite: kein Passwort, keine weitere Infrastruktur. PostgreSQL per `Database:Provider` für gemeinsam genutzte Installationen; dasselbe Modell, kein providerspezifischer Code außer dem Schema-Upgrade, das nur für SQLite-Bestände nötig ist. `DateTime` (UTC) statt `DateTimeOffset`, weil SQLite danach nicht sortieren kann; PostgreSQL speichert es als `timestamptz`. |
| Text aus PDF | Poppler `pdftotext -layout` | Robust, schnell, behält Spaltenreihenfolge; Seiten per Form Feed getrennt → exakte Seitenzitate. |
| OCR | PaddleOCR als Sidecar, Tesseract als Fallback | PaddleOCR erkennt Scans und Fotos deutlich besser, braucht aber Python. Tesseract läuft im Web-Container und springt ein, wenn der Sidecar fehlt. Die Layout-Pipeline (PP-Structure) ist auf CPU zu langsam und bewusst nicht im Einsatz. |
| Chunking | pro Seite und Abschnitt, ≈1000 Zeichen, 150 Überlappung | Chunks überschreiten nie eine Seitengrenze, dadurch stimmen die Zitate. Nummerierte Überschriften („3. Wände und Dach“, „2.1 …“) und Zeilen in Großbuchstaben beginnen einen neuen Abschnitt, damit ein Chunk nicht zwei Themen mischt (Dach und Garantie). Innerhalb eines Abschnitts Schnitte bevorzugt an Absatz-, dann Satz-, dann Wortgrenzen. |
| Inhaltsverzeichnisse | Einträge vor dem Zerlegen entfernen | Ein Inhaltsverzeichnis nennt fast jedes Thema, beantwortet aber keins; im Index gewinnt es Stichwortsuchen und wird statt der Regel zitiert. Erkannt wird eine Seite mit mindestens vier Einträgen (Punkte als Füllzeichen oder breite Lücke, dann Seitenzahl), die mindestens die Hälfte der Zeilen ausmachen und deren Seitenzahlen nie kleiner werden. Die Seitenverweise zu nutzen, um die verwiesene Seite nach vorn zu holen, wäre der nächste Schritt; gedruckte Seitenzahlen weichen aber oft von den PDF-Seiten ab. |
| Hybrid-Suche | Vektorsuche entscheidet über Relevanz, Stichwortsuche ordnet und rettet | Reine Stichwortsuche mischt Themen („Garantie“ steht im Kaffee- und im Gartenhaus-Handbuch). Deshalb filtert die Vektorsuche mit relativer Schwelle wie bisher; die Stichwortsuche sortiert per Reciprocal Rank Fusion um und holt ihre zwei stärksten Treffer zurück, wenn sie über dem absoluten Mindestscore liegen (`Rag:KeywordRescue`). Angezeigt wird weiter der Kosinus-Score. |
| Stichwort-Vektor | Wörter + Vier-Buchstaben-Stücke, BM25-Sättigung, IDF in Qdrant | Wortstücke machen deutsche Komposita auffindbar („gewartet“ ↔ „Wartungsprotokoll“), ohne Stemmer pro Sprache. Akzente und Groß-/Kleinschreibung werden ignoriert. Qdrant rechnet die IDF selbst (Sparse-Vektor mit `modifier: idf`), daher keine zweite Suchmaschine. Längennormalisierung entfällt, weil Chunks ähnlich lang sind. |
| Suchart | pro Unterhaltung: kombiniert, nach Bedeutung, nach Stichwörtern | „Nach Stichwörtern“ braucht kein Embedding und hat keine Themen-Schwelle (BM25-Scores haben keine gemeinsame Skala) – gedacht für exakte Begriffe wie Kartennamen oder Regelnummern. |
| Embedding-Text | Kontextzeile „Dokumenttitel › Überschrift“ + Chunk-Text | Ohne Kontext weiß ein Chunk „4. Pflege und Garantie“ nicht, zu welchem Produkt er gehört, und die Garantie der Kaffeemaschine landet in der Antwort zum Gartenhaus. Bewusst nur Titel und Überschrift, keine Dateinamen oder Seitenzahlen – die stehen in der Payload. Die Kontextzeile steht auch im Prompt. |
| Kontext | Budget in Zeichen | Kleine lokale Modelle verlieren still Kontext, wenn `num_ctx` überläuft. Erst die besten Treffer, dann der neueste Verlauf. |
| Prompt | nummerierte Quellen, Zitierpflicht, feste Ablehnung | Reduziert Halluzinationen und macht Antworten prüfbar. Quellentext wird als Daten markiert (Prompt-Injection aus PDFs). |
| Hintergrundverarbeitung | `Channel<Guid>` + `BackgroundService` | Upload antwortet sofort; ein Dokument nach dem anderen, damit Chat-Antworten nicht ausgebremst werden. Unfertige Dokumente werden nach einem Neustart erneut eingereiht. |
| Wechsel des Embedding-Modells | wird erkannt und abgelehnt | `EnsureCollectionAsync` vergleicht die Vektorgröße und fordert ein Neu-Einlesen statt still falscher Treffer. |
| Sammlungen | Filter auf die Dokument-IDs der Sammlung (`match any` auf `document_id`) | Die Zuordnung steht nur in der Datenbank. Ein Dokument in eine andere Sammlung zu verschieben, ist deshalb ein Datenbank-Update ohne neues Embedding; der Filter nutzt den vorhandenen Keyword-Index. Für Sammlungen mit Tausenden Dokumenten wäre die Sammlungs-ID in der Payload günstiger. |
| Leere Sammlung | keine Suche, Modell lehnt ab | Eine Unterhaltung auf eine leere Sammlung bekommt keine Quellen, statt still auf alle Dokumente auszuweichen. |
| REST-API | Minimal APIs im Web-Projekt über denselben Use Cases | Keine eigene Logik: Oberfläche und API verhalten sich gleich. Fragen als komplette Antwort oder als Server-Sent Events (Quellen, Tokens, Abschluss). Ohne Schlüssel nur lokal erreichbar; mit `Api:Key` ist der Header `X-Api-Key` Pflicht. |
| Feedback | Bewertung an der Antwort, Export als Fragenkatalog-Entwurf | Die Bewertung allein verbessert nichts. Erst als Testfall in `eval-set.json` wird sie Teil der nächtlichen Messung: hilfreiche Antworten sichern als Regressionstest die Quelle, nicht hilfreiche werden zu Fehlerfällen. Der Entwurf wird von Hand geprüft, bevor er in den Katalog kommt – Schlüsselbegriffe der richtigen Antwort kann nur ein Mensch festlegen. |
| Schema-Änderungen | `EnsureCreated` + `SchemaUpgrader` | `EnsureCreated` ändert bestehende Datenbanken nie. Ergänzungen (z. B. Sammlungen) prüft und ergänzt ein kleiner, idempotenter Schritt beim Start. |
| Blazor Server + EF Core | DbContext pro Operation | Circuits leben lange; ein langlebiger DbContext wäre nicht threadsicher und würde veralten. |
