using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Jellyfin.Plugin.Protonfin.Services;

public static class MountProbe
{
    public static bool? IsMounted(string path)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        try
        {
            var target = Path.GetFullPath(path).TrimEnd('/');
            foreach (var line in File.ReadLines("/proc/self/mountinfo"))
            {
                var fields = line.Split(' ');
                if (fields.Length > 4 && Decode(fields[4]).TrimEnd('/') == target)
                {
                    return true;
                }
            }

            return false;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static async Task UnmountAsync(string path, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsLinux())
        {
            await TryRunAsync("fusermount3", new[] { "-uz", path }, cancellationToken).ConfigureAwait(false);
            if (IsMounted(path) == true)
            {
                await TryRunAsync("fusermount", new[] { "-uz", path }, cancellationToken).ConfigureAwait(false);
            }

            if (IsMounted(path) == true)
            {
                await TryRunAsync("umount", new[] { "-l", path }, cancellationToken).ConfigureAwait(false);
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            await TryRunAsync("umount", new[] { path }, cancellationToken).ConfigureAwait(false);
        }
    }

    public static bool FuseAvailable()
    {
        if (!OperatingSystem.IsLinux())
        {
            return true;
        }

        return File.Exists("/dev/fuse") && (OnPath("fusermount3") || OnPath("fusermount"));
    }

    private static bool OnPath(string name)
    {
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator);
        foreach (var directory in paths)
        {
            if (directory.Length > 0 && File.Exists(Path.Combine(directory, name)))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task TryRunAsync(string file, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo
        {
            FileName = file,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(info);
            if (process is null)
            {
                return;
            }

            _ = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(true);
                }
                catch (InvalidOperationException)
                {
                }
            }
        }
        catch (Win32Exception)
        {
        }
    }

    private static string Decode(string value)
    {
        if (value.IndexOf('\\') < 0)
        {
            return value;
        }

        var builder = new StringBuilder();
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && IsOctal(value, i + 1))
            {
                builder.Append((char)Convert.ToInt32(value.Substring(i + 1, 3), 8));
                i += 3;
            }
            else
            {
                builder.Append(value[i]);
            }
        }

        return builder.ToString();
    }

    private static bool IsOctal(string value, int start)
    {
        if (start + 3 > value.Length)
        {
            return false;
        }

        for (var i = start; i < start + 3; i++)
        {
            if (value[i] < '0' || value[i] > '7')
            {
                return false;
            }
        }

        return true;
    }
}
