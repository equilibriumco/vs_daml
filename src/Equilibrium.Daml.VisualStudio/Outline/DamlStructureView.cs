using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Equilibrium.Daml.VisualStudio.Core.Logging;
using Equilibrium.Daml.VisualStudio.Core.Outline;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Equilibrium.Daml.VisualStudio.Options;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Outlining;
using Microsoft.VisualStudio.Threading;

namespace Equilibrium.Daml.VisualStudio.Outline;

/// <summary>
/// The content of the Daml Structure window: the symbols of the current Daml editor. The row of
/// the caret is selected; double-click or Enter goes to a row's name. Works only while it can be seen.
/// </summary>
internal sealed class DamlStructureView : Border, IDisposable
{
    internal const string NoFile = "Open a Daml file to see its structure.";
    internal const string NeedsEngine = "The structure comes from the TreeSitter syntax engine. Turn it on under Tools > Options > EQ Daml Tools > General.";
    internal const string Suspended = "The TreeSitter syntax engine is off after repeated errors; the Output window has them. To try again, set the syntax engine to Lexer in the options and back.";
    internal const string NoStructure = "There is no structure yet. Very large files have none.";

    private readonly DamlOpenViews _views;
    private readonly IDamlLogger _logger;
    private readonly SyntaxEngineSetting _engine;
    private readonly IOutliningManagerService _outlining;
    private readonly JoinableTaskFactory _joinableTaskFactory;
    private readonly DispatcherTimer _caretPause;
    private readonly TreeView _tree;
    private readonly TextBlock _message;
    private OutlineModel _model = new();
    private IWpfTextView? _view;
    private DamlOutlineReader? _reader;
    private DamlOutline? _shown;
    private string _filter = "";
    private bool _disposed;

    public DamlStructureView(DamlOpenViews views, IDamlLogger logger, SyntaxEngineSetting engine, IOutliningManagerService outlining, JoinableTaskFactory joinableTaskFactory)
    {
        _views = views;
        _logger = logger;
        _engine = engine;
        _outlining = outlining;
        _joinableTaskFactory = joinableTaskFactory;
        SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);

