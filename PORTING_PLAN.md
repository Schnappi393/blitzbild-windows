# Architektur- & Portierungsplan: Blitzbild für Windows (x64)

> **Status:** Alle 5 Meilensteine inkl. Dark Mode umgesetzt  
> **Referenzstand:** `cmagnussen/blitzbild-app` · v3.0.0 (Build 18) · Commit `2fce6e3d1f1537ce454cc2ee2d40c7d794f77938`  
> **Zielplattform:** Windows 10/11 (x64), cross-kompiliert unter Linux und testbar unter Wine (`wine-11.23`)

---

## Bestätigte Entscheidungen & Vorgaben (Stand vor M1)
- **Apple-Vision-Ersatz (M3):** Volle lokale ONNX-Pipeline (On-Demand-Download nach `%LocalAppData%\Blitzbild\Models\`) inklusive optionalem technischem Schärfe-/Belichtungs-Check (Laplacian-Varianz & Histogramm-Clipping).
- **RAW & HEIC (M5):** Schnelles Auslesen eingebetteter RAW-JPEGs plus HEIC/AVIF-Dekodierung (kein LibRaw-Demosaicing nötig).
- **Aussortieren & Papierkorb (M2):** `H` blendet wie im Original strikt nicht-destruktiv aus; zusätzlich wird ein optionaler Papierkorb-Befehl (`Entf` mit Bestätigungsdialog) ergänzt.
- **.NET & Name:** **.NET 10 LTS** und Projektname **Blitzbild** bestätigt.
- **Designsprache:** Natives **Windows 11 Fluent Design** via `FluentAvaloniaUI` (`2.5.1`) + `FluentIcons.Avalonia` (abgerundete Ecken, System-Dark/Light-Theme); Mica wird ausschließlich unter echtem Windows 11 ohne `--software-render` aktiviert und fällt unter Linux/Wine sauber auf solide Oberflächenfarben zurück.
- **Ausgabepfad der `.exe`:** `dotnet publish` schreibt die fertige `Blitzbild.exe` immer direkt in `./dist/win-x64` (`-o ./dist/win-x64`).

---

## 0. Überblick, Rahmenbedingungen & Lizenz / Markenrecht

### 0.1 Charakter des Originals
Das macOS-Original in `reference-macos/` ist eine kompakte, sehr fokussierte native SwiftUI-/AppKit-App (~99 KB über 9 Swift-Dateien, **0 externe Drittanbieter-Pakete**). Sie fungiert als digitaler Kontaktbogen für Fotografen: Ordner öffnen, blitzschnell per Tastatur durchschalten, Best Shots und Fotobuch-Auswahl markieren, optional lokal oder per Vision-LLM bewerten lassen und die Auswahl als sortierte Originale in einen neuen Ordner exportieren.

### 0.2 Verbindliche Rahmenbedingungen für den Windows-Port
- **Tech-Stack:** C# mit **.NET 10 LTS** (alternativ `.NET 8 LTS`) und **Avalonia UI 11.x** (Skia-Backend).
- **Ausgeschlossene Technologien:** Kein WinUI 3, kein UWP, kein Edge WebView2 / Tauri – damit die Binary keine fragilen OS-Komponenten voraussetzt und sauber unter **Linux via Wine** läuft.
- **Build & Deployment:**
  - Direktes Cross-Compiling unter Linux: `dotnet publish -r win-x64 --self-contained true`
  - Eigenes CLI-Flag `--software-render`, um unter Wine und in VMs ohne GPU-/Direct3D-Treiberprobleme zu rendern.
  - Dedizierte Build- und Wine-Testskripte (`scripts/build-win.sh`, `scripts/test-wine.sh`).
- **Festgestellte Host-Umgebung (CachyOS Linux):**
  - `git` und `wine-11.23` sind bereits installiert.
  - Das `.NET SDK` ist aktuell noch nicht installiert und muss vor Meilenstein 1 eingerichtet werden (z. B. `dotnet-sdk` über Paketmanager oder `dotnet-install.sh`).

### 0.3 Lizenz & Markenrecht (`LICENSE` / `TRADEMARKS.md`)
- Der Quellcode von `cmagnussen/blitzbild-app` steht unter der **MIT-Lizenz**.
- **Ausdrücklich nicht unter MIT stehen** (`TRADEMARKS.md`):
  - der Name **Blitzbild**, das Logo, das App-Icon (`Icon.swift`-Motiv) sowie das visuelle Erscheinungsbild,
  - sämtliche Fotos und Screenshots in `site/public/`.
- Für den privaten/internen Port kann die Struktur 1:1 übernommen werden; bei einer späteren öffentlichen Veröffentlichung als Fork oder eigenständiger Release sind ein eigener App-Name, ein eigenes `.ico`-Icon und eine eigene App-ID erforderlich.

---

## 1. Bestandsaufnahme des macOS-Originals (`reference-macos`)

### 1.1 Quellcode-Inventar
| Datei | Größe | Verantwortlichkeit |
| --- | ---: | --- |
| `App.swift` | 37.7 KB | Einstieg (`Kontaktbogen: App`), `Workspace`, `Photograph`, `PreviewMemory` (128 MB `NSCache`), `PencilCircle`, Grid, Inspector/Split-View, Toolbars, Footer, Key-Handling |
| `Library.swift` | 11.7 KB | Ordner-Katalog (`catalog`), Bücher-Verwaltung (`Book`), Picks/BestShot/Rejected/Protected-State, `UserDefaults`-Persistenz, Perzentil-Ranking (`ranks`), atomarer Export (`copySelection`) |
| `Review.swift` | 11.1 KB | Einzelbild-LLM-Bewertung (`PhotoReview`, `Reviews`, `Verdict`), OpenAI / Claude / LM Studio Payloads, JSON-Parsing, Bewertungs-Disk-Cache |
| `BookReview.swift` | 11.0 KB | `BookEditor`, `BookComparison` (Kontaktbogen-JPEG-Synthese via `CGContext` + `CTLineDraw`), `VariantPanel` |
| `Providers.swift` | 8.5 KB | `Provider`-Enum (OpenAI, Claude, LM Studio), `Credentials` (macOS Keychain), `ProviderSettings`, `NoRedirect` (`URLSessionTaskDelegate`) |
| `Analysis.swift` | 6.1 KB | `preview()` (`ImageIO`), Geometrie (Goldener Schnitt & harmonische Diagonalen), 320-px-Sobel-Kantenkarte (`edgeMap`), `measure()` mit 4 Apple-Vision-Requests |
| `Commands.swift` | 6.1 KB | Alle 34 `SheetCommand`-Aktionen, `Keycap`-Badge, `CommandFinder` (Command Palette `⌘K` / `?`) |
| `Welcome.swift` | 3.7 KB | `WelcomeView` mit animiertem 2×3-Kontaktbogen-Symbol + gezeichnetem `PencilCircle` (`ReduceMotion`-bewusst) |
| `Icon.swift` | 3.1 KB | Build-Zeit-Generator für das 1024-px-App-Icon |

---

### 1.2 Kernfunktionen & Datenmodell

1. **Kontaktbogen-Workflow & visuelle Markierungen (`App.swift`):**
   - **Gelber Bildcursor** (`#FFCF1F`, 5 px schwarzer + 3 px gelber Rahmen): Steuert die aktive Position für Tastaturkommandos.
   - **Auswahl / Picks** (`#D64F3D`, 1.5 px roter Rahmen + Checkmark-Badge): Geordnete Liste (`picks`) für das Fotobuch; Quick-Pick-Button auf jeder Kachel.
   - **Best Shot** (1 pro Buch/Ordner): Rot gezeichneter `PencilCircle` (Bezier-Ellipse) direkt auf der Kachel + Fadenkreuz-Icon (`scope`); nimmt das Bild automatisch in `picks` auf.
   - **Varianten-Markierung (`M` / `C`):** Temporäre Markierungsliste (`variants`) zum Gegenüberstellen mehrerer ähnlicher Aufnahmen im `VariantPanel`.
   - **KI-Sperre (`L`):** Ordnerweit gespeicherte Ausschlussliste (`protectedNames`); gesperrte Bilder werden weder an lokale Vision-Analyse noch an lokale/Cloud-LLMs oder den Variantenvergleich gesendet.
2. **Bücher-System (`Library.Book`):**
   - Ein Bildordner kann mehrere Fotobücher enthalten (`id`, `name`, `goal`). Standardmäßig existiert Buch `"original"` (Name = Ordnername, Ziel leer).
   - **Pro Buch getrennt gespeichert:** `picks`, `best`, `rejected`, `useVision`, `exportFolder`.
   - **Ordnerweit geteilt:** `protectedNames` (KI-Sperre).
   - **Manuelle Buchreihenfolge (`manualSequence`):** In der Ansicht `Auswahl` (`selection && bookOrder`) lassen sich Bilder per Drag & Drop oder Kontextmenü (*Im Fotobuch nach vorn* / *nach hinten*) umsortieren.
3. **Persistenz & Caches:**
   - **`UserDefaults`-Keys** (auf Basis von `SHA256(standardizedFileURL.path)`):
     - `Auswahl.<hash>.books` (JSON `[Book]`), `.bookID`, `.private` (`[String]`)
     - Pro Buch (`<hash>` bzw. `<hash>.<bookID>`): `<key>` (`picks`), `<key>.best`, `<key>.rejected`, `<key>.vision`, `<key>.export`, `<key>.undo.<filename>` (+ `.best`)
     - Global: `lastImageFolder`, `tileWidth` (Default `205.0`), `model.<Provider>`
   - **RAM-Cache (`PreviewMemory`):** `NSCache` mit `totalCostLimit = 128 MB`, Key `pfad|mtime|size|pixels`. **Wichtig:** Das Original lädt erst bei Bedarf pro View (kein aktives Preloading im Hintergrund).
   - **Vision-Analyse-Disk-Cache:** `~/Library/Caches/de.kontaktbogen.native/<folderHash>-vision2.json` (`[filename: Entry(modified, size, Metrics)]`).
   - **LLM-Bewertungs-Disk-Cache:** `~/Library/Application Support/Kontaktbogen Studio/Bewertungen/<sha256(provider|model-editorial2|path|mtime|size)>.json` (`Verdict`).
4. **Besondere UX-Details:**
   - **`stationaryPointer` (`NSEvent.mouseLocation`):** Verhindert, dass beim Scrollen oder bei Tastaturnavigation ein ruhender Mauszeiger ungewollt den Bildcursor auf eine andere Kachel zieht. Erst echte Mausbewegung aktiviert Hover wieder.
   - **CLI-Argument:** `--folder <pfad>` überschreibt beim Start `lastImageFolder`.

---

### 1.3 Views, Panels & Dialoge

| View / Panel | Quelle | Beschreibung & Layout |
| --- | --- | --- |
| **`WelcomeView`** | `Welcome.swift` | Animiertes 2×3-Kontaktbogen-Symbol (Diagonalen, Goldener Schnitt, animierter `PencilCircle`), Titel, Kurzbeschreibung, Button *„Bildordner öffnen …“*. Respektiert `ReduceMotion`. |
| **`Workspace` – `toolbar`** | `App.swift` | Ordner-Button (`⌘O`), Segmented Picker `Alle (N)` / `Auswahl (M)`, Sortier-Picker (`Buchreihenfolge`, `Dateiname`, `KI-Ranking · Apple Vision ↓`, `KI-Ranking · <Provider> ↓`), `SettingsLink`, Button `Befehle suchen (⌘K)`. |
| **`Workspace` – `bookTools`** | `App.swift` | Aktives Buch + Ziel (`J`), `Markieren (M)`, `Vergleichen (N) (C)`. |
| **`Workspace` – `toolShelf`** | `App.swift` | Responsive Leiste (`ViewThatFits`): Bearbeitung (`Drehen`, `Kopfüber`, `Diagonalen`, `Goldener Schnitt`, `Aussortieren`, bedingt `Zurückholen`) + Bewertung (`Ohne KI`, `Apple Vision`, `LM Studio`, `OpenAI`, `Claude`). |
| **`Workspace` – `grid` & `card`** | `App.swift` | Dynamisches `LazyVGrid` (`tileWidth` 100–380 px, Aspekt 1.45:1, `800 px` Thumbnails), Hover-Overlay (`␣ Vorschau`, `X Auswahl`, ab 215 px `P Pick & weiter`), Quick-Pick-Button, Metazeile (Varianten-/Best-Shot-/Lock-Icons, 2-stellige Buchnummer, Dateiname ohne Endung, Score), 9-teiliges Kontextmenü, Empty-States (`ContentUnavailableView`). |
| **`Workspace` – `inspector`** | `App.swift` | Großansicht (schwarzer Hintergrund): Topbar (`← Kontaktbogen`, `←`/`→`), Zoom `100 %–400 %` in 0.5er Schritten (`1600 px`, bei Zoom > 100 % `4096 px` mit Scrollbars), **Best-Shot-Split-View (`V`)** (nebeneinander bei Breite > 680 px, sonst übereinander, Best Shot in `2048 px` mit Kapsel-Label), Bottombar mit Dateiname, KI-Urteil (`Provider · Score/100 · Begründung`), Vergleichs-Toggle, Best Shot (`B`), KI-Sperre, Auswahl (`X`). |
| **Fortschrittsbalken & `footer`** | `App.swift` | Gelber linearer Fortschrittsbalken (`done von total`, Dateiname + `Stopp`-Button bei LLM-Batch); Footer mit Modus-Text, `-` / Kachel-Slider (`100..380`) bzw. Zoom-`%` / `+`, `Auswahl in neuen Ordner (E)` und bedingt `Auswahlordner öffnen (F)`. |
| **`CommandFinder`** | `Commands.swift` | Durchsuchbare Command Palette (`410×360`), filtert nach Titel, Taste oder *„Leertaste Space“*, aktive Befehle oben, deaktivierte unten, `↑↓` + `↵` + `Esc`. |
| **`BookEditor`** | `BookReview.swift` | Modales Sheet (`idealWidth: 460`): Buchtitel, Buch-Wechselmenü (*Bücher* + *Neues Buch*), mehrzeiliges Textfeld *„Was soll dieses Buch erzählen?“*, Speichern/Abbrechen. |
| **`VariantPanel`** | `BookReview.swift` | Modales Sheet (`380..560 px`): Buchziel editierbar, nummeriertes Mini-Grid (`420 px`, gelber Rahmen um Sieger), Favoriten-Headline + 2-Satz-Begründung (kopierbar), Provider-Toggle (`Lokal · LM Studio` vs. `Cloud · OpenAI`), Fortschrittsbalken, *„Favorit übernehmen“*. |
| **AI-Batch-Bestätigung** | `App.swift` | Modales Sheet (`410 px`): Provider + Modellname, Scope-Picker (`Einzelbild` / `Auswahl` / `Ordner`), Datenschutz-/Kostenhinweis, Zähler *„Freigegebene Bilder“*, *„Bewertung starten“*. |
| **`ProviderSettings`** | `Providers.swift` | Separates Einstellungsfenster (`510 px`): Provider-Tabs (`OpenAI`, `Claude`, `LM Studio`), Live-Modellabruf (`127.0.0.1:1234/v1/models` bzw. Verifikation gegen `stableModels`), `SecureField` für API-Key, Links zu Qwen3-VL 4B / Gemma 3 4B, Speichern. |

---

### 1.4 Vollständige Tastenkürzel-Referenz (34 `SheetCommand`-Befehle + Sonderkürzel)

| Taste (macOS) | Taste (Windows) | `SheetCommand` | Aktion | Bedingung / Hinweis |
| --- | --- | --- | --- | --- |
| `Space` (`␣`) | `Space` | `.preview` | Großansicht öffnen / schließen | Erfordert aktives Bild (`target != nil`) |
| `Esc` | `Esc` | *(Sonderfall)* | Großansicht schließen (in Modals: Modal schließen) | Nur wenn `detail != nil` |
| `←` / `→` / `↑` / `↓` | `←` / `→` / `↑` / `↓` | `.left/.right/.up/.down` | Navigation im Grid (zeilenweise) bzw. Detail | `↑`/`↓` springen im Grid um `columns` |
| `X` | `X` | `.pick` | Bild in Auswahl aufnehmen / entfernen | `target != nil` |
| `P` | `P` | `.pickNext` | Auswählen (falls nicht gewählt) & zum nächsten Bild | `target != nil` |
| `B` | `B` | `.best` | Als Best Shot markieren / lösen | `target != nil` |
| `H` | `H` | `.discard` | Bild nicht-destruktiv aussortieren (verbergen) | `target != nil`; stoppt laufenden LLM-Batch |
| `Z` | `Z` | `.restore` | Zuletzt aussortiertes Bild zurückholen | `!rejected.isEmpty` |
| `V` | `V` | `.compare` | Mit Best Shot vergleichen (Split-View) | `target != nil && best != nil && target != best` |
| `R` | `R` | `.rotate` | Vorschau um 90° im Uhrzeigersinn drehen (temporär) | `target != nil`; speichert nicht in Datei |
| `U` | `U` | `.invert` | Alle Bilder kopfüber (+180°) betrachten (Kompositionscheck) | Immer aktiv |
| `D` | `D` | `.diagonal` | Harmonische Diagonalen ein- / ausblenden | Immer aktiv |
| `G` | `G` | `.golden` | Goldenen Schnitt ein- / ausblenden | Immer aktiv |
| `+` / `=` | `+` / `=` | `.enlarge` | Vergrößern (Grid: `+25 px`, Detail: `+50 %` bis 400 %) | Immer aktiv |
| `-` | `-` | `.reduce` | Verkleinern (Grid: `-25 px`, Detail: `-50 %` bis 100 %) | Immer aktiv |
| `1` | `1` | `.allPhotos` | Alle sichtbaren Bilder anzeigen | Ordner geladen |
| `2` | `2` | `.pickedPhotos` | Nur Fotobuchauswahl anzeigen | Ordner geladen |
| `S` | `S` | `.selection` | Zwischen `Alle` und `Auswahl` umschalten | Ordner geladen |
| `L` | `L` | `.protect` | KI-Sperre für aktuelles Bild umschalten | `target != nil` |
| `K` | `K` | `.rank` | Nach Ranking sortieren (Apple Vision bzw. aktives LLM) | Ordner geladen |
| `N` | `N` | `.name` | Nach Dateiname sortieren (natürliche Sortierung) | Ordner geladen |
| `⌘0` | `Ctrl+0` | `.manual` | Ohne KI sichten | Ordner geladen & kein LLM-Batch aktiv |
| `⌘1` | `Ctrl+1` | `.vision` | Mit lokalem Ranking bewerten (Apple Vision) | Ordner geladen & kein LLM-Batch aktiv |
| `⌘2` | `Ctrl+2` | `.lm` | Mit lokalem LLM (LM Studio) bewerten | Ordner geladen & kein LLM-Batch aktiv |
| `⌘3` | `Ctrl+3` | `.openAI` | Mit OpenAI bewerten | Ordner geladen & kein LLM-Batch aktiv |
| `⌘4` | `Ctrl+4` | `.claude` | Mit Claude bewerten | Ordner geladen & kein LLM-Batch aktiv |
| `J` | `J` | `.book` | Buchziel bearbeiten oder Buch wechseln | Ordner geladen |
| `M` | `M` | `.markVariant` | Variante für Vergleich markieren / lösen | `target != nil` und nicht KI-gesperrt |
| `C` | `C` | `.compareVariants` | Markierte Varianten fürs Buch vergleichen | Mind. 2 freigegebene Varianten markiert |
| `E` | `E` | `.export` | Auswahl in neuen Ordner kopieren & öffnen | `!picks.isEmpty && !exporting` |
| `F` | `F` | `.finder` | Letzten Exportordner im Dateimanager öffnen | `exportFolder != nil` |
| `⌘O` | `Ctrl+O` | `.folder` | Bildordner öffnen | Immer aktiv |
| `⌘K` / `?` | `Ctrl+K` / `?` | *(CommandFinder)* | Befehle und Tastenkürzel suchen | Nicht während offenem Modal |
| `⌘,` | `Ctrl+,` | *(Settings)* | Einstellungsfenster öffnen | Immer aktiv |

*(Hinweis: Auf deutschen Tastaturen muss beim Port sowohl das `+`-Zeichen (`OemPlus`) als auch Numpad-`+`/`-` sauber abgefangen werden, da `=` unter Windows/DE auf `Shift+0` liegt.)*

---

### 1.5 Unterstützte Bildformate & Auflösungsstufen

- **Verzeichnis-Scan (`catalog`):** Nicht-rekursiv, versteckte Dateien ausgeschlossen, Filter im Original über `UTType.conforms(to: .image)`, sortiert mit `localizedStandardCompare` (natürliche Zahlenreihenfolge).
- **Durch `ImageIO` abgedeckte Formate:**
  - Standardformate: JPEG (`.jpg`, `.jpeg`), PNG, TIFF (`.tif`, `.tiff`), WebP, GIF, BMP.
  - Moderne Container: HEIC / HEIF, AVIF.
  - Kamera-RAWs (sofern von macOS/CameraRAW unterstützt): DNG, CR2, CR3, NEF, ARW, RAF, ORF, RW2, PEF, SRW.
- **Vorschau- und Dekodiergrößen im Original (`preview(url, pixels:)` inkl. EXIF-Orientierung):**
  - `320 px` (intern aus 768 px): Graustufen-Sobel-Kantenkarte
  - `420 px`: Miniaturkacheln im `VariantPanel`
  - `768 px`: Lokale Vision-Kompositionsanalyse
  - `800 px`: Kacheln im Kontaktbogen-Grid (dient zudem als Sofort-Placeholder in der Großansicht)
  - `1400 px`: Einzelbild-Upload an Vision-LLMs (JPEG, Qualität `0.80`)
  - `1600 px`: Großansicht bei `100 %` Zoom
  - `2048 px`: Best Shot in der Split-Vergleichsansicht (`V`)
  - `4096 px`: Großansicht bei `Zoom > 100 %`
  - `140..540 px` pro Zelle (Gesamtbreite max. `2300 px`): Nummeriertes Vergleichs-Contact-Sheet für `BookComparison` (JPEG, Qualität `0.88`, Hintergrund Grau `0.11`)

---

### 1.6 Dateisystem-Aktionen (Löschen, Papierkorb, Verschieben, XMP/Sidecars)

> **Wichtige Erkenntnis aus dem Swift-Quellcode:**  
> Das macOS-Original führt **keinerlei destruktive Dateioperationen** aus. Es gibt **kein Löschen**, **keinen Papierkorb**, **kein Verschieben von Originalen** und **keine XMP-Sidecar-Dateien**.

- **Originale bleiben unangetastet:** Auch `Drehen (R)` und `Kopfüber (U)` ändern keine EXIF-Flags oder Bilddateien, sondern wirken rein auf die Anzeige im Arbeitsspeicher.
- **Aussortieren (`H`) & Zurückholen (`Z`):** Schreibt ausschließlich den Dateinamen in die App-interne Ausblendliste (`rejected`) des jeweiligen Buches. Beim Zurückholen werden bei Bedarf die frühere `picks`-Position und der `best`-Status aus den Undo-Metadaten rekonstruiert.
- **Einzige Schreibaktion in Benutzerordner (`E` / `copySelection`):**
  1. Erstellt im aktuellen Bildordner ein Staging-Verzeichnis `.kontaktbogen-<UUID>`.
  2. Kopiert alle `picks` in aktueller Reihenfolge als `0001 – <Dateiname>`, `0002 – <Dateiname>`, …
  3. Schreibt `Auswahl.tsv` mit Header `Position\tDateiname` (bzw. `Position\tDateiname\tBest Shot` falls ein Best Shot gesetzt ist).
  4. Benennt `.kontaktbogen-<UUID>` atomar um nach `Fotobuch-Auswahl` (bei Existenz `Fotobuch-Auswahl (2)`, `(3)`, …) und öffnet diesen Ordner im Dateimanager (`F` öffnet ihn später erneut).

---

### 1.7 KI-Bewertungsfunktionen im Original

#### A. Lokale Kompositions- & Ästhetik-Analyse (`Analysis.swift` & `Library.swift`)
Das Original analysiert **nicht** technische Schärfe oder Belichtung, sondern **visuelle Komposition** und **Ästhetik**:
1. **Sobel-Kantenkarte (`320 px` Graustufen):** Berechnet Sobel-Gradienten entlang der **4 Goldenen-Schnitt-Linien** (`phi = 0.381966`, `1 - phi`) und der **6 harmonischen Diagonalen** (2 Hauptdiagonalen + 4 reziproke Diagonalen) an jeweils 240 Samplepunkten mit ±2 px Suchradius, normiert gegen das **80. Perzentil** der Bildkanten (`gEdge`, `dEdge` = Schnitt der besten 2 Linien).
2. **Apple Vision Motiv-Erkennung (`768 px`):**
   - `VNDetectFaceRectanglesRequest` → Mittelpunkte mit Gewicht `1.0`
   - `VNDetectHumanRectanglesRequest` → Mittelpunkte mit Gewicht `0.6`
   - `VNGenerateAttentionBasedSaliencyImageRequest` → Mittelpunkte der `salientObjects` mit Gewicht `0.8`
3. **Motiv-Linien-Nähe:** Gauß-Gewichtung der Distanz zum nächsten Liniensegment (`sigma = 0.06 * min(W, H)`, Goldene-Schnitt-Kreuzungspunkte mit Faktor `0.7` bevorzugt; Fallback `0.25` falls keine Motive gefunden):
   - `golden = 0.5 * gEdge + 1.25 * gMot`
   - `diagonal = 0.5 * dEdge + 1.25 * dMot`
4. **Apple Vision Ästhetik (`macOS 15+`):** `VNCalculateImageAestheticsScoresRequest` liefert `overallScore`.
5. **Ordnerweites Perzentil-Ranking (`ranks`):**
   - `geometry = (pct(golden) + pct(diagonal)) / 2`
   - Mit Ästhetik-Wert: `overall = geometry * 0.55 + pct(aesthetic) * 0.45`, sonst `geometry` → Skala `0..100`.

#### B. Einzelbild-LLM-Bewertung (`Review.swift`, `Providers.swift`)
- **Rubrik (System-Prompt):** Dokumentarische Fotobuch-Redaktion mit Ankerwerten (`35` austauschbar, `55` brauchbar, `75` eigenständig, `90` Schlüsselbild) und gewichteter Teilbewertung (`Verdict`):
  `score = round((composition*30 + light*20 + moment*35 + craft*15) / 100.0)` + `reason` (2 knappe deutsche Sätze).
- **Unterstützte Provider:**
  - **OpenAI:** `POST https://api.openai.com/v1/responses` (`store: false`, `detail: "high"`, Strict JSON Schema `photo_review`, Default `gpt-5.4`, Verifikation via `GET /v1/models` gegen `stableModels`).
  - **Claude (Anthropic):** `POST https://api.anthropic.com/v1/messages` (`anthropic-version: 2023-06-01`, Forced Tool-Use `photo_review`, Default `claude-sonnet-4-6`, Verifikation via `GET /v1/models?limit=1000`).
  - **LM Studio (Lokal):** `POST http://127.0.0.1:1234/v1/chat/completions` (`temperature: 0.2`, `max_tokens: 850`, Default `qwen/qwen3-vl-4b`, Live-Liste via `GET /v1/models`).
- **Sicherheit:** `NoRedirect` (`URLSessionTaskDelegate` verweigert HTTP-Redirects, damit API-Keys nie weitergeleitet werden), ephemerale Session, Keys im macOS-Schlüsselbund (`de.kontaktbogen.studio.api`).

#### C. Buch-Variantenvergleich (`BookReview.swift`)
- Zeichnet die markierten Varianten nummeriert auf ein einzelnes JPEG-Kontaktblatt (`BookComparison.sheet`, max. `2300 px` breit, Zellen `140..540 px`, Qualität `0.88`).
- Sendet das Kontaktblatt samt `Buchziel` an **LM Studio** oder **OpenAI** (Claude ist dort im Original noch nicht eingebunden) und erwartet strikt `{ ranking: [Int], reason: String }` (vollständige Permutation von `1..n` + 2-Satz-Begründung).

---

## 2. API-Mapping: macOS → Windows (.NET 10 + Avalonia UI)

| Kategorie | macOS Original | Windows-Port (.NET 10 / Avalonia 11) | Wine- & Plattform-Hinweise |
| --- | --- | --- | --- |
| **UI-Framework & Layout** | `SwiftUI` (`Window`, `Settings`, `.sheet`, `.alert`, `ViewThatFits`, `LazyVGrid`) | **Avalonia UI 11.x** (Fluent/Custom Dark-Light-Theme, `Window`, modale Dialog-`Window`s, `ItemsRepeater` + `UniformGridLayout` / eigenes Grid-Layout) | Läuft komplett über Skia ohne WinUI3/UWP/WebView2; unter Wine mit `--software-render` pixelstabil. |
| **Vektor- & Overlay-Zeichnen** | SwiftUI `Canvas`, `Path`, `PencilCircle` `Shape` | Avalonia `Control.Render(DrawingContext)` bzw. `SKCanvas`-Overlay (Goldener Schnitt, Diagonalen, animierter `PencilCircle`) | Pure Managed/Skia; `ReduceMotion` über `SystemParameters` / Setting abbildbar. |
| **Tastatureingabe** | SwiftUI `.onKeyPress(phases: .down)`, `.keyboardShortcut` | Zentraler `AddHandler(KeyDownEvent, ..., RoutingStrategies.Tunnel)` am `MainWindow` + `KeyBinding`s | `Tunnel`-Strategie fängt Tasten vor Fokus-Verlust durch Buttons/Slider ab; DE-Layout (`OemPlus`/`Add`/`OemMinus`) beachten. |
| **Ruhender Mauszeiger** | `NSEvent.mouseLocation` (`stationaryPointer`) | Avalonia `PointerMoved` mit Koordinaten-Delta-Schwellwert (`> 2 px` gegen letzte gepinnte Position) | Kein Win32-`GetCursorPos`-P/Invoke nötig; identisches UX beim Scrollen und Blättern per Tastatur. |
| **Ordner-Auswahldialog** | `NSOpenPanel` (`canChooseDirectories = true`) | Avalonia `TopLevel.StorageProvider.OpenFolderPickerAsync()` | Verwendet unter Windows & Wine natives `IFileDialog`; auf Linux-Host XDG-Portal/GTK. |
| **Dateimanager & Web-Links** | `NSWorkspace.shared.open(url)`, SwiftUI `Link` | `Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })` | Öffnet unter Windows den Explorer / Standardbrowser; unter Wine `winebrowser` / `explorer.exe`. |
| **Bilddekodierung & EXIF** | `ImageIO` (`CGImageSourceCreateThumbnailAtIndex` mit Transform) | **`SkiaSharp.SKCodec`** (schnelles IDCT-Downscaling + `SKEncodedOrigin`-Drehung) + RAW-Embedded-JPEG-Extraktor (`MetadataExtractor` / `Sdcb.LibRaw`) + HEIC/AVIF (`Magick.NET-Q8-x64`) | `SKCodec` skaliert JPEGs direkt im Dekoder (sehr schnell, minimaler RAM). Kein WIC/Direct2D nötig → 100 % Wine-sicher. |
| **Offscreen-Rendering (Sheet & Icon)** | `CGContext`, `CTLineDraw`, `CGImageDestination` | **`SkiaSharp`** (`SKSurface`, `SKCanvas`, `SKFont`, `SKImage.Encode(SKEncodedImageFormat.Jpeg, 88)`) | Identisches Ergebnis auf Windows, Wine und Linux. |
| **RAM-Bildcache** | `NSCache` (`128 MB` Limit) | Eigener thread-sicherer, byte-budgetierter **`LruBitmapCache`** (Default `384 MB`) mit Ref-Counting (`BitmapLease`) | Verhindert `ObjectDisposedException` auf UI-Thread und hält RAM bei 10.000+ Fotos strikt gedeckelt. |
| **Apple Vision** | `VNDetectFaceRectanglesRequest`, `VNDetectHumanRectanglesRequest`, `VNGenerateAttentionBasedSaliencyImageRequest`, `VNCalculateImageAestheticsScoresRequest` | **`ILocalAnalysisEngine`**: Pure-C# Sobel/Geometrie + **`Microsoft.ML.OnnxRuntime`** (CPU Execution Provider) mit YuNet, YOLO11n/YOLOv8n, U²-Netp / Spectral Residual, NIMA-MobileNetV2 | CPU-EP von `OnnxRuntime` benötigt keine GPU-Treiber/DirectML und läuft stabil unter Windows x64, Wine und Linux-Tests. |
| **Einstellungen & Buch-State** | `UserDefaults` (`Auswahl.<sha256>`) | Atomar geschriebene JSON-Dateien (`File.Move(..., overwrite: true)`) unter `%LocalAppData%\Blitzbild\state\` (`settings.json`, `folders/<hash>.json`) | Portabel, lesbar, keine Registry-Abhängigkeit, leicht per Unit-Test prüfbar. |
| **Disk-Caches** | `~/Library/Caches/...` & `Application Support/Kontaktbogen Studio/Bewertungen/` | `%LocalAppData%\Blitzbild\Cache\Vision\<hash>-vision2.json` & `%LocalAppData%\Blitzbild\Cache\Reviews\<sha256>.json` | Exakt gleiche Cache-Invalidierung über `mtime` + `fileSize` + Provider/Modell-Signatur. |
| **API-Key-Speicherung** | macOS Keychain (`Security` / `SecItem*`) | **`ISecretStore`**: `ProtectedData.Protect(..., DataProtectionScope.CurrentUser)` (Windows DPAPI) in `%LocalAppData%\Blitzbild\secrets.dat` | Native Windows-Sicherheit ohne externe Secrets-Datenbank; unter Wine prüfen & bei Bedarf klaren Hinweis / optionalen Env-Var-Fallback für Tests bieten. |
| **Natürliche Sortierung** | `localizedStandardCompare` | Pure C# **`NaturalStringComparer`** (nummernweise Tokenisierung + `StringComparison.CurrentCultureIgnoreCase`) | Vermeidet Win32 `StrCmpLogicalW`-P/Invoke und liefert identische Ergebnisse unter Linux, Wine und Windows. |
| **Netzwerk & Redirect-Schutz** | `URLSession(.ephemeral)` + `NoRedirect` Delegate | `HttpClient` mit `SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }` + `System.Text.Json` | Blockiert Redirects zuverlässig vor Weitergabe von `Authorization` / `x-api-key`. |
| **Hashing** | `CryptoKit.SHA256` | `System.Security.Cryptography.SHA256.HashData` | Eingebaut in .NET BCL. |
| **Aussortieren / Papierkorb** | Non-destruktives `rejected`-Array (kein Löschen) | 1:1 non-destruktives `rejected`-Array; falls optional echter Papierkorb gewünscht: Win32 `SHFileOperationW` (`FO_DELETE \| FOF_ALLOWUNDO`) | `SHFileOperationW` funktioniert sowohl nativ unter Windows als auch unter Wine (`~/.local/share/Trash`). |

---

## 3. Konkretes Konzept: Ersatz für Apple Vision & KI-Integration

Da Apple Vision in Blitzbild **Komposition (Motive relativ zu Goldenem Schnitt & Diagonalen) + Ästhetik** bewertet, ersetzt ein reiner Schärfe-/Belichtungs-Check das Original nicht. Stattdessen setzen wir auf eine **3-stufige modulare Pipeline (`ILocalAnalysisEngine` + `ILlmReviewService`)**, die offline, Wine-kompatibel und stufenweise erweiterbar ist.

### 3.1 Stufe 1: Pure C# Geometrie & Spectral-Residual-Saliency *(immer verfügbar, 0 MB Downloads)*
- **1:1-Nachbau der mathematischen Pipeline aus `Analysis.swift`:**
  - `edgeMap` auf `320 px` Graustufenbild (ITU-R BT.601 Luma + 3×3-Sobel-Operator).
  - `goldenLines` (`phi = 0.381966`) und `harmonicLines` (2 Haupt- + 4 reziproke Diagonalen).
  - `lineStrength` (240 Samplepunkte, ±2 px Suchfenster, Normierung auf das **80. Perzentil**).
  - **Spectral-Residual-Saliency (Pure C# / 64×64 FFT):** Findet auffällige Bildbereiche komplett ohne neuronales Netz (~2 ms/Bild) als Fallback, solange keine ONNX-Modelle geladen sind.

### 3.2 Stufe 2: Lokale ONNX-Modelle (`Microsoft.ML.OnnxRuntime`, CPU-EP)
Um alle 4 `VN*Request`-Aufrufe aus `Analysis.swift` gleichwertig unter Windows x64 und Wine abzubilden, nutzen wir vier schlanke, MIT-/Apache-kompatible ONNX-Modelle auf dem **CPU Execution Provider** (kein DirectML nötig → 100 % Wine-kompatibel):

| Apple Vision Request | Gewicht / Rolle | ONNX-Ersatzmodell | Modellgröße | Input / Laufzeit (x64 CPU) | Hinweise |
| --- | --- | --- | ---: | --- | --- |
| `VNDetectFaceRectanglesRequest` | Motivgewicht `1.0` | **YuNet** (`face_detection_yunet_2023mar.onnx`) | ~0.23 MB | `320×320` / ~5 ms | Sehr schnell und präzise auch bei kleinen/seitlichen Gesichtern. |
| `VNDetectHumanRectanglesRequest` | Motivgewicht `0.6` | **YOLO11n / YOLOv8n** (gefiltert auf Klasse `0: person`) | ~6–12 MB | `320×320` / ~20–30 ms | Erkennt stehende/sitzende Personen inkl. Teilkörper. |
| `VNGenerateAttentionBasedSaliencyImageRequest` | Motivgewicht `0.8` | **U²-Netp** (`u2netp.onnx`) → Connected Components | ~4.7 MB | `320×320` / ~30–45 ms | Extrahiert die wichtigsten Vordergrund-Objekte als normierte Bounding-Boxes. |
| `VNCalculateImageAestheticsScoresRequest` | `45 %` des Rankings | **NIMA-MobileNetV2** (trainiert auf AVA-Dataset) | ~14 MB | `224×224` / ~15–25 ms | Gibt Wahrscheinlichkeitsverteilung über 1–10 Ästhetik-Sterne → Erwartungswert `1..10` → Perzentil-Ranking im Ordner. |

**Berechnungs-Parität:**  
`golden = 0.5 * gEdge + 1.25 * gMot`, `diagonal = 0.5 * dEdge + 1.25 * dMot`, anschließend ordnerweites Perzentil-Ranking identisch zu `ranks()` in `Library.swift` (`geometry * 0.55 + aestheticPct * 0.45`).

**Optionale Erweiterung (Technische Bildqualität):**  
Ergänzend lässt sich ein separater, nicht in die Kompositionsformel eingreifender Technik-Check berechnen (in Pure C# auf der 768-px-Vorschau, < 3 ms/Bild):
- **Schärfe / Fokus:** Varianz des 2D-Laplacian-Filters (hilft beim Aussortieren verwackelter Serienaufnahmen).
- **Belichtung / Clipping:** Anteil ausgebrannter Lichter (`> 252`) und abgesoffener Tiefen (`< 3`) + mittlerer Luma-Wert.
Diese Werte können als kleines Badge/Tooltip oder optionaler Filter angezeigt werden.

**Deployment der ONNX-Modelle:**  
Die ~25 MB an `.onnx`-Dateien werden **nicht** in das Basis-ZIP einkompiliert, sondern beim ersten Aktivieren von „Lokal bewerten“ (mit Fortschrittsbalken und SHA-256-Verifikation) nach `%LocalAppData%\Blitzbild\Models\` heruntergeladen. Bis dahin oder komplett offline liefert Stufe 1 sofort Ergebnisse.

### 3.3 Stufe 3: Lokale & Cloud-Vision-LLMs (1:1 + Ollama-Erweiterung)
Über ein gemeinsames Interface `ILlmReviewService`:
1. **OpenAI:** `POST https://api.openai.com/v1/responses` (`store: false`, `json_schema` `strict: true`), Modell-Abgleich gegen `GET /v1/models`.
2. **Anthropic (Claude):** `POST https://api.anthropic.com/v1/messages` (Tool-Calling `photo_review`), Modell-Abgleich gegen `GET /v1/models?limit=1000`.
3. **LM Studio (Lokal):** `POST http://127.0.0.1:1234/v1/chat/completions` + Live-Discovery `GET /v1/models`.
4. **Ollama (Lokal – neue Ergänzung):** `POST http://127.0.0.1:11434/v1/chat/completions` (OpenAI-kompatible API von Ollama) + Live-Discovery über `GET http://127.0.0.1:11434/api/tags` bzw. `/v1/models`, inkl. konfigurierbarer Base-URL in den Einstellungen (z. B. für entfernte Workstation im LAN).
5. **Erweiterung im Buchvergleich (`VariantPanel`):** Neben LM Studio und OpenAI lassen sich perspektivisch auch **Ollama** und **Claude** für `BookComparison` freischalten.

