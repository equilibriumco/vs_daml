using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Equilibrium.Daml.Build.Core.FileSystem;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

namespace Equilibrium.Daml.VisualStudio.Core.Outline;

/// <summary>A symbol and where it is declared.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Name">Its name.</param>
/// <param name="Container">The module, with the names of the declarations it is in, joined by dots.</param>
/// <param name="FilePath">The file.</param>
/// <param name="Line">The line of the name, from 0.</param>
/// <param name="Column">The column of the name, from 0.</param>
public sealed record DamlSymbolPlace(DamlSymbolKind Kind, string Name, string Container, string FilePath, int Line, int Column);

/// <summary>
/// The symbols of many files. A file is read when it is asked for and its version isn't the one
/// known, so nothing has to watch the files, and nobody pays who doesn't search.
/// </summary>
public sealed class DamlSymbolIndex
{
    private const int Workers = 2;

    private readonly ConcurrentDictionary<string, Entry> _entries = new(DamlPath.Comparer);
    private readonly Func<string, CancellationToken, IReadOnlyList<DamlSymbol>> _symbolsOf;

    /// <summary>An empty index.</summary>
    /// <param name="symbolsOf">Finds the symbols of a text; called on several threads at once.</param>
    public DamlSymbolIndex(Func<string, CancellationToken, IReadOnlyList<DamlSymbol>> symbolsOf) =>
        _symbolsOf = symbolsOf ?? throw new ArgumentNullException(nameof(symbolsOf));

    /// <summary>The number of files known.</summary>
    public int Count => _entries.Count;

    /// <summary>Forgets every file that isn't one of these.</summary>
    public void Keep(IEnumerable<DamlSourceFile> files)
    {
        var paths = new HashSet<string>((files ?? throw new ArgumentNullException(nameof(files))).Select(f => f.Path), DamlPath.Comparer);
        foreach (var path in _entries.Keys.Where(p => !paths.Contains(p)))
        {
            _entries.TryRemove(path, out _);
        }
    }

    /// <summary>Gives the symbols of these files, the ones already known first.</summary>
    /// <param name="files">The files.</param>
    /// <param name="found">Called for each file with its symbols and how many files are done; one call at a time.</param>
    /// <param name="cancellationToken">Stops it; what was read stays known.</param>
    public async Task VisitAsync(IReadOnlyList<DamlSourceFile> files, Action<IReadOnlyList<DamlSymbolPlace>, int> found, CancellationToken cancellationToken)
    {
        if (files is null)
        {
            throw new ArgumentNullException(nameof(files));
        }
        if (found is null)
        {
            throw new ArgumentNullException(nameof(found));
        }
        var queue = new ConcurrentQueue<DamlSourceFile>(files.OrderBy(f => Known(f) is null));
        var gate = new object();
        var done = 0;
        await Task.WhenAll(Enumerable.Range(0, Workers).Select(_ => Task.Run(() =>
        {
            while (queue.TryDequeue(out var file))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var places = Known(file) ?? Read(file, cancellationToken);
                lock (gate)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    found(places, ++done);
                }
            }
        }, cancellationToken))).ConfigureAwait(false);
    }

    private IReadOnlyList<DamlSymbolPlace>? Known(DamlSourceFile file) =>
        _entries.TryGetValue(file.Path, out var entry) && entry.Version.Equals(file.Version) ? entry.Places : null;

    private List<DamlSymbolPlace> Read(DamlSourceFile file, CancellationToken cancellationToken)
    {
        if (file.Read() is not { } text)
        {
            return [];
        }
        var places = new List<DamlSymbolPlace>();
        var symbols = _symbolsOf(text, cancellationToken);
        var starts = LineStarts(text);
        Add(symbols, symbols.FirstOrDefault(s => s.Kind == DamlSymbolKind.Module)?.Name ?? "");
        _entries[file.Path] = new Entry(file.Version, places);
        return places;

        void Add(IReadOnlyList<DamlSymbol> from, string container)
        {
            foreach (var symbol in from)
            {
                // An instance is found by what it is an instance of, which has a name of its own.
                if (symbol.Kind is not (DamlSymbolKind.Instance or DamlSymbolKind.InterfaceInstance))
                {
                    var line = starts.BinarySearch(symbol.NameRange.Start);
                    line = line >= 0 ? line : ~line - 1;
                    places.Add(new DamlSymbolPlace(symbol.Kind, symbol.Name, symbol.Kind == DamlSymbolKind.Module ? "" : container, file.Path, line, symbol.NameRange.Start - starts[line]));
                }
                Add(symbol.Children, container.Length == 0 ? symbol.Name : container + "." + symbol.Name);
            }
        }
    }

    // The line breaks of Visual Studio's editor.
    private static List<int> LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '\n' or '\u0085' or '\u2028' or '\u2029' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')))
            {
                starts.Add(i + 1);
            }
        }
        return starts;
    }

    private sealed record Entry(object Version, IReadOnlyList<DamlSymbolPlace> Places);
}
