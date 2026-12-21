// daml_parse: what `tree-sitter parse` does for the grammar's scripts, through daml_ts.dll. The
// scripts check the grammar with the CLI, whose runtime is the upstream release as it is. This
// runs the same checks on the library that ships, with the patches its runtime carries.
//
//   daml_parse parse <file> [--quiet] [--time] [-d normal] [--edits "<row>,<column> <delete> <insert>"]...
//
// As the CLI does: the file is parsed, each edit is applied to the tree and the text and parsed
// again from the edited tree, and the last tree is printed unless --quiet. -d writes the parser's
// log to stderr, --time the time of the parse and of each edit. A tree with errors gets a line
// naming the first one, and exit code 1.
#include <fcntl.h>
#include <io.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <wchar.h>
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <tree_sitter/api.h>
#include <tree_sitter/tree-sitter-daml.h>

typedef struct {
  char *data;
  uint32_t length;
} Text;

static void fail(const char *what, const char *detail) {
  fprintf(stderr, "daml_parse: %s%s%s\n", what, detail ? ": " : "", detail ? detail : "");
  exit(2);
}

// Arguments come as UTF-16; the grammar reads UTF-8, and so must the text an edit inserts.
static char *utf8(const wchar_t *wide) {
  int size = WideCharToMultiByte(CP_UTF8, 0, wide, -1, NULL, 0, NULL, NULL);
  char *narrow = malloc((size_t)size);
  if (narrow == NULL || WideCharToMultiByte(CP_UTF8, 0, wide, -1, narrow, size, NULL, NULL) == 0) {
    fail("an argument isn't valid UTF-16", NULL);
  }
  return narrow;
}

static Text read_file(const wchar_t *path, const char *name) {
  FILE *file = _wfopen(path, L"rb");
  if (file == NULL) fail("can't open", name);
  fseek(file, 0, SEEK_END);
  long size = ftell(file);
  fseek(file, 0, SEEK_SET);
  Text text = {malloc((size_t)size + 1), (uint32_t)size};
  if (text.data == NULL || fread(text.data, 1, (size_t)size, file) != (size_t)size) fail("can't read", name);
  text.data[size] = 0;
  fclose(file);
  return text;
}

static TSPoint point_at(const Text *text, uint32_t offset) {
  TSPoint point = {0, 0};
  for (uint32_t i = 0; i < offset; i++) {
    if (text->data[i] == '\n') {
      point.row++;
      point.column = 0;
    } else {
      point.column++;
    }
  }
  return point;
}

// "<row>,<column>" in bytes, or a byte offset.
static uint32_t offset_of(const Text *text, const char *position, const char *edit) {
  char *end;
  unsigned long first = strtoul(position, &end, 10);
  if (*end != ',') return (uint32_t)first;
  unsigned long column = strtoul(end + 1, NULL, 10);
  uint32_t offset = 0;
  for (unsigned long row = 0; row < first; row++) {
    const char *line_break = memchr(text->data + offset, '\n', text->length - offset);
    if (line_break == NULL) fail("an edit is past the end of the text", edit);
    offset = (uint32_t)(line_break - text->data) + 1;
  }
  return offset + (uint32_t)column;
}

// Applies "<position> <delete> <insert>" to the text and tells the tree; the insert is the rest of
// the argument, spaces and line breaks included.
static void apply_edit(TSTree *tree, Text *text, const char *edit) {
  const char *count = strchr(edit, ' ');
  const char *inserted = count ? strchr(count + 1, ' ') : NULL;
  if (inserted == NULL) fail("an edit is <position> <delete> <insert>", edit);
  inserted++;
  uint32_t start = offset_of(text, edit, edit);
  uint32_t removed = (uint32_t)strtoul(count + 1, NULL, 10);
  uint32_t added = (uint32_t)strlen(inserted);
  if (start > text->length || removed > text->length - start) fail("an edit is past the end of the text", edit);

  TSInputEdit input = {start, start + removed, start + added,
                       point_at(text, start), point_at(text, start + removed), {0, 0}};
  char *data = malloc((size_t)text->length - removed + added + 1);
  if (data == NULL) fail("out of memory", NULL);
  memcpy(data, text->data, start);
  memcpy(data + start, inserted, added);
  memcpy(data + start + added, text->data + start + removed, text->length - start - removed);
  free(text->data);
  text->data = data;
  text->length = text->length - removed + added;
  text->data[text->length] = 0;
  input.new_end_point = point_at(text, start + added);
  ts_tree_edit(tree, &input);
}

// The CLI indents what the lexer logs under the parser's line for the token.
static void write_log(void *payload, TSLogType type, const char *message) {
  (void)payload;
  if (type == TSLogTypeLex) fputs("  ", stderr);
  fputs(message, stderr);
  fputc('\n', stderr);
}

static void print_range(TSNode node) {
  TSPoint start = ts_node_start_point(node);
  TSPoint end = ts_node_end_point(node);
  printf(" [%u, %u] - [%u, %u]", start.row, start.column, end.row, end.column);
}

