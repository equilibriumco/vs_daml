# tree-sitter-daml: nodes

The nodes Daml adds to the Haskell grammar, with their fields. Queries and editors may rely on
these names; changing one is a breaking change of the grammar. Nodes inherited from
tree-sitter-haskell (`signature`, `bind`, `function`, `data_type`, `class`, `instance`, `do`,
`case`, `let`, `import`, comments, pragmas and the rest) keep upstream's names and fields.
One of them differs in extent: `imports` ends at its last import, where upstream's runs on to the
first declaration and holds the comments in between.

The rules live in `tree-sitter-daml/grammar/daml.js`.

## Fields after `with`

| Node | Fields | Notes |
|---|---|---|
| `with_fields` | `field`* (`field`) | The layout block after `with` in templates and choices: one field per line, or several on a line separated by `;` or `,`. Each `field` is upstream's node: `name` (`field_name`, more than one for `a, b : Party`) and `type`. Documentation comments between fields stay in the block; one after the last field follows the block. |

## Records

A record written with `with` gives the same nodes as one written with braces, so queries treat
both alike. In Daml both kinds separate fields with `,` or `;`.

| Written as | Node | Fields |
|---|---|---|
| `data P = P with x : Int`, `\| C with …`, `P {x : Int}` | `record` in `data_constructor` | `name` (`constructor`), `fields` (`fields` with `field`*) |
| `newtype N = N with x : Int` | `record` in `newtype_constructor` | `field`* (`field`) |
| `T with f = v`, `x with f = v`, `(e) with a.b = v` | `record` (expression) | `expression`, `field`* (`field_update`: a name or `field_path` with an optional `expression`, a pun, or `wildcard` for `..`) |
| `V1 with payload -> …`, `(T with a, b)`, `T with a; b <- fetch cid` | `record` (pattern) | `constructor`, `field`* (`field_pattern`) |

`with` binds tighter than application: `create Asset with …` is `create` applied to the record.
The block after `with` ends where its indentation ends, or at `)`, `]`, `then`, `else`, `in`,
`deriving`, `|` between constructors, the `->` after a pattern, the `<-` of a statement that binds
the pattern, an `=` that can't give a field its
value (`f Con with a; .. = …`) and a `:` that can't annotate a field's value (`key K with a; b : T`).

## Templates

| Node | Fields | Notes |
|---|---|---|
| `template_declaration` | `name` (`name`), `parameters` (`with_fields`)?, `body` (`template_body`)? | `template T with … where …`; `with` may end the header line or start the next one. A template without `with` or without `where` still parses. |
| `template_body` | — | The layout block after `where`; its children are the clauses and choices below. |
| `signatory_clause` | `party` (expression)+ | `signatory a, b`: one `party` per comma-separated expression (a party, a list or a set). |
| `observer_clause` | `party` (expression)+ | As `signatory_clause`; also a choice's observers. |
| `ensure_clause` | `condition` (expression) | |
| `key_clause` | `expression` (expression), `type` (type) | `key (bank, number) : (Party, Text)`. Keys compile by default from SDK 3.6 (3.5 only with a development target). |
| `maintainer_clause` | `party` (expression)+ | `maintainer key._1`. |

`key` and `maintainer` are keywords only in a template body; a key still being written
(`key e :`) keeps its `key_clause` with a `MISSING` type.

A clause still being written (`signatory` with nothing after it) gives an `ERROR` inside
`template_body`; the declarations after the template are not affected.

## Choices

| Node | Fields | Notes |
|---|---|---|
| `choice_declaration` | `modifier` (`choice_modifier`)?, `name` (`name`), `return_type` (type), `parameters` (`with_fields`)?, `observer` (`observer_clause`)?, `controller` (`controller_clause`), `body` (`do`) | `nonconsuming choice Name : Type with … observer … controller … do …`, in that order. Each part after the name may start a line of its own, indented more than `choice` (`: Type` too). A `with` without fields right before `controller` is allowed. The body is upstream's `do` node. |
| `choice_modifier` | — | `nonconsuming`, `preconsuming` or `postconsuming`; the node's text says which. |
| `controller_clause` | `party` (expression)+ | `controller a, b`, also with operators (`controller (view this).admin :: extraActors`). The `do` after the last party starts the body; it is never an argument of the party. |

