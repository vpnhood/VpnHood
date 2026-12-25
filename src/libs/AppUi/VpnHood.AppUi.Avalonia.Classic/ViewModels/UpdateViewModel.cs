using System.ComponentModel;
using System.Runtime.CompilerServices;
using VpnHood.AppLogic.Api.Updaters;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Common;

namespace VpnHood.AppUi.Avalonia.Classic.ViewModels;

// A newer version of the app and the way to it, as the line at the top of the home (UpdateBar) and its details (UpdateDialog)
// tell it. The app updates itself, or, where it cannot, the update is a link: to the store, else to the installation page.
public sealed class UpdateViewModel : INotifyPropertyChanged
{
    // how long the browser's page of a TV says that Android asks on the TV's screen, after its Install: a person who is
    // there is quick to answer, and one the person turned down there is not waited on for good
    private static readonly TimeSpan RemoteInstallHintLife = TimeSpan.FromSeconds(30);
    private DateTime _remoteInstallUntil;
    private AppUpdaterStatus? _status;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsShown { get; private set => Set(ref field, value); }

    // null where the update is a link. Told before the rest changes, so a view can pass the focus on from a button that goes
    public AppUpdateStage? Stage { get; private set => Set(ref field, value); }

    // this version stops working soon, so the line cannot be closed; its details still have Later
    public bool IsDeprecated { get; private set => Set(ref field, value); }

    public string Glyph { get; private set => Set(ref field, value); } = Mdi.Update;
    public string Title { get; private set => Set(ref field, value); } = "";
    public string CurrentVersion { get; private set => Set(ref field, value); } = "";
    public string NewVersion { get; private set => Set(ref field, value); } = "";

    // what to know before the action, or why the last one failed
    public string? Message { get; private set => Set(ref field, value); }
    public string? DeprecatedMessage { get; private set => Set(ref field, value); }

    // the way forward: in a word, on the line, and in full, in the details
    public bool HasAction { get; private set => Set(ref field, value); }
    public string ActionText { get; private set => Set(ref field, value); } = "";
    public string FullActionText { get; private set => Set(ref field, value); } = "";
    public bool HasStoreLink { get; private set => Set(ref field, value); }

    // an install that has something to say first: the VPN disconnects, or Android asks for a permission
    public bool IsActionExplained => Stage == AppUpdateStage.Downloaded && Message != null;

    public bool IsDownloading { get; private set => Set(ref field, value); }
    public bool IsSizeUnknown { get; private set => Set(ref field, value); }
    public int DownloadPercent { get; private set => Set(ref field, value); }

    // Read every second with the state, the words too, as the language may have changed
    public void Refresh(AppUpdaterStatus? status, bool isPrompted)
    {
        _status = status;
        if (!isPrompted || status?.PublishInfo is not { } publishInfo) {
            IsShown = false;
            return;
        }

        var strings = Strings.Current;
        var update = status.UpdateState;
        Stage = update?.Stage;

        IsDeprecated = status.VersionStatus == VersionStatus.Deprecated;
        Glyph = IsDeprecated ? Mdi.AlertCircle : Mdi.Update;
        CurrentVersion = VhApp.Descriptor.Version.ToString(3);
        NewVersion = publishInfo.Version.ToString(3);

        IsDownloading = Stage == AppUpdateStage.Downloading;
        IsSizeUnknown = update?.TotalBytes is null;
        DownloadPercent = update?.TotalBytes > 0 ? (int)(update.DownloadedBytes * 100 / update.TotalBytes.Value) : 0;

        // a browser driving a TV: Android asks on the TV's screen, which nothing here would tell
        var isAskedOnTv = Stage is AppUpdateStage.Downloaded or AppUpdateStage.Installing && DateTime.UtcNow < _remoteInstallUntil;
        Title = Stage switch {
            AppUpdateStage.Downloading => IsSizeUnknown ? strings.Updating : strings.UpdateDownloading(DownloadPercent),
            _ when isAskedOnTv => strings.ContinueOnTvTitle,
            AppUpdateStage.Downloaded => strings.UpdateReady,
            AppUpdateStage.Installing => strings.UpdateInstalling,
            AppUpdateStage.Failed => strings.UpdateFailedTitle,
            _ => IsDeprecated ? strings.VersionTooOld : strings.UpdateAvailable
        };

        DeprecatedMessage = IsDeprecated ? strings.VersionIsDeprecated(VhApp.Descriptor.AppName) : null;
        Message = Stage switch {
            AppUpdateStage.Failed => strings.UpdateFailed(update?.ErrorMessage ?? ""),
            _ when isAskedOnTv => null,
            // before Install opens Android's page for it, where a TV lists every app that asked
            AppUpdateStage.Downloaded when update?.IsInstallPermissionNeeded == true => strings.UpdateAllowInstalls(VhApp.Descriptor.AppName),
            AppUpdateStage.Available or AppUpdateStage.Downloading or AppUpdateStage.Downloaded when VhApp.IsConnected() => strings.UpdateVpnDisconnects,
            _ => null
        };

        HasStoreLink = Stage == null && publishInfo.GooglePlayUrl != null;
        HasAction = Stage is null or AppUpdateStage.Available or AppUpdateStage.Failed or AppUpdateStage.Downloaded;
        ActionText = Stage == AppUpdateStage.Downloaded ? strings.Install : strings.Update;
        FullActionText = Stage switch {
            null => HasStoreLink ? strings.UpdateFromGooglePlay : strings.UpdateFromDirectLink,
            AppUpdateStage.Downloaded => strings.Install,
            _ => strings.UpdateNow
        };

        IsShown = true;
    }

    public void Hide()
    {
        IsShown = false;
    }

    // Download, then Install, which closes the app and the VPN with it; or the link
    public async Task Act(MainView host, CancellationToken cancellationToken)
    {
        switch (Stage) {
            case null when _status?.PublishInfo?.GooglePlayUrl is { } storeUrl:
                await host.OpenLink(storeUrl, Strings.Current.UpdateFromGooglePlay, cancellationToken);
                break;

            case null:
                await OpenInstallationPage(host, cancellationToken);
                break;

            case AppUpdateStage.Downloaded:
                await VhApp.Api.App.CompleteUpdate(cancellationToken);
                if (VhApp.IsTvRemote)
                    _remoteInstallUntil = DateTime.UtcNow + RemoteInstallHintLife;
                break;

            case AppUpdateStage.Available or AppUpdateStage.Failed:
                await VhApp.Api.App.StartUpdate(cancellationToken);
                break;
        }
    }

    public async Task OpenInstallationPage(MainView host, CancellationToken cancellationToken)
    {
        if (_status?.PublishInfo?.InstallationPageUrl is { } url)
            await host.OpenLink(url, Strings.Current.UpdateFromDirectLink, cancellationToken);
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
