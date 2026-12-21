// Smoke test of daml_ts.dll through its exports: the runtime takes the language, a contract
// template parses into the nodes the queries rely on, an edit parses incrementally and reuses what
// it didn't touch, a query finds what the edit changed, and what the API allocates for the caller
// can be freed by the caller.
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <tree_sitter/api.h>
#include <tree_sitter/tree-sitter-daml.h>

static const char source[] =
    "module Main where\n"
    "\n"
    "template Iou\n"
    "  with\n"
    "    issuer : Party\n"
    "    owner : Party\n"
    "  where\n"
    "    signatory issuer\n"
    "    observer owner\n"
    "\n"
    "    choice Transfer : ContractId Iou\n"
    "      with\n"
    "        newOwner : Party\n"
    "      controller owner\n"
    "      do create this with owner = newOwner\n";

static int failures = 0;

static void check(bool condition, const char *what) {
  if (!condition) {
    fprintf(stderr, "FAILED: %s\n", what);
    failures++;
  }
}

static TSPoint point_at(const char *text, uint32_t offset) {
  TSPoint point = {0, 0};
  for (uint32_t i = 0; i < offset; i++) {
    if (text[i] == '\n') {
      point.row++;
      point.column = 0;
    } else {
      point.column++;
    }
  }
  return point;
}

static void edit_text(TSTree *tree, char *text, uint32_t start, uint32_t removed,
                      const char *inserted, uint32_t added) {
  TSInputEdit edit = {start, start + removed, start + added,
                      point_at(text, start), point_at(text, start + removed), {0, 0}};
  memmove(text + start + added, text + start + removed, strlen(text + start + removed) + 1);
  memcpy(text + start, inserted, added);
  edit.new_end_point = point_at(text, start + added);
  ts_tree_edit(tree, &edit);
}

static void check_layout_undo(TSParser *parser) {
  const char original[] = "\nf =\n  let g : Int\n      g = 1\n  in g\n\n";
  char text[sizeof original];
  memcpy(text, original, sizeof original);
  TSTree *tree = ts_parser_parse_string(parser, NULL, text, (uint32_t)strlen(text));
  char *expected = ts_node_string(ts_tree_root_node(tree));

  // Two edits before a reparse, then one undo batch. The layout opener changes columns.
  edit_text(tree, text, 19, 6, "", 0);
  edit_text(tree, text, 5, 1, "", 0);
  TSTree *changed = ts_parser_parse_string(parser, tree, text, (uint32_t)strlen(text));
  edit_text(changed, text, 5, 0, original + 5, 1);
  edit_text(changed, text, 19, 0, original + 19, 6);
  TSTree *restored = ts_parser_parse_string(parser, changed, text, (uint32_t)strlen(text));
  char *actual = ts_node_string(ts_tree_root_node(restored));
  check(strcmp(text, original) == 0 && strcmp(actual, expected) == 0,
        "undoing batched indentation edits restores the original layout");
  free(expected);
  free(actual);
  ts_tree_delete(restored);
  ts_tree_delete(changed);
  ts_tree_delete(tree);
}

static void check_bind_suffix_undo(TSParser *parser) {
  const char original[] = "f = do\n  (-1) <- action\n  pure ()\n";
  char text[sizeof original];
  memcpy(text, original, sizeof original);
  uint32_t start = (uint32_t)(strstr(original, "<-") - original);
  uint32_t length = (uint32_t)strlen(original);
  TSTree *tree = ts_parser_parse_string(parser, NULL, text, length);
  char *expected = ts_node_string(ts_tree_root_node(tree));
  edit_text(tree, text, start, length - start, "", 0);
  TSTree *truncated = ts_parser_parse_string(parser, tree, text, start);
  edit_text(truncated, text, start, 0, original + start, length - start);
  TSTree *restored = ts_parser_parse_string(parser, truncated, text, length);
  char *actual = ts_node_string(ts_tree_root_node(restored));
  check(strcmp(actual, expected) == 0, "restoring a bind suffix reparses the preceding parentheses");
  free(expected);
  free(actual);
  ts_tree_delete(restored);
  ts_tree_delete(truncated);
  ts_tree_delete(tree);
}

