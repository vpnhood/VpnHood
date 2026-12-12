using VpnHood.AppHosting.Desktop.Abstractions;

namespace VpnHood.AppUi.Test.Providers;

// The desktop's shell as a test sees it: the links the UI hands over, in order, each opened at once
internal sealed class LinkRecordingShell : IDesktopShell
{
    private readonly List<Uri> _openedLinks = [];

    public IReadOnlyList<Uri> OpenedLinks => _openedLinks.ToArray();

    public Task<bool> OpenLink(Uri url, CancellationToken cancellationToken)
    {
        _openedLinks.Add(url);
        return Task.FromResult(true);
    }

    public void CopyText(string text)
    {
    }

    public void ShowConnectionBadge(DesktopConnectionBadge? badge)
    {
    }
}
