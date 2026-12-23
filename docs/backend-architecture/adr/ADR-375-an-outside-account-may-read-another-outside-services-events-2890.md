# ADR-375 — An account outside the platform may read another outside service's events, named one by one (#2890), amending ADR-278

**Decision.** The grant of a service outside the platform may consume an event
that another such service publishes, and takes for it what a platform event
takes. The event is named in full in `configure` or `read`, under the
publisher's own namespace. `check_permissions.py` accepts the name when the
publisher's definitions file is handed to it together with the reader's and
that grant publishes. A grant publishes, and is owed the whole of
[ADR-278](ADR-278-a-service-outside-the-platform-has-an-account-whose-grant-says-what-it-consumes-and-publishes-2522.md)'s
publishing part, when its `write` covers its own namespace or the interface
exchange.
**Why.** An adopter with two services of its own could not judge the second:
the check was red whatever the account said, which hides a real fault among
the expected lines. The files the check is already given say which namespaces
are outside services' and which of those publish, so a list of events on the
command line would be a second copy of the reader's grant. `configure` and
`read` on an exchange are also what consuming takes, so neither alone says a
service publishes.
**Consequences.** The check knows no type of an outside service, so a misspelt
or departed event of one passes it. A name is recognised only where the
pattern ends it, with `$` or in its fault exchange with `--$`, so one spelled
through a group or left open is refused. A grant that hears one is, in every
verb, one `^(...)` of names, `$`, `|`, groups and escaped dots, and spells
another outside service's namespace only inside an event named in full, since no
probe reaches every name a wider pattern could. Someone judging a reader needs the
publisher's definitions file, which another team may keep. Nothing asks the
publisher to agree: the adopter who keeps both files decides.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
