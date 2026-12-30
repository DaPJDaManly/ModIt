using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using ModIt.Core;
using ModIt.Desktop.Services;
using ModIt.Desktop.ViewModels;
using ModIt.Desktop.Views;
using ModIt.Installation;
using ModIt.Platform;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;

namespace ModIt.Desktop;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var home = Program.HomeOverride ?? KnownFolders.DefaultModItHome();

            // Plugins: bundled ones ship in <app>/plugins and are installed into the data folder, where each runs
            // in its own AppContainer sandbox. Without a sandbox (non-Windows), plugins only run in developer mode.
            var plugins = new PluginManager(new PluginHostOptions
            {
                PluginsRoot = Path.Combine(home, "plugins"),
                DataRoot = Path.Combine(home, "plugin-data"),
                LogsRoot = Path.Combine(home, "logs", "plugins"),
                BundledDirectories = [Path.Combine(AppContext.BaseDirectory, "plugins")],
                Sandbox = OperatingSystem.IsWindows() ? new AppContainerSandbox() : null,
                AllowUnsandboxed = Program.DeveloperMode,
                Secrets = OperatingSystem.IsWindows() ? new WindowsCredentialStore() : new InMemorySecretStore(),
                FileSigner = OperatingSystem.IsWindows() ? AuthenticodeSigner.SignerOf : null,
                HostVersion = ModItApp.AppVersion,
            });
            plugins.InstallBundledAndDiscover();
            var integrations = new PluginGameIntegrations(plugins);
            var sources = new PluginModSources(plugins);

            var platformServices = OperatingSystem.IsWindows()
                ? new ModItServices { Sources = sources, Stores = new WindowsGameStores(), Launcher = new WindowsUriLauncher() }
                : new ModItServices { Sources = sources };
            var core = ModItApp.Open(home, PlatformFactory.CreateForCurrentOs(), new EnvironmentCrashInjector(), integrations, platformServices);
            var theme = new SkinThemeService(this, core.Paths.Home);
            theme.Restore(); // the skin and Theme chosen last time, before anything is shown
            var window = new MainWindow();
            var dialogHost = new DialogHost();
            core.FomodPrompt = new FomodPrompt(dialogHost); // mods with an installer ask their options in a wizard
            var services = new AppServices(core, new AvaloniaDialogService(window, dialogHost), theme,
                plugins: plugins, gameIntegrations: integrations, modSources: sources)
            {
                Sounds = new UiSoundPlayer(core.Paths.Home), // the Neon Awakening interface sounds (Settings → Appearance)
                LinkHandlers = OperatingSystem.IsWindows() && Environment.ProcessPath is { } exe && Path.GetFileNameWithoutExtension(exe).Equals("ModIt", StringComparison.OrdinalIgnoreCase)
                    ? new WindowsLinkHandlers(exe, Program.HomeOverride)
                    : null, // only the real ModIt.exe can be registered (not dotnet.exe during development)
            };

            // Download links a site opens while ModIt runs (sent by the copy Windows starts for them) or that started it.
            var linkPipe = new LinkPipe(home);
            void OpenLink(string link) => Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
            {
                if (window.WindowState == WindowState.Minimized)
                {
                    window.WindowState = WindowState.Normal;
                }

                window.Activate();
                await services.Links.OpenAsync(link);
            });
            var vm = new MainWindowViewModel(services, dialogHost);
            window.DataContext = vm;
            desktop.MainWindow = window;
            window.Opened += async (_, _) =>
            {
                // The startup identity: it starts Neon Awakening on its first frame (Settings → Appearance turns the
                // sound off; Windows' "Animation effects" off means the calm version), and hands over once ModIt is ready.
                window.Splash.Start(() => StartupSound.PlayIfOn(core.Paths.Home), ModIt.Platform.Windows.WindowsMotion.AnimationsOff());
                try
                {
                    await vm.CheckRecoveryAsync();
                    await Task.Run(services.RefreshGameTypesAsync);

                    // Once per data folder: the Games layout (documentation/DIRECTORY_ARCHITECTURE.md). It needs the game
                    // types loaded, and comes before the pages read any folder. What it can't finish now, it finishes next time.
                    if (core.NeedsDirectoryUpgrade)
                    {
                        window.Splash.Hold("Moving your games and modlists into ModIt's Games folder…");
                    }

                    var layout = await Task.Run(() => core.UpgradeDirectories());
                    window.Splash.Hold(null);
                    if (!layout.Complete)
                    {
                        services.Notifications.Show(NotificationLevel.Warning, "Some folders couldn't move to ModIt's Games folder yet",
                            string.Join(" ", layout.Problems.Take(3)) + " ModIt keeps using them where they are and tries again next time.");
                    }
                    if (vm.CurrentPage is not null)
                    {
                        await vm.CurrentPage.LoadAsync();
                    }
                }
                finally
                {
                    window.Splash.MarkReady(); // even after an error: ModIt shows, never stays behind the identity
                }

                await window.Splash.Finished; // What's New and offers come after the identity, not under it

                await WhatsNew.ShowIfNewAsync(services.Dialogs, core.Paths.Home, WhatsNew.BuiltIn(), ModItApp.AppVersion,
                    opened: () => services.Sounds.Play(UiSound.WhatsNew)); // once after each update

                // A newer ModIt: offered once it has started (Settings → About can turn this off).
                _ = AppUpdates.OfferAsync(services, askedByUser: false);

                // Shared modlists the user follows: offer each newer version now, then every 30 minutes while ModIt runs.
                _ = UpdatePrompts.OfferModlistUpdatesAsync(services);
                var updateTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
                updateTimer.Tick += async (_, _) => await UpdatePrompts.OfferModlistUpdatesAsync(services, fresh: true);
                updateTimer.Start();

                linkPipe.Start(OpenLink);
                if (Program.PendingLink is { } pending)
                {
                    Program.PendingLink = null;
                    OpenLink(pending);
                }
            };
            desktop.ShutdownRequested += (_, _) =>
            {
                linkPipe.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
                plugins.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(10));
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed class AvaloniaDialogService(Window owner, DialogHost host) : IDialogService
{
    public async Task CopyTextAsync(string text)
    {
        if (owner.Clipboard is { } clipboard)
        {
            await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text);
        }
    }

    public Task ShowInfoAsync(string title, string message, string buttonText) =>
        host.ShowAsync(new DialogViewModel { Title = title, Message = message, ConfirmText = buttonText, InfoOnly = true });

    public Task ShowWhatsNewAsync(ModIt.Desktop.ViewModels.WhatsNewViewModel whatsNew) => host.ShowWhatsNewAsync(whatsNew);

    public Task EditIniAsync(ModIt.Desktop.ViewModels.IniEditorViewModel editor) => host.EditIniAsync(editor);

    public void StartProgram(ModIt.Core.ToolCommand command)
    {
        var start = new System.Diagnostics.ProcessStartInfo(command.ExePath) { WorkingDirectory = command.WorkingDirectory, UseShellExecute = false };
        foreach (var arg in command.Arguments)
        {
            start.ArgumentList.Add(arg);
        }

        System.Diagnostics.Process.Start(start)?.Dispose();
    }

    public void OpenWebPage(string url)
    {
        if (url.StartsWith("https://", StringComparison.Ordinal))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
    }

    public void OpenFolder(string path)
    {
        if (OperatingSystem.IsWindows() && Directory.Exists(path))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = false });
        }
    }

    public async Task<string?> PasteTextAsync() =>
        owner.Clipboard is { } clipboard ? await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(clipboard) : null;

    public async Task<string?> PickArchiveAsync(string title)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new Avalonia.Platform.Storage.FilePickerFileType("Mod archives") { Patterns = ["*.zip", "*.7z", "*.rar", "*.tar", "*.tar.gz", "*.tgz"] },
                new Avalonia.Platform.Storage.FilePickerFileType("All files") { Patterns = ["*"] },
            ],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText, bool destructive = false) =>
        await host.ShowAsync(new DialogViewModel { Title = title, Message = message, ConfirmText = confirmText, Destructive = destructive }) is not null;

    public Task<string?> PromptAsync(string title, string label, string initialValue = "") =>
        host.ShowAsync(new DialogViewModel { Title = title, InputLabel = label, ConfirmText = "OK", Input = initialValue });

    public async Task<string?> PickFileAsync(string title, string filterName, IReadOnlyList<string> patterns)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(filterName) { Patterns = patterns.ToList() }, new FilePickerFileType("All files") { Patterns = ["*"] }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> SaveFileAsync(string title, string suggestedName, string extension)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension.TrimStart('.'),
            FileTypeChoices = [new FilePickerFileType("ModIt modlist") { Patterns = ["*" + extension] }],
        });
        return file?.TryGetLocalPath();
    }

    public async Task<int?> ChooseAsync(string title, string message, IReadOnlyList<string> options, int selected = 0)
    {
        var result = await host.ShowAsync(new DialogViewModel { Title = title, Message = message, ConfirmText = "Continue", Options = options, SelectedOption = Math.Clamp(selected, 0, Math.Max(0, options.Count - 1)) });
        return int.TryParse(result, out var index) ? index : null;
    }

    public async Task<bool> EditSettingsAsync(string title, string? message, IReadOnlyList<ViewModels.SettingFieldViewModel> fields) =>
        await host.ShowAsync(new DialogViewModel { Title = title, Message = message, ConfirmText = "Save", Fields = fields }) is not null;
}
