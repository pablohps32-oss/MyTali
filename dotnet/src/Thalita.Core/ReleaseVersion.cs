using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Thalita.Core;

/// <summary>SemVer precedence, independent of Windows' numeric file version.</summary>
public sealed record ReleaseVersion(int Major, int Minor, int Patch, string Prerelease = "") : IComparable<ReleaseVersion>
{
    public bool IsPrerelease => Prerelease.Length != 0;
    public static bool TryParse(string? value, [NotNullWhen(true)] out ReleaseVersion? version)
    {
        version = null;
        if (string.IsNullOrEmpty(value) || value.Length > 128 || value.Any(char.IsWhiteSpace)) return false;
        string[] build = value.Split('+');
        if (build.Length > 2 || (build.Length == 2 && !Identifiers(build[1], false))) return false;
        int dash = build[0].IndexOf('-');
        string core = dash < 0 ? build[0] : build[0][..dash];
        string pre = dash < 0 ? "" : build[0][(dash + 1)..];
        if (dash >= 0 && !Identifiers(pre, true)) return false;
        string[] parts = core.Split('.');
        if (parts.Length != 3 || !Number(parts[0], out int major) || !Number(parts[1], out int minor) || !Number(parts[2], out int patch)) return false;
        version = new(major, minor, patch, pre);
        return true;
    }
    private static bool Number(string text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) &&
        text.All(char.IsAsciiDigit) && (text.Length == 1 || text[0] != '0');
    private static bool Identifiers(string value, bool prerelease) => value.Length > 0 && value.Split('.').All(part =>
        part.Length > 0 && part.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') &&
        (!prerelease || !part.All(char.IsAsciiDigit) || part.Length == 1 || part[0] != '0'));
    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null) return 1;
        int result = Major.CompareTo(other.Major);
        if (result == 0) result = Minor.CompareTo(other.Minor);
        if (result == 0) result = Patch.CompareTo(other.Patch);
        if (result != 0) return result;
        if (!IsPrerelease || !other.IsPrerelease) return IsPrerelease == other.IsPrerelease ? 0 : IsPrerelease ? -1 : 1;
        string[] left = Prerelease.Split('.'), right = other.Prerelease.Split('.');
        for (int i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            bool ln = left[i].All(char.IsAsciiDigit), rn = right[i].All(char.IsAsciiDigit);
            result = ln && rn ? (left[i].Length != right[i].Length ? left[i].Length.CompareTo(right[i].Length) : string.CompareOrdinal(left[i], right[i]))
                : ln != rn ? (ln ? -1 : 1) : string.CompareOrdinal(left[i], right[i]);
            if (result != 0) return result;
        }
        return left.Length.CompareTo(right.Length);
    }
    public override string ToString() => $"{Major}.{Minor}.{Patch}" + (IsPrerelease ? "-" + Prerelease : "");
}
