; What a file declares, for its outline and for searching symbols. Unlike the grammar's own tags
; it has the fields, constructors and instances too, and functions without a signature.
;
; @symbol.<kind> is the whole declaration, @name its name and @detail what tells it from others of
; that name. The code nests them by where they lie in the text.

(header
  module: (_) @name) @symbol.module

(template_declaration
  name: (_) @name) @symbol.template

(interface_declaration
  name: (_) @name) @symbol.interface

(interface_instance
  interface: (_) @name
  for: (_) @detail) @symbol.interface-instance

(exception_declaration
  name: (_) @name) @symbol.exception

(choice_declaration
  name: (_) @name) @symbol.choice

(data_type
  name: (_) @name) @symbol.type

(newtype
  name: (_) @name) @symbol.type

(type_synonym
  name: (_) @name) @symbol.type-synonym

(class
  name: (_) @name) @symbol.class

(instance
  name: (_) @name
  patterns: (_)? @detail) @symbol.instance

(data_constructor
  constructor: (_
    name: (_) @name)) @symbol.constructor

(newtype_constructor
  name: (_) @name) @symbol.constructor

(field
  name: (field_name) @name) @symbol.field

(interface_body
  (signature
    name: (_) @name) @symbol.method)

(interface_body
  (signature
    names: (binding_list
      (_) @name)) @symbol.method)

(class_declarations
  (signature
    name: (_) @name) @symbol.method)

(class_declarations
  (signature
    names: (binding_list
      (_) @name)) @symbol.method)

; A signature and every equation match; the code makes one symbol of those with one name.
(declarations
  (signature
    name: (_) @name) @symbol.function)

(declarations
  (signature
    names: (binding_list
      (_) @name)) @symbol.function)

(declarations
  (function
    name: (_) @name) @symbol.function)

(declarations
  (bind
    name: (_) @name) @symbol.function)
