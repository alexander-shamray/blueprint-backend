# ADR-288 — A service outside the platform has a Redis user of its own, limited to its key prefix, declared in a file its adopter keeps and that users.conf includes (#2571), amending ADR-278

**Decision.** A service that is not in this repository and calls
`AddRedisConnections` from the published blocks
([ADR-263](ADR-263-the-building-blocks-a-service-is-built-from-are-published-as-one-set-of-prerelease-packages-2459-amending-adr-149.md))
uses the platform's two Redis deployments under a user of its own, and never
runs instances of its own. The user is
[ADR-278](ADR-278-a-service-outside-the-platform-has-an-account-whose-grant-says-what-it-consumes-and-publishes-2522.md)'s
`<name>-svc`, its key pattern is the host's `ApplicationName` followed by `:*`,
as [§8.1](../08-caching-redis.md) provisions a platform service's, and its rules
are a platform service's rules, unchanged. It is declared on one line in a file
its adopter keeps, copied from `deploy/compose/redis/outside-service.conf`.
Locally, `users.conf` includes every `.conf` file under
`/usr/local/etc/redis/outside/`, and the adopter's own Compose file mounts its
file there in both instances. In a deployed environment, the line is provisioned
on both Redis deployments as a platform service's is, and the service's chart
names a Secret of its own in `redis.secretRef`. `RedisAclTests` holds the
example to the platform's rules and starts Redis as Compose does, with the
example included, to prove the user reaches its own keys and no other service's.
Where ADR-278 gives an outside service a broker account, read: and, where it
calls `AddRedisConnections`, a Redis user.
**Why.** `AddRedisConnections` reads both connection strings eagerly, so a host
that calls it does not start without them, and `users.conf` refused every
service it does not name: an outside service had to edit the platform's file,
which meets each release as a conflict, or run Redis of its own, which leaves
the eviction split of §8.1 for each adopter to get right. A user of its own is
the isolation §8.1 already gives a platform service, so an outside service needs
no other: the key pattern keeps it out of every other service's keys, and the
rules take away the three commands that name no key. The rules vary by nothing
but the name and the prefix, so the example is the whole grant and a copy of it
needs no check of its own. An `include` with a pattern that matches nothing is
no error, so the platform's stack runs unchanged with no file mounted.
**Consequences.** Nothing checks an adopter's copy: unlike ADR-278's grant, it
is the example with two words replaced, and the copy is the adopter's to keep in
step when the platform's rules change, which is when the example changes. A line
the server cannot parse stops both local instances starting, and the platform's
services that use Redis with them, and so does a file that names a platform user
or the default user, since Redis refuses a user declared twice; neither reaches
a deployed environment, which provisions users itself. Mounting a file recreates
both containers, and the coordination instance keeps its data on its named
volume. An outside service shares each deployment's memory with the platform, so
its keys are evicted beside the platform's on the cache and count against the
coordination instance's limit, where a write past it is refused for every
service.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
