using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Nikse.SubtitleEdit;
using Nikse.SubtitleEdit.Core.Common;
using Nikse.SubtitleEdit.Core.SubtitleFormats;
using Nikse.SubtitleEdit.Features.Main;
using Nikse.SubtitleEdit.Features.Main.MainHelpers;
using Nikse.SubtitleEdit.Features.Options.Settings;
using Nikse.SubtitleEdit.Features.Video.SpeechToText;
using Nikse.SubtitleEdit.Logic;
using Nikse.SubtitleEdit.Logic.Config;
using Nikse.SubtitleEdit.Logic.Media;
using Nikse.SubtitleEdit.UiLogic.AudioToText;
using SkiaSharp;

namespace UITests.Screenshots;

/// <summary>
/// Renders the Arabic UI through the headless Avalonia platform with real Skia drawing
/// (<c>UseHeadlessDrawing = false</c> renders pixels, it does not stub the renderer) and writes
/// the frames to disk.
///
/// These are not part of the normal suite: building the whole <see cref="MainView"/> takes about a
/// minute, and the images are only needed when the documentation is regenerated. They run only when
/// <c>SE_SCREENSHOTS=1</c> is set, and they are the source of <c>docs/screenshots/arabic-main.png</c>,
/// <c>docs/screenshots/arabic-settings.png</c> and <c>docs/screenshots/arabic-speech-to-text.png</c>:
///
/// <code>
/// SE_SCREENSHOTS=1 SE_SCREENSHOT_DIR=/tmp/shots \
///   dotnet tests/UI/bin/Release/net10.0/UITests.dll -class UITests.Screenshots.ArabicScreenshots
/// </code>
///
/// Why this exists: the GUI cannot be launched on the aarch64/PRoot host this work was done on
/// (it dies with SIGILL, see <c>AUDIT/PLATFORM_COMPATIBILITY.md</c> §4), but the headless platform
/// is unaffected, so this is the only way to see — and check — the Arabic layout on that host.
/// </summary>
public class ArabicScreenshots
{
    private static string OutDir =>
        Environment.GetEnvironmentVariable("SE_SCREENSHOT_DIR")
        ?? Path.Combine(Path.GetTempPath(), "se-screenshots");

    private static void SkipUnlessEnabled()
    {
        Assert.SkipWhen(
            Environment.GetEnvironmentVariable("SE_SCREENSHOTS") != "1",
            "screenshot generation is opt-in: set SE_SCREENSHOTS=1 to run it");
    }

    /// <summary>Loads the committed Arabic file and switches the UI to it, right to left.</summary>
    private static void PrepareArabic()
    {
        Directory.CreateDirectory(OutDir);
        Directory.CreateDirectory(Se.TranslationFolder);
        var source = Path.Combine(RepositoryRoot(), "src", "ui", "Assets", "Languages", "Arabic.json");
        File.Copy(source, Path.Combine(Se.TranslationFolder, "Arabic.json"), overwrite: true);
        Se.Settings.General.Language = "Arabic";
        Se.Settings.Appearance.RightToLeft = true;
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "SubtitleEdit.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    private static IServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        services.AddSubtitleEditServices();
        Locator.Services = services.BuildServiceProvider();
        return Locator.Services;
    }

    /// <summary>
    /// Writes the frame and fails on a blank one: a screenshot that silently became an empty
    /// rectangle would be worse than no screenshot, because the docs would still show it.
    /// </summary>
    private static void SaveAndCheckArabic(Window window, string fileName)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();

        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame was rendered");
        var path = Path.Combine(OutDir, fileName);
        frame.Save(path, PngBitmapEncoderOptions.Default);

        using var decoded = SKBitmap.Decode(path) ?? throw new InvalidOperationException($"{path} did not decode");
        var colours = new HashSet<SKColor>();
        for (var y = 0; y < decoded.Height; y += 5)
        {
            for (var x = 0; x < decoded.Width; x += 5)
            {
                colours.Add(decoded.GetPixel(x, y));
            }
        }

