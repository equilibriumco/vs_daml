; Indentation in the style of nvim-treesitter: the lines inside a captured block go one level
; deeper than the line it starts on. Best effort for a layout language: a level is counted once
; for each block that starts on an earlier line.

[
  (template_declaration)
  (interface_declaration)
  (exception_declaration)
  (choice_declaration)
  (interface_instance)
  (class)
  (instance)
  (data_type)
  (function name: (_))
  (bind)
] @indent.begin

[
  (do)
  (expression/case)
  (expression/let_in)
  (expression/conditional)
  (expression/lambda)
  (expression/record)
] @indent.begin

; The fields under a `with` and what stands under a `where` on a line of its own: the keyword
; belongs to the declaration, one level in, and the block starts on the line after it, one level
; further. A block gives no level to its own first line, and none at all when it is one line
; long, unless told to.
([
  (with_fields)
  (template_body)
  (exception_body)
  (local_binds)
] @indent.begin
  (#set! indent.start_at_same_line)
  (#set! indent.immediate))

; Comments keep the indentation they were written with.
[
  (comment)
  (haddock)
] @indent.auto
