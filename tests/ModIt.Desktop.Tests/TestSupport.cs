using System.IO.Compression;
using System.Text;
using Avalonia;
using Avalonia.Headless;
using ModIt.Core;
using ModIt.Desktop.Services;
using ModIt.Platform.Windows;
using ModIt.Storage;

namespace ModIt.Desktop.Tests;

public static class TestAppBuilder
{
    // Real Skia rendering (not headless drawing) so screenshot tests capture actual pixels.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// One headless Avalonia session per test process; UI tests dispatch their bodies onto its UI thread.
/// (Used instead of Avalonia.Headless.XUnit, which is built against xUnit v3 3.x.)
/// </summary>
public static class Ui
{
    private static readonly Lazy<HeadlessUnitTestSession> Session = new(() => HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder)));

    /// <summary>
    /// Runs a synchronous body on the headless UI thread. The session only pumps the dispatcher while the
    /// dispatched delegate is running, so bodies must not yield; use <see cref="Wait"/> to await tasks.
    /// </summary>
    public static Task Run(Action body) =>
        Session.Value.Dispatch(body, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(120));

    /// <summary>Blocks the UI thread on a task while still processing dispatcher jobs (continuations, bindings, rendering).</summary>
    public static T Wait<T>(Task<T> task)
    {
        Wait((Task)task);
        return task.Result;
    }

    public static void Wait(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("UI task did not complete within 60 s.");
            }

            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        task.GetAwaiter().GetResult();
    }

    /// <summary>Pumps the dispatcher for a while (lets animations/transitions finish).</summary>
    public static void Pump(TimeSpan duration)
    {
        var end = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < end)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(10);
        }
    }

    /// <summary>Optional stage tracing for diagnosing UI-test hangs (MODIT_UI_TRACE=file).</summary>
    public static void Trace(string stage)
    {
        var file = Environment.GetEnvironmentVariable("MODIT_UI_TRACE");
        if (!string.IsNullOrEmpty(file))
        {
            File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {stage}{Environment.NewLine}");
        }
    }
}

/// <summary>Scripted answers for dialogs.</summary>
public sealed class FakeDialogs : IDialogService
{
    public Queue<string?> Archives { get; } = new();

    public Queue<string?> Folders { get; } = new();

    public Queue<string?> Prompts { get; } = new();

    public Queue<bool> Confirms { get; } = new();

    public List<string> ConfirmTitles { get; } = [];

    public Task<string?> PickArchiveAsync(string title) => Task.FromResult(Archives.Dequeue());

    public Task<string?> PickFolderAsync(string title) => Task.FromResult(Folders.Dequeue());

    public Task<bool> ConfirmAsync(string title, string message, string confirmText, bool destructive = false)
    {
        ConfirmTitles.Add(title);
        return Task.FromResult(Confirms.Dequeue());
    }

    public Task<string?> PromptAsync(string title, string label, string initialValue = "") => Task.FromResult(Prompts.Dequeue());

    public Queue<int?> Choices { get; } = new();

    public List<string> ChooseMessages { get; } = [];

    /// <summary>What the user does in each settings form (fill in fields); null cancels. With none queued, the form is saved as shown.</summary>
    public Queue<Action<IReadOnlyList<ModIt.Desktop.ViewModels.SettingFieldViewModel>>?> SettingsForms { get; } = new();

    public List<IReadOnlyList<ModIt.Desktop.ViewModels.SettingFieldViewModel>> ShownForms { get; } = [];

    public Task<bool> EditSettingsAsync(string title, string? message, IReadOnlyList<ModIt.Desktop.ViewModels.SettingFieldViewModel> fields)
    {
        ShownForms.Add(fields);
        if (SettingsForms.Count == 0)
        {
            return Task.FromResult(true);
        }

        var fill = SettingsForms.Dequeue();
        fill?.Invoke(fields);
        return Task.FromResult(fill is not null);
    }

    /// <summary>What the user does in each INI file popup.</summary>
    public Queue<Func<ModIt.Desktop.ViewModels.IniEditorViewModel, Task>> IniEdits { get; } = new();

    public Task EditIniAsync(ModIt.Desktop.ViewModels.IniEditorViewModel editor) => IniEdits.Dequeue()(editor);

    public Queue<string?> Files { get; } = new();

    public Queue<string?> SaveTargets { get; } = new();

    public Task<string?> PickFileAsync(string title, string filterName, IReadOnlyList<string> patterns) => Task.FromResult(Files.Dequeue());

    public Task<string?> SaveFileAsync(string title, string suggestedName, string extension) => Task.FromResult(SaveTargets.Dequeue());

    public Task<int?> ChooseAsync(string title, string message, IReadOnlyList<string> options, int selected = 0)
    {
        ChooseCalls.Add((title, options, selected));
        ChooseMessages.Add(message);
        return Task.FromResult(Choices.Dequeue());
    }

    public List<(string Title, IReadOnlyList<string> Options, int Selected)> ChooseCalls { get; } = [];

    public string? CopiedText { get; private set; }

    public Task CopyTextAsync(string text)
    {
        CopiedText = text;
        return Task.CompletedTask;
    }

    /// <summary>What the clipboard holds when the app pastes (null: nothing); reading it is counted.</summary>
    public string? Clipboard { get; set; }

    public int ClipboardReads { get; private set; }

    public Task<string?> PasteTextAsync()
    {
        ClipboardReads++;
        return Task.FromResult(Clipboard);
    }

