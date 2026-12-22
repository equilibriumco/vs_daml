using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Shouldly;
using Xunit;

namespace Equilibrium.Daml.VisualStudio.Core.Tests.Syntax.Tree;

public class TextStepsTests
{
    [Fact, Trait("Category", "Unit")]
    public void Changes_come_last_first_with_the_positions_the_text_has_before_the_step()
    {
        // "bb" becomes two lines, "d" goes, "f" grows.
        var step = Step("aa bb\ncc d\nee f", "aa x\ny\ncc \nee ffff", (3, 2, 3), (9, 1, 0), (14, 1, 4));

        TextSteps.Changes(step).ShouldBe(
        [
            new TextChange(14, 15, 18, At(2, 3), At(2, 4), At(2, 7)),
            new TextChange(9, 10, 9, At(1, 3), At(1, 4), At(1, 3)),
            new TextChange(3, 5, 6, At(0, 3), At(0, 5), At(1, 1)),
        ]);
    }

    [Theory, Trait("Category", "Unit")]
    // Only \n starts a line for the parser: \r\n does, a \r alone and the Unicode separator don't.
    [InlineData("a\r\nbX", 4, 1, 1)]
    [InlineData("a\rbX", 3, 0, 3)]
    [InlineData("a\u2028bX", 3, 0, 3)]
    [InlineData("\U0001F422X", 2, 0, 2)]
    public void Lines_are_counted_as_the_parser_counts_them(string text, int start, int line, int column)
    {
        var change = TextSteps.Changes(Step(text, text.Remove(start, 1), (start, 1, 0))).ShouldHaveSingleItem();

        change.StartPosition.ShouldBe(At(line, column));
        change.OldEndPosition.ShouldBe(At(line, column + 1));
        change.NewEndPosition.ShouldBe(At(line, column));
    }

    [Fact, Trait("Category", "Unit")]
    public void Positions_hold_in_a_text_longer_than_one_reading_and_at_its_very_end()
    {
        // The buffer takes 4096 units, so edits lie on its edge, just after it and at the end.
        var line = new string('x', 63) + "\n";
        var text = string.Concat(Enumerable.Repeat(line, 200));
        var after = text.Insert(text.Length, "end").Insert(4097, "\n").Insert(4096, "ab");

        TextSteps.Changes(Step(text, after, (4096, 0, 2), (4097, 0, 1), (text.Length, 0, 3))).ShouldBe(
        [
            new TextChange(text.Length, text.Length, text.Length + 3, At(200, 0), At(200, 0), At(200, 3)),
            new TextChange(4097, 4097, 4098, At(64, 1), At(64, 1), At(65, 0)),
            new TextChange(4096, 4096, 4098, At(64, 0), At(64, 0), At(64, 2)),
        ]);
    }

    [Fact, Trait("Category", "Unit")]
    public void A_change_outside_of_the_text_is_an_error() =>
        Should.Throw<ArgumentException>(() => TextSteps.Changes(Step("ab", "ab", (3, 0, 0))));

    [Fact, Trait("Category", "Unit")]
    public void Told_one_after_another_the_changes_give_the_text_after()
    {
        var random = new Random(20261221);
        for (var round = 0; round < 500; round++)
        {
            var before = RandomText(random, 60);
            var replacements = new List<TextReplacement>();
            var after = new StringBuilder();
            var inserted = new List<string>();
            var position = 0;
            while (position < before.Length && replacements.Count < 5)
            {
                var start = random.Next(position, before.Length + 1);
                var length = random.Next(0, Math.Min(6, before.Length - start) + 1);
                var text = RandomText(random, 6);
                after.Append(before, position, start - position).Append(text);
                replacements.Add(new TextReplacement(start, length, text.Length));
                inserted.Add(text);
                // At least one unit in between: replacements that touch are one.
                position = start + length + 1;
                if (position <= before.Length) { after.Append(before, position - 1, 1); }
            }
            if (position < before.Length) { after.Append(before, position, before.Length - position); }

            var changes = TextSteps.Changes(new TextStep(Version(1, before), Version(2, after.ToString()), replacements));

            var current = before;
            for (var i = 0; i < changes.Count; i++)
            {
                var change = changes[i];
                change.StartPosition.ShouldBe(PositionIn(current, change.Start));
                change.OldEndPosition.ShouldBe(PositionIn(current, change.OldEnd));
                current = current.Remove(change.Start, change.OldEnd - change.Start).Insert(change.Start, inserted[inserted.Count - 1 - i]);
                change.NewEndPosition.ShouldBe(PositionIn(current, change.NewEnd));
            }
            current.ShouldBe(after.ToString());
        }
    }

