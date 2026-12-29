using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Equilibrium.Daml.Build.Core.FileSystem;
using Equilibrium.Daml.VisualStudio.Core.Logging;
using Equilibrium.Daml.VisualStudio.Core.Options;
using Equilibrium.Daml.VisualStudio.Core.Outline;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Equilibrium.Daml.VisualStudio.Editing;
using Equilibrium.Daml.VisualStudio.LanguageClient;
using Equilibrium.Daml.VisualStudio.Options;
using Equilibrium.Daml.VisualStudio.TreeSitter;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Threading;
using Task = System.Threading.Tasks.Task;

namespace Equilibrium.Daml.VisualStudio.Outline;

/// <summary>
/// The Daml symbols of the open solution or folder, for Visual Studio's search. Files are read
/// when somebody searches; open ones as they are in the editor, saved or not.
/// </summary>
[Export]
[PartCreationPolicy(CreationPolicy.Shared)]
internal sealed class DamlSymbolSearch
{
    private static readonly SyntaxTreeLimits Limits = new();

    private readonly DamlOpenViews _views;
    private readonly SyntaxEngineSetting _engine;
    private readonly IDamlLogger _logger;
    private readonly JoinableTaskFactory _joinableTaskFactory;
    private readonly SolutionDamlProjects _projects;
    private readonly DamlSourceFiles _sources = new(TimeProvider.System);
    private readonly DamlSymbolIndex _index = new(SymbolsOf);
    private int _failed;

    [ImportingConstructor]
    public DamlSymbolSearch(DamlOpenViews views, SyntaxEngineSetting engine, IDamlLogger logger, JoinableTaskContext joinableTaskContext)
    {
        _views = views;
        _engine = engine;
        _logger = logger;
        _joinableTaskFactory = joinableTaskContext.Factory;
        // It would log the projects on every search.
        _projects = new SolutionDamlProjects(_joinableTaskFactory, NullDamlLogger.Instance);
    }

    /// <summary>
    /// Gives the symbols file by file, with the number of files done and of all files; nothing while
    /// the lexer is the engine.
    /// </summary>
    public async Task VisitAsync(bool currentDocumentOnly, Action<IReadOnlyList<DamlSymbolPlace>, int, int> found, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _failed) != 0 || await _engine.GetAsync().ConfigureAwait(false) != SyntaxEngine.TreeSitter)
        {
            return;
        }
        var (roots, open, current) = await StateAsync(cancellationToken);
        await TaskScheduler.Default;
        try
        {
            IReadOnlyList<DamlSourceFile> files;
            if (currentDocumentOnly)
            {
                files = [.. open.Where(f => DamlPath.Comparer.Equals(f.Path, current))];
            }
            else
            {
                var edited = open.ToDictionary(f => f.Path, DamlPath.Comparer);
                files = [.. _sources.In(roots, cancellationToken).Where(f => !edited.ContainsKey(f.Path)), .. open.Where(f => roots.Count == 0 || roots.Any(r => DamlPath.IsSameOrUnder(f.Path, r)))];
                _index.Keep(files);
            }
            await _index.VisitAsync(files, (places, done) => found(places, done, files.Count), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is GrammarLoadException or DamlQueryException)
        {
            if (Interlocked.Exchange(ref _failed, 1) == 0)
            {
                _logger.Log(DamlLogCategory.Extension, DamlLogLevel.Error, "Search finds no Daml symbols. " + e.Message, e);
            }
        }
    }

    // The folders to look in, the files open in editors, and the one used last.
    private async Task<(IReadOnlyCollection<string> Roots, IReadOnlyList<DamlSourceFile> Open, string? Current)> StateAsync(CancellationToken cancellationToken)
    {
        await _joinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        var roots = new List<string>();
        if (await AsyncServiceProvider.GlobalProvider.GetServiceAsync(typeof(SVsSolution)) is IVsSolution solution
            && ErrorHandler.Succeeded(solution.GetSolutionInfo(out var directory, out _, out _))
            && !string.IsNullOrEmpty(directory))
        {
            roots.Add(directory);
        }
        // A solution's projects may be anywhere.
        roots.AddRange((await _projects.ManifestsAsync()).Select(m => Path.GetDirectoryName(m)!));
        await _joinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        var open = _views.All.Select(v => File(v.TextDataModel.DocumentBuffer)).OfType<DamlSourceFile>().GroupBy(f => f.Path, DamlPath.Comparer).Select(g => g.Last()).ToList();
        return (roots, open, _views.Current is { } view ? File(view.TextDataModel.DocumentBuffer)?.Path : null);
    }

    private static DamlSourceFile? File(ITextBuffer buffer)
    {
        if (!buffer.Properties.TryGetProperty(typeof(ITextDocument), out ITextDocument document) || string.IsNullOrEmpty(document.FilePath))
        {
            return null;
        }
        var snapshot = buffer.CurrentSnapshot;
        // Versions count from zero in each buffer; the file may be closed and opened again.
        var id = buffer.Properties.GetOrCreateSingletonProperty(typeof(DamlSymbolSearch), () => new object());
        return new DamlSourceFile(document.FilePath, (id, snapshot.Version.VersionNumber), () => snapshot.Length <= Limits.MaxLength ? snapshot.GetText() : null);
    }

    private static IReadOnlyList<DamlSymbol> SymbolsOf(string text, CancellationToken cancellationToken)
    {
        if (text.Length > Limits.MaxLength)
        {
            return [];
        }
        var source = new StringTextSource(text);
        using var parser = new DamlParser(DamlSyntaxTrees.Grammar.Value);
        using var tree = parser.Parse(source, null, Limits.IdleBudget, cancellationToken);
        return tree is null ? [] : DamlSymbols.Build(DamlOutlineReader.Query.Value.Matches(tree, source, new TextRange(0, text.Length), cancellationToken), r => text.Substring(r.Start, r.Length));
    }
}
