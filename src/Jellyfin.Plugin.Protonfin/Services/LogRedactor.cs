using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.Protonfin.Services;

public static class LogRedactor
{
    private static readonly Regex Url = new(@"https?://[^\s""'<>]+", RegexOptions.Compiled);
    private static readonly Regex Secret = new(@"(?i)\b(password|passwd|pass|token|secret|authorization|cookie|key)\b(\s*[=:]\s*)\S+", RegexOptions.Compiled);
    private static readonly Regex LongToken = new(@"\b[A-Za-z0-9_\-]{40,}\b", RegexOptions.Compiled);

    public static string Redact(string? text, bool enabled = true)
    {
        if (string.IsNullOrEmpty(text) || !enabled)
        {
            return text ?? string.Empty;
        }

        var result = Url.Replace(text, match =>
        {
            var value = match.Value;
            var query = value.IndexOfAny(new[] { '?', '#' });
            return query >= 0 ? value.Substring(0, query) + "?[redacted]" : value;
        });
        result = Secret.Replace(result, "$1$2[redacted]");
        result = LongToken.Replace(result, "[redacted]");
        return result;
    }
}
