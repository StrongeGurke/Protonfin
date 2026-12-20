namespace Jellyfin.Plugin.Protonfin.Services;

public static class CacheCleaner
{
    private static readonly string[] CacheFolders = { "vfs", "vfsMeta" };

    public static (bool Ok, string Message) Clear(string cacheDirectory)
    {
        if (!MountArguments.IsValidMountPoint(cacheDirectory))
        {
            return (false, "The cache folder is not valid.");
        }

        if (!Directory.Exists(cacheDirectory))
        {
            return (true, "The cache is already empty.");
        }

        long freed = 0;
        var removed = 0;
        foreach (var name in CacheFolders)
        {
            var path = Path.Combine(cacheDirectory, name);
            if (!Directory.Exists(path))
            {
                continue;
            }

            try
            {
                freed += new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
                Directory.Delete(path, true);
                removed++;
            }
            catch (IOException ex)
            {
                return (false, "The cache could not be cleared: " + ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                return (false, "The cache could not be cleared: " + ex.Message);
            }
        }

        return (true, removed == 0 ? "The cache is already empty." : $"Cache cleared, {Format(freed)} freed.");
    }

    private static string Format(long bytes)
    {
        double value = bytes;
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:0.#} {units[unit]}";
    }
}
