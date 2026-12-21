using System;
using System.Runtime.InteropServices;

// For every DllImport here, kernel32 included.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace Equilibrium.Daml.VisualStudio.TreeSitter;

/// <summary>
/// The functions of <c>daml_ts.dll</c> this extension uses, as <c>tree_sitter/api.h</c> declares
/// them. They resolve to the module <see cref="DamlGrammar"/> loaded by its full path: Windows
/// takes a module of that name that is already in the process before it looks for a file, and the
/// search path is limited to the system folder, so a library lying in a project is never picked up.
/// </summary>
internal static unsafe class NativeMethods
{
    private const string Library = "daml_ts";
    private const CallingConvention C = CallingConvention.Cdecl;

    public const uint LoadWithAlteredSearchPath = 0x00000008;
    public const int Utf16LittleEndian = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public uint Row;
        public uint Column;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Range
    {
        public Point StartPoint;
        public Point EndPoint;
        public uint StartByte;
        public uint EndByte;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct InputEdit
    {
        public uint StartByte;
        public uint OldEndByte;
        public uint NewEndByte;
        public Point StartPoint;
        public Point OldEndPoint;
        public Point NewEndPoint;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Input
    {
        public IntPtr Payload;
        public IntPtr Read;
        public int Encoding;
        public IntPtr Decode;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ParseOptions
    {
        public IntPtr Payload;
        public IntPtr Progress;
    }

    /// <summary>A node, by value. It points into its tree and is good only while the tree is alive.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Node
    {
        public fixed uint Context[4];
        public IntPtr Id;
        public IntPtr Tree;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct QueryCapture
    {
        public Node Node;
        public uint Index;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct QueryMatch
    {
        public uint Id;
        public ushort PatternIndex;
        public ushort CaptureCount;
        public QueryCapture* Captures;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PredicateStep
    {
        public int Type;
        public uint ValueId;
    }

    /// <summary>Gives the text from a byte on; no bytes means the end.</summary>
    [UnmanagedFunctionPointer(C)]
    public delegate IntPtr ReadCallback(IntPtr payload, uint byteIndex, Point position, uint* bytesRead);

    /// <summary>Called now and then during a parse; anything but 0 stops it. A C <c>bool</c> is one byte.</summary>
    [UnmanagedFunctionPointer(C)]
    public delegate byte ProgressCallback(IntPtr state);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    public static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);

    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern IntPtr GetModuleHandleW(string name);

    [DllImport("kernel32", CharSet = CharSet.Ansi, BestFitMapping = false, ExactSpelling = true)]
    public static extern IntPtr GetProcAddress(IntPtr module, [MarshalAs(UnmanagedType.LPStr)] string name);

    [DllImport("kernel32", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool FreeLibrary(IntPtr module);

    [DllImport(Library, CallingConvention = C)]
    public static extern IntPtr tree_sitter_daml();

    [DllImport(Library, CallingConvention = C)]
    public static extern void daml_ts_free(IntPtr memory);

    [DllImport(Library, CallingConvention = C)]
    public static extern uint ts_language_abi_version(IntPtr language);

    [DllImport(Library, CallingConvention = C)]
    public static extern byte* ts_language_metadata(IntPtr language);

    [DllImport(Library, CallingConvention = C)]
    public static extern ParserHandle ts_parser_new();

    [DllImport(Library, CallingConvention = C)]
    public static extern void ts_parser_delete(IntPtr parser);

    [DllImport(Library, CallingConvention = C)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool ts_parser_set_language(ParserHandle parser, IntPtr language);

    [DllImport(Library, CallingConvention = C)]
    public static extern TreeHandle ts_parser_parse_with_options(ParserHandle parser, IntPtr oldTree, Input input, ParseOptions options);

    [DllImport(Library, CallingConvention = C)]
    public static extern void ts_parser_reset(ParserHandle parser);

    [DllImport(Library, CallingConvention = C)]
    public static extern TreeHandle ts_tree_copy(TreeHandle tree);

    [DllImport(Library, CallingConvention = C)]
    public static extern void ts_tree_delete(IntPtr tree);

    [DllImport(Library, CallingConvention = C)]
    public static extern void ts_tree_edit(TreeHandle tree, ref InputEdit edit);

    [DllImport(Library, CallingConvention = C)]
    public static extern Node ts_tree_root_node(TreeHandle tree);

    [DllImport(Library, CallingConvention = C)]
    public static extern Range* ts_tree_get_changed_ranges(TreeHandle oldTree, TreeHandle newTree, out uint length);

    [DllImport(Library, CallingConvention = C)]
    public static extern IntPtr ts_node_string(Node node);

    [DllImport(Library, CallingConvention = C)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool ts_node_has_error(Node node);

    [DllImport(Library, CallingConvention = C)]
    public static extern uint ts_node_start_byte(Node node);

    [DllImport(Library, CallingConvention = C)]
    public static extern uint ts_node_end_byte(Node node);

    [DllImport(Library, CallingConvention = C)]
    public static extern QueryHandle ts_query_new(IntPtr language, byte* source, uint length, out uint errorOffset, out int errorType);

    [DllImport(Library, CallingConvention = C)]
    public static extern void ts_query_delete(IntPtr query);

    [DllImport(Library, CallingConvention = C)]
    public static extern uint ts_query_pattern_count(QueryHandle query);

    [DllImport(Library, CallingConvention = C)]
    public static extern uint ts_query_capture_count(QueryHandle query);

    [DllImport(Library, CallingConvention = C)]
    public static extern PredicateStep* ts_query_predicates_for_pattern(QueryHandle query, uint pattern, out uint stepCount);

    [DllImport(Library, CallingConvention = C)]
    public static extern byte* ts_query_capture_name_for_id(QueryHandle query, uint id, out uint length);

    [DllImport(Library, CallingConvention = C)]
    public static extern byte* ts_query_string_value_for_id(QueryHandle query, uint id, out uint length);

    [DllImport(Library, CallingConvention = C)]
    public static extern QueryCursorHandle ts_query_cursor_new();

    [DllImport(Library, CallingConvention = C)]
    public static extern void ts_query_cursor_delete(IntPtr cursor);

    [DllImport(Library, CallingConvention = C)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool ts_query_cursor_set_byte_range(QueryCursorHandle cursor, uint startByte, uint endByte);

    [DllImport(Library, CallingConvention = C)]
    public static extern void ts_query_cursor_exec(QueryCursorHandle cursor, QueryHandle query, Node node);

    [DllImport(Library, CallingConvention = C)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool ts_query_cursor_next_match(QueryCursorHandle cursor, out QueryMatch match);
}
