namespace Nikse.SubtitleEdit.UiLogic.Models;

public enum ModelKind
{
    Other,
    SpeechToText,
    Translation,
    TextToSpeech,
    Ocr,
    VoiceActivity,
    Diarization,
}

/// <summary>
/// One downloadable model, described by a manifest that ships with the application. The SHA-256 is
/// mandatory: a model that cannot be verified against a published digest is not installable.
/// </summary>
public sealed class ModelManifestEntry
{
    public required string Id { get; init; }

    public required string DisplayName { get; init; }

    public string? Description { get; init; }

    public required string Url { get; init; }

    public required string Sha256 { get; init; }

    /// <summary>Expected size in bytes; 0 when the publisher does not state one.</summary>
    public long SizeBytes { get; init; }

    public required string License { get; init; }

    public string? LicenseUrl { get; init; }

    public string? Homepage { get; init; }

    public ModelKind Kind { get; init; }

    /// <summary>
    /// True for weights whose licence forbids commercial use (for example CC-BY-NC). The UI must
    /// show this, and a commercial build must not offer the model.
    /// </summary>
    public bool IsNonCommercial
    {
        get
        {
            var licence = License.Trim().ToLowerInvariant();
            return licence == "nc" ||
                   licence.Contains("noncommercial") ||
                   licence.Contains("non-commercial") ||
                   licence.Contains("-nc-") ||
                   licence.EndsWith("-nc") ||
                   licence.StartsWith("nc-");
        }
    }
}
