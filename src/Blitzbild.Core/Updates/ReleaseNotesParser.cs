using System.Text.RegularExpressions;

namespace Blitzbild.Core.Updates;

public static partial class ReleaseNotesParser
{
    [GeneratedRegex(@"\[([^\]]+)\]\(([^)]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"\*\*([^*]+)\*\*|__([^_]+)__", RegexOptions.CultureInvariant)]
    private static partial Regex BoldRegex();

    [GeneratedRegex(@"`([^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex InlineCodeRegex();

    public static IReadOnlyList<ReleaseNoteBlock> Parse(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return [new ReleaseNoteBlock(ReleaseNoteBlockKind.Paragraph, "Keine Release Notes für diese Version hinterlegt.")];
        }

        var blocks = new List<ReleaseNoteBlock>();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (line.StartsWith('#'))
            {
                var heading = CleanInline(line.TrimStart('#').Trim());
                if (!string.IsNullOrWhiteSpace(heading))
                {
                    blocks.Add(new ReleaseNoteBlock(ReleaseNoteBlockKind.Heading, heading));
                }
                continue;
            }

            if (line.StartsWith("- ", StringComparison.Ordinal) ||
                line.StartsWith("* ", StringComparison.Ordinal) ||
                line.StartsWith("+ ", StringComparison.Ordinal) ||
                line.StartsWith("• ", StringComparison.Ordinal))
            {
                var bullet = CleanInline(line[2..].Trim());
                if (!string.IsNullOrWhiteSpace(bullet))
                {
                    blocks.Add(new ReleaseNoteBlock(ReleaseNoteBlockKind.Bullet, bullet));
                }
                continue;
            }

            var paragraph = CleanInline(line);
            if (!string.IsNullOrWhiteSpace(paragraph))
            {
                blocks.Add(new ReleaseNoteBlock(ReleaseNoteBlockKind.Paragraph, paragraph));
            }
        }

        return blocks.Count > 0
            ? blocks
            : [new ReleaseNoteBlock(ReleaseNoteBlockKind.Paragraph, "Keine Release Notes für diese Version hinterlegt.")];
    }

    private static string CleanInline(string text)
    {
        var result = MarkdownLinkRegex().Replace(text, "$1");
        result = BoldRegex().Replace(result, m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        result = InlineCodeRegex().Replace(result, "$1");
        return result.Trim();
    }
}
