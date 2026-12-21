; Indentation, written by hand for Zed: a new line inside one of these blocks goes one level deeper
; than the line the block starts on, as queries/indents.scm does it. Zed has no way to count a
; block on its own first line, so the fields under a `with` and the body under a `where` on a
; line of its own stay at the level of their keyword here.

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
  (do)
  (expression/case)
  (expression/let_in)
  (expression/conditional)
  (expression/lambda)
  (expression/record)
] @indent

(_ "[" "]" @end) @indent

(_ "{" "}" @end) @indent

(_ "(" ")" @end) @indent
