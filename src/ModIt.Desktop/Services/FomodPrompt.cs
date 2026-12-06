using Avalonia.Threading;
using ModIt.Core;
using ModIt.Installation.Fomod;

namespace ModIt.Desktop.Services;

/// <summary>
/// Shows a mod's FOMOD installer as a wizard in the main window. Installs run as background jobs: this waits there for the
/// user while the window stays responsive; cancelling the job closes the wizard.
/// </summary>
public sealed class FomodPrompt(DialogHost host) : IFomodPrompt
{
    public bool Choose(FomodSession session, Func<string, string?> imagePath, CancellationToken cancellationToken)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            throw new ModItException("An installer's options can't be asked for while the window is busy. Try again.");
        }

        ViewModels.FomodWizardViewModel? wizard = null;
        using var cancel = cancellationToken.Register(() => Dispatcher.UIThread.Post(() => wizard?.Cancel()));
        return Dispatcher.UIThread.InvokeAsync(() =>
        {
            wizard = new ViewModels.FomodWizardViewModel(session, imagePath);
            return host.ShowFomodAsync(wizard);
        }).GetAwaiter().GetResult();
    }
}
