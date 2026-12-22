using System;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

namespace Equilibrium.Daml.VisualStudio.TreeSitter;

/// <summary>
/// Parses Daml text into trees. The owner disposes it. It works for one caller at a time: use it
/// from one thread at once and don't dispose it during a parse.
/// </summary>
public sealed class DamlParser : IDisposable
{
    private const int DefaultBufferSize = 4096;

    private readonly ParserHandle _parser;
    private readonly TextReaderCallback _reader;
    private readonly NativeMethods.ProgressCallback _progress;
    private readonly IntPtr _progressPointer;
    private readonly Stopwatch _clock = new();
    private TimeSpan _budget;
    private CancellationToken _cancellation;

    /// <summary>A parser for the loaded grammar.</summary>
    public DamlParser(DamlGrammar grammar)
        : this(grammar, DefaultBufferSize)
    {
    }

    internal DamlParser(DamlGrammar grammar, int bufferSize)
    {
        if (grammar is null)
        {
            throw new ArgumentNullException(nameof(grammar));
        }
        _parser = NativeHandle.New(NativeMethods.ts_parser_new());
        if (!NativeMethods.ts_parser_set_language(_parser, grammar.Language))
        {
            _parser.Dispose();
            throw new GrammarLoadException(GrammarLoadFailure.IncompatibleAbi, "The parser doesn't take the grammar.");
        }
        _reader = new TextReaderCallback(bufferSize);
        _progress = _ => ShouldStop() ? (byte)1 : (byte)0;
        _progressPointer = Marshal.GetFunctionPointerForDelegate(_progress);
    }

    /// <summary>Parses a whole text.</summary>
    /// <param name="text">The text.</param>
    /// <param name="oldTree">
    /// The tree of an earlier version, told of every change since (<see cref="DamlTree.Edit"/>), to
    /// reuse what didn't change; it is only read. Null to parse from scratch.
    /// </param>
    /// <param name="budget">The time after which to give up.</param>
    /// <param name="cancellationToken">Stops the parse.</param>
    /// <returns>The tree, which the caller disposes; null when the time ran out.</returns>
    /// <exception cref="OperationCanceledException">The parse was cancelled.</exception>
    public DamlTree? Parse(ITextSource text, DamlTree? oldTree, TimeSpan budget, CancellationToken cancellationToken)
    {
        if (text is null)
        {
            throw new ArgumentNullException(nameof(text));
        }
        if (text.Length > int.MaxValue / 2)
        {
            throw new ArgumentException("The text is too long to parse.", nameof(text));
        }
        cancellationToken.ThrowIfCancellationRequested();

        _budget = budget;
        _cancellation = cancellationToken;
        _reader.Use(text);
        _clock.Restart();
        TreeHandle tree;
        Exception? failure;
        try
        {
            tree = Run(oldTree);
            failure = _reader.Failure;
        }
        finally
        {
            _reader.Use(null);
            _cancellation = default;
        }

        if (failure is not null)
        {
            Abandon(tree);
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        if (tree.IsInvalid)
        {
            Abandon(tree);
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        return new DamlTree(tree);
    }

    /// <summary>Frees the native parser. Trees it made live on.</summary>
    public void Dispose()
    {
        _parser.Dispose();
        _reader.Dispose();
    }

    private TreeHandle Run(DamlTree? oldTree)
    {
        var input = new NativeMethods.Input { Read = _reader.Pointer, Encoding = NativeMethods.Utf16LittleEndian };
        var options = new NativeMethods.ParseOptions { Progress = _progressPointer };
        try
        {
            if (oldTree is null)
            {
                return NativeHandle.New(NativeMethods.ts_parser_parse_with_options(_parser, IntPtr.Zero, input, options));
            }
            using var old = new HandleLease(oldTree.Handle);
            return NativeHandle.New(NativeMethods.ts_parser_parse_with_options(_parser, old.Pointer, input, options));
        }
        finally
        {
            // Native code holds only pointers to the two delegates.
            GC.KeepAlive(this);
        }
    }

    // A parse that stopped would be taken up where it stopped by the next one, on another text.
    private void Abandon(TreeHandle tree)
    {
        tree.Dispose();
        NativeMethods.ts_parser_reset(_parser);
    }

    private bool ShouldStop() => _reader.Failure is not null || _cancellation.IsCancellationRequested || _clock.Elapsed > _budget;
}
