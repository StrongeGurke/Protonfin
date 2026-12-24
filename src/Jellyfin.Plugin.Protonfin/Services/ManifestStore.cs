using System.Text.Json;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed class ManifestStore
{
    private readonly string _directory;

    public ManifestStore(string directory)
    {
        _directory = directory;
    }

    public Dictionary<string, ManifestEntry> Load(string key)
    {
        var path = PathFor(key);
        if (!File.Exists(path))
        {
            return new Dictionary<string, ManifestEntry>(StringComparer.Ordinal);
        }

        try
        {
            var json = File.ReadAllText(path);
            var data = JsonSerializer.Deserialize<Dictionary<string, ManifestEntry>>(json);
            return data is null
                ? new Dictionary<string, ManifestEntry>(StringComparer.Ordinal)
                : new Dictionary<string, ManifestEntry>(data, StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new Dictionary<string, ManifestEntry>(StringComparer.Ordinal);
        }
        catch (IOException)
        {
            return new Dictionary<string, ManifestEntry>(StringComparer.Ordinal);
        }
    }

    public void Save(string key, Dictionary<string, ManifestEntry> data)
    {
        Directory.CreateDirectory(_directory);
        var path = PathFor(key);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(data));
        File.Move(temp, path, true);
    }

    public RemovalState LoadState(string key)
    {
        try
        {
            var path = PathFor(key) + ".state";
            return File.Exists(path) ? JsonSerializer.Deserialize<RemovalState>(File.ReadAllText(path)) ?? new RemovalState() : new RemovalState();
        }
        catch (Exception ex) when (ex is JsonException || ex is IOException)
        {
            return new RemovalState();
        }
    }

    public void SaveState(string key, RemovalState state)
    {
        Directory.CreateDirectory(_directory);
        var path = PathFor(key) + ".state";
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(state));
        File.Move(path + ".tmp", path, true);
    }

    private string PathFor(string key)
    {
        var safe = PathSafety.SanitizeName(key) ?? "mapping";
        return Path.Combine(_directory, "manifest-" + safe + ".json");
    }
}
