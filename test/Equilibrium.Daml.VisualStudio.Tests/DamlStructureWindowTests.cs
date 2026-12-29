using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Equilibrium.Daml.VisualStudio.Outline;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text.Editor;
using Shouldly;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.Tests;

public class DamlStructureWindowTests
{
    [Fact, Trait("Category", "Editor")]
    public void The_package_registers_the_window()
    {
        typeof(DamlPackage).GetCustomAttributes<ProvideToolWindowAttribute>().ShouldContain(a => a.ToolType == typeof(DamlStructureToolWindow));
    }

    // The editor tells one object about its views and the window asks one: they must be the same.
    [Fact, Trait("Category", "Editor")]
    public async Task The_window_and_the_editor_share_the_list_of_open_views()
    {
        var parts = await MefParts.DiscoverAsync();

        MefParts.PartsExporting(parts, typeof(DamlOpenViews)).ShouldHaveSingleItem().IsShared.ShouldBeTrue();
        MefParts.PartsExporting(parts, typeof(IWpfTextViewCreationListener)).ShouldContain(p => p.Type == typeof(DamlOpenViews));
    }

    [Fact, Trait("Category", "Editor")]
    public void A_new_window_has_content_and_the_search_box()
    {
        (object? Content, bool Search) window = default;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var pane = new DamlStructureToolWindow();
                window = (pane.Content, pane.SearchEnabled);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        failure.ShouldBeNull();
        window.Content.ShouldNotBeNull();
        window.Search.ShouldBeTrue();
    }

    [Fact, Trait("Category", "Editor")]
    public void Every_kind_of_symbol_has_an_icon_and_a_description()
    {
        foreach (var kind in Enum.GetValues(typeof(DamlSymbolKind)).Cast<DamlSymbolKind>())
        {
            DamlStructureView.Icon(kind).Id.ShouldNotBe(0, kind.ToString());
            DamlStructureView.Description(kind).ShouldBe(DamlStructureView.Description(kind).ToLowerInvariant());
        }
    }
}
