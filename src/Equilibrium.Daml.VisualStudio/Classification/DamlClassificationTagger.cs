using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Linq;
using Equilibrium.Daml.VisualStudio.Core.Logging;
using Equilibrium.Daml.VisualStudio.Core.Options;
using Equilibrium.Daml.VisualStudio.Core.Syntax;
using Equilibrium.Daml.VisualStudio.Editing;
using Equilibrium.Daml.VisualStudio.Options;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Threading;
using Microsoft.VisualStudio.Utilities;

namespace Equilibrium.Daml.VisualStudio.Classification;

/// <summary>
/// Hands out classification taggers for Daml buffers. Each caller gets its own, which it disposes;
/// they share the buffer's tokens and its syntax tree.
/// </summary>
[Export(typeof(ITaggerProvider))]
[ContentType(DamlContentDefinition.ContentTypeName)]
[TagType(typeof(IClassificationTag))]
internal sealed class DamlClassificationTaggerProvider : ITaggerProvider
{
    private readonly IClassificationTypeRegistryService _registry;
    private readonly SyntaxEngineSetting _engine;
    private readonly IDamlLogger _logger;
    private readonly JoinableTaskContext _joinableTaskContext;

    [ImportingConstructor]
    public DamlClassificationTaggerProvider(IClassificationTypeRegistryService registry, SyntaxEngineSetting engine, IDamlLogger logger, JoinableTaskContext joinableTaskContext)
    {
        _registry = registry;
        _engine = engine;
        _logger = logger;
        _joinableTaskContext = joinableTaskContext;
    }

    public ITagger<T>? CreateTagger<T>(ITextBuffer buffer)
        where T : ITag =>
        typeof(T).IsAssignableFrom(typeof(IClassificationTag))
            ? new DamlClassificationTagger(buffer, _registry, _engine, _logger, _joinableTaskContext.Factory) as ITagger<T>
            : null;
}

/// <summary>
/// Colours a Daml buffer from the tokens every other feature of the buffer shares. After an edit
/// only the lines the token cache lexed again are reported, e.g. every line below a newly opened
/// block comment, but nothing past the point where the lexer state agrees with the old one again.
/// With the tree-sitter engine the syntax tree refines the names, a moment after the text appears
/// or changes; everything else, and all of it while there is no tree, is the lexer's.
/// </summary>
internal sealed class DamlClassificationTagger : ITagger<IClassificationTag>, IDisposable
{
    private readonly object _gate = new();
    private readonly IClassificationTypeRegistryService _registry;
    private readonly Dictionary<string, IClassificationTag> _tags = new(StringComparer.Ordinal);
    private readonly DamlTokenCache _tokens;
    private readonly ITextBuffer _buffer;
    private readonly SyntaxEngineSetting _engine;
    private readonly IDamlLogger _logger;
    private readonly JoinableTaskFactory _joinableTaskFactory;
    private DamlTreeHighlights? _highlights;
    private bool _disposed;

    public DamlClassificationTagger(ITextBuffer buffer, IClassificationTypeRegistryService registry, SyntaxEngineSetting engine, IDamlLogger logger, JoinableTaskFactory joinableTaskFactory)
    {
        _buffer = buffer;
        _registry = registry;
        _engine = engine;
        _logger = logger;
        _joinableTaskFactory = joinableTaskFactory;
        _tokens = DamlTokenCache.For(buffer);
        buffer.Changed += OnBufferChanged;
        engine.Changed += OnEngineChanged;
        FollowEngine();
    }

    public event EventHandler<SnapshotSpanEventArgs>? TagsChanged;