// An error at the top of the file leaves the layout scanner in a state that puts the final #endif
// inside the instance body. Undoing the error moves it back out: both trees are right for their
// text, and the changed ranges between them must cover the #endif line. Before tree-sitter 0.27.3
// the runtime declared the enclosing declarations identical.
static void check_changed_ranges_after_recovery(TSParser *parser) {
  const char original[] = "\ninstance A where\n  a = a\n\n#if\n  a = a\n#endif\n";
  char text[sizeof original + 1];
  memcpy(text, original, sizeof original);
  TSTree *tree = ts_parser_parse_string(parser, NULL, text, (uint32_t)strlen(text));
  char *expected = ts_node_string(ts_tree_root_node(tree));
  edit_text(tree, text, 0, 0, ">", 1);
  TSTree *broken = ts_parser_parse_string(parser, tree, text, (uint32_t)strlen(text));
  edit_text(broken, text, 0, 1, "", 0);
  TSTree *restored = ts_parser_parse_string(parser, broken, text, (uint32_t)strlen(text));
  char *actual = ts_node_string(ts_tree_root_node(restored));
  check(strcmp(actual, expected) == 0, "undoing an error at the top restores the original tree");

  uint32_t endif_start = (uint32_t)(strstr(original, "#endif") - original);
  uint32_t endif_end = endif_start + (uint32_t)strlen("#endif");
  uint32_t count = 0;
  TSRange *ranges = ts_tree_get_changed_ranges(broken, restored, &count);
  bool covered = false;
  for (uint32_t i = 0; i < count; i++) {
    if (ranges[i].start_byte <= endif_start && endif_end <= ranges[i].end_byte) covered = true;
  }
  check(covered, "the changed ranges after undoing the error cover the #endif that moved");
  free(ranges);
  free(expected);
  free(actual);
  ts_tree_delete(restored);
  ts_tree_delete(broken);
  ts_tree_delete(tree);
}

// A bracket typed after the last import breaks the line, and error recovery closes the imports
// before it. Until tree-sitter 0.27.3 they stayed closed after the bracket was taken out again,
// because the runtime reused the nodes recovery had made. Cut down from a real file with Windows
// line endings.
static void check_undo_after_recovery(TSParser *parser) {
  const char original[] =
      "import Daml.Script\r\n"
      "import Utilities\r\n"
      "setup =\r\n"
      "  script do\r\n"
      "    [issuer, owner, newOwner] <- allocateParties [\"Bank\", \"Me\", \"You\"]\r\n"
      "    -- the first one gives its coin to the second, twice\r\n";
  char text[sizeof original + 2];
  memcpy(text, original, sizeof original);
  uint32_t end_of_import = (uint32_t)(strstr(original, "Utilities") - original) + (uint32_t)strlen("Utilities");
  TSTree *tree = ts_parser_parse_string(parser, NULL, text, (uint32_t)strlen(text));
  check(!ts_node_has_error(ts_tree_root_node(tree)), "the imports parse without errors");
  char *expected = ts_node_string(ts_tree_root_node(tree));

  edit_text(tree, text, end_of_import, 0, " (", 2);
  TSTree *broken = ts_parser_parse_string(parser, tree, text, (uint32_t)strlen(text));
  check(ts_node_has_error(ts_tree_root_node(broken)), "an open bracket after the last import is an error");
  edit_text(broken, text, end_of_import, 2, "", 0);
  TSTree *restored = ts_parser_parse_string(parser, broken, text, (uint32_t)strlen(text));
  char *actual = ts_node_string(ts_tree_root_node(restored));
  check(strcmp(text, original) == 0 && strcmp(actual, expected) == 0,
        "taking the bracket out again leaves the imports as they were");
  free(expected);
  free(actual);
  ts_tree_delete(restored);
  ts_tree_delete(broken);
  ts_tree_delete(tree);
}

static unsigned lexed_tokens;

static void count_lexed_tokens(void *payload, TSLogType type, const char *message) {
  (void)payload;
  if (type == TSLogTypeParse && strncmp(message, "lexed_lookahead ", 16) == 0) lexed_tokens++;
}