        _message = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8) };
        _message.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
        _tree = CreateTree();
        _tree.PreviewMouseDoubleClick += OnDoubleClick;
        _tree.KeyDown += OnKeyDown;
        _tree.AddHandler(TreeViewItem.SelectedEvent, new RoutedEventHandler(OnSelected));
        Child = _message;

        _caretPause = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        _caretPause.Tick += OnCaretPause;
        views.CurrentChanged += OnCurrentChanged;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    /// <summary>Shows only what has <paramref name="text"/> in its name.</summary>
    public void Filter(string text)
    {
        _filter = text;
        _model.Filter(text);
    }

    public void Dispose()
    {
        _disposed = true;
        _views.CurrentChanged -= OnCurrentChanged;
        IsVisibleChanged -= OnIsVisibleChanged;
        Follow(null);
        _caretPause.Tick -= OnCaretPause;
    }

    internal static ImageMoniker Icon(DamlSymbolKind kind) => kind switch
    {
        DamlSymbolKind.Module => KnownMonikers.Module,
        DamlSymbolKind.Template => KnownMonikers.Class,
        DamlSymbolKind.Interface => KnownMonikers.Interface,
        DamlSymbolKind.InterfaceInstance or DamlSymbolKind.Instance => KnownMonikers.ImplementInterface,
        DamlSymbolKind.Exception => KnownMonikers.ExceptionPublic,
        DamlSymbolKind.Choice => KnownMonikers.Event,
        DamlSymbolKind.Type => KnownMonikers.Structure,
        DamlSymbolKind.TypeSynonym => KnownMonikers.TypeDefinition,
        DamlSymbolKind.Class => KnownMonikers.Interface,
        DamlSymbolKind.Constructor => KnownMonikers.EnumerationItemPublic,
        DamlSymbolKind.Field => KnownMonikers.Field,
        _ => KnownMonikers.Method,
    };

    internal static string Description(DamlSymbolKind kind) => kind switch
    {
        DamlSymbolKind.InterfaceInstance => "interface instance",
        DamlSymbolKind.TypeSynonym => "type synonym",
        _ => kind.ToString().ToLowerInvariant(),
    };

    private static TreeView CreateTree()
    {
        var icon = new FrameworkElementFactory(typeof(CrispImage));
        icon.SetBinding(CrispImage.MonikerProperty, new Binding(nameof(OutlineItem.Kind)) { Converter = new KindConverter(k => Icon(k)) });
        icon.SetValue(WidthProperty, 16.0);
        icon.SetValue(HeightProperty, 16.0);
        icon.SetValue(MarginProperty, new Thickness(0, 1, 4, 1));
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(OutlineItem.Name)));
        name.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        row.SetBinding(ToolTipProperty, new Binding(nameof(OutlineItem.Kind)) { Converter = new KindConverter(Description) });
        row.AppendChild(icon);
        row.AppendChild(name);

        var item = new Style(typeof(TreeViewItem), Application.Current?.TryFindResource(VsResourceKeys.ThemedDialogTreeViewItemStyleKey) as Style);
        item.Setters.Add(new Setter(TreeViewItem.IsExpandedProperty, new Binding(nameof(OutlineItem.IsExpanded)) { Mode = BindingMode.TwoWay }));
        item.Setters.Add(new Setter(TreeViewItem.IsSelectedProperty, new Binding(nameof(OutlineItem.IsSelected)) { Mode = BindingMode.TwoWay }));
        item.Setters.Add(new Setter(AutomationProperties.NameProperty, new Binding(nameof(OutlineItem.Name))));
        item.Setters.Add(new Setter(AutomationProperties.ItemTypeProperty, new Binding(nameof(OutlineItem.Kind)) { Converter = new KindConverter(Description) }));

        var tree = new TreeView
        {
            ItemContainerStyle = item,
            ItemTemplate = new HierarchicalDataTemplate(typeof(OutlineItem)) { ItemsSource = new Binding(nameof(OutlineItem.Children)), VisualTree = row },
        };
        tree.SetResourceReference(StyleProperty, VsResourceKeys.ThemedDialogTreeViewStyleKey);
        tree.BorderThickness = default;
        AutomationProperties.SetName(tree, "Daml Structure");
        return tree;
    }

    private void OnCurrentChanged(object? sender, EventArgs e) => FollowCurrent();

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => FollowCurrent();

    private void FollowCurrent() => Follow(IsVisible && !_disposed ? _views.Current : null);

    private void Follow(IWpfTextView? view)
    {
        if (_view == view)
        {
            if (view is null)
            {
                Say(NoFile);
            }
            return;
        }
        if (_view is not null)
        {
            _view.Caret.PositionChanged -= OnCaretMoved;
        }
        if (_reader is not null)
        {
            _reader.Changed -= OnOutlineRead;
            _reader.Dispose();
            _reader = null;
        }
        _caretPause.Stop();
        _view = view;
        _shown = null;
        // Kept with the editor, so its rows are still open or closed as they were left.
        _model = view?.Properties.GetOrCreateSingletonProperty(() => new OutlineModel()) ?? new OutlineModel();
        _model.Filter(_filter);
        _tree.ItemsSource = _model.Items;
        // Nothing is said until the reader has looked: usually there is an outline in a moment.
        Say(view is null ? NoFile : "");
        if (view is not null)
        {
            view.Caret.PositionChanged += OnCaretMoved;
            _reader = new DamlOutlineReader(view.TextBuffer, _logger, _engine);
            _reader.Changed += OnOutlineRead;
        }
    }

    private void OnOutlineRead(object? sender, EventArgs e) => _joinableTaskFactory.RunAsync(async () =>
    {
        await _joinableTaskFactory.SwitchToMainThreadAsync();
        // The view may be another one by now.
        if (sender != _reader || _reader is null)
        {
            return;
        }
        if (_reader.Latest is not { } outline)
        {
            _shown = null;
            _model.Show([]);
            Say(_reader.IsEngineOn ? NoStructure : _engine.IsSuspended ? Suspended : NeedsEngine);
            return;
        }
        if (outline != _shown)
        {
            _shown = outline;
            _model.Show(outline.Symbols);
            Child = _tree;
            SelectAtCaret();
        }
    }).FileAndForget("daml/outline/show");

    private void Say(string message)
    {
        _message.Text = message;
        Child = _message;
    }

    private void OnCaretMoved(object sender, CaretPositionChangedEventArgs e)
    {
        _caretPause.Stop();
        _caretPause.Start();
    }

    private void OnCaretPause(object sender, EventArgs e)
    {
        _caretPause.Stop();
        SelectAtCaret();
    }

    private void SelectAtCaret()
    {
        if (_view is { IsClosed: false } && _shown is not null)
        {
            var caret = _view.Caret.Position.BufferPosition;
            if (caret.Snapshot.Version.VersionNumber >= _shown.Snapshot.Version.VersionNumber)
            {
                _model.SelectAt(Tracking.TrackPositionBackwardInTime(PointTrackingMode.Positive, caret.Position, caret.Snapshot.Version, _shown.Snapshot.Version));
            }
        }
    }

    private void OnSelected(object sender, RoutedEventArgs e) => (e.OriginalSource as TreeViewItem)?.BringIntoView();

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        for (var element = e.OriginalSource as DependencyObject; element is not null and not TreeView; element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is ToggleButton)
            {
                return;
            }
            if (element is TreeViewItem { DataContext: OutlineItem item })
            {
                GoTo(item);
                // The tree would open or close the row, and take the focus back.
                e.Handled = true;
                return;
            }
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (e.Key == Key.Enter && _tree.SelectedItem is OutlineItem item)
        {
            GoTo(item);
            e.Handled = true;
        }
    }

    private void GoTo(OutlineItem item)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_view is not { IsClosed: false } view || _shown is null)
        {
            return;
        }
        var name = new SnapshotSpan(_shown.Snapshot, item.Symbol.NameRange.Start, item.Symbol.NameRange.Length).TranslateTo(view.TextSnapshot, SpanTrackingMode.EdgeExclusive);
        _outlining.GetOutliningManager(view)?.ExpandAll(name, _ => true);
        view.Selection.Clear();
        view.Caret.MoveTo(name.Start);
        view.ViewScroller.EnsureSpanVisible(name, EnsureSpanVisibleOptions.AlwaysCenter);
        // The editor may be behind another tab.
        if (view.TextDataModel.DocumentBuffer.Properties.TryGetProperty(typeof(ITextDocument), out ITextDocument document)
            && VsShellUtilities.IsDocumentOpen(ServiceProvider.GlobalProvider, document.FilePath, Guid.Empty, out _, out _, out var frame))
        {
            ErrorHandler.ThrowOnFailure(frame.Show());
        }
        view.VisualElement.Focus();
    }

    private sealed class KindConverter(Func<DamlSymbolKind, object> convert) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is DamlSymbolKind kind ? convert(kind) : DependencyProperty.UnsetValue;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
