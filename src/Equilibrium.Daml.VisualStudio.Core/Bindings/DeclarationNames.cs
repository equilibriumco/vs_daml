using System;

namespace Equilibrium.Daml.VisualStudio.Core.Bindings;

/// <summary>
/// The names C# code uses for generated declarations, for a quick guess at whether the name at a
/// place in the code may stand for Daml before the compiler has been asked.
/// </summary>
public static class DeclarationNames
{
    /// <summary>
    /// The name code refers to the declaration <paramref name="declarationId"/> by: the last part of
    /// its documentation comment ID, without parameters or the number of type parameters. Null for
    /// a declaration code doesn't name, such as a constructor, which is written as its type.
    /// </summary>
    public static string? SimpleNameOf(string declarationId)
    {
        if (declarationId is null)
        {
            throw new ArgumentNullException(nameof(declarationId));
        }
        var start = declarationId.Length > 1 && declarationId[1] == ':' ? 2 : 0;
        var end = declarationId.IndexOf('(', start);
        if (end < 0)
        {
            end = declarationId.Length;
        }
        var lastDot = declarationId.LastIndexOf('.', end - 1, end - start);
        var nameStart = lastDot < 0 ? start : lastDot + 1;
        var arity = declarationId.IndexOf('`', nameStart, end - nameStart);
        if (arity >= 0)
        {
            end = arity;
        }
        var name = declarationId.Substring(nameStart, end - nameStart);
        return name.Length == 0 || name[0] == '#' ? null : name;
    }

    /// <summary>
    /// The identifier <paramref name="position"/> of <paramref name="text"/> is in or right
    /// after, the way a caret sits on a name; null when there is none.
    /// </summary>
    public static string? IdentifierAt(string text, int position)
    {
        if (text is null)
        {
            throw new ArgumentNullException(nameof(text));
        }
        if (position < 0 || position > text.Length)
        {
            return null;
        }
        var start = position;
        while (start > 0 && IsIdentifierPart(text[start - 1]))
        {
            start--;
        }
        var end = position;
        while (end < text.Length && IsIdentifierPart(text[end]))
        {
            end++;
        }
        return end == start || char.IsDigit(text[start]) ? null : text.Substring(start, end - start);
    }

    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';
}