// A letter typed in a statement of a `do` block, twenty scripts into a file of forty. The line
// below starts with a token of no width that changes the scanner's state, and the old nodes after
// it were made in the state it leaves. The upstream runtime compares them with the state before
// that token, finds a difference and drops them whole, one after another to the end of the file:
// half the file is lexed again. The runtime we build goes into such a node instead.
static void check_edit_reuses_what_follows(TSParser *parser) {
  static const char script[] =
      "setup : Script ()\n"
      "setup = script do\n"
      "  alice <- allocateParty \"Alice\"\n"
      "  bob <- allocateParty \"Bob\"\n"
      "  cid <- submit alice do\n"
      "    createCmd Asset with issuer = alice; owner = alice; name = \"gold\"\n"
      "  newCid <- submit alice do\n"
      "    exerciseCmd cid Give with newOwner = bob\n"
      "  asset <- queryContractId bob newCid\n"
      "  assert (isSome asset)\n"
      "  pure ()\n"
      "\n";
  enum { scripts = 40 };
  static const char header[] = "module Scripts where\n\n";
  size_t unit = strlen(script);
  // One byte more than the text: the typed letter.
  char *text = malloc(strlen(header) + scripts * unit + 2);
  memcpy(text, header, strlen(header));
  for (int i = 0; i < scripts; i++) memcpy(text + strlen(header) + i * unit, script, unit + 1);

  ts_parser_set_logger(parser, (TSLogger){NULL, count_lexed_tokens});
  lexed_tokens = 0;
  TSTree *tree = ts_parser_parse_string(parser, NULL, text, (uint32_t)strlen(text));
  unsigned whole = lexed_tokens;
  check(!ts_node_has_error(ts_tree_root_node(tree)), "the scripts parse without errors");

  const char *statement = strstr(text + strlen(header) + (scripts / 2) * unit, "queryContractId bob");
  edit_text(tree, text, (uint32_t)(statement - text) + (uint32_t)strlen("queryContractId bob"), 0, "x", 1);
  lexed_tokens = 0;
  TSTree *edited = ts_parser_parse_string(parser, tree, text, (uint32_t)strlen(text));
  unsigned again = lexed_tokens;
  ts_parser_set_logger(parser, (TSLogger){NULL, NULL});

  TSTree *fresh = ts_parser_parse_string(parser, NULL, text, (uint32_t)strlen(text));
  char *expected = ts_node_string(ts_tree_root_node(fresh));
  char *actual = ts_node_string(ts_tree_root_node(edited));
  check(strcmp(actual, expected) == 0, "the tree after a typed letter is the tree a parse from scratch gives");
  if (again * 10 >= whole) {
    fprintf(stderr, "a typed letter made the parser lex %u of %u tokens again\n", again, whole);
  }
  check(again * 10 < whole, "a typed letter leaves the statements and scripts after it reused");
  free(expected);
  free(actual);
  ts_tree_delete(fresh);
  ts_tree_delete(edited);
  ts_tree_delete(tree);
  free(text);
}

// The same text as UTF-8 and as UTF-16, which is how .NET hosts hold it: the same tree, and every
// offset twice the index of the UTF-16 unit.
static void check_utf16(TSParser *parser) {
  uint32_t length = (uint32_t)strlen(source);
  char *wide = malloc(2 * (size_t)length);
  for (uint32_t i = 0; i < length; i++) {
    wide[2 * i] = source[i];
    wide[2 * i + 1] = 0;
  }
  TSTree *narrow_tree = ts_parser_parse_string(parser, NULL, source, length);
  TSTree *wide_tree = ts_parser_parse_string_encoding(parser, NULL, wide, 2 * length, TSInputEncodingUTF16LE);
  char *expected = ts_node_string(ts_tree_root_node(narrow_tree));
  char *actual = ts_node_string(ts_tree_root_node(wide_tree));
  check(strcmp(actual, expected) == 0, "UTF-16 text gives the tree of the UTF-8 text");
  check(ts_node_end_byte(ts_tree_root_node(wide_tree)) == 2 * length, "a UTF-16 offset is twice the unit's index");
  daml_ts_free(expected);
  daml_ts_free(actual);
  daml_ts_free(NULL);
  ts_tree_delete(wide_tree);
  ts_tree_delete(narrow_tree);
  free(wide);
}

typedef struct {
  const char *text;
  uint32_t length;
} Source;

static const char *read_source(void *payload, uint32_t byte_index, TSPoint position, uint32_t *bytes_read) {
  (void)position;
  const Source *whole = payload;
  *bytes_read = byte_index < whole->length ? whole->length - byte_index : 0;
  return whole->text + (byte_index < whole->length ? byte_index : whole->length);
}

static bool cancel(TSParseState *state) {
  (void)state;
  return true;
}

