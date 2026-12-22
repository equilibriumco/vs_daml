using System;
using System.Collections.Generic;

namespace Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

/// <summary>
/// What a syntax tree says about the names in a piece of text, laid over the colours the lexer
/// gives. The lexer decides where every token is and what isn't a name: the tree can only say
/// what kind of name a name is, so comments, strings, keywords and numbers never depend on it.
/// </summary>
public sealed class TreeColors
{
    private const string Module = "module";

    // The captures by where they start.
    private readonly Dictionary<int, List<(int Length, int Pattern, string Name)>> _captures = [];

    /// <summary>Takes the matches of the highlight query for the text to colour.</summary>
    public TreeColors(IEnumerable<SyntaxMatch> matches)
    {
        if (matches is null)
        {
            throw new ArgumentNullException(nameof(matches));
        }
        foreach (var match in matches)
        {
            foreach (var capture in match.Captures)
            {
                if (!_captures.TryGetValue(capture.Start, out var here))
                {
                    _captures[capture.Start] = here = [];
                }
                here.Add((capture.Length, match.Pattern, capture.Name));
            }
        }
    }

    /// <summary>The classification a capture of the highlight query stands for; null when it says nothing about a name.</summary>
    public static string? ClassificationOf(string capture) => capture switch
    {
        // "error", "assertMsg", "debug" and the like are functions with a colour of their own in other editors.
        "function" or "function.call" or "function.method" or "keyword.exception" or "keyword.debug" => DamlClassificationNames.Function,
        "constructor" => DamlClassificationNames.Constructor,
        "variable.member" => DamlClassificationNames.Field,
        "variable.parameter" => DamlClassificationNames.Parameter,
        "variable" => DamlClassificationNames.Identifier,
        Module => DamlClassificationNames.Module,
        "type" => DamlClassificationNames.Type,
        _ => null,
    };

    /// <summary>The coloured spans of a line, in order, as <see cref="ClassificationMapper.SpansOf"/> gives them but for the names.</summary>
    /// <param name="line">The line with its tokens.</param>
    /// <param name="lineStart">Where the line starts in the text the captures are given for.</param>
    public IReadOnlyList<ClassifiedSpan> SpansOf(LineTokens line, int lineStart)
    {
        if (line is null)
        {
            throw new ArgumentNullException(nameof(line));
        }
        var spans = new List<ClassifiedSpan>(line.Tokens.Count);
        foreach (var token in line.Tokens)
        {
            if (ClassificationMapper.Map(token, line.Text.AsSpan()) is not { } classification)
            {
                continue;
            }
            switch (token.Kind)
            {
                case DamlTokenKind.VarId or DamlTokenKind.ConId:
                    spans.Add(new ClassifiedSpan(token.Start, token.Length, Refined(lineStart + token.Start, token.Length) ?? classification));
                    break;
                case DamlTokenKind.QualifiedName:
                    AddQualified(spans, token, line.Text, lineStart, classification);
                    break;
                default:
                    spans.Add(new ClassifiedSpan(token.Start, token.Length, classification));
                    break;
            }
        }
        return spans;
    }

    // DA.Map.insert is one token of the lexer, but to the tree a module and a name in it.
    private void AddQualified(List<ClassifiedSpan> spans, DamlToken token, string text, int lineStart, string classification)
    {
        var name = text.LastIndexOf('.', token.Start + token.Length - 1, token.Length) + 1;
        // An operator may have dots itself, as in Prelude.<.>: it keeps the lexer's one colour.
        if (classification == DamlClassificationNames.Operator || Best(lineStart + token.Start, token.Length)?.Name != Module)
        {
            spans.Add(new ClassifiedSpan(token.Start, token.Length, classification));
            return;
        }
        var refined = Refined(lineStart + name, token.Start + token.Length - name) ?? classification;
        if (refined == DamlClassificationNames.Module)
        {
            // The name of a module, in its header or an import.
            spans.Add(new ClassifiedSpan(token.Start, token.Length, refined));
            return;
        }
        spans.Add(new ClassifiedSpan(token.Start, name - token.Start, DamlClassificationNames.Module));
        spans.Add(new ClassifiedSpan(name, token.Start + token.Length - name, refined));
    }

    private string? Refined(int start, int length) => Best(start, length) is { } best ? ClassificationOf(best.Name) : null;

    // The capture of the token itself. One of a longer node that starts here too, a whole pattern or
    // declaration, isn't about the token. One may be shorter, though: the tree can be of the text
    // from before the last keystroke, which made the name longer. Of several, the query's last pattern wins.
    private (int Length, int Pattern, string Name)? Best(int start, int length)
    {
        if (!_captures.TryGetValue(start, out var here))
        {
            return null;
        }
        (int Length, int Pattern, string Name)? best = null;
        foreach (var capture in here)
        {
            if (capture.Length <= length && capture.Length > 0
                && (best is not { } b || capture.Length > b.Length || (capture.Length == b.Length && capture.Pattern >= b.Pattern)))
            {
                best = capture;
            }
        }
        return best;
    }
}