`choice` and `controller` are keywords only where a choice or its controller can start; elsewhere
they stay ordinary names (a record field `choice : Text`, a variable `controller`). A choice still
being written (`controller` with nothing after it) gives an `ERROR` inside `template_body`.

```
(choice_declaration
  modifier: (choice_modifier)
  name: (name)
  return_type: (apply constructor: (name) argument: (name))
  parameters: (with_fields field: (field name: (field_name (variable)) type: (name)))
  observer: (observer_clause party: (variable))
  controller: (controller_clause party: (variable))
  body: (do statement: (exp …)))
```

## Interfaces

| Node | Fields | Notes |
|---|---|---|
| `interface_declaration` | `name` (`name`), `requires` (`requires_clause`)?, `body` (`interface_body`)? | `interface Name requires A, B where …`. |
| `requires_clause` | `interface` (`name` or `qualified`)+ | The interfaces this one requires, comma-separated. |
| `interface_body` | — | The layout block after `where`: `viewtype_clause`, methods as upstream's `signature` (the type may start the next line), and `choice_declaration`. |
| `viewtype_clause` | `type` (`name` or `qualified`) | `viewtype View`. |
| `interface_instance` | `interface` (`name` or `qualified`), `for` (`name` or `qualified`), `body` (`instance_declarations`)? | `interface instance I for T where …`, in a template body; the `where` may start the next line. The body is upstream's class-instance body: `view = …` and the methods are `bind`/`function` declarations under `declaration:` fields. |

`viewtype` and `requires` are keywords only in an interface; elsewhere they stay ordinary names. A
method still being written (`getOwner :`) stays a `signature` with a `MISSING` type, and an
instance still being written (`interface instance I for`) an `interface_instance` with a `MISSING`
name; what follows them is not affected.

```
(interface_declaration
  name: (name)
  requires: (requires_clause interface: (qualified module: (module (module_id)) id: (name)))
  body: (interface_body
    (viewtype_clause type: (name))
    (signature name: (variable) type: (name))
    (choice_declaration …)))

(interface_instance
  interface: (name)
  for: (name)
  body: (instance_declarations
    declaration: (bind name: (variable) match: (match expression: (record …)))
    declaration: (function name: (variable) patterns: (patterns (variable)) match: (match …))))
```

## Exceptions

Deprecated since SDK 3.3 in favour of `failWithStatus`, but still compiled (with a warning).

| Node | Fields | Notes |
|---|---|---|
| `exception_declaration` | `name` (`name`), `parameters` (`with_fields`)?, `body` (`exception_body`)? | `exception Name with … where message …`. |
| `exception_body` | — | The layout block after `where`, holding the `message_clause`. |
| `message_clause` | `message` (expression) | `message "MyException(" <> show field1`. |
| `try` | `body` (expression), `alternatives` (`alternatives`)? | `try <body> catch <alternatives>`, an expression; the alternatives are upstream's, as in `case`. `catch` may stand in the column of the block around the `try`, or carry one alternative on its own line. |

`try`, `catch` and `message` are keywords only where these constructs can be; `catch` and
`message` stay ordinary names elsewhere (`message` is also a method of `HasMessage`). A `try` at
the start of a top-level declaration is read as an expression, as upstream reads any expression
there. The Daml compiler is stricter with two of them: `try` and `catch` are reserved everywhere
(with SDK 3.8.0, `catch : Int` and a parameter named `catch` are parse errors), `message` is not.
The grammar takes the `catch` the compiler refuses as a name and reports no error for it.
