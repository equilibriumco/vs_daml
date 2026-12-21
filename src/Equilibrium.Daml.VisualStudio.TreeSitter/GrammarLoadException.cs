using System;

namespace Equilibrium.Daml.VisualStudio.TreeSitter;

/// <summary>Why the native parser can't be used.</summary>
public enum GrammarLoadFailure
{
    /// <summary>The process isn't x64, the only architecture the library is built for.</summary>
    WrongProcess,

    /// <summary>There is no library at the path.</summary>
    NotFound,

    /// <summary>The file isn't an x64 library.</summary>
    WrongArchitecture,

    /// <summary>Windows couldn't load the library for another reason.</summary>
    LoadFailed,

    /// <summary>The library loaded isn't the Daml grammar, or an older build without a function used here.</summary>
    NotTheGrammar,

    /// <summary>Another <c>daml_ts.dll</c>, from another folder, is in the process already.</summary>
    AnotherCopyLoaded,

    /// <summary>The grammar was generated for a parser runtime this code doesn't know.</summary>
    IncompatibleAbi,

    /// <summary>The library is of another version than the queries this assembly carries.</summary>
    VersionMismatch,
}

/// <summary>The native parser can't be used; the message says why, for a log.</summary>
public sealed class GrammarLoadException : Exception
{
    /// <summary>A failure of the given kind.</summary>
    public GrammarLoadException(GrammarLoadFailure failure, string message)
        : base(message) => Failure = failure;

    /// <summary>What went wrong.</summary>
    public GrammarLoadFailure Failure { get; }
}
