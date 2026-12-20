using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed class GlobMatcher
{
    private readonly List<(Regex Pattern, bool MatchesAnySegment)> _rules = new();

    public GlobMatcher(string? patterns)
    {
        foreach (var line in (patterns ?? string.Empty).Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var anchored = trimmed.Contains('/');
            var regex = new Regex(ToRegex(trimmed.TrimStart('/')), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
            _rules.Add((regex, !anchored));
        }
    }

    public bool HasRules => _rules.Count > 0;

    public bool IsExcluded(string relativePath)
    {
        if (_rules.Count == 0)
        {
            return false;
        }

        var normalized = relativePath.Replace('\\', '/').Trim('/');
        var segments = normalized.Split('/');
        foreach (var (pattern, anySegment) in _rules)
        {
            try
            {
                if (anySegment)
                {
                    foreach (var segment in segments)
                    {
                        if (pattern.IsMatch(segment))
                        {
                            return true;
                        }
                    }
                }
                else if (pattern.IsMatch(normalized))
                {
                    return true;
                }
            }
            catch (RegexMatchTimeoutException)
            {
            }
        }

        return false;
    }

    private static string ToRegex(string glob)
    {
        var builder = new StringBuilder("^");
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            if (c == '*')
            {
                if (i + 1 < glob.Length && glob[i + 1] == '*')
                {
                    builder.Append(".*");
                    i++;
                }
                else
                {
                    builder.Append("[^/]*");
                }
            }
            else if (c == '?')
            {
                builder.Append("[^/]");
            }
            else
            {
                builder.Append(Regex.Escape(c.ToString()));
            }
        }

        builder.Append('$');
        return builder.ToString();
    }
}
