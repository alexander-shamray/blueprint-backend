# ADR-402 — A switch file that does not parse keeps the switches last read (#3077), amending ADR-113, ADR-115 and ADR-119

**Decision.** A reload that meets a switch file which does not parse keeps the
switches last read, in both files `Common.Web`'s `SwitchFile` reads:
[ADR-113](ADR-113-an-operator-switches-a-receive-endpoint-or-a-worker-off-from-a-file-that-reloads-and-no-feature-flag-library-is-adopted-954.md)'s
and
[ADR-119](ADR-119-an-operator-switches-a-gateway-route-from-a-file-that-reloads-and-the-gateway-chart-renders-it-1022.md)'s.
The failure is logged at Error, and a host that carries the
`operator-switches` check reports it there as Degraded, with the reason and
whether or not a name is off, until a reload reads the file or finds it
removed. A file that does not parse at the host's first load stops the host
from starting, as before.
**Why.** The framework's file provider answers an exception on a reload by
emptying its data, and raises no change token. The switches cached at that
moment held, and the next reload of any other source turned everything that was
off back on, with no log line and a Healthy check, in the incident the switch
is for. The last switches read are a better guess at the operator's intent
than none. The failure travels as a configuration key, `Switches:Unread`,
which only the source sets, so the check needs no reference to the web building
block and no host gains a second check. The report is Degraded and not
Unhealthy for
[ADR-115](ADR-115-an-operator-switched-name-is-reported-by-an-operator-switches-readiness-check-1013.md)'s
reason: a mistake in the file must not take the pod out of service. The first
load is not relaxed, since nothing was read before it that could be kept.
**Consequences.** A change written into a broken file does not take effect until
the file is mended, a switch being turned on included, and the signal is an
Error line and a Degraded entry that must be read. A pod restarted while the
file is broken does not start. Removing the file is still none off. The gateway
has no switch check, so there the log line is the only signal. A file that
parses and holds a scalar at `Switches:Off` is still what
[ADR-147](ADR-147-a-scalar-switchesoff-refuses-the-host-at-start-and-is-reported-degraded-on-a-reload-1291-amending-adr-113-and-adr-115.md)
says: reported, and bound as none. A file that exists and cannot be opened
fails before it is parsed; it empties nothing and is not reported. ADR-113,
ADR-115 and ADR-119 are otherwise unchanged.

**Amended by
[ADR-417](ADR-417-how-long-an-orders-price-is-held-follows-rules-from-a-file-that-reloads-3192-amending-adr-113-adr-128-adr-187-and-adr-402.md)**:
Ordering's file of price rules also keeps what was last read where its
values are out of bounds or the file is removed. This record is otherwise
unchanged for the switches.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
