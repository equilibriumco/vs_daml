using System;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using Equilibrium.Daml.VisualStudio.Core.Logging;
using Equilibrium.Daml.VisualStudio.Options;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text.Outlining;

namespace Equilibrium.Daml.VisualStudio.Outline;

/// <summary>"Daml Structure": what the current Daml file declares, with Visual Studio's own search box as the filter.</summary>
[Guid(PackageGuids.StructureWindowString)]
public sealed class DamlStructureToolWindow : ToolWindowPane
{
    // Visual Studio frames the pane's content when it creates the window; the view comes later.
    private readonly ContentControl _host = new();
    private DamlStructureView? _view;

    /// <summary>Created by Visual Studio through the package.</summary>
    public DamlStructureToolWindow()
        : base(null)
    {
        Caption = "Daml Structure";
        BitmapImageMoniker = KnownMonikers.DocumentOutline;
        Content = _host;
    }

    /// <inheritdoc />
    public override bool SearchEnabled => true;

    /// <inheritdoc />
    public override void OnToolWindowCreated()
    {
        base.OnToolWindowCreated();
        ThreadHelper.ThrowIfNotOnUIThread();
        if (ServiceProvider.GlobalProvider.GetService(typeof(SComponentModel)) is IComponentModel components)
        {
            _view = new DamlStructureView(
                components.GetService<DamlOpenViews>(),
                components.GetService<IDamlLogger>(),
                components.GetService<SyntaxEngineSetting>(),
                components.GetService<IOutliningManagerService>(),
                ThreadHelper.JoinableTaskFactory);
            _host.Content = _view;
        }
    }

    /// <inheritdoc />
    public override IVsSearchTask? CreateSearch(uint dwCookie, IVsSearchQuery pSearchQuery, IVsSearchCallback pSearchCallback) =>
        pSearchQuery is null || pSearchCallback is null ? null : new FilterTask(dwCookie, pSearchQuery, pSearchCallback, Filter);

    /// <inheritdoc />
    public override void ClearSearch()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Filter("");
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _view?.Dispose();
        }
        base.Dispose(disposing);
    }

    private void Filter(string text) => _view?.Filter(text);

    // Visual Studio runs a search on a background thread; this one is quick and belongs to the UI.
    private sealed class FilterTask(uint cookie, IVsSearchQuery query, IVsSearchCallback callback, Action<string> filter) : VsSearchTask(cookie, query, callback)
    {
        protected override void OnStartSearch()
        {
            ThreadHelper.JoinableTaskFactory.Run(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (TaskStatus != VSConstants.VsSearchTaskStatus.Stopped)
                {
                    filter(SearchQuery.SearchString);
                }
            });
            base.OnStartSearch();
        }
    }
}
