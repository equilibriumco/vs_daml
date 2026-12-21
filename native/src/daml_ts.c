// What daml_ts.dll adds to the tree-sitter API.
#include <stdlib.h>
#include <tree_sitter/tree-sitter-daml.h>

// The runtime allocates with this library's C runtime. A host that isn't sure to share it (a .NET
// process, say) can't call the right free() itself.
void daml_ts_free(void *memory) {
  free(memory);
}
