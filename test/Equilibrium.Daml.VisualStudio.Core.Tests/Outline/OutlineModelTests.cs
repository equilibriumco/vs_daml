using System.Collections.Generic;
using System.Linq;
using Equilibrium.Daml.VisualStudio.Core.Outline;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Shouldly;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.Core.Tests.Outline;

public class OutlineModelTests
{
    private static readonly DamlSymbol[] File =
    [
        Symbol(DamlSymbolKind.Type, "R", 0, 20, Symbol(DamlSymbolKind.Field, "a", 5, 9)),
        Symbol(DamlSymbolKind.Template, "T", 30, 90,
            Symbol(DamlSymbolKind.Field, "p", 35, 40),
            Symbol(DamlSymbolKind.Choice, "Go", 50, 80, Symbol(DamlSymbolKind.Field, "x", 55, 60))),
        Symbol(DamlSymbolKind.Function, "f", 100, 110),
    ];

    [Fact, Trait("Category", "Unit")]
    public void Templates_start_open_and_the_rest_closed()
    {
        var model = Shown(File);

        model.Items.Select(i => (i.Name, i.IsExpanded)).ShouldBe([("R", false), ("T", true), ("f", false)]);
        model.Items[1].Children[1].IsExpanded.ShouldBeFalse();
    }

    [Fact, Trait("Category", "Unit")]
    public void A_new_declaration_leaves_the_other_rows_as_they_are()
    {
        var model = Shown(File);
        var rows = model.Items.ToList();
        rows[0].IsExpanded = true;
        rows[1].IsExpanded = false;
        var changes = 0;
        model.Items.CollectionChanged += (_, _) => changes++;

        model.Show([File[0], Symbol(DamlSymbolKind.Function, "new", 22, 28), File[1] with { Extent = new TextRange(40, 60) }, File[2]]);

        model.Items.Select(i => i.Name).ShouldBe(["R", "new", "T", "f"]);
        model.Items[0].ShouldBeSameAs(rows[0]);
        model.Items[2].ShouldBeSameAs(rows[1]);
        model.Items[2].Symbol.Extent.Start.ShouldBe(40);
        (rows[0].IsExpanded, rows[1].IsExpanded).ShouldBe((true, false));
        changes.ShouldBe(1);
    }

    [Fact, Trait("Category", "Unit")]
    public void A_renamed_symbol_keeps_its_row()
    {
        var model = Shown(File);
        var template = model.Items[1];
        var changed = new List<string?>();
        template.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        var rowChanges = 0;
        model.Items.CollectionChanged += (_, _) => rowChanges++;

        model.Show([File[0], File[1] with { Name = "Tt" }, File[2]]);

        model.Items[1].ShouldBeSameAs(template);
        template.Name.ShouldBe("Tt");
        changed.ShouldBe(["Name"]);
        rowChanges.ShouldBe(0);
    }

    [Fact, Trait("Category", "Unit")]
    public void Rows_are_removed_down_to_none()
    {
        var model = Shown(File);

        model.Show([File[1] with { Children = [File[1].Children[1]] }]);
        model.Items.ShouldHaveSingleItem().Children.ShouldHaveSingleItem().Name.ShouldBe("Go");
        model.Show([]);
        model.Items.ShouldBeEmpty();
    }

    [Fact, Trait("Category", "Unit")]
    public void The_filter_opens_what_it_keeps_and_goes_away_without_a_trace()
    {
        var model = Shown(File);

        model.Filter(" X");
        model.Items.ShouldHaveSingleItem().Children.ShouldHaveSingleItem().Children.ShouldHaveSingleItem().Name.ShouldBe("x");
        model.Items[0].Children[0].IsExpanded.ShouldBeTrue();
        model.Show([File[0], File[1]]);
        model.Items.ShouldHaveSingleItem().Name.ShouldBe("T");

        model.Filter("");
        model.Items.Select(i => (i.Name, i.IsExpanded)).ShouldBe([("R", false), ("T", true)]);
        model.Items[1].Children[1].IsExpanded.ShouldBeFalse();
    }

    [Theory, Trait("Category", "Unit")]
    [InlineData(37, "p")]
    [InlineData(57, "Go")] // its field is in a closed row
    [InlineData(7, "R")]
    [InlineData(85, "T")]
    [InlineData(105, "f")]
    public void The_row_at_the_caret_is_the_innermost_that_shows(int position, string expected)
    {
        var model = Shown(File);
        model.SelectAt(38);

        model.SelectAt(position)!.Name.ShouldBe(expected);

        Selected(model.Items).ShouldHaveSingleItem().ShouldBe(expected);
    }

    [Fact, Trait("Category", "Unit")]
    public void Between_declarations_the_selection_stays()
    {
        var model = Shown(File);
        model.SelectAt(105);

        model.SelectAt(95).ShouldBeNull();

        Selected(model.Items).ShouldBe(["f"]);
    }

    [Fact, Trait("Category", "Unit")]
    public void An_outline_of_broken_code_is_shown_only_when_it_lost_nothing()
    {
        DamlSymbol[] withoutTemplate = [File[0], File[2]];
        DamlSymbol[] withoutChoice = [File[0], File[1] with { Children = [File[1].Children[0]] }, File[2]];
        DamlSymbol[] withMore = [.. File, Symbol(DamlSymbolKind.Function, "g", 120, 130)];

        OutlineModel.Replaces(null, withoutTemplate, hasError: true).ShouldBeTrue();
        OutlineModel.Replaces(File, withoutTemplate, hasError: false).ShouldBeTrue();
        OutlineModel.Replaces(File, withoutTemplate, hasError: true).ShouldBeFalse();
        OutlineModel.Replaces(File, withoutChoice, hasError: true).ShouldBeFalse();
        OutlineModel.Replaces(File, withMore, hasError: true).ShouldBeTrue();
    }

    private static OutlineModel Shown(IReadOnlyList<DamlSymbol> symbols)
    {
        var model = new OutlineModel();
        model.Show(symbols);
        return model;
    }

    private static IEnumerable<string> Selected(IEnumerable<OutlineItem> items) =>
        items.SelectMany(i => Selected(i.Children).Concat(i.IsSelected ? [i.Name] : []));

    private static DamlSymbol Symbol(DamlSymbolKind kind, string name, int start, int end, params DamlSymbol[] children) =>
        new(kind, name, new TextRange(start, end - start), new TextRange(start, name.Length), children);
}
