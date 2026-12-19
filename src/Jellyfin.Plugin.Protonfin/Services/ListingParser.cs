using System.Globalization;
using System.Text.Json;

namespace Jellyfin.Plugin.Protonfin.Services;

public static class ListingParser
{
    public static IReadOnlyList<RemoteNode> Parse(string output)
    {
        var result = new List<RemoteNode>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return result;
        }

        var start = output.IndexOfAny(new[] { '[', '{' });
        if (start < 0)
        {
            throw new FormatException("The Proton Drive CLI did not return JSON.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(output.Substring(start));
        }
        catch (JsonException ex)
        {
            throw new FormatException("The Proton Drive CLI returned JSON that could not be read.", ex);
        }

        using (document)
        {
            var items = FindArray(document.RootElement);
            if (items is null)
            {
                return result;
            }

            foreach (var item in items.Value.EnumerateArray())
            {
                var node = ParseNode(item);
                if (node is not null)
                {
                    result.Add(node);
                }
            }
        }

        return result;
    }

    private static JsonElement? FindArray(JsonElement root)
    {
        var element = Unwrap(root);
        if (element is null)
        {
            return null;
        }

        if (element.Value.ValueKind == JsonValueKind.Array)
        {
            return element;
        }

        if (element.Value.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.Value.EnumerateObject())
            {
                var inner = Unwrap(property.Value);
                if (inner is not null && inner.Value.ValueKind == JsonValueKind.Array)
                {
                    return inner;
                }
            }
        }

        return null;
    }

    private static RemoteNode? ParseNode(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var nameElement = Unwrap(Get(item, "name"));
        var name = nameElement is not null && nameElement.Value.ValueKind == JsonValueKind.String
            ? nameElement.Value.GetString()
            : null;
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        var typeElement = Unwrap(Get(item, "type"));
        var type = typeElement is not null && typeElement.Value.ValueKind == JsonValueKind.String
            ? typeElement.Value.GetString() ?? string.Empty
            : string.Empty;

        bool isFolder;
        if (type.Contains("folder", StringComparison.OrdinalIgnoreCase) || type.Equals("dir", StringComparison.OrdinalIgnoreCase) || type.Equals("directory", StringComparison.OrdinalIgnoreCase))
        {
            isFolder = true;
        }
        else if (type.Equals("file", StringComparison.OrdinalIgnoreCase))
        {
            isFolder = false;
        }
        else
        {
            return null;
        }

        long? size = null;
        string? stamp = null;
        string? sha1 = null;

        var revision = Unwrap(Get(item, "activeRevision"));
        if (revision is not null && revision.Value.ValueKind == JsonValueKind.Object)
        {
            var sizeElement = Unwrap(Get(revision.Value, "claimedSize"));
            if (sizeElement is not null && sizeElement.Value.ValueKind == JsonValueKind.Number && sizeElement.Value.TryGetInt64(out var parsedSize))
            {
                size = parsedSize;
            }

            stamp = ReadString(Get(revision.Value, "claimedModificationTime"));

            var digests = Unwrap(Get(revision.Value, "claimedDigests"));
            if (digests is not null && digests.Value.ValueKind == JsonValueKind.Object)
            {
                sha1 = ReadString(Get(digests.Value, "sha1"));
            }
        }

        if (stamp is null)
        {
            stamp = ReadString(Get(item, "modificationTime"));
        }

        return new RemoteNode(name, isFolder, size, stamp, sha1);
    }

    public static DateTime? TryParseStamp(string? stamp)
    {
        if (string.IsNullOrWhiteSpace(stamp))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            return parsed.UtcDateTime;
        }

        return null;
    }

    private static string? ReadString(JsonElement? element)
    {
        var unwrapped = Unwrap(element);
        if (unwrapped is null)
        {
            return null;
        }

        return unwrapped.Value.ValueKind == JsonValueKind.String ? unwrapped.Value.GetString() : null;
    }

    private static JsonElement? Get(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        return null;
    }

    private static JsonElement? Unwrap(JsonElement? element)
    {
        if (element is null)
        {
            return null;
        }

        var value = element.Value;
        if (value.ValueKind == JsonValueKind.Object)
        {
            var ok = Get(value, "ok");
            var inner = Get(value, "value");
            if (ok is not null && inner is not null && (ok.Value.ValueKind == JsonValueKind.True || ok.Value.ValueKind == JsonValueKind.False))
            {
                return ok.Value.ValueKind == JsonValueKind.True ? inner : null;
            }
        }

        return value;
    }
}
