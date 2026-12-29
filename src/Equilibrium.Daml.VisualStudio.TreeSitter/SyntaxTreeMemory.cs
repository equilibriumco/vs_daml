using System;
using System.Collections.Generic;
using System.Linq;

namespace Equilibrium.Daml.VisualStudio.TreeSitter;

/// <summary>
/// Keeps the trees of all open documents together within a limit. Over it, the documents nobody has
/// read for longest lose theirs, and get a new one when they are read again. A tree in use stays,
/// so documents that are all on screen may go over the limit.
/// </summary>
internal sealed class SyntaxTreeMemory
{
    // Native memory can't be asked for its size; measured, trees take 43 to 56 bytes for a character.
    private const int BytesPerCharacter = 64;
    private const long DefaultLimit = 128L * 1024 * 1024;
    private static readonly TimeSpan InUse = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly Dictionary<SyntaxTreeService, (long Bytes, DateTimeOffset Read)> _trees = [];
    private readonly long _limit;
    private readonly TimeProvider _time;

    public SyntaxTreeMemory()
        : this(DefaultLimit, TimeProvider.System)
    {
    }

    public SyntaxTreeMemory(long limit, TimeProvider time)
    {
        _limit = limit;
        _time = time;
    }

    /// <summary>The one for all documents of the process.</summary>
    public static SyntaxTreeMemory Shared { get; } = new();

    /// <summary>What the trees take, as estimated.</summary>
    public long Bytes
    {
        get
        {
            lock (_gate)
            {
                return _trees.Values.Sum(t => t.Bytes);
            }
        }
    }

    /// <summary>
    /// Notes the tree a document has now, by the length of its text, and names the documents that
    /// have to give up theirs. The caller tells them, without holding a lock.
    /// </summary>
    public IReadOnlyList<SyntaxTreeService> Add(SyntaxTreeService document, int length)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            _trees[document] = ((long)length * BytesPerCharacter, now);
            var bytes = _trees.Values.Sum(t => t.Bytes);
            if (bytes <= _limit)
            {
                return [];
            }
            var given = new List<SyntaxTreeService>();
            foreach (var tree in _trees.Where(t => now - t.Value.Read >= InUse).OrderBy(t => t.Value.Read).ToList())
            {
                _trees.Remove(tree.Key);
                given.Add(tree.Key);
                bytes -= tree.Value.Bytes;
                if (bytes <= _limit)
                {
                    break;
                }
            }
            return given;
        }
    }

    /// <summary>Notes that a document's tree is being read.</summary>
    public void Read(SyntaxTreeService document)
    {
        lock (_gate)
        {
            if (_trees.TryGetValue(document, out var tree))
            {
                _trees[document] = (tree.Bytes, _time.GetUtcNow());
            }
        }
    }

    /// <summary>Notes that a document has no tree any more.</summary>
    public void Remove(SyntaxTreeService document)
    {
        lock (_gate)
        {
            _trees.Remove(document);
        }
    }
}
