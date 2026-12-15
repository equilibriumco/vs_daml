using System;
using System.ComponentModel.Composition;
using System.Threading;
using System.Threading.Tasks;
using Equilibrium.Daml.VisualStudio.Core.Bindings;
using Equilibrium.Daml.VisualStudio.Core.Concurrency;
using Equilibrium.Daml.VisualStudio.Core.ScriptResults;
using Equilibrium.Daml.VisualStudio.Roslyn.Bindings;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Threading;
using Microsoft.VisualStudio.Utilities;

namespace Equilibrium.Daml.VisualStudio.Bindings;

/// <summary>Follows the caret of every C# editor, for the Daml commands that depend on it.</summary>
[Export(typeof(IWpfTextViewCreationListener))]
[ContentType("CSharp")]
[TextViewRole(PredefinedTextViewRoles.Document)]
internal sealed class DamlCaretBindingsListener : IWpfTextViewCreationListener
{
    private readonly DamlBindingService _service;
    private readonly JoinableTaskContext _joinableTaskContext;

    [ImportingConstructor]
    public DamlCaretBindingsListener(DamlBindingService service, JoinableTaskContext joinableTaskContext)
    {
        _service = service;
        _joinableTaskContext = joinableTaskContext;
    }

    public void TextViewCreated(IWpfTextView textView) =>
        textView.Properties.GetOrCreateSingletonProperty(() => new DamlCaretBindings(textView, _service, _joinableTaskContext.Factory));
}

/// <summary>
/// Whether the name at a C# editor's caret stands for Daml, looked up a moment after the caret
/// stops moving, so a context menu can tell at once whether to offer going there. A menu opened
/// before that, as by a right-click on the name, goes by whether generated code declares the
/// name at all. It is looked up again when the bindings index changes, since a lookup before
/// the index was read finds nothing.
/// The answer always belongs to a caret position, and only the latest lookup's counts; the command
/// itself looks again before it goes.
/// </summary>
internal sealed class DamlCaretBindings : IDisposable
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(250);

    private readonly ITextView _view;
    private readonly DamlBindingService _service;
    private readonly JoinableTaskFactory _joinableTaskFactory;
    private readonly Debouncer _debouncer = new(Quiet, TimeProvider.System);
    private readonly LatestResult<Answer> _answers = new();

    public DamlCaretBindings(ITextView view, DamlBindingService service, JoinableTaskFactory joinableTaskFactory)
    {
        _view = view;
        _service = service;
        _joinableTaskFactory = joinableTaskFactory;
        _view.Caret.PositionChanged += OnCaretMoved;
        _view.Closed += OnClosed;
        _service.IndexChanged += OnIndexChanged;
        LookAt(_view.Caret.Position.BufferPosition);
    }

    /// <summary>The caret tracking of <paramref name="view"/>, if it is a C# editor.</summary>
    public static DamlCaretBindings? Of(ITextView view) =>
        view.Properties.TryGetProperty(typeof(DamlCaretBindings), out DamlCaretBindings bindings) ? bindings : null;

    /// <summary>Whether the name at the caret, as it is now, was found to stand for Daml.</summary>
    public bool AtCaret
    {
        get
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var caret = _view.Caret.Position.BufferPosition;
            if (_answers.Current is { } answer && answer.Snapshot == caret.Snapshot)
            {
                if (answer.Found is { } found && found.Span.Start <= caret.Position && caret.Position <= found.Span.End)
                {
                    return true;
                }
                if (answer.Position == caret.Position)
                {
                    return false;
                }
            }
            // Not looked up yet: the caret has only just landed, as under a right-click, which
            // opens the menu at once. Until the answer is in, a name that generated code declares
            // counts; the command looks properly before it goes anywhere.
            return MayStandForDaml(caret);
        }
    }

    private bool MayStandForDaml(SnapshotPoint caret)
    {
        var line = caret.GetContainingLine();
        return DeclarationNames.IdentifierAt(line.GetText(), caret.Position - line.Start.Position) is { } name
            && Workspace.TryGetWorkspace(caret.Snapshot.TextBuffer.AsTextContainer(), out var workspace)
            && _service.IndexOf(workspace) is { } index
            && index.HasDeclarationNamed(name);
    }

    private void OnCaretMoved(object sender, CaretPositionChangedEventArgs e) => LookAt(e.NewPosition.BufferPosition);

    // Raised on any thread; the caret is read on the UI thread.
    private void OnIndexChanged(object? sender, EventArgs e) =>
        _joinableTaskFactory.RunAsync(async () =>
        {
            await _joinableTaskFactory.SwitchToMainThreadAsync();
            if (!_view.IsClosed)
            {
                LookAt(_view.Caret.Position.BufferPosition);
            }
        }).FileAndForget("daml/bindings/caretIndexChanged");

    /// <summary>Stops following the caret.</summary>
    public void Dispose()
    {
        _view.Caret.PositionChanged -= OnCaretMoved;
        _view.Closed -= OnClosed;
        _service.IndexChanged -= OnIndexChanged;
        _debouncer.Dispose();
        _answers.Dispose();
    }

    private void OnClosed(object sender, EventArgs e) => Dispose();

    private void LookAt(SnapshotPoint point)
    {
        // A newer lookup makes every one still under way stale, however late it finishes.
        _answers.Invalidate();
        _joinableTaskFactory.RunAsync(async () =>
        {
            if (!await _debouncer.WaitAsync())
            {
                return;
            }
            var generation = _answers.Generation;
            await TaskScheduler.Default;
            var document = point.Snapshot.GetOpenDocumentInCurrentContextWithChanges();
            var found = document is null ? null : await _service.FindAsync(document, point.Position, CancellationToken.None);
            _answers.TryPublish(generation, new Answer(point.Snapshot, point.Position, found?.Found));
        }).FileAndForget("daml/bindings/caret");
    }

    private sealed record Answer(ITextSnapshot Snapshot, int Position, BindingsAtPosition? Found);
}
