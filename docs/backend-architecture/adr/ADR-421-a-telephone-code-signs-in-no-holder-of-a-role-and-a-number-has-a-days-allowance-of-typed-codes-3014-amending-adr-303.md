# ADR-421 — A telephone code signs in no holder of a role, and a number has a day's allowance of typed codes (#3014), amending ADR-303

**Decision.** The telephone sign-in keeps
[ADR-303](ADR-303-a-customer-signs-in-by-telephone-and-a-one-time-code-through-the-platforms-own-keycloak-authenticator-2506.md)'s
flow and gains three rules.

1. **A code opens no account that holds a role beyond the realm's defaults.** The authenticator compares every role the
   user holds, given directly, by a group or inside another role, with what the realm's default role expands to. A
   holder of any other is sent to their password, as a holder of a second factor is.
2. **A number has twenty typed codes a day**, whatever codes they are typed against. Once they are spent a code is
   compared no more, and no new one is sent. The figure is the authenticator's option `number-attempts`; the day is the
   clock's own, in UTC.
3. **A browser that signed in with a number is counted apart from every other.** It keeps a cookie that holds an end and
   an HMAC of the number and that end, under the realm's key, for as long as the proof of the number lasts. Its sends
   and its typed codes come out of a second allowance for the number, of the same size. The address and realm limits
   count it as they count anyone.

**Why.** Whoever holds a number receives its codes: a thief of the telephone, a new subscriber the carrier gave it to,
or the carrier itself. A customer's account is worth that risk to the shop, and one that changes prices or refunds money
is not. The rule reads the roles rather than a list of staff ones, so that a role added later is covered by nobody
remembering it.

Five attempts bounded one code and nothing bounded the codes, so five sends an hour were some six hundred guesses a day
at one number, for as long as somebody cared to go on. Twenty leave them a chance of one in fifty thousand a day, and a
customer who mistypes stays far below it.

Both limits on a number can be spent by a stranger, who then keeps its owner out. Removing the limits gives back the
guesses and the bill, so the owner is told from the stranger instead, by the one thing a stranger lacks: a browser that
has been let in before. A CAPTCHA was rejected, since it shows every customer to a third party the deployment must then
name, and a proof of work was too, since it costs a script less than it costs an old telephone.

**Consequences.** A number's worst case doubles, to ten sends an hour and forty typed codes a day, and only for whoever
holds one of its browsers. All of a number's known browsers share the one second allowance.

An owner on a browser the realm has not seen, or who cleared its cookies, can still be kept out by a stranger, until the
next hour where the sends were spent and until the next day where the typed codes were. The cookie remembers the last
number that signed in and no other, and a rotated realm key ends every one. Neither locks anybody out by itself: the
browser is counted as a new one again.

The Compose realm's `demo` user holds staff roles and a number, and no longer signs in with it. An adopter that gives
its customers a role adds it to the realm's default role, or those customers are sent to a password they may not have.
A person who works for the shop and buys from it signs in with their password, or keeps an account for each.

**Amends** ADR-303, whose refusals stopped at a second factor, and whose limits counted a code's attempts and never a
number's.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
