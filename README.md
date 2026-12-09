# Blitzbild für Windows (x64)

Windows-Port der schnellen Kontaktbogen-App [`cmagnussen/blitzbild-app`](https://github.com/cmagnussen/blitzbild-app), umgesetzt mit **.NET 10 LTS**, **Avalonia UI 11**, **FluentAvalonia** (Windows-11-Fluent-Design mit **Dark Mode**, Light Mode & System-Modus), **SkiaSharp**, **Magick.NET**, **Microsoft.ML.OnnxRuntime** und direkter Cross-Compilation von Linux auf `win-x64`.

## Features
- **Verzögerungsfreier Kontaktbogen:** Virtualisiertes Kachelraster, byte-budgetierter L1 RAM-Cache, priorisiertes Asynchron-Preloading (`+1/+2/-1/+3/-2`) und L2 Disk-Thumbnail-Cache.
- **Unterstützte Bildformate:** JPEG, PNG, WebP, TIFF, BMP, GIF, **HEIC / HEIF / AVIF** (`Magick.NET`) sowie schnelle Embedded-JPEG-Vorschauen für **Kamera-RAWs** (`.dng`, `.cr2`, `.cr3`, `.nef`, `.nrw`, `.arw`, `.raf`, `.orf`, `.rw2`, `.pef`, `.srw`).
- **Dark Mode & Windows 11 Fluent Design:** Standardmäßig im dunklen Modus, jederzeit per Button oder `Strg+Umschalt+T` zwischen **Dunkel**, **Hell** und **System** umschaltbar; sicherer Solid-Surface-Fallback unter Linux/Wine.
- **Fotobuch-Kuration & Mehr-Buch-Verwaltung:** Gelber Bildcursor, Auswahl (`X`, `P`), Best Shot (`B` + Split-Vergleich `V`), mehrere Bücher pro Ordner (`J`), Drag-&-Drop-Reihenfolge, nicht-destruktives Aussortieren (`H`/`Z`), optionaler System-Papierkorb (`Entf` mit Bestätigung), atomarer Export inkl. `Auswahl.tsv` (`E`, öffnen mit `F`), Command Palette (`Strg+K` / `?`).
- **Lokaler Apple-Vision-Ersatz:** 320-px-Sobel-Kompositionsanalyse + 4 ONNX-Modelle auf CPU (`YuNet`, `YOLOv8n`, `U²-Netp`, `NIMA`, On-Demand-Download mit SHA-256-Prüfung) plus optionaler Schärfe- & Belichtungs-Check (`T`).
- **Cloud- & Lokal-LLM-Bewertung & Variantenvergleich:** Unterstützung für **OpenAI**, **Claude**, **LM Studio** und **Ollama** (API-Schlüssel via DPAPI verschlüsselt) sowie Kontaktblatt-Variantenvergleich (`M` / `C`).

## Wichtigste Tastenkürzel
| Taste | Aktion |
| --- | --- |
| `Strg+O` | Bildordner öffnen |
| `←` `→` `↑` `↓` | Navigation im Kontaktbogen / Detail |
| `Leertaste` / `Esc` | Großansicht öffnen / schließen |
| `X` / `P` | Auswählen / Auswählen & weiter |
| `B` / `V` | Best Shot / Split-Vergleich mit Best Shot |
| `H` / `Z` | Nicht-destruktiv aussortieren / zurückholen |
| `Entf` | Nach Bestätigung in den System-Papierkorb verschieben |
| `R` / `U` | Ansicht drehen / kopfüber betrachten |
| `D` / `G` | Harmonische Diagonalen / Goldener Schnitt |
| `1` / `2` / `S` | Alle Bilder / Auswahl / umschalten |
| `J` / `M` / `C` | Buchziel / Variante markieren / Varianten vergleichen |
| `Strg+0` / `Strg+1` | Ohne KI / Lokale ONNX-Analyse |
| `Strg+2..5` | LM Studio (`2`), OpenAI (`3`), Claude (`4`), Ollama (`5`) |
| `K` / `N` / `T` | Nach Ranking / Dateiname sortieren / Technik-Check |
| `E` / `F` | Auswahl exportieren / Exportordner öffnen |
| `Strg+K` oder `?` | Command Palette |
| `Strg+Umschalt+T` | Dark / Light / System-Modus wechseln |

## Bauen & Testen unter Linux
```bash
# Unit-Tests ausführen
dotnet test Blitzbild.sln -c Release

# Windows x64 Executable direkt nach ./dist/win-x64/Blitzbild.exe bauen
./scripts/build-win.sh

# Windows-Setup-Installer (./dist/Blitzbild-Setup-win-x64.exe) bauen
./scripts/build-installer.sh

# Release-ZIP + Windows-Setup-Installer + SHA256SUMS.txt erzeugen
./scripts/build-win.sh --all

# Mit Wine testen (Software-Renderer)
./scripts/test-wine.sh --folder "Z:\home\schnappi\Bilder"
```

## Windows-Installation (Setup)
Der All-in-One-Installer `./dist/Blitzbild-Setup-win-x64.exe` (basiert auf Inno Setup 6) bündelt die komplette Anwendung inklusive .NET-10-Runtime und aller nativen Bibliotheken in einer einzigen Setup-Datei:
- **Sprachen:** Deutsch & Englisch
- **Rechte:** Standardmäßig pro Benutzer ohne Adminrechte installierbar (über „Für alle Benutzer installieren“ optional systemweit)
- **Integration:** Startmenü-Eintrag, optionale Desktop-Verknüpfung, optionaler Explorer-Kontextmenü-Eintrag *„Mit Blitzbild öffnen“* für Ordner sowie sauberer Uninstaller unter *Apps & Features*

## Lizenz & Hinweise
Der Quellcode des Referenz-Originals in `reference-macos/` steht unter der MIT-Lizenz ([reference-macos/LICENSE](reference-macos/LICENSE)). Name, Logo und visuelle Markenbestandteile von Blitzbild unterliegen den Hinweisen in [reference-macos/TRADEMARKS.md](reference-macos/TRADEMARKS.md); die Windows-Version nutzt ein eigenes generiertes App-Icon (`src/Blitzbild.App/Assets/Blitzbild.ico`).
