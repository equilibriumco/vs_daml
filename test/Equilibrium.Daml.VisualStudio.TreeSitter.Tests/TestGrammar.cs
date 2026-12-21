using System;
using System.IO;
using System.Threading;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;
using Shouldly;

namespace Equilibrium.Daml.VisualStudio.TreeSitter.Tests;

/// <summary>The library built with the solution, and short ways to parse with it.</summary>
internal static class TestGrammar
{
    public static readonly TimeSpan NoLimit = TimeSpan.FromMinutes(1);

    private static readonly Lazy<DamlGrammar> LazyInstance = new(() => DamlGrammar.Load(LibraryPath));

    /// <summary>Where the build puts the library; <c>scripts/build.ps1</c> makes it.</summary>
    public static string LibraryPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"native\x64\daml_ts.dll");

    public static DamlGrammar Instance => LazyInstance.Value;

    public static DamlTree Parse(this DamlParser parser, string text, DamlTree? oldTree = null) =>
        parser.Parse(new StringTextSource(text), oldTree, NoLimit, CancellationToken.None).ShouldNotBeNull();

    /// <summary>Replaces <paramref name="oldText"/>, which occurs in the text once, and says how the tree has to be told.</summary>
    public static (string Text, TextChange Change) Replace(string text, string oldText, string newText)
    {
        var start = text.IndexOf(oldText, StringComparison.Ordinal);
        start.ShouldBeGreaterThanOrEqualTo(0, oldText);
        var edited = text.Remove(start, oldText.Length).Insert(start, newText);
        var oldEnd = start + oldText.Length;
        var newEnd = start + newText.Length;
        return (edited, new TextChange(start, oldEnd, newEnd, PositionAt(text, start), PositionAt(text, oldEnd), PositionAt(edited, newEnd)));
    }

    private static TextPosition PositionAt(string text, int index)
    {
        var line = 0;
        var lineStart = 0;
        for (var i = 0; i < index; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }
        return new TextPosition(line, index - lineStart);
    }
}
