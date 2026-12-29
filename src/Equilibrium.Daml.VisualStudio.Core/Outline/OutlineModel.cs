using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

namespace Equilibrium.Daml.VisualStudio.Core.Outline;

/// <summary>The outline of one file as a window shows it. Used from one thread.</summary>
public sealed class OutlineModel
{
    private IReadOnlyList<DamlSymbol> _symbols = [];
    private string _filter = "";

    /// <summary>The rows at the top.</summary>
    public ObservableCollection<OutlineItem> Items { get; } = [];

    /// <summary>
    /// Whether an outline just read takes the place of the one before. While code is typed the
    /// parser may lose whole declarations around an error, so an outline of broken code has to have
    /// everything the last one had.
    /// </summary>
    /// <param name="before">The symbols shown now, or null when there are none yet.</param>
    /// <param name="found">The symbols just read.</param>
    /// <param name="hasError">Whether the code they were read from has a syntax error.</param>
    public static bool Replaces(IReadOnlyList<DamlSymbol>? before, IReadOnlyList<DamlSymbol> found, bool hasError)
    {
        if (found is null)
        {
            throw new ArgumentNullException(nameof(found));
        }
        return before is null || !hasError || HasAll(found, before);
    }

    /// <summary>Shows these symbols; rows of symbols that were there before stay as they are.</summary>
    public void Show(IReadOnlyList<DamlSymbol> symbols)
    {
        _symbols = symbols ?? throw new ArgumentNullException(nameof(symbols));
        Sync(Items, DamlSymbols.Filter(_symbols, _filter));
        if (_filter.Length > 0)
        {
            ExpandAll(Items);
        }
    }

    /// <summary>Shows only what has <paramref name="text"/> in its name, all of it open; an empty text shows everything again.</summary>
    public void Filter(string text)
    {
        text = (text ?? throw new ArgumentNullException(nameof(text))).Trim();
        if (string.Equals(text, _filter, StringComparison.Ordinal))
        {
            return;
        }
        _filter = text;
        if (text.Length == 0)
        {
            // Rows opened for the filter would stay open.
            Items.Clear();
        }
        Show(_symbols);
    }

    /// <summary>
    /// Selects the row of the innermost symbol at a place in the text the symbols were read from.
    /// Rows that are closed stay closed: the closed one is selected then. Returns the row, or null
    /// when the place is in none, and then nothing changes.
    /// </summary>
    public OutlineItem? SelectAt(int position)
    {
        OutlineItem? found = null;
        IReadOnlyList<OutlineItem> items = Items;
        while (DamlSymbols.At(items.Select(i => i.Symbol with { Children = [] }).ToList(), position) is { } symbol)
        {
            found = items.First(i => i.Symbol.Extent == symbol.Extent && i.Symbol.NameRange == symbol.NameRange);
            if (!found.IsExpanded)
            {
                break;
            }
            items = found.Children;
        }
        if (found is not null)
        {
            Unselect(Items, found);
            found.IsSelected = true;
        }
        return found;
    }

    // An edit changes one place, so rows are matched from both ends and only those between are new.
    internal static void Sync(ObservableCollection<OutlineItem> items, IReadOnlyList<DamlSymbol> symbols)
    {
        var start = 0;
        while (start < items.Count && start < symbols.Count && IsSame(items[start], symbols[start]))
        {
            start++;
        }
        var end = 0;
        while (end < items.Count - start && end < symbols.Count - start && IsSame(items[items.Count - 1 - end], symbols[symbols.Count - 1 - end]))
        {
            end++;
        }
        // One row between them on both sides is one that was renamed.
        if (items.Count - start - end == 1 && symbols.Count - start - end == 1 && items[start].Kind == symbols[start].Kind)
        {
            start++;
        }
        for (var i = items.Count - end - 1; i >= start; i--)
        {
            items.RemoveAt(i);
        }
        for (var i = start; i < symbols.Count - end; i++)
        {
            items.Insert(i, new OutlineItem(symbols[i]));
        }
        for (var i = 0; i < symbols.Count; i++)
        {
            if (!ReferenceEquals(items[i].Symbol, symbols[i]))
            {
                items[i].Update(symbols[i]);
            }
        }
    }

    private static bool IsSame(OutlineItem item, DamlSymbol symbol) =>
        item.Kind == symbol.Kind && string.Equals(item.Name, symbol.Name, StringComparison.Ordinal);

    private static bool HasAll(IReadOnlyList<DamlSymbol> found, IReadOnlyList<DamlSymbol> before)
    {
        var left = found.ToLookup(s => (s.Kind, s.Name));
        return before.GroupBy(s => (s.Kind, s.Name)).All(g =>
            left[g.Key].Count() >= g.Count() && HasAll([.. left[g.Key].SelectMany(s => s.Children)], [.. g.SelectMany(s => s.Children)]));
    }

    private static void ExpandAll(IEnumerable<OutlineItem> items)
    {
        foreach (var item in items)
        {
            item.IsExpanded = true;
            ExpandAll(item.Children);
        }
    }

    private static void Unselect(IEnumerable<OutlineItem> items, OutlineItem except)
    {
        foreach (var item in items)
        {
            if (item != except)
            {
                item.IsSelected = false;
            }
            Unselect(item.Children, except);
        }
    }
}
