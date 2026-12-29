using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel.Composition;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Equilibrium.Daml.VisualStudio.Core.Outline;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Language.NavigateTo.Interfaces;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.PatternMatching;
using Microsoft.VisualStudio.TextManager.Interop;
using Task = System.Threading.Tasks.Task;

namespace Equilibrium.Daml.VisualStudio.Outline;

/// <summary>Puts Daml symbols into Visual Studio's code search (Ctrl+, and Ctrl+T).</summary>
[Export(typeof(INavigateToItemProviderFactory))]
[method: ImportingConstructor]
internal sealed class DamlNavigateToProviderFactory(DamlSymbolSearch search, IPatternMatcherFactory matchers) : INavigateToItemProviderFactory
{
    public bool TryCreateNavigateToItemProvider(IServiceProvider serviceProvider, out INavigateToItemProvider provider)
    {
        // Always: the option that turns this on may change while Visual Studio keeps the provider.
        provider = new DamlNavigateToProvider(search, matchers);
        return true;
    }
}

/// <summary>One search box's searches; a new one ends the one before.</summary>
internal sealed class DamlNavigateToProvider(DamlSymbolSearch search, IPatternMatcherFactory matchers) : INavigateToItemProvider2
{
    private const string Language = "Daml";
    private static readonly HashSet<string> AllKinds = [.. Enum.GetValues(typeof(DamlSymbolKind)).Cast<DamlSymbolKind>().Select(ItemKind)];

    private readonly object _gate = new();
    private CancellationTokenSource? _current;

    public ISet<string> KindsProvided => new HashSet<string>(AllKinds);

    public bool CanFilter => true;

    /// <summary>What Visual Studio sorts and filters a kind of symbol as.</summary>
    internal static string ItemKind(DamlSymbolKind kind) => kind switch
    {
        DamlSymbolKind.Module => NavigateToItemKind.Module,
        DamlSymbolKind.Interface or DamlSymbolKind.Class => NavigateToItemKind.Interface,
        DamlSymbolKind.Type or DamlSymbolKind.TypeSynonym => NavigateToItemKind.Structure,
        DamlSymbolKind.Constructor => NavigateToItemKind.EnumItem,
        DamlSymbolKind.Field => NavigateToItemKind.Field,
        DamlSymbolKind.Choice or DamlSymbolKind.Method or DamlSymbolKind.Function => NavigateToItemKind.Method,
        _ => NavigateToItemKind.Class,
    };

    public void StartSearch(INavigateToCallback callback, string searchValue) => Start(callback, searchValue, null);

    public void StartSearch(INavigateToCallback callback, string searchValue, INavigateToFilterParameters filter) => Start(callback, searchValue, filter?.Kinds);

    public void StopSearch() => Replace(null);

    public void Dispose() => StopSearch();

    private void Start(INavigateToCallback callback, string text, ISet<string>? kinds)
    {
        var stop = new CancellationTokenSource();
        Replace(stop);
        var token = stop.Token;
        Task.Run(async () =>
        {
            try
            {
                await SearchAsync(callback, text.Trim(), kinds is { Count: > 0 } ? kinds : null, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Its results aren't wanted any more.
            }
            finally
            {
                callback.Done();
            }
        }).FileAndForget("daml/navigateTo/search");
    }

    private async Task SearchAsync(INavigateToCallback callback, string text, ISet<string>? kinds, CancellationToken cancellationToken)
    {
        if (text.Length == 0)
        {
            return;
        }
        var matcher = matchers.CreatePatternMatcher(text, new PatternMatcherCreationOptions(CultureInfo.CurrentCulture, PatternMatcherCreationFlags.IncludeMatchedSpans));
        var currentOnly = callback.Options is INavigateToOptions2 { SearchCurrentDocument: true };
        // One file at a time comes back, so the matcher has one user at a time.
        await search.VisitAsync(currentOnly, (places, done, all) =>
        {
            foreach (var place in places)
            {
                var kind = ItemKind(place.Kind);
                if ((kinds is null || kinds.Contains(kind)) && matcher.TryMatch(place.Name) is { } match)
                {
                    callback.AddItem(new NavigateToItem(place.Name, kind, Language, place.Container + place.FilePath, new Result(place, match), match, DisplayFactory.Instance));
                }
            }
            callback.ReportProgress(done, all);
        }, cancellationToken).ConfigureAwait(false);
    }

    private void Replace(CancellationTokenSource? next)
    {
        CancellationTokenSource? before;
        lock (_gate)
        {
            before = _current;
            _current = next;
        }
        // Not disposed: its search may still ask the token, and it holds nothing native.
        before?.Cancel();
    }

    private sealed record Result(DamlSymbolPlace Place, PatternMatch Match);

    private sealed class DisplayFactory : INavigateToItemDisplayFactory
    {
        public static DisplayFactory Instance { get; } = new();

        public INavigateToItemDisplay CreateItemDisplay(NavigateToItem item) => new Display((Result)item.Tag);
    }

    private sealed class Display(Result result) : INavigateToItemDisplay3
    {
        private readonly DamlSymbolPlace _place = result.Place;

        public Icon? Glyph => null;

        public ImageMoniker GlyphMoniker => DamlStructureView.Icon(_place.Kind);

        public string Name => _place.Name;

        public string AdditionalInformation => _place.Container.Length == 0 ? Path.GetFileName(_place.FilePath) : $"{DamlStructureView.Description(_place.Kind)} in {_place.Container}";

        public string Description => _place.FilePath;

        public ReadOnlyCollection<DescriptionItem> DescriptionItems { get; } = new(
        [
            Item("Kind:", DamlStructureView.Description(result.Place.Kind)),
            Item("File:", result.Place.FilePath),
            Item("Line:", (result.Place.Line + 1).ToString(CultureInfo.CurrentCulture)),
        ]);

        public IReadOnlyList<Span> GetNameMatchRuns(string searchValue) => result.Match.MatchedSpans;

        public IReadOnlyList<Span> GetAdditionalInformationMatchRuns(string searchValue) => [];

        // Daml files open in the text editor, which has a preview tab.
        public int GetProvisionalViewingStatus() => (int)__VSPROVISIONALVIEWINGSTATUS.PVS_Enabled;

        public void PreviewItem()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            NavigateTo();
        }

        public void NavigateTo()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            IVsTextView view;
            try
            {
                VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, _place.FilePath, Guid.Empty, out _, out _, out _, out view);
            }
            catch (Exception ex) when (ex is COMException or IOException or InvalidOperationException or ArgumentException)
            {
                return; // deleted since the search
            }
            // The file may have become shorter since; then the caret stays where it was.
            if (view is not null && ErrorHandler.Succeeded(view.SetCaretPos(_place.Line, _place.Column)))
            {
                view.CenterLines(_place.Line, 1);
            }
        }

        private static DescriptionItem Item(string category, string details) =>
            new(new ReadOnlyCollection<DescriptionRun>([new DescriptionRun(category, bold: true)]), new ReadOnlyCollection<DescriptionRun>([new DescriptionRun(details)]));
    }
}
