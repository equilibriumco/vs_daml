using System;
using System.Linq;
using System.Threading.Tasks;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Equilibrium.Daml.VisualStudio.Outline;
using Microsoft.VisualStudio.Language.NavigateTo.Interfaces;
using Shouldly;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.Tests;

public class DamlNavigateToTests
{
    // Two providers would list every symbol twice.
    [Fact, Trait("Category", "Editor")]
    public async Task There_is_one_provider_and_one_index_behind_it()
    {
        var parts = await MefParts.DiscoverAsync();

        MefParts.PartsExporting(parts, typeof(INavigateToItemProviderFactory)).ShouldHaveSingleItem().Type.ShouldBe(typeof(DamlNavigateToProviderFactory));
        MefParts.PartsExporting(parts, typeof(DamlSymbolSearch)).ShouldHaveSingleItem().IsShared.ShouldBeTrue();
    }

    [Fact, Trait("Category", "Editor")]
    public void Visual_Studio_is_told_every_kind_of_result_there_may_be()
    {
        using var provider = new DamlNavigateToProvider(null!, null!);

        provider.KindsProvided.ShouldBe(Enum.GetValues(typeof(DamlSymbolKind)).Cast<DamlSymbolKind>().Select(DamlNavigateToProvider.ItemKind).Distinct(), ignoreOrder: true);
        DamlNavigateToProvider.ItemKind(DamlSymbolKind.Template).ShouldBe(NavigateToItemKind.Class);
        DamlNavigateToProvider.ItemKind(DamlSymbolKind.Choice).ShouldBe(NavigateToItemKind.Method);
    }
}