    [Fact, Trait("Category", "Unit")]
    public void What_was_touched_moves_with_the_changes_before_it()
    {
        TextSteps.Touched([]).ShouldBeNull();
        // Ten in, then three more in front of it.
        TextSteps.Touched([Change(5, 5, 15), Change(0, 0, 3)]).ShouldBe(new TextRange(0, 18));
        // The second change takes away part of what the first put in.
        TextSteps.Touched([Change(5, 5, 15), Change(10, 20, 10)]).ShouldBe(new TextRange(5, 5));
        // A deletion touches a place without length.
        TextSteps.Touched([Change(4, 9, 4)]).ShouldBe(new TextRange(4, 0));
        TextSteps.Touched([Change(2, 3, 3), Change(8, 9, 9)]).ShouldBe(new TextRange(2, 7));
    }

    [Fact, Trait("Category", "Unit")]
    public void The_history_gives_every_step_between_two_versions_or_none()
    {
        var history = new TextHistory();
        history.Add(Between(1, 2));
        history.Add(Between(2, 3));
        history.Add(Between(3, 4));

        history.Between(1, 4)!.Select(s => s.After.Number).ShouldBe([2L, 3L, 4L]);
        history.Between(2, 3)!.ShouldHaveSingleItem();
        history.Between(4, 4)!.ShouldBeEmpty();
        history.Between(0, 4).ShouldBeNull();
        history.Between(1, 5).ShouldBeNull();
        history.Between(3, 2).ShouldBeNull();

        history.ForgetUpTo(3);
        history.Between(1, 4).ShouldBeNull();
        history.Between(3, 4)!.ShouldHaveSingleItem();
    }

    [Fact, Trait("Category", "Unit")]
    public void A_missing_step_or_too_many_changes_break_the_history()
    {
        var history = new TextHistory();
        history.Add(Between(1, 2));
        history.Add(Between(3, 4));
        history.Between(1, 4).ShouldBeNull();
        history.Between(3, 4).ShouldNotBeNull();

        history.Add(Between(4, 5, TextHistory.MaxReplacements));
        history.Between(4, 5).ShouldBeNull();
        history.Add(Between(5, 6));
        history.Between(5, 6).ShouldNotBeNull();
    }

    private static TextStep Between(long from, long to, int replacements = 1) =>
        new(Version(from, ""), Version(to, ""), new TextReplacement[replacements]);

    private static TextStep Step(string before, string after, params (int Start, int Old, int New)[] replacements) =>
        new(Version(1, before), Version(2, after), [.. replacements.Select(r => new TextReplacement(r.Start, r.Old, r.New))]);

    private static TextVersion Version(long number, string text) => new(number, new StringTextSource(text), 1);

    private static TextPosition At(int line, int column) => new(line, column);

    private static TextChange Change(int start, int oldEnd, int newEnd) => new(start, oldEnd, newEnd, default, default, default);

    private static TextPosition PositionIn(string text, int index)
    {
        var before = text.Substring(0, index);
        return new TextPosition(before.Count(c => c == '\n'), index - (before.LastIndexOf('\n') + 1));
    }

    private static string RandomText(Random random, int length) =>
        string.Concat(Enumerable.Range(0, random.Next(length)).Select(_ => "ab \n\r"[random.Next(5)]));
}