    public IEnumerable<ITagSpan<IClassificationTag>> GetTags(NormalizedSnapshotSpanCollection spans)
    {
        var result = new List<ITagSpan<IClassificationTag>>();
        if (spans.Count == 0)
        {
            return result;
        }

        // An older snapshot than the cache's is lexed on its own, so no paint goes uncoloured.
        var snapshot = spans[0].Snapshot;
        var lines = _tokens.Get(snapshot);
        DamlTreeHighlights? highlights;
        lock (_gate)
        {
            highlights = _highlights;
        }
        var lastLine = -1;
        foreach (var span in spans)
        {
            var first = Math.Max(snapshot.GetLineNumberFromPosition(span.Start), lastLine + 1);
            var last = snapshot.GetLineNumberFromPosition(span.End);
            if (first > last)
            {
                continue;
            }
            var colors = highlights?.ColorsOf(new SnapshotSpan(snapshot.GetLineFromLineNumber(first).Start, snapshot.GetLineFromLineNumber(last).End));
            for (var number = first; number <= last; number++)
            {
                var start = snapshot.GetLineFromLineNumber(number).Start;
                foreach (var classified in colors?.SpansOf(lines[number], start) ?? ClassificationMapper.SpansOf(lines[number]))
                {
                    result.Add(new TagSpan<IClassificationTag>(new SnapshotSpan(snapshot, start + classified.Start, classified.Length), Tag(classified.Classification)));
                }
            }
            lastLine = last;
        }
        return result;
    }

    public void Dispose()
    {
        DamlTreeHighlights? highlights;
        lock (_gate)
        {
            _disposed = true;
            highlights = _highlights;
            _highlights = null;
        }
        _buffer.Changed -= OnBufferChanged;
        _engine.Changed -= OnEngineChanged;
        highlights?.Dispose();
    }

    private void OnEngineChanged(object? sender, EventArgs e)
    {
        FollowEngine();
        var snapshot = _buffer.CurrentSnapshot;
        ColorAgain(new NormalizedSnapshotSpanCollection(new SnapshotSpan(snapshot, 0, snapshot.Length)));
    }

    private void FollowEngine()
    {
        DamlTreeHighlights? stopped = null;
        lock (_gate)
        {
            var wanted = !_disposed && _engine.Current == SyntaxEngine.TreeSitter;
            if (wanted && _highlights is null)
            {
                _highlights = new DamlTreeHighlights(_buffer, _logger, ColorAgain);
            }
            else if (!wanted)
            {
                stopped = _highlights;
                _highlights = null;
            }
        }
        stopped?.Dispose();
    }

    // Called on any thread; the editor expects to hear on its own.
    private void ColorAgain(NormalizedSnapshotSpanCollection spans) =>
        _joinableTaskFactory.RunAsync(async () =>
        {
            await _joinableTaskFactory.SwitchToMainThreadAsync();
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
            }
            var snapshot = _buffer.CurrentSnapshot;
            foreach (var span in new NormalizedSnapshotSpanCollection(spans.Select(s => WholeLines(s.TranslateTo(snapshot, SpanTrackingMode.EdgeInclusive)))))
            {
                TagsChanged?.Invoke(this, new SnapshotSpanEventArgs(span));
            }
        }).FileAndForget("daml/classification/tagsChanged");

    private static SnapshotSpan WholeLines(SnapshotSpan span) =>
        new(span.Start.GetContainingLine().Start, span.End.GetContainingLine().EndIncludingLineBreak);

    private void OnBufferChanged(object sender, TextContentChangedEventArgs e)
    {
        // Brings the cache to this snapshot now, on the editor's thread, so the paint that follows
        // finds it there; another feature may have got there first, in which case this is free.
        _tokens.Get(e.After);
        var changed = _tokens.Relexed(e.Before, e.After) ?? new LineRange(0, e.After.LineCount - 1);
        if (!changed.IsEmpty)
        {
            var start = e.After.GetLineFromLineNumber(changed.FirstLine).Start;
            var end = e.After.GetLineFromLineNumber(changed.LastLine).EndIncludingLineBreak;
            TagsChanged?.Invoke(this, new SnapshotSpanEventArgs(new SnapshotSpan(start, end)));
        }
    }

    private IClassificationTag Tag(string classification)
    {
        lock (_gate)
        {
            if (!_tags.TryGetValue(classification, out var tag))
            {
                tag = new ClassificationTag(_registry.GetClassificationType(classification));
                _tags[classification] = tag;
            }
            return tag;
        }
    }
}
