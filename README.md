# Blitzbild für Windows (x64)

Windows-Port der schnellen Kontaktbogen-App [`cmagnussen/blitzbild-app`](https://github.com/cmagnussen/blitzbild-app), umgesetzt mit **.NET 10 LTS**, **Avalonia UI 11**, **FluentAvalonia** (Windows-11-Fluent-Design mit **dynamischen Windows-Akzentfarben**, **Dark/Light/System-Modus**), **SkiaSharp**, **Magick.NET** und direkter Cross-Compilation von Linux auf `win-x64`.

## Features
- **Verzögerungsfreier Kontaktbogen & Multi-Ordner-Seitenleiste:** Virtualisiertes Kachelraster, byte-budgetierter L1 RAM-Cache, priorisiertes Asynchron-Preloading (`+1/+2/-1/+3/-2`), L2 Disk-Thumbnail-Cache sowie Öffnen und Wechseln mehrerer Bildordner über die Seitenleiste (`Strg+B`, Mehrfachauswahl per `Strg+O` oder Drag & Drop aus dem Explorer).
- **Unterstützte Bildformate:** JPEG, PNG, WebP, TIFF, BMP, GIF, **HEIC / HEIF / AVIF** (`Magick.NET`) sowie schnelle Embedded-JPEG-Vorschauen für **Kamera-RAWs** (`.dng`, `.cr2`, `.cr3`, `.nef`, `.nrw`, `.arw`, `.raf`, `.orf`, `.rw2`, `.pef`, `.srw`).
- **Dynamische Windows-11-Farben & Dark Mode:** Übernimmt live die Windows-11-Akzentfarbe dezent für Oberfläche, Karten und Steuerelemente (jederzeit in den Einstellungen umschaltbar; Fotohintergrund bleibt 100 % farbneutral); per `Strg+Umschalt+T` zwischen **Dunkel**, **Hell** und **System** wechselbar.
- **Fotobuch-Kuration & Mehr-Buch-Verwaltung:** Gelber Bildcursor, Auswahl (`X`, `P`), Best Shot (`B` + Split-Vergleich `V`), mehrere Bücher pro Ordner (`J`), Drag-&-Drop-Reihenfolge, nicht-destruktives Aussortieren (`H`/`Z`), optionaler System-Papierkorb (`Entf` mit Bestätigung), atomarer Export inkl. `Auswahl.tsv` (`E`, öffnen mit `F`), Command Palette (`Strg+K` / `?`).
- **Lokale KI & Cloud-KI zur Wahl (kostenlos offline oder per API):**
  - **Lokale ONNX-Analyse (`Strg+2`, Laptop / CPU):** Blitzschnelle Offline-Analyse mit Gesichtern (YuNet), Personen (YOLOv8n), Saliency (U²-Netp), Ästhetik (NIMA) sowie Schärfe- und Belichtungsprüfung direkt auf der CPU.
  - **Lokale Vision-LLMs (`Strg+3` Ollama / `Strg+4` LM Studio, PC / GPU):** Vollständige Bildbewertung und Variantenvergleich kostenlos auf deiner eigenen Grafikkarte (z. B. `gemma4:12b`, `qwen3-vl:8b`).
  - **Google Gemini (`Strg+1`):** Cloud-Bewertung & Variantenvergleich über die Google Gemini API (mit automatischem `503`/`429`-Retry und verschlüsselter DPAPI-Key-Speicherung).
- **In-App GitHub-Updater:** Automatische Update-Prüfung beim Start via GitHub Releases mit SHA-256-Prüfung, Fortschrittsanzeige und direktem Neustart.
- **In-App Diagnose & Logs (`Strg+Umschalt+D`):** Live-Protokollierung von Fehlern, Warnungen und Systemstatus mit Schweregrad-Filter, Suche, Bericht-Export und automatischer API-Key-Schwärzung.

## Wichtigste Tastenkürzel
| Taste | Aktion |
| --- | --- |
| `Strg+O` / `Strg+B` | Bildordner öffnen (Mehrfachauswahl) / Seitenleiste ein-/ausblenden |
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
| `Strg+0` / `Strg+1` | Ohne KI sichten / Mit Google Gemini bewerten (Cloud) |
| `Strg+2` / `Strg+3` / `Strg+4` | Lokale ONNX-Analyse / Ollama / LM Studio (kostenlos &amp; offline) |
| `K` / `N` | Nach KI-Ranking / Dateiname sortieren |
| `E` / `F` | Auswahl exportieren / Exportordner öffnen |
| `Strg+K` oder `?` | Command Palette |
| `Strg+Umschalt+D` | Diagnose-, Fehler- & Log-Fenster öffnen |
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
