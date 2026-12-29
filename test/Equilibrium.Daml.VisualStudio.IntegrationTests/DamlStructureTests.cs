using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.IntegrationTests;

public class DamlStructureTests
{
    private const int ShowDamlStructure = 0x0208;

    [IdeFact(MinVersion = VisualStudioVersion.VS18, MaxVersion = VisualStudioVersion.VS18), Trait("Category", "Integration")]
    public async Task The_window_shows_the_template_with_its_choice_and_goes_there()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var before = await Ide.SetDamlOptionAsync("SyntaxEngine", "TreeSitter");
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        IVsWindowFrame? frame = null;
        try
        {
            var view = Ide.OpenFile(Path.Combine(Ide.CopySample("single-package"), "daml", "Main.daml"));
            Ide.RunDamlCommand(ShowDamlStructure);
            Assert.NotNull(await Ide.WaitForToolWindowAsync(c => c == "Daml Structure", TimeSpan.FromSeconds(30)));
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            frame = Frame();

            Assert.True(await Ide.UntilAsync(() => Task.FromResult(Children(Row(frame, "Asset")).Any(c => Name(c) == "Give")), TimeSpan.FromSeconds(30)));

            // An open bracket takes the template out of the tree while it is typed, but not out of the window.
            var buffer = view.TextBuffer;
            var signatory = buffer.CurrentSnapshot.GetText().IndexOf("signatory ", StringComparison.Ordinal) + "signatory ".Length;
            buffer.Insert(signatory, "(");
            await Task.Delay(2000);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            Assert.Contains(Children(Row(frame, "Asset")), c => Name(c) == "Give");

            var give = Children(Row(frame, "Asset")).Single(c => Name(c) == "Give");
            give.GetType().GetProperty("IsSelected")!.SetValue(give, true);
            var tree = Tree(frame)!;
            tree.UpdateLayout();
            Assert.Same(give, tree.SelectedItem);
            tree.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(tree), 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });

            var caret = view.Caret.Position.BufferPosition;
            Assert.StartsWith("Give", caret.Snapshot.GetText(caret, 4), StringComparison.Ordinal);

            // The row follows the caret back to the template.
            view.Caret.MoveTo(new Microsoft.VisualStudio.Text.SnapshotPoint(caret.Snapshot, caret.Snapshot.GetText().IndexOf("template Asset", StringComparison.Ordinal)));
            Assert.True(await Ide.UntilAsync(() => Task.FromResult(Name(Tree(frame)?.SelectedItem) == "Asset"), TimeSpan.FromSeconds(10)));

            await Ide.SetDamlOptionAsync("SyntaxEngine", "Lexer");
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            Assert.True(await Ide.UntilAsync(() => Task.FromResult(Tree(frame) is null), TimeSpan.FromSeconds(10)));
        }
        finally
        {
            await Ide.SetDamlOptionAsync("SyntaxEngine", before!);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            frame?.Hide();
            Ide.CloseAllDocuments();
        }
    }

    private static IVsWindowFrame Frame()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var shell = ServiceProvider.GlobalProvider.GetService(typeof(SVsUIShell)) as IVsUIShell ?? throw new InvalidOperationException("There is no UI shell.");
        ErrorHandler.ThrowOnFailure(shell.GetToolWindowEnum(out var frames));
        var frame = new IVsWindowFrame[1];
        while (frames.Next(1, frame, out var fetched) == VSConstants.S_OK && fetched == 1)
        {
            if (ErrorHandler.Succeeded(frame[0].GetProperty((int)__VSFPROPID.VSFPROPID_Caption, out var caption)) && caption as string == "Daml Structure")
            {
                return frame[0];
            }
        }
        throw new InvalidOperationException("The Daml Structure window isn't there.");
    }

    // The tree the window shows, or null while it shows a message.
    private static TreeView? Tree(IVsWindowFrame frame)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ErrorHandler.ThrowOnFailure(frame.GetProperty((int)__VSFPROPID.VSFPROPID_DocView, out var pane));
        return ((pane as ToolWindowPane)?.Content as ContentControl)?.Content is Border border ? border.Child as TreeView : null;
    }

    private static object? Row(IVsWindowFrame frame, string name)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return Tree(frame)?.ItemsSource.Cast<object>().FirstOrDefault(i => Name(i) == name);
    }

    private static IEnumerable<object> Children(object? row) =>
        (row?.GetType().GetProperty("Children")!.GetValue(row) as IEnumerable)?.Cast<object>() ?? [];

    private static string? Name(object? row) => row?.GetType().GetProperty("Name")!.GetValue(row) as string;
}
