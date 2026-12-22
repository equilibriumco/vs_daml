using System;
using System.Collections.Generic;

namespace Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

/// <summary>Turns the changes between versions into what a syntax tree has to be told.</summary>
public static class TextSteps
{
    /// <summary>
    /// The changes of one step, the last in the text first. Told in that order, none moves the
    /// place of one still to come, so each can be given as the text before the step has it.
    /// </summary>
    public static IReadOnlyList<TextChange> Changes(TextStep step)
    {
        if (step is null)
        {
            throw new ArgumentNullException(nameof(step));
        }
        var replacements = step.Replacements;
        var oldEdges = new int[replacements.Count * 2];
        var newEdges = new int[replacements.Count * 2];
        var shift = 0;
        for (var i = 0; i < replacements.Count; i++)
        {
            var (start, oldLength, newLength) = replacements[i];
            oldEdges[2 * i] = start;
            oldEdges[(2 * i) + 1] = start + oldLength;
            newEdges[2 * i] = start + shift;
            newEdges[(2 * i) + 1] = start + shift + newLength;
            shift += newLength - oldLength;
        }
        var oldPositions = Positions(step.Before.Text, oldEdges);
        var newPositions = Positions(step.After.Text, newEdges);

        var changes = new TextChange[replacements.Count];
        for (var i = 0; i < changes.Length; i++)
        {
            var (start, oldLength, newLength) = replacements[i];
            var from = oldPositions[2 * i];
            // Where the new piece ends if it is put in before anything above it changes.
            var lines = newPositions[(2 * i) + 1].Line - newPositions[2 * i].Line;
            var newEnd = lines == 0
                ? new TextPosition(from.Line, from.Column + newLength)
                : new TextPosition(from.Line + lines, newPositions[(2 * i) + 1].Column);
            changes[changes.Length - 1 - i] = new TextChange(start, start + oldLength, start + newLength, from, oldPositions[(2 * i) + 1], newEnd);
        }
        return changes;
    }

    /// <summary>
    /// The piece of the final text that holds everything the changes touched. The changes are in the
    /// order they were made, each in the text the one before left; null when there are none.
    /// </summary>
    public static TextRange? Touched(IEnumerable<TextChange> changes)
    {
        if (changes is null)
        {
            throw new ArgumentNullException(nameof(changes));
        }
        (int Start, int End)? touched = null;
        foreach (var change in changes)
        {
            var (start, end) = touched ?? (change.Start, change.OldEnd);
            // What lies after the change moves with it; what the change overlaps grows to hold it.
            end = Math.Max(end, change.OldEnd) + change.NewEnd - change.OldEnd;
            touched = (Math.Min(start, change.Start), end);
        }
        return touched is { } t ? new TextRange(t.Start, t.End - t.Start) : null;
    }

    // Lines are counted by \n alone, as the parser counts them; an editor may break lines elsewhere too.
    private static TextPosition[] Positions(ITextSource text, int[] ascending)
    {
        var result = new TextPosition[ascending.Length];
        var buffer = new char[4096];
        var (index, line, lineStart, next) = (0, 0, 0, 0);
        while (next < ascending.Length)
        {
            var count = Math.Min(buffer.Length, text.Length - index);
            text.CopyTo(index, buffer, count);
            for (var i = 0; i <= count && next < ascending.Length; i++)
            {
                // The end of this piece is the start of the next one, but for the end of the text.
                if (i == count && index + count < text.Length)
                {
                    break;
                }
                while (next < ascending.Length && ascending[next] == index + i)
                {
                    result[next++] = new TextPosition(line, index + i - lineStart);
                }
                if (i < count && buffer[i] == '\n')
                {
                    line++;
                    lineStart = index + i + 1;
                }
            }
            index += count;
            if (count == 0 && next < ascending.Length)
            {
                throw new ArgumentException("A change lies outside of the text.");
            }
        }
        return result;
    }
}
