# Private record templates across Give source files

A namespace can combine distinct private record templates with ordinary imports.
Each file declares its own private templates. Public templates can come from a
[separate library](../../examples/collections/README.md). For example, a file
can declare `private record Box<T>{T item;}` and expose
`public int Price(int n){return Box<int>(Money(n).cents).item;}` when it imports
a checked `Money` constructor. Peers can call `Price` by its ordinary signature.
A private helper returning `Box<int>` stays in that file, including inferred
calls through unused locals and references to closed constants. Duplicate
template names still conflict across the namespace.

Private generic functions can be shared by files in one namespace if
their signatures keep file-private products out. For example,
`LastOr<T>(Series<T> samples, T fallback)` can use `Series<T>` from a
public import. A function returning a local private `Box<T>` cannot be
passed to a second file even if the caller infers the type. See the
[meter application](../../examples/collections/readings/README.md) and
[peer checks](../GenericForeachChecks/PeerHelperChecks.cs).

## Store a record from another library

In the [inventory lesson](../../examples/collections/inventory/README.md),
`Stock` keeps `Page<Inches>` and `Length` owns `Inches`. Only a directly
imported public concrete record is eligible. The record may also be a
field of a private ordinary record such as `Offcut` or pass through an
explicit or inferred helper. A spelling like `byte` can name a record.
A record and a primitive with that spelling remain distinct. A caller
cannot import two different records under one short name.

Use a scalar entry in an inline retained package. Supply source or
verified pins. A library that stores the imported record and any library
forwarding its lookup can use [experimental v37 or v38](../LanguageChecks/Modules.md#imported-record-elements).
Each library must keep its public surface scalar. An editable caller or a
v38 library can store imported records in a private array, directly or
through [Series](../../examples/collections/inventory/grow/README.md).
The caller owns the columns and each row keeps its declared type. The storage
unit and every library must stay pure, including dormant declarations.
A separate editable application may declare plain reads and pass them as
arguments. The [supplier example](../../examples/collections/inventory/bins/supply/README.md)
shows a missing bin that needs one read and a zero value that needs none.
The [dispatch application](../WorkerChecks/Dispatch.md) also declares a plain ordered receiver. This requires one physical file for the application namespace, one explicit scalar entry and a matching requirement for every ordered declaration. The storage owner and all imported namespaces remain pure.
Scalar links, legacy expansion, catalog builds and record
entry selection still reject it. A public signature cannot expose this
private storage. These limits apply even in unused code.
Project an eligible public field before passing it to an older route.

The [reader](../Computation/ApplicationBoundaries.md#private-fields-in-giveentriesv19)
requires a newer package only if a retained field crosses a unit boundary.
An identity helper on `Inches` alone needs no new representation. A file
that owns a private template still controls access to its applications.
A peer can call a scalar lookup without seeing its private page.

## Other module and storage routes

A pure namespace can pack a private template and use it behind its scalar
or ordinary record exports. The [module checks](../GenericForeachChecks/PrivateRecordModuleChecks.cs)
compare a small freight library with and without an unused array helper.
Both versions produce identical executable bytes. A source library with
private templates still needs a namespace. Host hooks in that namespace
remain unsupported. The runtime continues to see only concrete records.

Run `dotnet run -c Release --project Experiments/GenericScopeChecks` from the
source tree with .NET 10. The checks reread retained packages and exercise
both checked and prepared execution. The printed digest covers a fixture with
two private templates, a public scalar entry and a public ordinary record entry.
