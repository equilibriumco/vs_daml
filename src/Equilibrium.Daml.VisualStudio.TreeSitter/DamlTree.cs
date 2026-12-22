using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

namespace Equilibrium.Daml.VisualStudio.TreeSitter;

/// <summary>
/// A syntax tree. Whoever got it from <see cref="DamlParser.Parse"/> or <see cref="Copy"/> disposes
/// it. Several threads may read a tree at once, but <see cref="Edit"/> changes it: edit only a copy
/// nobody else has.
/// </summary>
public sealed unsafe class DamlTree : IDisposable
{
    internal DamlTree(TreeHandle handle) => Handle = handle;

    /// <summary>Whether the text has an error anywhere.</summary>
    public bool HasError
    {
        get
        {
            using var lease = new HandleLease(Handle);
            return NativeMethods.ts_node_has_error(NativeMethods.ts_tree_root_node(Handle));
        }
    }

    internal TreeHandle Handle { get; }

    /// <summary>A tree of the caller's own; the two share their memory, so it costs next to nothing.</summary>
    public DamlTree Copy() => new(NativeHandle.New(NativeMethods.ts_tree_copy(Handle)));

    /// <summary>
    /// Tells the tree that its text changed, before the new text is parsed with it. Changes are told
    /// in the order they were made, each in the text the one before left.
    /// </summary>
    public void Edit(TextChange change)
    {
        var edit = new NativeMethods.InputEdit
        {
            StartByte = Bytes(change.Start),
            OldEndByte = Bytes(change.OldEnd),
            NewEndByte = Bytes(change.NewEnd),
            StartPoint = Point(change.StartPosition),
            OldEndPoint = Point(change.OldEndPosition),
            NewEndPoint = Point(change.NewEndPosition),
        };
        NativeMethods.ts_tree_edit(Handle, ref edit);
    }

    /// <summary>
    /// Where the structure of the text differs between this tree, told of the changes, and the tree
    /// parsed with it. The changed text itself need not be included.
    /// </summary>
    public IReadOnlyList<TextRange> ChangedRanges(DamlTree newTree)
    {
        if (newTree is null)
        {
            throw new ArgumentNullException(nameof(newTree));
        }
        var ranges = NativeMethods.ts_tree_get_changed_ranges(Handle, newTree.Handle, out var count);
        try
        {
            var result = new TextRange[count];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = Range(ranges[i].StartByte, ranges[i].EndByte);
            }
            return result;
        }
        finally
        {
            NativeMethods.daml_ts_free((IntPtr)ranges);
        }
    }

    /// <summary>The tree as an S-expression, for tests and logs.</summary>
    public override string ToString()
    {
        if (Handle.IsClosed)
        {
            return "(disposed)";
        }
        using var lease = new HandleLease(Handle);
        var text = NativeMethods.ts_node_string(NativeMethods.ts_tree_root_node(Handle));
        try
        {
            return Marshal.PtrToStringAnsi(text);
        }
        finally
        {
            NativeMethods.daml_ts_free(text);
        }
    }

    /// <summary>Frees this tree; copies live on.</summary>
    public void Dispose() => Handle.Dispose();

    // The parser counts bytes of UTF-16: two for each unit, in columns as well.
    internal static TextRange Range(uint startByte, uint endByte)
    {
        // A range that reaches the end of the text may be given as "to the last possible byte".
        var start = (int)(startByte / 2);
        return new TextRange(start, (int)(endByte / 2) - start);
    }

    internal static uint Bytes(int index) => checked((uint)index * 2);

    private static NativeMethods.Point Point(TextPosition position) => new() { Row = checked((uint)position.Line), Column = Bytes(position.Column) };
}
