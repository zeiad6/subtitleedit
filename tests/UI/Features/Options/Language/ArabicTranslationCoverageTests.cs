using System.Text.Json;

namespace UITests.Features.Options.Language;

/// <summary>
/// Arabic ships as a first-class UI language, so it must stay complete: every English key has an
/// Arabic value, every format placeholder survives, and the file tracks the English string version.
/// A translation gap is otherwise invisible until a user meets an English label in an Arabic UI.
/// </summary>
public class ArabicTranslationCoverageTests
{
    [Fact]
    public void Arabic_HasEveryEnglishKey()
    {
        var english = Flatten(EnglishPath());
        var arabic = Flatten(ArabicPath());

        var missing = english.Keys.Where(k => !arabic.ContainsKey(k)).Order().ToList();

        Assert.True(missing.Count == 0,
            $"Arabic.json is missing {missing.Count} key(s), e.g.:{Environment.NewLine}" +
            string.Join(Environment.NewLine, missing.Take(20)));
    }

    [Fact]
    public void Arabic_KeepsEveryFormatPlaceholder()
    {
        var english = Flatten(EnglishPath());
        var arabic = Flatten(ArabicPath());

        var broken = new List<string>();
        foreach (var (key, englishText) in english)
        {
            if (!arabic.TryGetValue(key, out var arabicText))
            {
                continue;
            }

            var expected = Placeholders(englishText);
            var actual = Placeholders(arabicText);
            if (!expected.SequenceEqual(actual))
            {
                broken.Add($"{key}: expected {string.Join(",", expected)} but found {string.Join(",", actual)}");
            }
        }

        Assert.True(broken.Count == 0,
            $"Arabic.json has {broken.Count} placeholder mismatch(es):{Environment.NewLine}" +
            string.Join(Environment.NewLine, broken.Take(20)));
    }

    [Fact]
    public void Arabic_TracksEnglishStringVersion()
    {
        using var english = JsonDocument.Parse(File.ReadAllText(EnglishPath()));
        using var arabic = JsonDocument.Parse(File.ReadAllText(ArabicPath()));

        Assert.Equal(
            english.RootElement.GetProperty("version").GetString(),
            arabic.RootElement.GetProperty("version").GetString());
    }

    /// <summary>
    /// The loader is case-insensitive, so the gate compares lower-case paths; otherwise a
    /// capitalised duplicate would count as missing.
    /// </summary>
    private static Dictionary<string, string> Flatten(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Walk(document.RootElement, string.Empty, result);
        return result;
    }

    private static void Walk(JsonElement element, string prefix, Dictionary<string, string> result)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    Walk(property.Value, prefix.Length == 0 ? property.Name : prefix + "." + property.Name, result);
                }

                break;
            case JsonValueKind.String:
                result[prefix] = element.GetString() ?? string.Empty;
                break;
        }
    }

    private static List<string> Placeholders(string value)
    {
        var placeholders = new List<string>();
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '{')
            {
                continue;
            }

            var end = value.IndexOf('}', i + 1);
            if (end < 0)
            {
                break;
            }

            var inner = value.Substring(i + 1, end - i - 1);
            if (inner.Length > 0 && inner.All(char.IsDigit))
            {
                placeholders.Add(inner);
            }

            i = end;
        }

        return placeholders;
    }

    private static string ArabicPath() => Path.Combine(LanguagesFolder(), "Arabic.json");

    private static string EnglishPath() => Path.Combine(LanguagesFolder(), "English.json");

    private static string LanguagesFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "ui")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("Could not find repo root"),
            "src", "ui", "Assets", "Languages");
    }
}