// The progress callback stops a parse, which gives no tree; after a reset the parser is as good as new.
static void check_cancelled_parse(TSParser *parser) {
  enum { copies = 200 };
  size_t unit = strlen(source);
  char *text = malloc(copies * unit + 1);
  for (int i = 0; i < copies; i++) memcpy(text + i * unit, source, unit + 1);
  Source whole = {text, (uint32_t)(copies * unit)};
  TSInput input = {&whole, read_source, TSInputEncodingUTF8, NULL};
  TSTree *cancelled = ts_parser_parse_with_options(parser, NULL, input, (TSParseOptions){NULL, cancel});
  check(cancelled == NULL, "a cancelled parse gives no tree");
  if (cancelled != NULL) ts_tree_delete(cancelled);
  ts_parser_reset(parser);
  TSTree *tree = ts_parser_parse_string(parser, NULL, source, (uint32_t)strlen(source));
  check(tree != NULL && !ts_node_has_error(ts_tree_root_node(tree)), "the parser works again after a cancelled parse");
  ts_tree_delete(tree);
  free(text);
}

int main(void) {
  const TSLanguage *language = tree_sitter_daml();
  uint32_t abi = ts_language_abi_version(language);
  check(abi >= TREE_SITTER_MIN_COMPATIBLE_LANGUAGE_VERSION && abi <= TREE_SITTER_LANGUAGE_VERSION,
        "the runtime accepts the language's ABI version");
  // A parser generated before tree-sitter.json last changed would carry another version.
  const TSLanguageMetadata *version = ts_language_metadata(language);
  check(version != NULL && version->major_version == DAML_TS_VERSION_MAJOR &&
            version->minor_version == DAML_TS_VERSION_MINOR &&
            version->patch_version == DAML_TS_VERSION_PATCH,
        "the language carries the grammar's version from tree-sitter.json");

  TSParser *parser = ts_parser_new();
  check(ts_parser_set_language(parser, language), "the parser takes the language");
  TSTree *tree = ts_parser_parse_string(parser, NULL, source, (uint32_t)strlen(source));
  check(!ts_node_has_error(ts_tree_root_node(tree)), "the template parses without errors");

  // The API's own allocation, released with the C runtime's free() as its documentation says.
  char *sexp = ts_node_string(ts_tree_root_node(tree));
  check(strstr(sexp, "(template_declaration") != NULL, "the tree has a template_declaration");
  check(strstr(sexp, "(choice_declaration") != NULL, "the tree has a choice_declaration");
  free(sexp);

  char edited[sizeof source];
  memcpy(edited, source, sizeof source);
  char *name = strstr(edited, "Transfer");
  memcpy(name, "Transmit", 8);
  uint32_t start = (uint32_t)(name - edited);
  TSInputEdit edit = {start, start + 8, start + 8,
                      point_at(edited, start), point_at(edited, start + 8), point_at(edited, start + 8)};
  ts_tree_edit(tree, &edit);
  TSTree *reparsed = ts_parser_parse_string(parser, tree, edited, (uint32_t)strlen(edited));
  check(!ts_node_has_error(ts_tree_root_node(reparsed)), "the edited template parses without errors");

  const char pattern[] = "(choice_declaration name: (_) @name)";
  uint32_t error_offset;
  TSQueryError error;
  TSQuery *query = ts_query_new(language, pattern, (uint32_t)strlen(pattern), &error_offset, &error);
  check(query != NULL, "the query compiles");
  bool found = false;
  if (query != NULL) {
    TSQueryCursor *cursor = ts_query_cursor_new();
    ts_query_cursor_exec(cursor, query, ts_tree_root_node(reparsed));
    TSQueryMatch match;
    if (ts_query_cursor_next_match(cursor, &match) && match.capture_count == 1) {
      uint32_t from = ts_node_start_byte(match.captures[0].node);
      uint32_t to = ts_node_end_byte(match.captures[0].node);
      found = to - from == 8 && memcmp(edited + from, "Transmit", 8) == 0;
    }
    ts_query_cursor_delete(cursor);
    ts_query_delete(query);
  }
  check(found, "the query finds the renamed choice");

  ts_tree_delete(reparsed);
  ts_tree_delete(tree);
  check_layout_undo(parser);
  check_bind_suffix_undo(parser);
  check_changed_ranges_after_recovery(parser);
  check_undo_after_recovery(parser);
  check_utf16(parser);
  check_cancelled_parse(parser);
  check_edit_reuses_what_follows(parser);
  ts_parser_delete(parser);

  if (version != NULL) {
    printf("daml_ts: grammar %u.%u.%u, language ABI %u\n", version->major_version,
           version->minor_version, version->patch_version, abi);
  }
  printf("%s\n", failures == 0 ? "smoke test passed" : "smoke test FAILED");
  return failures == 0 ? 0 : 1;
}