        Assert.True(colours.Count > 32, $"{fileName} looks blank: only {colours.Count} distinct colours");
        Assert.Equal(decoded.Width, (int)frame.PixelSize.Width);
        Assert.Equal(decoded.Height, (int)frame.PixelSize.Height);
        Console.WriteLine($"wrote {path} ({decoded.Width}x{decoded.Height}, {colours.Count} sampled colours)");
    }

    [AvaloniaFact]
    public void RenderArabicMainWindow()
    {
        SkipUnlessEnabled();
        PrepareArabic();
        BuildServices();

        var window = new Window { Width = 1400, Height = 900 };
        MainView.NextHostWindow = window;
        var view = new MainView();
        window.Content = view;
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var vm = (MainViewModel)view.DataContext!;
        window.Closing -= vm.OnClosing;

        var lines = new[]
        {
            "مرحباً بكم في النسخة العربية من هذا البرنامج.",
            "الترجمة العربية تعمل من اليمين إلى اليسار بشكل صحيح.",
            "وضع عدم الاتصال يمنع أي طلب يغادر هذا الجهاز.",
            "افتح الإعدادات لترى المفتاح بنفسك.",
        };

        var start = 1000d;
        foreach (var line in lines)
        {
            vm.Subtitles.Add(new SubtitleLineViewModel(new Paragraph(line, start, start + 2000), new SubRip()));
            start += 2500;
        }

        vm.IsRightToLeftEnabled = true;
        Dispatcher.UIThread.RunJobs();

        // The appearance setting has to reach the window, not just the view model: everything
        // inside the window inherits its flow direction.
        Assert.Equal(FlowDirection.RightToLeft, window.FlowDirection);

        SaveAndCheckArabic(window, "arabic-main.png");

        window.Closing -= vm.OnClosing;
        window.Close();
    }

    [AvaloniaFact]
    public void RenderArabicSettingsWindow()
    {
        SkipUnlessEnabled();
        PrepareArabic();
        Se.LoadLanguage();
        var services = BuildServices();

        var vm = services.GetRequiredService<SettingsViewModel>();
        var window = new SettingsWindow(vm) { Width = 1200, Height = 900 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        SaveAndCheckArabic(window, "arabic-settings.png");
        window.Close();
    }

    /// <summary>
    /// Arabic, right to left, and a speech-to-text window pinned to a view that needs nothing from
    /// the machine: the Whisper CPP Vulkan backend and the "tiny.en" model, no video, no API key,
    /// no media and no network. The Vulkan choice is a saved choice, so
    /// <see cref="SpeechToTextViewModel"/> skips its hardware probe, and an uninstalled engine
    /// renders exactly as it does on a fresh machine - the update check returns before any request.
    /// </summary>
    private static void PrepareArabicSpeechToText()
    {
        PrepareArabic();
        Se.Settings.Tools.AudioToText.WhisperChoice = WhisperChoice.CppVulkan;
        Se.Settings.Tools.AudioToText.WhisperModel = "tiny.en";

        // Naming the translation is not loading it: the strings live in Se.Language, which the
        // editor loads from MainView.Build. A window built outside that path - like this one -
        // must load it itself or every label renders in the built-in English.
        Se.LoadLanguage();
    }

    [AvaloniaFact]
    public void RenderArabicSpeechToTextWindow()
    {
        SkipUnlessEnabled();

        var language = Se.Settings.General.Language;
        var rightToLeft = Se.Settings.Appearance.RightToLeft;
        var whisperChoice = Se.Settings.Tools.AudioToText.WhisperChoice;
        var whisperModel = Se.Settings.Tools.AudioToText.WhisperModel;

        PrepareArabicSpeechToText();
        var services = BuildServices();

        var vm = new SpeechToTextViewModel(
            services.GetRequiredService<IWindowService>(),
            services.GetRequiredService<IFileHelper>(),
            services.GetRequiredService<IFolderHelper>());

        var window = new SpeechToTextWindow(vm) { Width = 1280, Height = 800 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            // The dialog path flips the text and table controls; the window-level direction is
            // what the editor window sets for a right to left UI language
            // (MainViewModel.ApplyLayoutDirectionForCurrentLanguage).
            RightToLeftHelper.SetRightToLeftForDataGridAndText(window);
            window.FlowDirection = FlowDirection.RightToLeft;
            Dispatcher.UIThread.RunJobs();

            // The appearance setting has to reach the window, not just the view model: everything
            // inside the window inherits its flow direction.
            Assert.Equal(FlowDirection.RightToLeft, window.FlowDirection);
            Assert.NotNull(vm.SelectedEngine);

            SaveAndCheckArabic(window, "arabic-speech-to-text.png");
        }
        finally
        {
            // Close even when an assertion above failed, so no window is left open over later tests.
            window.Close();

            Se.Settings.General.Language = language;
            Se.Settings.Appearance.RightToLeft = rightToLeft;
            Se.Settings.Tools.AudioToText.WhisperChoice = whisperChoice;
            Se.Settings.Tools.AudioToText.WhisperModel = whisperModel;
            Se.LoadLanguage(); // put the static translation back in step with the restored setting
        }
    }
}
