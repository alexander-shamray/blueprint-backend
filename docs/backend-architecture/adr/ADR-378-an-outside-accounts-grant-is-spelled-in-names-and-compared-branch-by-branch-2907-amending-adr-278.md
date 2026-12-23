# ADR-378 — An outside account's grant is spelled in names and compared branch by branch (#2907), amending ADR-278

**Decision.** Every verb of the grant of a service outside the platform is
spelled in names, `^`, `$`, `|`, groups and escaped dots. `check_permissions.py`
reads each branch such a pattern spells, and each starts at `^`. A branch is
under a prefix that is the account's own, or it is one name the verb is owed,
ended with `$`. The check refuses any other branch, and any other spelling.
**Why.** The check compared the words of a pattern with the words of the owed
names, so a pattern that put those words together into another exchange's name
passed, unless a probe happened to cover it. A branch compared whole has no
such second reading, and only a pattern made of names can be taken apart into
branches.
**Consequences.** A grant that used a wildcard, a class, a quantifier or an
unescaped dot, or left a branch open on the left, is now red and is rewritten in
names, as the three examples already are. The own prefixes are the service's
queue prefix, and its namespace and fault exchanges when it publishes. A name
under one of them is not compared further, since it reaches nothing of anybody
else's. Nor is a name under the framework's prefix in `configure` or `write`,
for another reason: every service declares and writes those exchanges, and
what that reaches is the residual
[ADR-278](ADR-278-a-service-outside-the-platform-has-an-account-whose-grant-says-what-it-consumes-and-publishes-2522.md)
states.
[ADR-376](ADR-376-an-outside-account-may-read-another-outside-services-events-2890.md)'s
rules for a grant that hears another service stand.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
