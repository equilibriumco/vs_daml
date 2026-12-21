using Equilibrium.Daml.TestHelpers;
using Shouldly;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.TreeSitter.Tests;

public class CategoryTests
{
    [Fact, Trait("Category", "Unit")]
    public void Every_test_belongs_to_a_category() =>
        TestCategories.MethodsWithoutCategory(typeof(CategoryTests).Assembly).ShouldBeEmpty();
}