// One named node a line, with its field and its range, indented under its parent. As in the CLI's
// tree, tokens that have no name of their own are left out, and a node the parser made up to get
// past an error looks like any other; the line after the tree names the first of those.
static void print_tree(TSNode root) {
  TSTreeCursor cursor = ts_tree_cursor_new(root);
  bool needs_newline = false;
  bool visited_children = false;
  int indent = 0;
  for (;;) {
    TSNode node = ts_tree_cursor_current_node(&cursor);
    bool shown = ts_node_is_named(node);
    if (visited_children) {
      if (shown) {
        putchar(')');
        needs_newline = true;
      }
      if (ts_tree_cursor_goto_next_sibling(&cursor)) {
        visited_children = false;
      } else if (ts_tree_cursor_goto_parent(&cursor)) {
        indent--;
      } else {
        break;
      }
    } else {
      if (shown) {
        if (needs_newline) putchar('\n');
        for (int i = 0; i < indent; i++) fputs("  ", stdout);
        const char *field = ts_tree_cursor_current_field_name(&cursor);
        if (field != NULL) printf("%s: ", field);
        printf("(%s", ts_node_type(node));
        print_range(node);
        needs_newline = true;
      }
      if (ts_tree_cursor_goto_first_child(&cursor)) {
        indent++;
      } else {
        visited_children = true;
      }
    }
  }
  ts_tree_cursor_delete(&cursor);
  putchar('\n');
}

// The first node, in the order of the text, that is an error or was made up.
static bool first_error(TSNode node, TSNode *found) {
  if (ts_node_is_error(node) || ts_node_is_missing(node)) {
    *found = node;
    return true;
  }
  if (!ts_node_has_error(node)) return false;
  uint32_t count = ts_node_child_count(node);
  for (uint32_t i = 0; i < count; i++) {
    if (first_error(ts_node_child(node, i), found)) return true;
  }
  return false;
}

static double milliseconds(LARGE_INTEGER from, LARGE_INTEGER to) {
  LARGE_INTEGER frequency;
  QueryPerformanceFrequency(&frequency);
  return 1000.0 * (double)(to.QuadPart - from.QuadPart) / (double)frequency.QuadPart;
}

int wmain(int argc, wchar_t **argv) {
  const wchar_t *path = NULL;
  bool quiet = false;
  bool time = false;
  bool debug = false;
  char **edits = calloc((size_t)argc, sizeof *edits);
  int edit_count = 0;
  for (int i = 1; i < argc; i++) {
    const wchar_t *arg = argv[i];
    if (wcscmp(arg, L"--quiet") == 0 || wcscmp(arg, L"-q") == 0) {
      quiet = true;
    } else if (wcscmp(arg, L"--time") == 0 || wcscmp(arg, L"-t") == 0) {
      time = true;
    } else if ((wcscmp(arg, L"--debug") == 0 || wcscmp(arg, L"-d") == 0) && i + 1 < argc) {
      debug = true;
      i++;
    } else if (wcscmp(arg, L"--edits") == 0 && i + 1 < argc) {
      edits[edit_count++] = utf8(argv[++i]);
    } else if (arg[0] == L'-') {
      fail("an option this tool doesn't take", utf8(arg));
    } else if (wcscmp(arg, L"parse") != 0 || path != NULL) {
      if (path != NULL) fail("one file at a time", utf8(arg));
      path = arg;
    }
  }
  if (path == NULL) fail("usage: daml_parse parse <file> [--quiet] [--time] [-d normal] [--edits <edit>]...", NULL);
  char *name = utf8(path);
  Text text = read_file(path, name);

  // The tree and the log are megabytes; line endings stay as written.
  _setmode(_fileno(stdout), _O_BINARY);
  _setmode(_fileno(stderr), _O_BINARY);
  setvbuf(stdout, NULL, _IOFBF, 1 << 16);
  setvbuf(stderr, NULL, _IOFBF, 1 << 16);

  TSParser *parser = ts_parser_new();
  if (!ts_parser_set_language(parser, tree_sitter_daml())) fail("the runtime doesn't take the language", NULL);
  if (debug) ts_parser_set_logger(parser, (TSLogger){NULL, write_log});

  LARGE_INTEGER before, after;
  QueryPerformanceCounter(&before);
  TSTree *tree = ts_parser_parse_string(parser, NULL, text.data, text.length);
  QueryPerformanceCounter(&after);
  double parse_ms = milliseconds(before, after);
  uint32_t parsed_bytes = text.length;

  double *edit_ms = calloc((size_t)edit_count + 1, sizeof *edit_ms);
  for (int i = 0; i < edit_count; i++) {
    QueryPerformanceCounter(&before);
    apply_edit(tree, &text, edits[i]);
    TSTree *edited = ts_parser_parse_string(parser, tree, text.data, text.length);
    QueryPerformanceCounter(&after);
    edit_ms[i] = milliseconds(before, after);
    ts_tree_delete(tree);
    tree = edited;
  }

  TSNode root = ts_tree_root_node(tree);
  if (!quiet) print_tree(root);
  TSNode error;
  bool has_error = first_error(root, &error);
  if (time || has_error) {
    printf("%s\tParse: %8.2f ms\t%6.0f bytes/ms", name, parse_ms, parse_ms > 0 ? parsed_bytes / parse_ms : 0.0);
    if (has_error) {
      const char *kind = ts_node_type(error);
      if (!ts_node_is_missing(error)) {
        printf("\t(%s", kind);
      } else {
        printf(ts_node_is_named(error) ? "\t(MISSING %s" : "\t(MISSING \"%s\"", kind);
      }
      print_range(error);
      putchar(')');
    }
    putchar('\n');
    for (int i = 0; time && i < edit_count; i++) printf("\tEdit: %8.2f ms\n", edit_ms[i]);
  }

  ts_tree_delete(tree);
  ts_parser_delete(parser);
  fflush(stdout);
  fflush(stderr);
  return has_error ? 1 : 0;
}
