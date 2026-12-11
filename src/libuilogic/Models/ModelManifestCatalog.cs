using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Nikse.SubtitleEdit.UiLogic.Models;

/// <summary>
/// The Arabic speech-to-text models whose download SE verifies against a published SHA-256.
/// <para>
/// Backed by the <c>ArabicSpeechModels.json</c> embedded resource, which lists only files
/// whose publishing repository advertises them through the Hugging Face Git LFS metadata
/// (each <c>lfs.oid</c> is the file's SHA-256 per the Git LFS specification) and whose
/// resolve URL answers a HEAD request with 200. Every digest and size was recorded on
/// 2026-12-10.
/// </para>
/// <para>
/// The manifest is validated once on first use: a malformed manifest, a duplicate id, a
/// missing digest, or a plain-http URL is a build-time defect, not something each caller
/// has to defend against.
/// </para>
/// </summary>
public static class ModelManifestCatalog
{
    /// <summary>
    /// The embedded resource holding the manifest. Kept as a constant so the .csproj entry
    /// and the loader cannot drift apart.
    /// </summary>
    public const string ResourceName = "Models/ArabicSpeechModels.json";

    private static readonly object InitLock = new();
    private static List<ModelManifestEntry>? _ordered;
    private static Dictionary<string, ModelManifestEntry>? _byUrl;

    /// <summary>
    /// All entries in the manifest, in manifest order, parsed and validated on first use.
    /// Throws <see cref="ModelManifestException"/> when the shipped manifest is invalid,
    /// which is a programming error in the build rather than a runtime condition.
    /// </summary>
    public static IReadOnlyList<ModelManifestEntry> Entries
    {
        get
        {
            EnsureLoaded();

            lock (InitLock)
            {
                return _ordered!;
            }
        }
    }

    /// <summary>
    /// Looks up the manifest entry for <paramref name="url"/>, or null when the URL is not
    /// one of the verified downloads. Matching is exact and ordinal: a URL that differs by a
    /// single character, a case change, or a query string is a different resource and must
    /// not inherit another file's digest.
    /// </summary>
    public static ModelManifestEntry? FindByUrl(string? url)
    {
        if (string.IsNullOrEmpty(url))
        {
            return null;
        }

        return ByUrl().GetValueOrDefault(url);
    }

    /// <summary>
    /// True when <paramref name="url"/> has a published digest on file, so the caller can
    /// tell "verified download" from "no digest known" without comparing entry objects.
    /// </summary>
    public static bool IsVerifiedUrl(string? url)
    {
        return !string.IsNullOrEmpty(url) && ByUrl().ContainsKey(url);
    }

    private static Dictionary<string, ModelManifestEntry> ByUrl()
    {
        EnsureLoaded();

        lock (InitLock)
        {
            return _byUrl!;
        }
    }

    private static void EnsureLoaded()
    {
        // Fast path: both fields are written once under the lock and never mutated again, so
        // reading them without the lock is safe after they are non-null.
        if (_byUrl != null)
        {
            return;
        }

        lock (InitLock)
        {
            if (_byUrl != null)
            {
                return;
            }

            var parsed = ModelManifest.Parse(ReadResource());

            _byUrl = CreateUrlIndex(parsed);
            _ordered = parsed.ToList();
        }
    }

    internal static Dictionary<string, ModelManifestEntry> CreateUrlIndex(IEnumerable<ModelManifestEntry> entries)
    {
        var byUrl = new Dictionary<string, ModelManifestEntry>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            // The manifest already rejects duplicate ids, but two entries could still point
            // at one URL - then a download could not be told apart, so refuse it here too.
            if (!byUrl.TryAdd(entry.Url, entry))
            {
                throw new ModelManifestException(
                    $"The model manifest has two entries for '{entry.Url}' ('{byUrl[entry.Url].Id}' and '{entry.Id}').");
            }

            if (entry.SizeBytes <= 0)
            {
                throw new ModelManifestException(
                    $"Model '{entry.Id}' has no size on file. A digest without a size cannot detect a truncated download that still hashes to another published file.");
            }
        }

        return byUrl;
    }

    private static string ReadResource()
    {
        var assembly = typeof(ModelManifestCatalog).Assembly;
        using var stream = assembly.GetManifestResourceStream(ResourceName);
        if (stream == null)
        {
            var names = string.Join(", ", assembly.GetManifestResourceNames());
            throw new InvalidOperationException(
                $"The embedded resource '{ResourceName}' was not found in '{assembly.GetName().Name}'. Available: {names}.");
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}