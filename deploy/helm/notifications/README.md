# The Notifications charts

`notifications` is the worker, whose hook migrates the schema. `notifications-api`
has no `migrate-job.yaml` and reads that schema, so it is installed after the
worker and at the tag the worker serves: the two roll in lockstep and the
rollout refuses the worker's next tag otherwise
([ADR-122](../../../docs/backend-architecture/adr/ADR-122-notifications-two-hosts-roll-in-lockstep-so-a-migrations-previous-release-is-the-one-both-hosts-run-1038.md),
ADR-118). One filter builds all three images, so the two charts take one tag.

The relay, the sender and the relay user, the push providers' ids once an app
names their platform, Keycloak's admin base, and the language set, zone and
windows have no default: the relay and the push providers are processors the
deployment chooses, and the rest are facts about where it runs (ADR-053). The
language set is a list, which is the other reason it belongs in a values file
rather than behind `--set-string`'s comma. The BFF's two charts state the same
`push.apps`.

An environment's values file states, under the umbrella, as
[the charts' README](../README.md) lays the file out:

```yaml
notifications:
  mail:
    # The relay this deployment submits to, a processor with a country
    # (ADR-053). Its password is the notifications-mail Secret.
    host: smtp.staging.example.com
    from: "Commerce <no-reply@staging.example.com>"
    userName: notifications
  sms:
    # ADR-270's provider, a connector serving the neutral protocol; its key
    # is notifications-sms. The rollout holds it empty while either track
    # predates SMS (ADR-126).
    baseUrl: https://sms.staging.example.com/
    fallback:
      # ADR-296's second provider, its key notifications-sms-fallback; held
      # empty while either track predates the hand-on (ADR-297).
      baseUrl: https://sms-two.staging.example.com/
  push:
    # ADR-117's apps; the BFF states the same list, so every token it
    # registers has a provider here.
    apps: &apps
      - { appId: com.example.shop, platform: fcm }
      - { appId: com.example.shop.ios, platform: apns }
  fcm:
    # Required while an app names fcm; its key is notifications-fcm.
    projectId: commerce-staging
    clientEmail: notifications@commerce-staging.iam.gserviceaccount.com
  apns:
    # Required while an app names apns; its key is notifications-apns.
    teamId: ABCDE12345
    keyId: FGHIJ67890
  contactSource:
    # Keycloak's admin base; its realm is the authority's, which the chart
    # refuses to differ.
    baseUrl: https://id.example.com/
  jurisdiction:
    # ADR-053: the deployment's to state, and the chart ships none of them.
    languages: [ "en", "kk", "ru" ]
    timeZone: Asia/Almaty
    logRetention: "2190.00:00:00"
    contactRetention: "30.00:00:00"
    orderRetention: "90.00:00:00"
    consentRetention: "2190.00:00:00"
    # ADR-120's duties, which take no preference; [] states none.
    required: &required
      - order-placed/email
      - order-confirmed/email
      - order-packed/email
      - order-cancelled/email
      - payment-declined/email
      - payment-refunded/email
      - shipment-dispatched/email
      - shipment-delivered/email
      - receipt-issued/email
notifications-api:
  jurisdiction:
    # The same list, which the API host reads to show and refuse a duty.
    required: *required
```
