using System.Text;
using System.Text.RegularExpressions;

namespace Thalita.Core;

/// <summary>Removes common personal and machine identifiers before local logs or support exports are persisted.</summary>
public static partial class LogSanitizer
{
    public static string Sanitize(
        string? value,
        IEnumerable<string>? additionalSensitiveValues = null,
        bool maskMachineIdentity = true,
        int maximumLength = 512)
    {
        if (maximumLength < 1) throw new ArgumentOutOfRangeException(nameof(maximumLength));
        var text = new StringBuilder((value ?? string.Empty).Length);
        foreach (char ch in value ?? string.Empty)
        {
            if (ch is '\r' or '\n' or '\t') text.Append(' ');
            else if (!char.IsControl(ch)) text.Append(ch);
        }

        string result = text.ToString().Trim();
        if (maskMachineIdentity)
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(profile))
                result = result.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(Environment.UserName))
                result = result.Replace(Environment.UserName, "<usuario>", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(Environment.MachineName))
                result = result.Replace(Environment.MachineName, "<computador>", StringComparison.OrdinalIgnoreCase);
        }

        result = SidRegex().Replace(result, "<SID>");
        result = EmailRegex().Replace(result, "<email>");
        result = UserPathRegex().Replace(result, "[caminho do usuário]");
        result = NetworkAddressRegex().Replace(result, "[endereço de rede]");
        result = AbsolutePathRegex().Replace(result, "[caminho local]");
        result = GuidRegex().Replace(result, "[identificador]");

        if (additionalSensitiveValues is not null)
        {
            foreach (string secret in additionalSensitiveValues
                .Where(item => !string.IsNullOrWhiteSpace(item) && item.Trim().Length >= 3)
                .Select(item => item.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(item => item.Length))
                result = result.Replace(secret, "[identificador removido]", StringComparison.OrdinalIgnoreCase);
        }
        return result.Length <= maximumLength ? result : result[..maximumLength];
    }

    [GeneratedRegex(@"(?i)\bS-\d-(?:\d+-){1,14}\d+\b")]
    private static partial Regex SidRegex();

    [GeneratedRegex(@"(?i)\b[A-Z0-9.!#$%&'*+/=?^_`{|}~-]+@[A-Z0-9](?:[A-Z0-9-]{0,61}[A-Z0-9])?(?:\.[A-Z0-9](?:[A-Z0-9-]{0,61}[A-Z0-9])?)+\b")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?i)\b[A-Z]:\\Users\\[^\\\s,;<>\""|]+(?:\\[^\\\s,;<>\""|]+)*")]
    private static partial Regex UserPathRegex();

    [GeneratedRegex(@"(?i)(?:[A-Z]:\\|\\\\)[^,;<>\""|]+")]
    private static partial Regex AbsolutePathRegex();

    [GeneratedRegex(@"(?i)\b(?:\d{1,3}\.){3}\d{1,3}\b|\b(?:[0-9a-f]{2}[:-]){5}[0-9a-f]{2}\b|\b(?:[0-9a-f]{1,4}:){2,7}[0-9a-f]{0,4}(?:%[0-9a-z_.-]+)?\b")]
    private static partial Regex NetworkAddressRegex();

    [GeneratedRegex(@"\b[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}\b", RegexOptions.IgnoreCase)]
    private static partial Regex GuidRegex();
}