---

## 4. Performance-, Build- & Wine-Architektur

### 4.1 Verzögerungsfreies Durchschalten großer Bildordner
Das macOS-Original verlässt sich auf SwiftUI-Task-Trigger pro Kachel ohne aktives Preloading. Für 500–5.000 Bilder unter Windows bauen wir gezielt eine schnelle Pipeline:

1. **Zweistufige Dekodier-Strategie (Fast-Path):**
   - **JPEG / WebP / PNG:** `SKCodec.GetScaledDimensions` + `GetPixels` (nutzt bei JPEG natives libjpeg-turbo IDCT-Downscaling 1/2, 1/4, 1/8 → 800-px-Thumbnail eines 24-MP-JPEGs in ~6–12 ms statt >60 ms).
   - **Kamera-RAW (CR2/CR3/NEF/ARW/DNG/RAF/ORF):** Zuerst Extraktion des eingebetteten Full-Size-/Preview-JPEGs (`MetadataExtractor` / IFD-Parser) → ~5 ms statt >500 ms Voll-Demosaicing!
   - **Progressive Detail-Anzeige:** Beim Druck auf `Space` wird sofort das bereits im RAM-Cache liegende `800 px`-Bild hochskaliert angezeigt (0 ms wahrgenommene Latenz), während `1600 px` (bzw. `4096 px` bei Zoom) asynchron nachzieht.
