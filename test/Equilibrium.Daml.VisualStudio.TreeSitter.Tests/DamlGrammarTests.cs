using System;
using System.IO;
using Shouldly;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.TreeSitter.Tests;

public class DamlGrammarTests
{
    [Fact, Trait("Category", "Unit")]
    public void The_library_loads_by_its_path_and_has_the_version_of_the_queries()
    {
        var grammar = DamlGrammar.Load(TestGrammar.LibraryPath);

        grammar.Version.ShouldBe(DamlGrammar.ExpectedVersion);
        grammar.Version.ShouldNotBe(new Version(0, 0, 0));
        // Loading it again finds the same library.
        DamlGrammar.Load(TestGrammar.LibraryPath).Version.ShouldBe(grammar.Version);
    }

    [Fact, Trait("Category", "Unit")]
    public void A_missing_library_is_reported()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "daml_ts.dll");

        var failure = Should.Throw<GrammarLoadException>(() => DamlGrammar.Load(path));

        failure.Failure.ShouldBe(GrammarLoadFailure.NotFound);
        failure.Message.ShouldContain(path);
    }

    [Fact, Trait("Category", "Unit")]
    public void A_library_for_another_architecture_is_reported() =>
        Should.Throw<GrammarLoadException>(() => DamlGrammar.Load(SystemFile("SysWOW64", "version.dll")))
            .Failure.ShouldBe(GrammarLoadFailure.WrongArchitecture);

    [Fact, Trait("Category", "Unit")]
    public void A_library_that_is_not_the_grammar_is_reported() =>
        Should.Throw<GrammarLoadException>(() => DamlGrammar.Load(SystemFile("System32", "version.dll")))
            .Failure.ShouldBe(GrammarLoadFailure.NotTheGrammar);

    [Fact, Trait("Category", "Unit")]
    public void A_file_that_is_no_library_is_reported()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "not a library");

            Should.Throw<GrammarLoadException>(() => DamlGrammar.Load(path)).Failure.ShouldBe(GrammarLoadFailure.WrongArchitecture);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact, Trait("Category", "Unit")]
    public void A_second_copy_from_another_folder_is_reported()
    {
        _ = TestGrammar.Instance;
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        try
        {
            var copy = Path.Combine(folder.FullName, "daml_ts.dll");
            File.Copy(TestGrammar.LibraryPath, copy);

            Should.Throw<GrammarLoadException>(() => DamlGrammar.Load(copy)).Failure.ShouldBe(GrammarLoadFailure.AnotherCopyLoaded);
        }
        finally
        {
            // Works only because the refused copy was unloaded.
            folder.Delete(recursive: true);
        }
    }

    [Fact, Trait("Category", "Unit")]
    public void A_relative_path_is_refused() =>
        Should.Throw<ArgumentException>(() => DamlGrammar.Load("daml_ts.dll"));

    private static string SystemFile(string folder, string name) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), folder, name);
}
