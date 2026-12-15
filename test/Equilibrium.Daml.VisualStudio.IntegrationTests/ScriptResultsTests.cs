using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.Web.WebView2.Wpf;
using Xunit;
using Xunit.Abstractions;

namespace Equilibrium.Daml.VisualStudio.IntegrationTests;

// The way to script results a user takes: the row above a script in the editor, the results
// window it opens, and what the page in that window can and can't do.
public class ScriptResultsTests
{
    private const string LensLayer = "DamlLensRows";
    private const int ShowScriptResultsAtCaret = 0x0205;
    private static readonly TimeSpan ServerStart = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly ITestOutputHelper _output;

    public ScriptResultsTests(ITestOutputHelper output) => _output = output;

    [IdeFact(MinVersion = VisualStudioVersion.VS18, MaxVersion = VisualStudioVersion.VS18, Timeout = 6 * 60), Trait("Category", "Integration"), Trait("RequiresDaml", "true")]
    public async Task The_script_gets_a_results_row_and_its_results_open_at_the_caret()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        ResultsWindow.CloseAll();
        var folder = Ide.CopySample("single-package");
        Ide.OpenFolder(folder);
        try
        {
            var view = await OpenWithRowsAsync(Path.Combine(folder, "daml", "Main.daml"), expectedRows: 1);
            await ShowResultsOfAsync(view, "setup");

            Assert.True(await ResultsWindow.WaitForAsync("Script: setup") is not null, "No results window titled 'Script: setup' opened. " + await DiagnosticsAsync(view));
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ResultsWindow.CloseAll();
            Ide.CloseAllDocuments();
            await Ide.CloseFolderAsync();
        }
    }

    // Visual Studio draws a server's code lenses by itself since 18.14, in the room above the line
    // that the extension's own row takes. The script keeps one row, not two drawn over each other.
    [IdeFact(MinVersion = VisualStudioVersion.VS18, MaxVersion = VisualStudioVersion.VS18, Timeout = 6 * 60), Trait("Category", "Integration"), Trait("RequiresDaml", "true")]
    public async Task The_script_has_one_results_row_and_none_from_Visual_Studio()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        ResultsWindow.CloseAll();
        var folder = Ide.CopySample("single-package");
        Ide.OpenFolder(folder);
        try
        {
            var view = await OpenWithRowsAsync(Path.Combine(folder, "daml", "Main.daml"), expectedRows: 1);

            // Visual Studio asks for its lenses on its own time; a second row shows within seconds.
            var drawn = new List<string>();
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            do
            {
                await Task.Delay(500);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                drawn = TextsIn(view.VisualElement).Where(t => t.Contains("Script results")).ToList();
            }
            while (drawn.Count < 2 && DateTime.UtcNow < deadline);

            _output.WriteLine($"Texts in the editor: {string.Join(" | ", TextsIn(view.VisualElement))}");
            Assert.True(drawn.Count == 1, $"'Script results' is drawn {drawn.Count} times in the editor: {string.Join(" | ", drawn)}");
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ResultsWindow.CloseAll();
            Ide.CloseAllDocuments();
            await Ide.CloseFolderAsync();
        }
    }

    // A closed folder's results can't refresh and their links lead nowhere, and a script of the
    // same name in the next folder would get a second window with the same title.
    [IdeFact(MinVersion = VisualStudioVersion.VS18, MaxVersion = VisualStudioVersion.VS18, Timeout = 6 * 60), Trait("Category", "Integration"), Trait("RequiresDaml", "true")]
    public async Task Closing_the_folder_closes_its_results_windows()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        ResultsWindow.CloseAll();
        var folder = Ide.CopySample("single-package");
        Ide.OpenFolder(folder);
        var folderOpen = true;
        try
        {
            var view = await OpenWithRowsAsync(Path.Combine(folder, "daml", "Main.daml"), expectedRows: 1);
            await ShowResultsOfAsync(view, "setup");
            var browser = await BrowserAsync("Script: setup", view);
            Assert.Contains("TV", await ResultsWindow.WaitForTextAsync(browser, t => t.Contains("TV")));

            Ide.CloseAllDocuments();
            await Ide.CloseFolderAsync();
            folderOpen = false;

            var gone = await ResultsWindow.WaitForGoneAsync("Script: setup", TimeSpan.FromSeconds(15));
            var left = ResultsWindow.Find("Script: setup");
            Assert.True(gone, $"The results window stayed open after its folder closed (visible: {left?.IsVisible() == VSConstants.S_OK}). " + await DiagnosticsAsync(null));
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ResultsWindow.CloseAll();
            if (folderOpen)
            {
                Ide.CloseAllDocuments();
                await Ide.CloseFolderAsync();
            }
        }
    }

    // A file that stops compiling gets a note in the window, as text. Once it compiles again the
    // server sends the results it sent before, and the window shows them without the note.
    [IdeFact(MinVersion = VisualStudioVersion.VS18, MaxVersion = VisualStudioVersion.VS18, Timeout = 8 * 60), Trait("Category", "Integration"), Trait("RequiresDaml", "true")]
    public async Task A_file_that_compiles_again_brings_its_results_back_without_the_note()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        ResultsWindow.CloseAll();
        var folder = Ide.CopySample("single-package");
        Ide.OpenFolder(folder);
        try
        {
            var view = await OpenWithRowsAsync(Path.Combine(folder, "daml", "Main.daml"), expectedRows: 1);
            await ShowResultsOfAsync(view, "setup");
            var browser = await BrowserAsync("Script: setup", view);
            Assert.Contains("TV", await ResultsWindow.WaitForTextAsync(browser, t => t.Contains("TV")));

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var at = view.TextBuffer.CurrentSnapshot.GetText().IndexOf("\"TV\"", StringComparison.Ordinal);
            view.TextBuffer.Replace(new Span(at, 4), "TV"); // an unknown name: the file no longer compiles
            Ide.Dte().Documents.Item("Main.daml").Save();
            var broken = await ResultsWindow.WaitForTextAsync(browser, t => t.Contains("no longer compiles"));
            Assert.Contains("no longer compiles", broken);
            Assert.DoesNotContain("<span", broken);

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            view.TextBuffer.Replace(new Span(at, 2), "\"TV\"");
            Ide.Dte().Documents.Item("Main.daml").Save();
            var again = await ResultsWindow.WaitForTextAsync(browser, t => t.Contains("TV") && !t.Contains("no longer compiles"));
            Assert.DoesNotContain("no longer compiles", again);
            Assert.Contains("TV", again);
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ResultsWindow.CloseAll();
            Ide.CloseAllDocuments();
            await Ide.CloseFolderAsync();
        }
    }

    // Edit the script, save: the open window shows the new results without taking the focus.
    [IdeFact(MinVersion = VisualStudioVersion.VS18, MaxVersion = VisualStudioVersion.VS18, Timeout = 8 * 60), Trait("Category", "Integration"), Trait("RequiresDaml", "true")]
    public async Task Results_show_the_contracts_and_follow_an_edit_without_taking_the_focus()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        ResultsWindow.CloseAll();
        var folder = Ide.CopySample("single-package");
        Ide.OpenFolder(folder);
        try
        {
            var main = Path.Combine(folder, "daml", "Main.daml");
            var view = await OpenWithRowsAsync(main, expectedRows: 1);
            await ShowResultsOfAsync(view, "setup");
            var browser = await BrowserAsync("Script: setup", view);

            var before = await ResultsWindow.WaitForTextAsync(browser, t => t.Contains("TV"));
            Assert.Contains("TV", before);

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            Ide.Dte().Documents.Item("Main.daml").Activate();
            var snapshot = view.TextBuffer.CurrentSnapshot;
            var at = snapshot.GetText().IndexOf("\"TV\"", StringComparison.Ordinal);
            view.TextBuffer.Replace(new Span(at, 4), "\"Radio\"");
            Ide.Dte().Documents.Item("Main.daml").Save();

            var after = await ResultsWindow.WaitForTextAsync(browser, t => t.Contains("Radio"));
            Assert.Contains("Radio", after);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            Assert.Equal("Main.daml", Ide.Dte().ActiveWindow?.Document?.Name);
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ResultsWindow.CloseAll();
            Ide.CloseAllDocuments();
            await Ide.CloseFolderAsync();
        }
    }

    // Ten windows at once, then twenty open/close cycles of one: the browser processes of the
    // extension's profile don't pile up, and the memory of Visual Studio stays within reason.
    [IdeFact(MinVersion = VisualStudioVersion.VS18, MaxVersion = VisualStudioVersion.VS18, Timeout = 15 * 60), Trait("Category", "Integration"), Trait("RequiresDaml", "true")]
    public async Task Many_windows_and_open_close_cycles_leave_no_browser_processes_behind()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        ResultsWindow.CloseAll();
        var folder = Ide.CopySample("single-package");
        var scripts = Path.Combine(folder, "daml", "Scripts.daml");
        var source = new StringBuilder("module Scripts where\n\nimport Daml.Script\n");
        for (var i = 1; i <= 10; i++)
        {
            source.Append($"\ns{i} : Script ()\ns{i} = pure ()\n");
        }
        File.WriteAllText(scripts, source.ToString());
        Ide.OpenFolder(folder);
        try
        {
            var view = await OpenWithRowsAsync(scripts, expectedRows: 10);
            for (var i = 1; i <= 10; i++)
            {
                await ShowResultsOfAsync(view, $"s{i}");
                Assert.True(await ResultsWindow.WaitForAsync($"Script: s{i}") is not null, $"No results window titled 'Script: s{i}' opened. " + await DiagnosticsAsync(view));
            }
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            // Exactly these ten: "Script: setup" windows of earlier tests start the same way.
            var ten = new HashSet<string>(Enumerable.Range(1, 10).Select(i => $"Script: s{i}"));
            Assert.Equal(10, ResultsWindow.CountCaptionedLike(ten.Contains));
            var withTen = ResultsWindow.BrowserProcesses();
            for (var i = 1; i <= 10; i++)
            {
                ResultsWindow.Close(ResultsWindow.Find($"Script: s{i}")!);
            }

            await ShowResultsOfAsync(view, "s1");
            await BrowserAsync("Script: s1", view);
            var withOne = ResultsWindow.BrowserProcesses();
            var memoryBefore = ResultsWindow.DevenvPrivateBytes();
            for (var cycle = 0; cycle < 20; cycle++)
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                ResultsWindow.Close(ResultsWindow.Find("Script: s1")!);
                await ShowResultsOfAsync(view, "s1");
                await BrowserAsync("Script: s1", view);
            }
            // Closed windows' browser processes exit on their own time; wait for them to go.
            await Ide.UntilAsync(() => Task.FromResult(ResultsWindow.BrowserProcesses() <= withOne + 1), TimeSpan.FromSeconds(30));
            var afterCycles = ResultsWindow.BrowserProcesses();
            var growth = (ResultsWindow.DevenvPrivateBytes() - memoryBefore) / (1024 * 1024);
            _output.WriteLine($"browser processes: ten windows {withTen}, one window {withOne}, after 20 cycles {afterCycles}; devenv private bytes +{growth} MB");

            Assert.True(afterCycles <= withOne + 1, $"Browser processes grew from {withOne} to {afterCycles} over 20 open/close cycles.");
            Assert.True(growth < 300, $"Visual Studio grew by {growth} MB over 20 open/close cycles.");
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ResultsWindow.CloseAll();
            Ide.CloseAllDocuments();
            await Ide.CloseFolderAsync();
        }
    }

    // A source link in the results, clicked with the mouse, opens the script's file at the
    // linked lines. This is also how we learn that the browser reports such a click as the
    // user's: if it didn't, the link would be refused.
    [IdeFact(MinVersion = VisualStudioVersion.VS18, MaxVersion = VisualStudioVersion.VS18, Timeout = 6 * 60), Trait("Category", "Integration"), Trait("RequiresDaml", "true")]
    public async Task Clicking_a_source_link_in_the_results_opens_the_source()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        ResultsWindow.CloseAll();
        var folder = Ide.CopySample("single-package");
        Ide.OpenFolder(folder);
        try
        {
            var main = Path.Combine(folder, "daml", "Main.daml");
            var view = await OpenWithRowsAsync(main, expectedRows: 1);
            await ShowResultsOfAsync(view, "setup");
            var browser = await BrowserAsync("Script: setup", view);
            await ResultsWindow.WaitForTextAsync(browser, t => t.Contains("TV"));
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            view.Selection.Clear();
            Microsoft.VisualStudio.ErrorHandler.ThrowOnFailure(ResultsWindow.Find("Script: setup")!.Show());
            // The source links are in the transaction view; the table, shown first, has none.
            await ResultsWindow.EvalAsync(browser, "if (!document.body.classList.contains('hide_table')) toggle_view(); true");
            // What the mouse lands on, so a miss can be told from a link the window refused.
            await ResultsWindow.EvalAsync(browser, "window.clickedOn = 'nothing'; document.addEventListener('click', e => { window.clickedOn = (e.target.closest('a') || e.target).outerHTML.slice(0, 160); }, true); true");

            Assert.True(await ResultsWindow.ClickAsync(browser, "a[href^='command:daml.revealLocation']"), "The results have no source link.");

            var deadline = DateTime.UtcNow + Patience;
            while (DateTime.UtcNow < deadline && view.Selection.IsEmpty)
            {
                await Task.Delay(250);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            }
            // The Daml pane says whether the window refused the link (not a click, outside the
            // workspace) or the source didn't open.
            var diagnostics = view.Selection.IsEmpty
                ? $"The click landed on: {await ResultsWindow.EvalAsync(browser, "window.clickedOn")}; the click measured {ResultsWindow.LastClick}. " + await DiagnosticsAsync(view)
                : "";
            Assert.False(view.Selection.IsEmpty, "Clicking the source link selected nothing in Main.daml. " + diagnostics);
            Assert.Equal("Main.daml", Ide.Dte().ActiveWindow?.Document?.Name);
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ResultsWindow.CloseAll();
            Ide.CloseAllDocuments();
            await Ide.CloseFolderAsync();
        }
    }

    // The view chosen on the page (transactions instead of the table) is the user's choice for
    // that script: closing the window and opening it again brings it back, and it is kept in the
    // workspace's .vs folder for the next session.
    [IdeFact(MinVersion = VisualStudioVersion.VS18, MaxVersion = VisualStudioVersion.VS18, Timeout = 8 * 60), Trait("Category", "Integration"), Trait("RequiresDaml", "true")]
    public async Task The_chosen_view_comes_back_when_the_window_opens_again()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        ResultsWindow.CloseAll();
        var folder = Ide.CopySample("single-package");
        Ide.OpenFolder(folder);
        try
        {
            var view = await OpenWithRowsAsync(Path.Combine(folder, "daml", "Main.daml"), expectedRows: 1);
            await ShowResultsOfAsync(view, "setup");
            var browser = await BrowserAsync("Script: setup", view);
            await ResultsWindow.WaitForTextAsync(browser, t => t.Contains("TV"));
            Assert.Equal(false, (bool?)await ResultsWindow.EvalAsync(browser, "document.body.classList.contains('hide_table')"));

            // The page's own switch, as its button would call it.
            await ResultsWindow.EvalAsync(browser, "toggle_view()");
            var saved = Path.Combine(folder, ".vs", "EquilibriumDamlTools", "view-state.json");
            var deadline = DateTime.UtcNow + Patience;
            while (DateTime.UtcNow < deadline && !(File.Exists(saved) && File.ReadAllText(saved).Contains("transaction")))
            {
                await Task.Delay(250);
            }
            Assert.True(File.Exists(saved) && File.ReadAllText(saved).Contains("transaction"), $"The chosen view wasn't saved to {saved}.");

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ResultsWindow.Close(ResultsWindow.Find("Script: setup")!);
            await ShowResultsOfAsync(view, "setup");
            var reopened = await BrowserAsync("Script: setup", view);
            await ResultsWindow.WaitForTextAsync(reopened, t => t.Contains("TV"));

            deadline = DateTime.UtcNow + Patience;
            bool? transaction = false;
            while (DateTime.UtcNow < deadline && transaction != true)
            {
                transaction = (bool?)await ResultsWindow.EvalAsync(reopened, "document.body.classList.contains('hide_table')");
                await Task.Delay(250);
            }
            Assert.True(transaction, "The reopened window shows the table, not the transactions chosen before.");
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ResultsWindow.CloseAll();
            Ide.CloseAllDocuments();
            await Ide.CloseFolderAsync();
        }
    }

    // The page is shown, not trusted: it can't fetch from the network, open windows or go to
    // another address, whatever its script tries.
    [IdeFact(MinVersion = VisualStudioVersion.VS18, MaxVersion = VisualStudioVersion.VS18, Timeout = 6 * 60), Trait("Category", "Integration"), Trait("RequiresDaml", "true")]
    public async Task The_results_page_can_reach_nothing_outside_itself()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        ResultsWindow.CloseAll();
        var folder = Ide.CopySample("single-package");
        Ide.OpenFolder(folder);
        try
        {
            var view = await OpenWithRowsAsync(Path.Combine(folder, "daml", "Main.daml"), expectedRows: 1);
            await ShowResultsOfAsync(view, "setup");
            var browser = await BrowserAsync("Script: setup", view);
            await ResultsWindow.WaitForTextAsync(browser, t => t.Contains("TV"));
            var page = (string?)await ResultsWindow.EvalAsync(browser, "location.href");

            // no-cors: on a connected machine a request that is let through resolves (opaque), so
            // 'refused' comes from the page's policy or our filter, not from CORS.
            await ResultsWindow.EvalAsync(browser, "window.__fetch = 'pending'; fetch('https://example.com/', { mode: 'no-cors' }).then(r => window.__fetch = 'status ' + r.status, () => window.__fetch = 'refused');");
            Assert.Equal("null", (string?)await ResultsWindow.EvalAsync(browser, "String(window.open('https://example.com/'))"));
            await ResultsWindow.EvalAsync(browser, "location.href = 'https://example.com/'");
            await Ide.UntilAsync(async () => (string?)await ResultsWindow.EvalAsync(browser, "window.__fetch") != "pending", TimeSpan.FromSeconds(30));
            // A navigation that got through would take a moment longer than the refused fetch.
            await Task.Delay(TimeSpan.FromSeconds(1));

            Assert.Equal("refused", (string?)await ResultsWindow.EvalAsync(browser, "window.__fetch"));
            Assert.Equal(page, (string?)await ResultsWindow.EvalAsync(browser, "location.href"));
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ResultsWindow.CloseAll();
            Ide.CloseAllDocuments();
            await Ide.CloseFolderAsync();
        }
    }

    // Without a mouse: the jumps between contracts take the keyboard and land on the contract, and
    // a screen reader gets the words behind the S, O and W of the disclosure cells.
    [IdeFact(MinVersion = VisualStudioVersion.VS18, MaxVersion = VisualStudioVersion.VS18, Timeout = 6 * 60), Trait("Category", "Integration"), Trait("RequiresDaml", "true")]
    public async Task The_results_page_works_from_the_keyboard_and_names_its_disclosure_cells()
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        ResultsWindow.CloseAll();
        var folder = Ide.CopySample("single-package");
        Ide.OpenFolder(folder);
        try
        {
            var view = await OpenWithRowsAsync(Path.Combine(folder, "daml", "Main.daml"), expectedRows: 1);
            await ShowResultsOfAsync(view, "setup");
            var browser = await BrowserAsync("Script: setup", view);
            await ResultsWindow.WaitForTextAsync(browser, t => t.Contains("TV"));

            var names = (string?)await ResultsWindow.EvalAsync(browser,
                "Array.from(new Set(Array.from(document.querySelectorAll('td.disclosure.disclosed')).map(c => c.getAttribute('aria-label')))).sort().join(',')");
            Assert.Equal("Observer,Signatory,Witness", names);

            // The jumps live in the transaction view; the view the page opens with is put back after.
            await ResultsWindow.EvalAsync(browser, "toggle_view()");
            try
            {
                var pressed = (string?)await ResultsWindow.EvalAsync(browser, """
                    (() => { const jump = Array.from(document.querySelectorAll('.da-hl-link')).find(l => (l.getAttribute('onclick') || '').includes("'n#1:0'"));
                             if (!jump) return 'no jump to #1:0';
                             if (jump.tabIndex !== 0 || jump.getAttribute('role') !== 'link') return 'not a link: tabindex ' + jump.tabIndex + ', role ' + jump.getAttribute('role');
                             jump.focus();
                             if (document.activeElement !== jump) return 'the jump took no focus';
                             jump.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
                             return 'pressed'; })()
                    """);
                Assert.Equal("pressed", pressed);

                var landed = "";
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
                while (DateTime.UtcNow < deadline && landed != "n#1:0")
                {
                    await Task.Delay(200);
                    landed = (string?)await ResultsWindow.EvalAsync(browser, "document.activeElement ? document.activeElement.id : ''") ?? "";
                }
                Assert.Equal("n#1:0", landed);
            }
            finally
            {
                await ResultsWindow.EvalAsync(browser, "toggle_view()");
            }
        }
        finally
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ResultsWindow.CloseAll();
            Ide.CloseAllDocuments();
            await Ide.CloseFolderAsync();
        }
    }

    private static async Task<IWpfTextView> OpenWithRowsAsync(string path, int expectedRows)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var view = Ide.OpenFile(path);
        await Ide.WaitForServerAsync(ready: true, ServerStart);
        var deadline = DateTime.UtcNow + Patience;
        while (DateTime.UtcNow < deadline)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            // Rows are drawn only for lines on screen; all the samples here fit.
            if (view.GetAdornmentLayer(LensLayer).Elements.Count >= expectedRows)
            {
                return view;
            }
            await Task.Delay(500);
        }
        Assert.Fail($"Only {view.GetAdornmentLayer(LensLayer).Elements.Count} of {expectedRows} lens rows appeared in {Path.GetFileName(path)} within {Patience.TotalSeconds:0} s of the server being ready.");
        return view;
    }

    // Every piece of text drawn inside the element, whoever drew it; the editor's own text is not
    // among them, it is drawn as lines rather than text blocks.
    private static List<string> TextsIn(DependencyObject root)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var texts = new List<string>();
        var pending = new Stack<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var element = pending.Pop();
            if (element is TextBlock block)
            {
                texts.Add(new System.Windows.Documents.TextRange(block.ContentStart, block.ContentEnd).Text);
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            {
                pending.Push(VisualTreeHelper.GetChild(element, i));
            }
        }
        return texts;
    }

    // The menu command, with the caret in the script's body.
    private static async Task ShowResultsOfAsync(IWpfTextView view, string script)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var snapshot = view.TextBuffer.CurrentSnapshot;
        var declaration = snapshot.Lines.First(l => l.GetText().StartsWith(script + " =", StringComparison.Ordinal) || l.GetText().StartsWith(script + " :", StringComparison.Ordinal));
        Ide.Dte().Documents.Item(Path.GetFileName(view.TextBuffer.Properties.GetProperty<ITextDocument>(typeof(ITextDocument)).FilePath)).Activate();
        view.Caret.MoveTo(declaration.End);
        Ide.RunDamlCommand(ShowScriptResultsAtCaret);
    }

    // What the user would look at when nothing opens: the status bar, where the rows are, and
    // what the extension and Visual Studio logged.
    private static async Task<string> DiagnosticsAsync(IWpfTextView? view)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        var rows = view is null
            ? "no view"
            : string.Join(", ", view.GetAdornmentLayer(LensLayer).Elements
                .Where(e => e.VisualSpan is not null)
                .Select(e => e.VisualSpan!.Value.Snapshot.GetLineNumberFromPosition(e.VisualSpan.Value.Start))
                .Distinct());
        return $"Status bar: '{Ide.Dte().StatusBar.Text}'. Rows on lines (0-based): {rows}. "
            + $"Caret on line {(view is null ? -1 : view.Caret.Position.BufferPosition.GetContainingLine().LineNumber)}.{Environment.NewLine}"
            + $"EQ Daml Tools pane:{Environment.NewLine}{Ide.PaneText("EQ Daml Tools", 3000)}{Environment.NewLine}"
            + $"Extensions pane:{Environment.NewLine}{Ide.PaneText("Extensions", 3000)}";
    }

    private static async Task<WebView2> BrowserAsync(string caption, IWpfTextView? view = null)
    {
        var frame = await ResultsWindow.WaitForAsync(caption);
        Assert.True(frame is not null, $"No results window titled '{caption}' opened. " + await DiagnosticsAsync(view));
        var browser = await ResultsWindow.BrowserOfAsync(frame!);
        Assert.True(browser is not null, $"The '{caption}' window has no browser running.");
        return browser!;
    }
}
