using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

namespace Equilibrium.Daml.VisualStudio.Core.Outline;

/// <summary>One row of the outline. It stays the same object while its symbol is edited, so the row keeps its state.</summary>
public sealed class OutlineItem : INotifyPropertyChanged
{
    private bool _isExpanded;
    private bool _isSelected;

    internal OutlineItem(DamlSymbol symbol)
    {
        Symbol = symbol;
        // What people look for in a file is one step away; the fields of its records are two.
        _isExpanded = symbol.Kind is DamlSymbolKind.Template or DamlSymbolKind.Interface;
        OutlineModel.Sync(Children, symbol.Children);
    }

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The symbol, with its places in the text the outline was read from.</summary>
    public DamlSymbol Symbol { get; private set; }

    /// <summary>The name to show.</summary>
    public string Name => Symbol.Name;

    /// <summary>What it is.</summary>
    public DamlSymbolKind Kind => Symbol.Kind;

    /// <summary>The rows under this one.</summary>
    public ObservableCollection<OutlineItem> Children { get; } = [];

    /// <summary>Whether the rows under this one show.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set => Set(ref _isExpanded, value, nameof(IsExpanded));
    }

    /// <summary>Whether this is the selected row.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value, nameof(IsSelected));
    }

    internal void Update(DamlSymbol symbol)
    {
        var renamed = !string.Equals(symbol.Name, Name, StringComparison.Ordinal);
        Symbol = symbol;
        if (renamed)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
        }
        OutlineModel.Sync(Children, symbol.Children);
    }

    private void Set(ref bool field, bool value, string property)
    {
        if (field != value)
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
        }
    }
}
