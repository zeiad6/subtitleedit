using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.RegularExpressions;
using Nikse.SubtitleEdit.Logic.Config;
using Nikse.SubtitleEdit.Logic.Ocr.GoogleLens;
using SkiaSharp;

namespace UITests.Features.Ocr;

/// <summary>
/// A Google Lens API key used to be a compiled-in constant. It was reachable by anyone holding the
/// binary, so it had to be revoked; since then the key is the user's own, entered in the OCR window
/// and persisted in <see cref="SeOcr.GoogleLensApiKey"/>. These tests keep it that way: no key
/// pattern in the source, no request without one, and no key in the log.
/// </summary>
public class GoogleLensApiKeyTests
{
    // Shape of a Google API key. The literal pattern must stay out of "src" - it is written here in
    // a form that cannot match itself, and the test only ever scans src, never tests.
    private static readonly Regex GoogleApiKeyPattern =
        new Regex("AIza[0-9A-Za-z_-]{35}", RegexOptions.Compiled);

    private const string UnitTestKey = "unit-test-key-not-a-credential";

    [Fact]
    public void Source_HoldsNoEmbeddedGoogleApiKey()
    {
        var repository = FindRepositoryRoot();
        Assert.True(repository != null, "expected to run inside a checkout");

        var offenders = Directory
            .GetFiles(Path.Combine(repository!, "src"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(path => GoogleApiKeyPattern.Matches(File.ReadAllText(path))
                .Select(match => $"{Path.GetFileName(path)}:{match.Index}"))
            .ToList();

        Assert.True(offenders.Count == 0,
            $"found {offenders.Count} embedded Google API key(s), e.g.:{Environment.NewLine}" +
            string.Join(Environment.NewLine, offenders.Take(5)));
    }

    [Fact]
    public void Constants_ExposesNoApiKeyMember()
    {
        var keyMembers = typeof(Constants)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
            .Where(f => f.Name.Contains("apikey", StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Name)
            .ToList();

        Assert.Empty(keyMembers);
    }

    [Fact]
    public void SeOcr_GoogleLensApiKey_DefaultsToEmpty()
    {
        Assert.Equal(string.Empty, new SeOcr().GoogleLensApiKey);
    }

    [Fact]
    public void GoogleLensApiKey_SurvivesSaveAndLoad()
    {
        var savedSettings = Se.Settings;
        var path = Path.Combine(Path.GetTempPath(), "se_google_lens_roundtrip_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Se.Settings = new Se();
            Se.Settings.Ocr.GoogleLensApiKey = UnitTestKey;

            Se.SaveSettings(path);
            Se.Settings = new Se(); // start from defaults, so the value can only come from the file
            Se.LoadSettings(path);

            Assert.Equal(UnitTestKey, Se.Settings.Ocr.GoogleLensApiKey);
        }
        finally
        {
            Se.Settings = savedSettings;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task Lens_WithApiKey_SendsTheKeyAndLogsNothing()
    {
        var savedSettings = Se.Settings;
        try
        {
            // No key in the settings either: the one that ends up in the request has to come from
            // the config the caller handed to Lens.
            Se.Settings = new Se();

            var requests = new List<HttpRequestMessage>();
            var lens = new Lens(LensConfig(UnitTestKey), FakeFetch(requests));

            var log = await CaptureConsoleLog(() => lens.ScanByBitmap(new SKBitmap(1, 1), "en"));

            Assert.Single(requests);
            Assert.True(requests[0].Headers.TryGetValues("X-Goog-Api-Key", out var sentKeys), "the API key header was not sent");
            Assert.Contains(UnitTestKey, sentKeys);
            Assert.DoesNotContain(UnitTestKey, log);
        }
        finally
        {
            Se.Settings = savedSettings;
        }
    }

    [Fact]
    public async Task Lens_WithNoApiKeyAnywhere_MakesNoRequest()
    {
        var savedSettings = Se.Settings;
        try
        {
            Se.Settings = new Se(); // empty default, exactly like a fresh install

            var requests = new List<HttpRequestMessage>();
            var lens = new Lens(LensConfig(string.Empty), FakeFetch(requests));

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => lens.ScanByBitmap(new SKBitmap(1, 1), "en"));

            Assert.Contains("API key", exception.Message);
            Assert.Empty(requests);
        }
        finally
        {
            Se.Settings = savedSettings;
        }
    }

    [Fact]
    public async Task Lens_WithoutConfigKey_UsesThePersistedSetting()
    {
        var savedSettings = Se.Settings;
        try
        {
            Se.Settings = new Se();
            Se.Settings.Ocr.GoogleLensApiKey = UnitTestKey;

            var requests = new List<HttpRequestMessage>();
            var lens = new Lens(new Dictionary<string, object>(), FakeFetch(requests));

            var log = await CaptureConsoleLog(() => lens.ScanByBitmap(new SKBitmap(1, 1), "en"));

            Assert.Single(requests);
            Assert.True(requests[0].Headers.TryGetValues("X-Goog-Api-Key", out var sentKeys), "the API key header was not sent");
            Assert.Contains(UnitTestKey, sentKeys);
            Assert.DoesNotContain(UnitTestKey, log);
        }
        finally
        {
            Se.Settings = savedSettings;
        }
    }

    private static Dictionary<string, object> LensConfig(string apiKey) =>
        new Dictionary<string, object> { { "apiKey", apiKey } };

    private static Func<HttpRequestMessage, Task<HttpResponseMessage>> FakeFetch(List<HttpRequestMessage> requests) =>
        request =>
        {
            requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                // Empty body parses to an empty proto response, so the scan returns no text
                // instead of failing on the deserializer.
                Content = new ByteArrayContent(System.Array.Empty<byte>()),
            });
        };

    private static async Task<string> CaptureConsoleLog(Func<Task> action)
    {
        var original = Console.Out;
        var writer = new StringWriter();
        try
        {
            Console.SetOut(writer);
            await action();
        }
        finally
        {
            Console.SetOut(original);
        }

        return writer.ToString();
    }

    private static string? FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }
}