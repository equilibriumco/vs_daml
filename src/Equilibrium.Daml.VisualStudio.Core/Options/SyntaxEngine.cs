namespace Equilibrium.Daml.VisualStudio.Core.Options;

/// <summary>What the editor features that need Daml's syntax work from.</summary>
public enum SyntaxEngine
{
    /// <summary>The extension's own lexer and layout rules.</summary>
    Lexer,

    /// <summary>The lexer, refined by the syntax tree of the native tree-sitter parser.</summary>
    TreeSitter,
}
