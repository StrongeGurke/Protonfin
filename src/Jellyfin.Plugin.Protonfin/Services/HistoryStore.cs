using System.Text.Json;

namespace Jellyfin.Plugin.Protonfin.Services;

public sealed class HistoryStore
{
    private readonly string _path;
    private readonly object _lock = new();

    public HistoryStore(string directory)
    {
        _path = Path.Combine(directory, "history.json");
    }

    public IReadOnlyList<SyncReport> Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_path))
                {
                    return Array.Empty<SyncReport>();
                }

                var items = JsonSerializer.Deserialize<List<SyncReport>>(File.ReadAllText(_path));
                return items ?? new List<SyncReport>();
            }
            catch (JsonException)
            {
                return Array.Empty<SyncReport>();
            }
            catch (IOException)
            {
                return Array.Empty<SyncReport>();
            }
        }
    }

    public void Add(SyncReport report, int limit)
    {
        lock (_lock)
        {
            try
            {
                var items = Load().ToList();
                items.Insert(0, report);
                if (items.Count > limit)
                {
                    items.RemoveRange(limit, items.Count - limit);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var temp = _path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(items));
                File.Move(temp, _path, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_path))
                {
                    File.Delete(_path);
                }
            }
            catch (IOException)
            {
            }
        }
    }
}
