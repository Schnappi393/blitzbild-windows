namespace Blitzbild.Core.Commands;

public enum SheetCommandId
{
    Preview,
    Pick,
    PickNext,
    BestShot,
    Discard,
    Restore,
    DeleteToTrash,
    CompareBest,
    Left,
    Right,
    Up,
    Down,
    Rotate,
    Invert,
    Diagonal,
    Golden,
    Enlarge,
    Reduce,
    AllPhotos,
    PickedPhotos,
    ToggleSelection,
    Protect,
    SortByName,
    SortByBookOrder,
    SortByRank,
    ManualMode,
    LocalVisionMode,
    GeminiMode,
    OllamaMode,
    LmStudioMode,
    Book,
    MarkVariant,
    CompareVariants,
    Export,
    OpenExportFolder,
    OpenFolder,
    ToggleSidebar,
    OpenSettings,
    CycleTheme,
    CheckForUpdates,
    OpenDiagnostics
}

public sealed record SheetCommandInfo(
    SheetCommandId Id,
    string KeyDisplay,
    string Title,
    string SearchKeywords = "");

public sealed record SheetCommandMatch(
    SheetCommandInfo Command,
    bool IsEnabled);

public static class SheetCommandCatalog
{
    public static IReadOnlyList<SheetCommandInfo> All { get; } =
    [
        new(SheetCommandId.Preview, "␣", "Vorschau öffnen / schließen", "Leertaste Space Großansicht Detail"),
        new(SheetCommandId.Pick, "X", "Bild auswählen / entfernen", "Pick Fotobuch"),
        new(SheetCommandId.PickNext, "P", "Auswählen und zum nächsten Bild", "Pick Weiter"),
        new(SheetCommandId.BestShot, "B", "Best Shot markieren / lösen", "Favorit"),
        new(SheetCommandId.Discard, "H", "Bild aussortieren", "Ausblenden Verbergen Hide"),
        new(SheetCommandId.Restore, "Z", "Zuletzt aussortiertes Bild zurückholen", "Undo Rückgängig"),
        new(SheetCommandId.DeleteToTrash, "Entf", "Bild in den Papierkorb verschieben", "Papierkorb Löschen Delete Trash"),
        new(SheetCommandId.CompareBest, "V", "Mit Best Shot vergleichen", "Split Vergleich"),
        new(SheetCommandId.Left, "←", "Voriges Bild", "Links Navigation"),
        new(SheetCommandId.Right, "→", "Nächstes Bild", "Rechts Navigation"),
        new(SheetCommandId.Up, "↑", "Eine Bildreihe nach oben", "Oben Navigation"),
        new(SheetCommandId.Down, "↓", "Eine Bildreihe nach unten", "Unten Navigation"),
        new(SheetCommandId.Rotate, "R", "Bild drehen", "Rotation 90"),
        new(SheetCommandId.Invert, "U", "Kopfüber betrachten", "180 Spiegeln"),
        new(SheetCommandId.Diagonal, "D", "Diagonalen einblenden / ausblenden", "Harmonische Linien"),
        new(SheetCommandId.Golden, "G", "Goldener Schnitt einblenden / ausblenden", "Raster Komposition"),
        new(SheetCommandId.Enlarge, "+", "Vergrößern", "Zoom Kacheln Plus"),
        new(SheetCommandId.Reduce, "-", "Verkleinern", "Zoom Kacheln Minus"),
        new(SheetCommandId.AllPhotos, "1", "Alle Bilder anzeigen", "Filter"),
        new(SheetCommandId.PickedPhotos, "2", "Fotobuchauswahl anzeigen", "Auswahl Picks Filter"),
        new(SheetCommandId.ToggleSelection, "S", "Zwischen Auswahl und allen Bildern wechseln", "Filter"),
        new(SheetCommandId.Protect, "L", "KI-Sperre umschalten", "Schutz Privat Lock"),
        new(SheetCommandId.SortByName, "N", "Nach Dateiname sortieren", "Reihenfolge Sortierung"),
        new(SheetCommandId.SortByBookOrder, "Buch", "Nach Buchreihenfolge sortieren", "Auswahl Reihenfolge"),
        new(SheetCommandId.SortByRank, "K", "Nach Ranking sortieren", "Score Bewertung KI"),
        new(SheetCommandId.ManualMode, "Strg+0", "Ohne KI sichten", "Manuell Lokal"),
        new(SheetCommandId.LocalVisionMode, "Strg+2", "Lokale ONNX-Analyse starten (Laptop / CPU)", "Lokal ONNX Vision Schärfe Belichtung Laptop CPU offline kostenlos"),
        new(SheetCommandId.OllamaMode, "Strg+3", "Mit lokalem Ollama bewerten (PC / GPU)", "Ollama Lokal LLM PC GPU kostenlos offline"),
        new(SheetCommandId.LmStudioMode, "Strg+4", "Mit lokalem LM Studio bewerten (PC / GPU)", "LM Studio Lokal LLM PC GPU kostenlos offline"),
        new(SheetCommandId.GeminiMode, "Strg+1", "Mit Google Gemini bewerten", "KI AI Gemini Bildbewertung Google"),
        new(SheetCommandId.Book, "J", "Buchziel bearbeiten oder Buch wechseln", "Fotobuch Titel Ziel"),
        new(SheetCommandId.MarkVariant, "M", "Variante markieren / lösen", "Vergleich Buch"),
        new(SheetCommandId.CompareVariants, "C", "Markierte Varianten fürs Buch vergleichen", "Variantenvergleich Buch KI"),
        new(SheetCommandId.Export, "E", "Auswahl in neuen Ordner exportieren", "Kopieren TSV"),
        new(SheetCommandId.OpenExportFolder, "F", "Auswahlordner im Explorer öffnen", "Export Ordner"),
        new(SheetCommandId.OpenFolder, "Strg+O", "Bildordner öffnen", "Ordner laden"),
        new(SheetCommandId.ToggleSidebar, "Strg+B", "Ordner-Seitenleiste ein- / ausblenden", "Sidebar Seitenleiste Ordner Navigation Liste"),
        new(SheetCommandId.OpenSettings, "Strg+,", "Einstellungen öffnen", "API Schlüssel Modelle Provider"),
        new(SheetCommandId.CycleTheme, "Strg+Shift+T", "Designmodus wechseln (Dunkel / Hell / System)", "Dark Mode Light Hell Dunkel Theme Aussehen"),
        new(SheetCommandId.CheckForUpdates, "", "Nach Updates suchen", "Update Aktualisieren Version GitHub"),
        new(SheetCommandId.OpenDiagnostics, "Strg+Shift+D", "Diagnose, Fehler & Logs öffnen", "Diagnose Logs Fehler Debug Bug Crash")
    ];

    public static IReadOnlyList<SheetCommandMatch> Filter(
        string? query,
        Func<SheetCommandId, bool> isEnabled)
    {
        var term = query?.Trim() ?? string.Empty;

        var filtered = string.IsNullOrEmpty(term)
            ? All
            : All.Where(c =>
                c.Title.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
                c.KeyDisplay.Equals(term, StringComparison.OrdinalIgnoreCase) ||
                c.SearchKeywords.Contains(term, StringComparison.CurrentCultureIgnoreCase));

        var enabled = new List<SheetCommandMatch>();
        var disabled = new List<SheetCommandMatch>();

        foreach (var cmd in filtered)
        {
            var active = isEnabled(cmd.Id);
            var match = new SheetCommandMatch(cmd, active);
            if (active)
            {
                enabled.Add(match);
            }
            else
            {
                disabled.Add(match);
            }
        }

        enabled.AddRange(disabled);
        return enabled;
    }
}
