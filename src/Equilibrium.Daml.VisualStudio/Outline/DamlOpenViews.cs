using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Linq;
using Equilibrium.Daml.VisualStudio.Core;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;

namespace Equilibrium.Daml.VisualStudio.Outline;

/// <summary>
/// The Daml editor used last. It stays the current one while the focus is in a tool window or in
/// another language's file; when it closes, the one before it takes its place. Used on the UI thread.
/// </summary>
[Export]
[Export(typeof(IWpfTextViewCreationListener))]
[ContentType(DamlContentDefinition.ContentTypeName)]
[TextViewRole(PredefinedTextViewRoles.PrimaryDocument)]
[PartCreationPolicy(CreationPolicy.Shared)]
internal sealed class DamlOpenViews : IWpfTextViewCreationListener
{
    // The current one is the last.
    private readonly List<IWpfTextView> _views = [];

    /// <summary>Raised when <see cref="Current"/> is another one.</summary>
    public event EventHandler? CurrentChanged;

    public IWpfTextView? Current => _views.LastOrDefault();

    /// <summary>All of them.</summary>
    public IReadOnlyList<IWpfTextView> All => _views;

    public void TextViewCreated(IWpfTextView textView)
    {
        textView.GotAggregateFocus += OnFocus;
        textView.Closed += OnClosed;
        Change(() => _views.Add(textView));
    }

    private void OnFocus(object sender, EventArgs e) => Change(() =>
    {
        _views.Remove((IWpfTextView)sender);
        _views.Add((IWpfTextView)sender);
    });

    private void OnClosed(object sender, EventArgs e)
    {
        var view = (IWpfTextView)sender;
        view.GotAggregateFocus -= OnFocus;
        view.Closed -= OnClosed;
        Change(() => _views.Remove(view));
    }

    private void Change(Action change)
    {
        var before = Current;
        change();
        if (Current != before)
        {
            CurrentChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
