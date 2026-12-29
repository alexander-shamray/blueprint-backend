# ADR-431 — A service's Application project is cut by use case, and no slice names another's handler

**Decision.** Inside a service's `*.Application`, code is cut by use case. A slice is a namespace, such as
`Catalog.Application.Products.PublishProduct`. A command or a query is in the same namespace as its handler. No type of
the project outside a slice names that slice's handler, where a handler is any type that implements one of
`PluggableInterfaces` ([§6.2](../06-cqrs.md)). One slice uses another's types that are not handlers, and a handler that
[§6.3](../06-cqrs.md) lets take an `IDispatcher` may send another's message; a command handler inside a unit of work may
not. The layers stay: [§4.2](../04-solution-structure.md)'s table holds as it did, and a slice does not reach into
`*.Api` or `*.Infrastructure`. `SliceRule` holds the rule, and each service's Application suite calls it.
**Why.** The services were already laid out this way, by habit, and nothing held it. A handler that calls another
handler skips the pipeline of [§6.3](../06-cqrs.md): no validation, no transaction, no idempotency. One that borrows a
helper from another ties the two use cases together, so a change to one breaks the other. Catalog's `SearchPrices` did
the second, with `GetProducts`' ordering and `GetPrices`' statement. Vertical slices through the whole service, with the
endpoint and the `DbContext` in the slice and no layer projects, were rejected. The reference graph keeps a Domain free
of infrastructure, and so its tests fast, and a namespace cannot do that. The slices would have saved a new use case a
file in `*.Api`, at the price of every service's projects and of §4.2's gates.
**Consequences.** Code two slices share has to be lifted out of a handler, to a type of its own or to the model it
builds, and that is one more place to look. A use case still spans projects: its endpoint, and its repository or
migration where it needs one, are not in its slice. The rule does not see a `const` read off another slice's handler,
which the compiler copies in, nor every handler named only inside an `async` lambda, which is §4.2's gap in NetArchTest;
both are a reviewer's. It says nothing about a host or an Infrastructure type that reads a handler's constant, about a
validator or a result type left outside its slice, nor about several handlers in one namespace, which is how an area
that takes in many events, or a small one, is laid out on purpose.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
