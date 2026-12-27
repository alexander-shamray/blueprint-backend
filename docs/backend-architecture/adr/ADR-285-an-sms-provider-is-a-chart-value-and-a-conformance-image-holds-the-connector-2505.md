# ADR-285 — An SMS provider is a chart value under ADR-126's hold, the realm gate reads who may edit the number, and a conformance image holds the connector (#2505), amending ADR-053, ADR-065, ADR-126 and ADR-270

**Decision.** **Notifications' chart names an SMS provider by `sms.baseUrl`,
which it ships empty, and by `sms.apiKeySecretRef` the Secret holding the key
the provider knows the worker by.** An address renders `Sms__BaseUrl`, HTTPS as
`commerce.requireUrl` holds every third party's, mounts `Sms__ApiKey` from the
Secret and opens an egress rule to `networkPolicy.sms`, on the port the address
dials unless one is stated, as
[ADR-065](ADR-065-every-workload-is-fenced-by-a-default-deny-networkpolicy.md)
reads every third party's. Empty, none of the three renders and the worker
writes no SMS notice, as
[ADR-270](ADR-270-sms-is-a-third-channel-sent-over-a-neutral-protocol-to-a-number-the-customer-cannot-edit-2505-amending-adr-052-and-adr-120.md)
says. An `sms` block on any other chart is refused, as a key crossing a service
boundary.
**The notifications descriptor holds `sms.baseUrl` empty** under
[ADR-126](ADR-126-the-rollout-keeps-a-values-path-empty-while-either-track-serves-a-revision-older-than-the-one-its-descriptor-names-1059.md),
the second path beside `push.apps`, until
`75782b300f20eea340a233d92d7f4a10d23e3637`, the last commit of the pull request
that added SMS deliveries. A worker from before it claims an SMS notice as
mail.
**The realm gate reads the realm's user profile** (`deploy/keycloak/`,
`check_user_profile`), of the Compose export and of a deployed realm alike:
`phoneNumber` and `phoneNumberVerified` are each either declared with
`permissions.edit` exactly `admin`, or undeclared under an unmanaged-attribute
policy that lets no user write one. `read_admin.py` reads the profile from
`GET /admin/realms/{realm}/users/profile`, which the account's `view-realm`
already allows, so it holds no further role.
**The neutral SMS protocol has a conformance suite in
[§12.7](../12-test-strategy.md)'s form**, `tests/Notifications.Conformance.Tests`,
run against the SMS simulator in CI and published as the
`notifications-conformance` image, on
[ADR-259](ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md)'s
and
[ADR-262](ADR-262-each-redelivery-check-is-excused-by-itself-and-the-conformance-image-carries-the-checks-alone-2426-amending-adr-259.md)'s
terms.
**Why.** ADR-270 left the chart without the two keys for the hold's sake, and
§15.3 has a key join a chart when its host's code reads it, so the exception
ended when a commit on `main` could be named. A name is the pull request's tip
rather than `98f6a191`, the commit that made the claim channel-aware, because
the commits between reached `main` together and probably have no image, and
naming the tip only ever refuses more. The realm gate is ADR-270's
unread consequence: a realm already running does not take the shipped profile,
and a number its owner could edit keeps the verified flag the number before it
earned, so a stolen session would redirect the messages. A gate that read only
the export would pass that realm. §12.7 owes the suite from the release whose
chart can name a provider, which this one is.
**Consequences.** **The first provider is named in a second rollout**, once a
release from SMS deliveries onward is the stable track, and a deployment
that requires an SMS pair under ADR-120 cannot hold its address empty, so
it names that pair only after the same rollout. **The realm gate now
refuses a realm whose profile lets a customer edit either attribute**, every
rollout of every workload included and whether or not a provider is named,
because the gate is one predicate and the profile is the realm's, not
Notifications'. A realm that runs no SMS and declares neither attribute
passes while its unmanaged policy is absent, `DISABLED`, `ADMIN_VIEW` or
`ADMIN_EDIT`. **Delivery status and a
second provider are still owed** as ADR-270 states them, and the suite
holds what the first version of the protocol says and nothing more.

**Amended by
[ADR-408](ADR-408-a-proved-telephone-number-lapses-unless-it-signs-in-again-3096-amending-adr-052-adr-270-adr-285-adr-303-and-adr-313.md)**:
the realm gate judges a third attribute, `phoneNumberVerifiedUntil`, on the
terms of the other two.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
