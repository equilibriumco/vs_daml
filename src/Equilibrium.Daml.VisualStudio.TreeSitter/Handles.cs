using System;
using Microsoft.Win32.SafeHandles;

namespace Equilibrium.Daml.VisualStudio.TreeSitter;

// One handle for each kind of native object. A call that gets a handle keeps the object alive until
// it returns, even when another thread disposes it meanwhile; what nobody disposed, the finalizer frees.

internal sealed class ParserHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    protected override bool ReleaseHandle()
    {
        NativeMethods.ts_parser_delete(handle);
        return true;
    }
}

internal sealed class TreeHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    protected override bool ReleaseHandle()
    {
        NativeMethods.ts_tree_delete(handle);
        return true;
    }
}

internal sealed class QueryHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    protected override bool ReleaseHandle()
    {
        NativeMethods.ts_query_delete(handle);
        return true;
    }
}

internal sealed class QueryCursorHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    protected override bool ReleaseHandle()
    {
        NativeMethods.ts_query_cursor_delete(handle);
        return true;
    }
}

/// <summary>
/// Keeps a native object alive over several calls, for pointers into it that the runtime can't see:
/// a node points into its tree, a running cursor into its query and tree.
/// </summary>
internal readonly ref struct HandleLease
{
    private readonly SafeHandleZeroOrMinusOneIsInvalid _handle;

    /// <summary>Takes the lease; throws <see cref="ObjectDisposedException"/> when the object is gone.</summary>
    public HandleLease(SafeHandleZeroOrMinusOneIsInvalid handle)
    {
        var added = false;
        handle.DangerousAddRef(ref added);
        _handle = handle;
    }

    public IntPtr Pointer => _handle.DangerousGetHandle();

    public void Dispose() => _handle.DangerousRelease();
}
