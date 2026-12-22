using System;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Equilibrium.Daml.VisualStudio.TreeSitter;

/// <summary>
/// A native object. A call that gets a handle keeps the object alive until it returns, even when
/// another thread disposes it meanwhile; what nobody disposed, the finalizer frees.
/// </summary>
internal abstract class NativeHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    private static int s_live;

    /// <summary>The native objects not freed yet, to find leaks by.</summary>
    public static int Live => Volatile.Read(ref s_live);

    /// <summary>Counts a new handle; every call that makes one passes it through here.</summary>
    public static T New<T>(T handle)
        where T : NativeHandle
    {
        if (!handle.IsInvalid)
        {
            Interlocked.Increment(ref s_live);
        }
        return handle;
    }

    protected abstract void Delete();

    protected sealed override bool ReleaseHandle()
    {
        Delete();
        Interlocked.Decrement(ref s_live);
        return true;
    }
}

internal sealed class ParserHandle : NativeHandle
{
    protected override void Delete() => NativeMethods.ts_parser_delete(handle);
}

internal sealed class TreeHandle : NativeHandle
{
    protected override void Delete() => NativeMethods.ts_tree_delete(handle);
}

internal sealed class QueryHandle : NativeHandle
{
    protected override void Delete() => NativeMethods.ts_query_delete(handle);
}

internal sealed class QueryCursorHandle : NativeHandle
{
    protected override void Delete() => NativeMethods.ts_query_cursor_delete(handle);
}

/// <summary>
/// Keeps a native object alive over several calls, for pointers into it that the runtime can't see:
/// a node points into its tree, a running cursor into its query and tree.
/// </summary>
internal readonly ref struct HandleLease
{
    private readonly NativeHandle _handle;

    /// <summary>Takes the lease; throws <see cref="ObjectDisposedException"/> when the object is gone.</summary>
    public HandleLease(NativeHandle handle)
    {
        var added = false;
        handle.DangerousAddRef(ref added);
        _handle = handle;
    }

    public IntPtr Pointer => _handle.DangerousGetHandle();

    public void Dispose() => _handle.DangerousRelease();
}