    /// <summary>Folders shown in File Explorer (none is actually opened in tests).</summary>
    public List<string> OpenedFolders { get; } = [];

    public void OpenFolder(string path) => OpenedFolders.Add(path);

    /// <summary>Programs started (none is actually run in tests).</summary>
    public List<ModIt.Core.ToolCommand> Started { get; } = [];

    public void StartProgram(ModIt.Core.ToolCommand command) => Started.Add(command);

    public List<string> OpenedPages { get; } = [];

    public void OpenWebPage(string url) => OpenedPages.Add(url);

    /// <summary>Information shown with one button (title, message).</summary>
    public List<(string Title, string Message)> InfoShown { get; } = [];

    /// <summary>What's New windows shown (closed straight away).</summary>
    public List<ModIt.Desktop.ViewModels.WhatsNewViewModel> WhatsNewShown { get; } = [];

    public Task ShowWhatsNewAsync(ModIt.Desktop.ViewModels.WhatsNewViewModel whatsNew)
    {
        WhatsNewShown.Add(whatsNew);
        return Task.CompletedTask;
    }

    public Task ShowInfoAsync(string title, string message, string buttonText)
    {
        InfoShown.Add((title, message));
        return Task.CompletedTask;
    }
}

public sealed class FakeTheme : IThemeService
{
    public ThemeChoice Current { get; private set; } = ThemeChoice.Dark;

    public string Skin { get; private set; } = ModIt.UI.Skins.SkinCatalog.DefaultId;

    public void Apply(ThemeChoice theme) => Current = theme;

    public void ApplySkin(string skinId) => Skin = ModIt.UI.Skins.SkinCatalog.Find(skinId).Id;
}

/// <summary>Temp data directory, fake game folder, and archives for UI tests.</summary>
public sealed class DesktopTestEnv : IDisposable
{
    /// <param name="withUploadSource">Also installs the GitHub upload source (from the test output's samples folder) and plugin mod sources.</param>
    /// <param name="gameTypes">Game types to offer without plugins (e.g. a fake one whose setups are grouped).</param>
    public DesktopTestEnv(bool withPlugins = false, bool withUploadSource = false, ModIt.Core.IGameIntegrations? gameTypes = null, ModIt.Core.IModSources? sources = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "modit-tests", "desktop-" + Guid.NewGuid().ToString("N")[..10]);
        GameDir = Path.Combine(Root, "game");
        Directory.CreateDirectory(GameDir);
        Directory.CreateDirectory(Path.Combine(Root, "archives"));
        var home = Path.Combine(Root, "home");
        ModIt.Plugins.Host.PluginGameIntegrations? integrations = null;
        if (withPlugins && OperatingSystem.IsWindows())
        {
            Plugins = new ModIt.Plugins.Host.PluginManager(new ModIt.Plugins.Host.PluginHostOptions
            {
                PluginsRoot = Path.Combine(home, "plugins"),
                DataRoot = Path.Combine(home, "plugin-data"),
                LogsRoot = Path.Combine(home, "logs", "plugins"),
                BundledDirectories = withUploadSource
                    ? [Path.Combine(AppContext.BaseDirectory, "plugins"), Path.Combine(AppContext.BaseDirectory, "samples")]
                    : [Path.Combine(AppContext.BaseDirectory, "plugins")],
                Sandbox = new AppContainerSandbox(),
                Secrets = new ModIt.Platform.InMemorySecretStore(),
            });
            Plugins.InstallBundledAndDiscover();
            integrations = new ModIt.Plugins.Host.PluginGameIntegrations(Plugins);
            integrations.RefreshAsync().GetAwaiter().GetResult();
            if (withUploadSource)
            {
                Sources = new ModIt.Plugins.Host.PluginModSources(Plugins);
                Sources.RefreshAsync().GetAwaiter().GetResult();
            }
        }

        Core = ModItApp.Open(home, PlatformFactory.CreateForCurrentOs(), integrations: (ModIt.Core.IGameIntegrations?)integrations ?? gameTypes,
            services: sources is null ? null : new ModItServices { Sources = sources });
        Services = new AppServices(Core, Dialogs, new FakeTheme(), new NotificationsViewModel(TimeSpan.FromMilliseconds(50)), Plugins, integrations, Sources)
        {
            Sounds = SoundsPlayed,
        };
    }

    /// <summary>The interface sounds that would have played, in order (nothing is heard in tests).</summary>
    public RecordingSounds SoundsPlayed { get; } = new();

    public ModIt.Plugins.Host.PluginManager? Plugins { get; }

    public ModIt.Plugins.Host.PluginModSources? Sources { get; }

    public string Root { get; }

    public string GameDir { get; }

    public ModItApp Core { get; }

    public FakeDialogs Dialogs { get; } = new();

    public AppServices Services { get; }

    public string MakeZip(string name, params (string Path, string Content)[] files)
    {
        var path = Path.Combine(Root, "archives", name + ".zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (rel, content) in files)
        {
            using var s = zip.CreateEntry(rel).Open();
            s.Write(Encoding.UTF8.GetBytes(content));
        }

        return path;
    }

    public void Dispose()
    {
        Plugins?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        SqliteDatabase.ClearAllPools();
        try
        {
            foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(f, FileAttributes.Normal);
            }

            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>Records which interface sounds would play, instead of playing them.</summary>
public sealed class RecordingSounds : IUiSounds
{
    public List<UiSound> Played { get; } = [];

    public void Play(UiSound sound) => Played.Add(sound);
}
