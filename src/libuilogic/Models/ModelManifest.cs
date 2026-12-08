using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Nikse.SubtitleEdit.UiLogic.Models;

public sealed class ModelManifestException : Exception
{
    public ModelManifestException(string message) : base(message)
    {
    }
}

/// <summary>
/// Parses and validates a model manifest. Validation happens here, once, so the downloader never
/// has to defend against a path-traversal id or an unchecked digest coming from a manifest file.
/// </summary>
public static partial class ModelManifest
{
    private sealed class Document
    {
        public int Version { get; set; }

        public List<ModelManifestEntry> Models { get; set; } = new();
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Pattern();

    public static IReadOnlyList<ModelManifestEntry> Parse(string json)
    {
        Document? document;
        try
        {
            document = JsonSerializer.Deserialize<Document>(json, Options);
        }
        catch (JsonException exception)
        {
            throw new ModelManifestException("The model manifest is not valid JSON: " + exception.Message);
        }

        if (document?.Models == null || document.Models.Count == 0)
        {
            throw new ModelManifestException("The model manifest contains no models.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in document.Models)
        {
            Validate(entry);
            if (!seen.Add(entry.Id))
            {
                throw new ModelManifestException($"Duplicate model id '{entry.Id}'.");
            }
        }

        return document.Models;
    }

    public static ModelManifestEntry ParseEntry(string json) => Parse(json)[0];

    private static void Validate(ModelManifestEntry entry)
    {
        if (entry == null)
        {
            throw new ModelManifestException("The model manifest contains a null entry.");
        }

        if (string.IsNullOrWhiteSpace(entry.Id) || !IdPattern().IsMatch(entry.Id))
        {
            throw new ModelManifestException(
                $"Invalid model id '{entry.Id}': use 1-64 lower-case letters, digits, '.', '_' or '-'.");
        }

        if (string.IsNullOrWhiteSpace(entry.DisplayName))
        {
            throw new ModelManifestException($"Model '{entry.Id}' has no display name.");
        }

        if (string.IsNullOrWhiteSpace(entry.Sha256) || !Sha256Pattern().IsMatch(entry.Sha256))
        {
            throw new ModelManifestException($"Model '{entry.Id}' needs a 64-character hex SHA-256.");
        }

        if (string.IsNullOrWhiteSpace(entry.License))
        {
            throw new ModelManifestException($"Model '{entry.Id}' has no licence.");
        }

        if (entry.SizeBytes < 0)
        {
            throw new ModelManifestException($"Model '{entry.Id}' has a negative size.");
        }

        if (!Uri.TryCreate(entry.Url, UriKind.Absolute, out var uri))
        {
            throw new ModelManifestException($"Model '{entry.Id}' has an invalid URL.");
        }

        // Models are code-like inputs: a plain-HTTP download could be swapped on the wire even when
        // the digest matches a compromised manifest. Loopback stays allowed for self-hosted caches.
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
        {
            throw new ModelManifestException(
                $"Model '{entry.Id}' must use https (http is allowed for loopback only).");
        }
    }
}
