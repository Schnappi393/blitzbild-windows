using System.Reflection;

namespace Blitzbild.Core.Updates;

public readonly record struct SemVer(int Major, int Minor, int Patch, string? PreRelease = null) : IComparable<SemVer>
{
    public static bool TryParse(string? raw, out SemVer version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var text = raw.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..].TrimStart();
        }

        var plusIndex = text.IndexOf('+');
        if (plusIndex >= 0)
        {
            text = text[..plusIndex];
        }

        string? preRelease = null;
        var dashIndex = text.IndexOf('-');
        if (dashIndex >= 0)
        {
            preRelease = text[(dashIndex + 1)..].Trim();
            if (string.IsNullOrEmpty(preRelease))
            {
                preRelease = null;
            }
            text = text[..dashIndex];
        }

        var parts = text.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || parts.Length > 4)
        {
            return false;
        }

        if (!int.TryParse(parts[0], out var major) || major < 0 ||
            !int.TryParse(parts[1], out var minor) || minor < 0)
        {
            return false;
        }

        var patch = 0;
        if (parts.Length >= 3 && (!int.TryParse(parts[2], out patch) || patch < 0))
        {
            return false;
        }

        version = new SemVer(major, minor, patch, preRelease);
        return true;
    }

    public int CompareTo(SemVer other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;

        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;

        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;

        if (string.IsNullOrEmpty(PreRelease) && string.IsNullOrEmpty(other.PreRelease))
        {
            return 0;
        }

        // Release > PreRelease per SemVer 2.0.0.
        if (string.IsNullOrEmpty(PreRelease)) return 1;
        if (string.IsNullOrEmpty(other.PreRelease)) return -1;

        var leftParts = PreRelease.Split('.');
        var rightParts = other.PreRelease.Split('.');
        var len = Math.Min(leftParts.Length, rightParts.Length);
        for (var i = 0; i < len; i++)
        {
            var leftIsNum = int.TryParse(leftParts[i], out var leftNum);
            var rightIsNum = int.TryParse(rightParts[i], out var rightNum);

            if (leftIsNum && rightIsNum)
            {
                c = leftNum.CompareTo(rightNum);
            }
            else if (leftIsNum != rightIsNum)
            {
                c = leftIsNum ? -1 : 1;
            }
            else
            {
                c = string.CompareOrdinal(leftParts[i], rightParts[i]);
            }

            if (c != 0)
            {
                return c;
            }
        }

        return leftParts.Length.CompareTo(rightParts.Length);
    }

    public override string ToString()
        => string.IsNullOrEmpty(PreRelease)
            ? $"{Major}.{Minor}.{Patch}"
            : $"{Major}.{Minor}.{Patch}-{PreRelease}";
}

public static class AppVersionProvider
{
    public static SemVer GetCurrentVersion(Assembly? assembly = null)
    {
        var target = assembly ?? Assembly.GetEntryAssembly() ?? typeof(AppVersionProvider).Assembly;
        var infoAttr = target.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        if (infoAttr is not null && SemVer.TryParse(infoAttr.InformationalVersion, out var parsedInfo))
        {
            return parsedInfo;
        }

        var asmVer = target.GetName().Version;
        if (asmVer is not null)
        {
            return new SemVer(Math.Max(0, asmVer.Major), Math.Max(0, asmVer.Minor), Math.Max(0, asmVer.Build));
        }

        return new SemVer(1, 0, 0);
    }
}
