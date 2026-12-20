using System.Collections;
using System.Diagnostics;
using Jellyfin.Plugin.Protonfin.Configuration;

namespace Jellyfin.Plugin.Protonfin.Services;

public static class ProcessEnvironment
{
    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "PATH", "HOME", "USER", "USERNAME", "LOGNAME", "SHELL", "LANG", "LANGUAGE", "TMPDIR", "TEMP", "TMP", "TZ",
        "DBUS_SESSION_BUS_ADDRESS", "GNUPGHOME", "PASSWORD_STORE_DIR", "SSL_CERT_FILE", "SSL_CERT_DIR",
        "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "ALL_PROXY", "SYSTEMROOT", "WINDIR", "USERPROFILE", "APPDATA",
        "LOCALAPPDATA", "PROGRAMDATA", "COMSPEC", "PATHEXT",
    };

    public static void Filter(ProcessStartInfo info, PluginConfiguration config)
    {
        if (Settings.InheritEnvironment(config))
        {
            return;
        }

        var keep = new Dictionary<string, string>();
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && entry.Value is string value && IsAllowed(key))
            {
                keep[key] = value;
            }
        }

        info.Environment.Clear();
        foreach (var pair in keep)
        {
            info.Environment[pair.Key] = pair.Value;
        }
    }

    private static bool IsAllowed(string key)
    {
        return Allowed.Contains(key)
            || key.StartsWith("LC_", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("XDG_", StringComparison.OrdinalIgnoreCase);
    }
}
