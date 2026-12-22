using Equilibrium.Daml.VisualStudio.Core.Syntax;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Microsoft.VisualStudio.Text;

namespace Equilibrium.Daml.VisualStudio.Editing;

/// <summary>Editor snapshots and their changes in the line terms the syntax caches work in.</summary>
internal static class SnapshotText
{
    /// <summary>The lines of <paramref name="snapshot"/>, read on demand.</summary>
    public static ILineSource Lines(ITextSnapshot snapshot) => new SnapshotLines(snapshot);

    /// <summary>
    /// All of one version's changes as a single line edit: from the first changed line to the
    /// last, with the line count difference for matching up the lines below.
    /// </summary>
    public static LineEdit Edit(TextContentChangedEventArgs e)
    {
        var changes = e.Changes;
        // Reloading unchanged text (including encoding detection) can advance the version
        // without any text changes. Refresh the caches without indexing an empty list.
        if (changes.Count == 0)
        {
            return new LineEdit(0, e.After.LineCount - 1, e.After.LineCount - e.Before.LineCount);
        }
        var firstLine = e.Before.GetLineNumberFromPosition(changes[0].OldPosition);
        var lastLine = e.After.GetLineNumberFromPosition(changes[changes.Count - 1].NewEnd);
        return new LineEdit(firstLine, lastLine, e.After.LineCount - e.Before.LineCount);
    }

    /// <summary>The snapshot as a version of the text, for the syntax tree.</summary>
    public static TextVersion Version(ITextSnapshot snapshot) => new(snapshot.Version.VersionNumber, new SnapshotSource(snapshot), snapshot.LineCount);

    /// <summary>The snapshot a version from <see cref="Version"/> stands for.</summary>
    public static ITextSnapshot Snapshot(TextVersion version) => ((SnapshotSource)version.Text).Snapshot;

    private sealed class SnapshotSource(ITextSnapshot snapshot) : ITextSource
    {
        public ITextSnapshot Snapshot => snapshot;

        public int Length => snapshot.Length;

        public void CopyTo(int position, char[] destination, int count) => snapshot.CopyTo(position, destination, 0, count);
    }

    private sealed class SnapshotLines(ITextSnapshot snapshot) : ILineSource
    {
        public int LineCount => snapshot.LineCount;

        public string GetLineText(int line) => snapshot.GetLineFromLineNumber(line).GetText();
    }
}
