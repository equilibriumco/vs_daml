#ifndef TREE_SITTER_DAML_H_
#define TREE_SITTER_DAML_H_

typedef struct TSLanguage TSLanguage;

#ifdef __cplusplus
extern "C" {
#endif

// The Daml language for ts_parser_set_language and ts_query_new, from daml_ts.dll.
const TSLanguage *tree_sitter_daml(void);

// Frees what the API hands over for the caller to free (ts_node_string, ts_tree_get_changed_ranges).
// The memory comes from the C runtime daml_ts.dll uses; NULL is fine.
void daml_ts_free(void *memory);

#ifdef __cplusplus
}
#endif

#endif  // TREE_SITTER_DAML_H_
