# ADR-445 — A clone is renamed by one command, and a list says what keeps the old name (#3033)

**Decision.** `tools/rename-product` gives a fresh clone another product name and another package prefix in one command,
and its `check` fails on any old name left outside a list. "Commerce" is the product. "Blueprint" is the package prefix
wherever it names a thing somebody runs or installs: the package ids, the `BLUEPRINT_*` variables, the `blueprint.local`
registry default, the mobile redirect `blueprint://`, the Java package and Maven group of the phone sign-in and the
throwaway cluster. It is not the name where it means the specification, one of the repositories or the
`validate-blueprint` command. The places that keep the old name are the ADRs with their index, `docs/superpowers/`, the
closed records, the recorded reviews, the tool itself and every file the harness manages; the word "e-commerce" stays
everywhere. The tool's README holds the list and its suite compares the two. Each use of either word is renamed by a
rule, allowed by the list, or refused, and a rename that would leave a refused one writes nothing. The tool's suite runs
on every pull request, and CI's `rename-build` job renames a checkout with two different names, checks it, builds it and
runs its tests on each change of code.
**Why.** [ADR-062](ADR-062-the-domain-is-a-reference-implementation.md) has an adopter keep the building blocks, the
gates, the Compose baseline and the library chart, and all of them carry this product's name. The parts change together
or fail apart: a host refuses the token of a realm renamed without its audience. The uses of "blueprint" follow the
prefix because two applications on one telephone cannot both own a URL scheme, and a Java package or a registry default
under another's name is as much a leftover as a package id. Leaving them out would have made the list longer than the
rename. A template with placeholders was declined again, as ADR-062 declined a second repository: the names here stay
real, so this repository goes on building as it is. A list of files to edit was declined as well, because it says
nothing about the file added tomorrow.
**Consequences.** A new kind of use of "blueprint", or the bare word outside Markdown in a form the README does not
list, fails until it has a rule or another wording, on a pull request that has nothing to do with renaming. A name has
to be one PascalCase word, so a prefix such as `Contoso.Shop` is not on offer. `rename-build` is one more whole build,
and it leaves most container suites to `integration`, which runs them under the old name. The command reaches the clone
and nothing outside it: the apps that sign in to the realm, the registry, and a realm or a volume that already exists
are the adopter's to move.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
