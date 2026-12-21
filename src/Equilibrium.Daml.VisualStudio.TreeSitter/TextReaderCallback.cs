using System;
using System.Runtime.InteropServices;
using Equilibrium.Daml.VisualStudio.Core.Syntax.Tree;

namespace Equilibrium.Daml.VisualStudio.TreeSitter;

/// <summary>
/// Hands a text to the native parser through one small pinned buffer. What it returned last stays
/// valid until the next call, as the parser expects. An exception from the text never reaches
/// native code: it is kept, the parser is told the text has ended, and the caller gets it after.
/// </summary>
internal sealed unsafe class TextReaderCallback : IDisposable
{
    private readonly char[] _buffer;
    private GCHandle _pin;
    private ITextSource? _text;

    /// <param name="bufferSize">The buffer's length in UTF-16 units; at least 2, for a surrogate pair.</param>
    public TextReaderCallback(int bufferSize)
    {
        _buffer = new char[bufferSize];
        _pin = GCHandle.Alloc(_buffer, GCHandleType.Pinned);
        Callback = Read;
        Pointer = Marshal.GetFunctionPointerForDelegate(Callback);
    }

    /// <summary>The delegate behind <see cref="Pointer"/>, held so it isn't collected.</summary>
    public NativeMethods.ReadCallback Callback { get; }

    public IntPtr Pointer { get; }

    /// <summary>What reading the text threw, if it did.</summary>
    public Exception? Failure { get; private set; }

    /// <summary>Takes the text to read next; null when done, so the text isn't kept alive.</summary>
    public void Use(ITextSource? text)
    {
        _text = text;
        Failure = null;
    }

    public void Dispose()
    {
        if (_pin.IsAllocated)
        {
            _pin.Free();
        }
    }

    private IntPtr Read(IntPtr payload, uint byteIndex, NativeMethods.Point position, uint* bytesRead)
    {
        *bytesRead = 0;
        var start = _pin.AddrOfPinnedObject();
        try
        {
            var index = (int)(byteIndex / 2);
            if (_text is null || Failure is not null || index >= _text.Length)
            {
                return start;
            }
            var count = Math.Min(_buffer.Length, _text.Length - index);
            _text.CopyTo(index, _buffer, count);
            // The two halves of a character go together.
            if (count > 1 && index + count < _text.Length && char.IsHighSurrogate(_buffer[count - 1]))
            {
                count--;
            }
            *bytesRead = (uint)count * 2;
        }
#pragma warning disable CA1031 // Nothing managed may unwind through the native parser.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Failure = e;
        }
        return start;
    }
}