2. **Prioritäts-Loader (`PrioritizedImageLoader`):**
   - Begrenzte Worker-Anzahl (`Math.Clamp(Environment.ProcessorCount / 2, 2, 6)`), um UI-Thread und I/O nicht zu fluten.
   - Strikte Prioritätsstufen + sofortiges Verwerfen (`CancellationToken`) veralteter Requests bei schnellem Blättern (`→` gedrückt halten):
     - **Prio 0:** Aktives Detailbild + Best-Shot im Split-View
     - **Prio 1:** Asynchrones Preloading der Nachbarn im Detail & Cursor: `+1, +2, -1, +3, -2`
     - **Prio 2:** Sichtbare Grid-Kacheln + 1 Pufferzeile oberhalb/unterhalb
     - **Prio 3:** Hintergrund-Vision-Analyse
3. **RAM-schonender Cache (`LruBitmapCache`) + optionaler L2 Disk-Cache:**
   - Hartes Byte-Budget (Default `384 MB`, z. B. ausreichend für ~200× `800 px` Thumbnails + ~20× `1600 px` Detailbilder).
   - Sichere Lebenszyklus-Verwaltung über `BitmapLease` (Referenzzähler pro Bitmap, sodass ein verdrängtes Bild erst nach Detach aus dem UI-Control `Dispose()`d wird).
   - Optionaler L2-Disk-Thumbnail-Cache (`800 px` WebP/JPEG unter `%LocalAppData%\Blitzbild\Cache\Thumbs\`) für große RAW-Ordner beim erneuten Öffnen.
4. **Echte UI-Virtualisierung & 0-Lag-Hotkeys:**
   - `ItemsRepeater` mit virtualisierendem `UniformGridLayout` (statt alle 2.000 Controls zu instanziieren).
   - Key-Handling über `Tunnel`-Routing direkt an das `MainWindowViewModel`, sodass Pfeiltasten, `P`, `X`, `Space`, `H` ohne Focus-Hänger sofort greifen.

### 4.2 Build- & Wine-Strategie unter Linux
- **Target Frameworks (TFMs):**
  - `Blitzbild.Core`, `Blitzbild.Imaging`, `Blitzbild.Vision`, `Blitzbild.Ai`, `Blitzbild.Core.Tests`: **`net10.0`** (plattformneutral → `dotnet test` läuft nativ und blitzschnell direkt unter Linux).
  - `Blitzbild.App`: **`net10.0`** (mit RuntimeIdentifier `win-x64` beim Publish; DPAPI via `System.Security.Cryptography.ProtectedData` sauber mit `[SupportedOSPlatform("windows")]` und Fallback gekapselt).
- **Cross-Build-Kommando unter Linux:**
  - Direkt-Ausgabe in `./dist/win-x64` (für Wine-Tests und direkte Nutzung):
    ```bash
    dotnet publish src/Blitzbild.App/Blitzbild.App.csproj -c Release -r win-x64 --self-contained true -o ./dist/win-x64
    ```
- **`--software-render`-Flag (`Program.cs`):**
  ```csharp
  var softwareRender = args.Contains("--software-render", StringComparer.OrdinalIgnoreCase);
  builder.With(new Win32PlatformOptions
  {
      RenderingMode = softwareRender
          ? [Win32RenderingMode.Software]
          : [Win32RenderingMode.AngleEgl, Win32RenderingMode.Wgl, Win32RenderingMode.Software]
  });
  ```
  Damit startet die `.exe` unter `wine dist/win-x64-dir/Blitzbild.exe --software-render --folder Z:\pfad\zu\fotos` ohne Direct3D-/WGL-Flimmern.

---

## 5. Geplante Projektstruktur & Meilensteine

### 5.1 Geplante Verzeichnis- und Solution-Struktur
```text
blitzbild-windows/
├── reference-macos/                 # Unveränderter Referenz-Klon (Read-Only)
├── PORTING_PLAN.md                  # Dieses Architektur-Dokument
├── Blitzbild.sln
├── scripts/
│   ├── build-win.sh                 # Linux -> win-x64 Publish + SHA256SUMS.txt
│   └── test-wine.sh                 # Startet win-x64 Build unter Wine mit --software-render
├── src/
│   ├── Blitzbild.Core/              # Domain-Modelle, Book, SheetCommand, NaturalStringComparer,
│   │                                # LibraryState, JsonStateStore, ExportService
│   ├── Blitzbild.Imaging/           # IImageDecoder, SkiaImageDecoder, RawThumbDecoder, HeifDecoder,
│   │                                # LruBitmapCache, PrioritizedImageLoader, ContactSheetRenderer
│   ├── Blitzbild.Vision/            # GeometryAnalyzer (Sobel/Golden/Diag), SpectralResidualSaliency,
│   │                                # OnnxModelManager, OnnxCompositionAnalyzer, PercentileRanker,
│   │                                # (optional) TechnicalQualityAnalyzer
│   ├── Blitzbild.Ai/                # ISecretStore, DpapiSecretStore, OpenAiClient, AnthropicClient,
│   │                                # OpenAiCompatibleLocalClient (LM Studio/Ollama), ReviewCache,
│   │                                # BookComparisonService
│   └── Blitzbild.App/               # Avalonia UI: Program.cs (--software-render, --folder),
│                                    # App.axaml, Views (MainWindow, WelcomeView, Grid, Inspector,
│                                    # CommandFinder, BookEditor, VariantPanel, ProviderSettings),
│                                    # ViewModels, Controls (PencilCircle, GuideOverlay)
└── tests/
    └── Blitzbild.Core.Tests/        # xUnit: Ranking-Parität, Sobel/Geometrie, NaturalSort,
                                     # Export/TSV, Undo-Stack, Provider-JSON-Decoding
```

---

### 5.2 Meilensteine (4+1 einzeln testbare Ausbaustufen)

#### Meilenstein 1 (M1): Fundament, High-Speed-Kontaktbogen & Großansicht
- **Umfang:**
  - `.NET 10`-Solution & Projektstruktur anlegen (`Core`, `Imaging`, `App`, `Core.Tests`).
  - `Program.cs` mit `--software-render` und `--folder` CLI-Parsing sowie `App.axaml` (dunkle/neutrale Kontaktbogen-Ästhetik, Akzentfarben `#FFCF1F` & `#D64F3D`).
  - `WelcomeView` (2×3 Kontaktbogen-Mark + Animation + `ReduceMotion`) und nativer Ordner-Picker (`⌘O` → `Ctrl+O`).
  - `SkiaImageDecoder` (EXIF-Orientierung, schnelles IDCT-Skalieren), `LruBitmapCache` (RAM-Budget), `PrioritizedImageLoader` (inkl. `+1/+2/-1` Preloading).
  - Virtualisiertes Kontaktbogen-Grid (`tileWidth` 100–380 px, `stationaryPointer`-Schutz, gelber Bildcursor), Großansicht (`Space` / `Esc`, Zoom 100–400 %, `R` Drehen, `U` Kopfüber, `D` Diagonalen, `G` Goldener Schnitt) und komplette Pfeil-Navigation.
  - `scripts/build-win.sh` & `scripts/test-wine.sh`.
- **Abnahme / Test:**
  - `dotnet test` unter Linux grün (NaturalSort, Geometrie-Linien).
  - `dotnet publish -r win-x64 --self-contained true` baut fehlerfrei unter Linux.
  - Start in `wine` mit `--software-render --folder <Testordner mit 200+ Bildern>`: verzögerungsfreies Scrollen und Blättern im Detailmodus.

#### Meilenstein 2 (M2): Kuration, Bücher, Best-Shot-Vergleich, Export & Command Palette
- **Umfang:**
  - Auswahl (`X`, `P`), Ansichtswechsel (`1`, `2`, `S`), Best Shot (`B` + `PencilCircle` + Split-View `V` im Inspector), nicht-destruktives Aussortieren (`H`) + Undo (`Z`), optionaler Papierkorb-Befehl (`Entf` mit Bestätigungsdialog), KI-Sperre (`L`).
  - Mehrere Fotobücher pro Ordner (`J`, `BookEditor`), Drag & Drop / Kontextmenü-Umsortierung in `Auswahl` (`manualSequence`), persistente JSON-Speicherung unter `%LocalAppData%\Blitzbild\`.
  - Atomarer Export (`E` → `Fotobuch-Auswahl` + `0001 – ...` + `Auswahl.tsv`) & Ordner öffnen (`F`).
  - `CommandFinder` (`Ctrl+K` / `?`) mit allen 34 Befehlen und Status-Filterung.
- **Abnahme / Test:**
  - Unit-Tests für `Book`-Isolation, `rejected`/`restoreLast`-Undo-Stack (inkl. Pick-Position & Best Shot) und `ExportService` (`Auswahl.tsv`).
  - E2E-Test unter Wine: Ordner sichten, 2. Buch anlegen, Best Shot markieren & via `V` vergleichen, `H`/`Z` testen, Export mit `E` ausführen und Ergebnisordner prüfen.

#### Meilenstein 3 (M3): Lokale Bildanalyse (Apple-Vision-Ersatz)
- **Umfang:**
  - 1:1 Port von `Analysis.swift` in `Blitzbild.Vision`: `320 px` Sobel-Kantenkarte, 80.-Perzentil-Normierung, `goldenLines`, `harmonicLines`, `ranks()`.
  - `SpectralResidualSaliency` (Fallback ohne Downloads) + `OnnxModelManager` (On-Demand-Download nach `%LocalAppData%\Blitzbild\Models\` inkl. SHA-256-Prüfung).
  - `OnnxCompositionAnalyzer` (`Microsoft.ML.OnnxRuntime` CPU-EP: YuNet + YOLO11n + U²-Netp + NIMA-MobileNetV2).
  - Optional: `TechnicalQualityAnalyzer` (Laplacian-Schärfe & Histogramm-Clipping).
  - Analyse-Disk-Cache (`-vision2.json`), Fortschrittsbalken, Sortier-Umschaltung (`K` / `N` / `Ctrl+0` / `Ctrl+1`).
- **Abnahme / Test:**
  - Unit-Tests gegen bekannte Testbilder & Referenz-Perzentil-Werte aus `Library.ranks`.
  - Test unter Wine: Lokale Analyse über 100 Bilder läuft stabil auf CPU-EP, cached Ergebnisse beim zweiten Öffnen sofort und sortiert nach Score.

#### Meilenstein 4 (M4): Cloud- & Lokal-LLM-Bewertung + Buch-Variantenvergleich
- **Umfang:**
  - `ISecretStore` (`DpapiSecretStore` mit sicherer Fallback-Strategie für Wine/Dev) & `ProviderSettings`-Fenster (`Ctrl+,`).
  - `OpenAiClient` (Responses API), `AnthropicClient` (Messages API), `OpenAiCompatibleLocalClient` (LM Studio `127.0.0.1:1234` + Ollama `127.0.0.1:11434` / Custom URL), alle mit `AllowAutoRedirect = false`.
  - Batch-Bewertung (`Ctrl+2/3/4`) mit Scope-Bestätigungsdialog (`Einzelbild`/`Auswahl`/`Ordner`), Stopp-Button, Bewertungs-Disk-Cache und Score/2-Satz-Anzeige im Inspector.
  - `BookComparisonService` (SkiaSharp Kontaktblatt-JPEG) + `VariantPanel` (`M` / `C`) mit Favoriten-Übernahme.
- **Abnahme / Test:**
  - Unit-Tests mit gemockten HTTP-Responses für OpenAI-, Claude- und LM-Studio/Ollama-JSON-Payloads + Verifikation von `AllowAutoRedirect = false`.
  - Live-Test gegen lokalen Ollama-/LM-Studio-Server (oder Mock-Server) aus der Wine-App heraus.

#### Meilenstein 5 (M5): RAW/HEIC, Performance-Tuning, Packaging & Release
- **Umfang:**
  - Integration von Kamera-RAW-Embedded-JPEG-Extraktion und HEIC/AVIF-Dekodierung (`Magick.NET-Q8-x64` / `MetadataExtractor`, ohne LibRaw), ohne JPEG-Fast-Path auszubremsen.
  - Performance-Abnahme mit großem Testordner (1.000+ Bilder, Mischbetrieb JPEG + RAW): RAM-Obergrenze prüfen, Blättern im Detailmodus messen, optional L2 Disk-Thumbnail-Cache finalisieren.
  - Eigenes Windows-App-Icon (`.ico`, konform zu `TRADEMARKS.md`) einbinden.
  - Finales Release-Skript (`scripts/build-win.sh` → `Blitzbild-win-x64.zip` + `SHA256SUMS.txt`) sowie `.github/workflows/release-win.yml`.
- **Abnahme / Test:**
  - Sauberer Release-Build unter Linux, Start- und Smoke-Test in Wine sowie Checkliste für Verifikation auf nativem Windows 11 x64.


---

## 6. In-App GitHub-Online-Updater

1. **Zentrale Repo-Konfiguration (`src/Blitzbild.Core/Updates/UpdateConfig.cs`):**
   - `UpdateConfig.Owner` und `UpdateConfig.Repo` bilden die einzige Stelle für das Ziel-Repository (Standard-Platzhalter `<DEIN-GITHUB-USER>` / `<DEIN-REPO>`).
   - `AppVersionProvider` liest die App-Version aus `<Version>` / `AssemblyInformationalVersionAttribute`; `SemVer` vergleicht Releases sauber nach SemVer 2.0.0 (`v1.1.0` > `1.0.0`, Pre-Releases niedriger als Final-Releases).

2. **GitHub-API & Verifikation (`GitHubUpdateService`):**
   - Leichtgewichtiger `HttpClient` gegen `https://api.github.com/repos/{Owner}/{Repo}/releases/latest` mit `User-Agent: Blitzbild-Windows/<Version>` und `10 s` Timeout (kein Squirrel/Velopack → voller Erhalt von Single-Folder-Build und Wine-Kompatibilität).
   - Bevorzugt `Blitzbild-win-x64.zip`, alternativ `Blitzbild.exe` oder `Blitzbild-Setup-win-x64.exe` (fremde Plattform-Assets werden ignoriert).
   - Falls `<Asset>.sha256` oder `SHA256SUMS.txt` beiliegt, prüft `ChecksumVerifier` nach dem Streaming-Download automatisch die SHA-256-Prüfsumme.
   - Offline-Zustand, Timeouts, `404` und API-Rate-Limits erzeugen beim Autostart **niemals** Fehler-Popups (nur stilles Log unter `%LocalAppData%\Blitzbild\update.log`); erst ein manueller Check zeigt den Status in den Einstellungen.

3. **Download, Selbst-Ersetzung & Schreibschutz (`UpdateInstaller`):**
   - Asynchroner Download nach `%TEMP%\BlitzbildUpdate\` mit Fortschritt (Prozent + MB) und Abbrechen-Option.
   - Da eine laufende `.exe` unter Windows gesperrt ist, startet Blitzbild vor dem Beenden ein verstecktes `.cmd`-Skript (`apply-update-*.cmd`), das auf das Beenden der eigenen PID wartet, das ZIP (mit Zip-Slip-Prüfung) bzw. die neue `.exe` mit Retries in den App-Ordner überträgt, Blitzbild neu startet und `%TEMP%\BlitzbildUpdate\` bereinigt.
   - Bei schreibgeschütztem Installationsordner (z. B. `C:\Program Files`) und ZIP/EXE-Assets warnt die UI sauber und bietet den direkten Browser-Link zum GitHub-Release an.

4. **Windows-11-Fluent-UI & Testbarkeit:**
   - Unaufdringliche `FluentAvalonia.UI.Controls.InfoBar` oben im `MainWindow` sowie kompakter Detail-Dialog (`UpdateDialogWindow`) mit formatierten Markdown-Release-Notes (`ReleaseNotesParser`), „Jetzt aktualisieren“, „Später“ und „Diese Version überspringen“ (gespeichert in `AppPreferences`).
   - Neuer Bereich **„Updates“** in den Einstellungen (aktuelle Version, Auto-Check-Toggle, „Jetzt nach Updates suchen“, Fortschrittsbalken).
   - CLI-Flag **`--simulate-update`** (`SimulatedUpdateService`): simuliert ein verfügbares Update samt Fortschrittsbalken und SHA-256-Prüfung direkt lokal ohne echtes GitHub-Release.
