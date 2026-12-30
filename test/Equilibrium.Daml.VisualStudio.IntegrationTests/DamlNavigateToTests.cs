using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Language.NavigateTo.Interfaces;
using Microsoft.VisualStudio.Shell;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.IntegrationTests;

public class DamlNavigateToTests
{
    [IdeFact(MinVersion = VisualStudioVersion.VS18, MaxVersion = VisualStudioVersion.VS18), Trait("Category", "Integration")]
    public async Task Search_finds_templates_and_choices_once_and_text_not_saved_yet()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var before = await Ide.SetDamlOptionAsync("SyntaxEngine", "TreeSitter");
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        try
        {
            var folder = Ide.CopySample("single-package");
            Ide.OpenFolder(folder);
            await Ide.WaitForFolderAsync(folder);

            // No file is open: the names come from the disk.
            Assert.Equal("Asset", Assert.Single(await SearchAsync("Asset"), i => i.Name == "Asset").Name);
            var give = Assert.Single(await SearchAsync("Give"), i => i.Name == "Give");
            Assert.Equal(NavigateToItemKind.Method, give.Kind);

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            give.DisplayFactory.CreateItemDisplay(give).NavigateTo();
            var (path, line) = Ide.ActiveDocumentAndLine();
            Assert.EndsWith("Main.daml", path, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("choice Give", line, StringComparison.Ordinal);

            var view = Ide.OpenFile(path);
            view.TextBuffer.Insert(view.TextSnapshot.Length, "\nbrandNew : Int\nbrandNew = 1\n");
            Assert.Single(await SearchAsync("brandNew"));
            Assert.Single(await SearchAsync("Give"), i => i.Name == "Give");

            await Ide.SetDamlOptionAsync("SyntaxEngine", "Lexer");
            Assert.Empty(await SearchAsync("Give"));
        }
        finally
        {
            await Ide.SetDamlOptionAsync("SyntaxEngine", before!);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            Ide.CloseAllDocuments();
            await Ide.CloseFolderAsync();
        }
    }

    private static async Task<NavigateToItem[]> SearchAsync(string text)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var factory = Ide.ComponentModel().GetExtensions<INavigateToItemProviderFactory>().Single(f => f.GetType().Name == "DamlNavigateToProviderFactory");
        Assert.True(factory.TryCreateNavigateToItemProvider(ServiceProvider.GlobalProvider, out var provider));
        using (provider)
        {
            var results = new Results();
            provider.StartSearch(results, text);
            Assert.True(await Ide.UntilAsync(() => Task.FromResult(results.IsDone), TimeSpan.FromSeconds(30)));
            return [.. results.Items];
        }
    }

    private sealed class Results : INavigateToCallback
    {
        public ConcurrentQueue<NavigateToItem> Items { get; } = new();

        public bool IsDone { get; private set; }

        public INavigateToOptions Options { get; } = new NavigateToOptions();

        public void AddItem(NavigateToItem item) => Items.Enqueue(item);

        public void Done() => IsDone = true;

        public void Invalidate()
        {
        }

        public void ReportProgress(int current, int maximum)
        {
        }
    }
}
