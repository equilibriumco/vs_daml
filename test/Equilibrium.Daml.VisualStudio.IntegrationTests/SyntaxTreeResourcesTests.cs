using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.IntegrationTests;

public class SyntaxTreeResourcesTests
{
    [IdeFact(MinVersion = VisualStudioVersion.VS18, MaxVersion = VisualStudioVersion.VS18), Trait("Category", "Integration")]
    public async Task Opening_and_closing_a_file_twenty_times_frees_every_native_object()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var before = await Ide.SetDamlOptionAsync("SyntaxEngine", "TreeSitter");
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        try
        {
            var path = Path.Combine(Ide.CopySample("single-package"), "daml", "Main.daml");
            var afterFirst = 0;
            for (var round = 0; round < 20; round++)
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                var closed = Live();
                Ide.OpenFile(path);
                Assert.True(await Ide.UntilAsync(() => Task.FromResult(Live() > closed), TimeSpan.FromSeconds(30)), $"no tree in round {round}");
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                Ide.CloseAllDocuments();
                if (round == 0)
                {
                    // The queries, compiled once, stay for the session.
                    await Task.Delay(3000);
                    afterFirst = Live();
                }
                else
                {
                    Assert.True(await Ide.UntilAsync(() => Task.FromResult(Live() <= afterFirst), TimeSpan.FromSeconds(10)), $"{Live()} native objects after round {round}, {afterFirst} after the first");
                }
            }
        }
        finally
        {
            await Ide.SetDamlOptionAsync("SyntaxEngine", before!);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            Ide.CloseAllDocuments();
        }
    }

    // The extension's own count, in the copy of the assembly Visual Studio loaded.
    private static int Live() =>
        AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Equilibrium.Daml.VisualStudio.TreeSitter")
            ?.GetType("Equilibrium.Daml.VisualStudio.TreeSitter.NativeHandle")?.GetProperty("Live", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as int? ?? 0;
}
