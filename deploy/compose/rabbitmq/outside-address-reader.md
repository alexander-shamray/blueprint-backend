<!-- Removed with: Ordering -->
# Learn where a confirmed order goes

`OrderConfirmed` carries no address, so a service that chooses a stock location
or plans a route when an order is confirmed reads it from Ordering, by the call
Shipping makes: `DeliveryAddresses.Get`, over gRPC. The reply has the address,
its delivery details and, where the customer gave them, the latitude and
longitude as decimal text; each is empty where the order has none. The service
is called `routing` below.

1. **Make it a responder first.** It will hold a customer's address, so it needs
   its account, steps 1 to 3 of
   [the accounts' page](README.md#give-a-service-outside-the-platform-its-account),
   with the part that consumes `OrderConfirmed` and the part that answers
   erasure requests, and
   [its name in the responder set](outside-responder.md).
   Nothing checks this: a service that reads addresses and is in no responder
   set keeps them past an erasure, and no request says so.

2. **Create its realm client**, with the one permission the read takes. Locally,
   in the shipped realm:

   ```bash
   docker compose -f deploy/compose/docker-compose.yml exec keycloak \
       /opt/keycloak/bin/kcadm.sh config credentials \
       --server http://localhost:8080 --realm master --user admin --password admin
   docker compose -f deploy/compose/docker-compose.yml exec -T keycloak \
       bash -s routing-worker < deploy/compose/keycloak/outside-address-reader.sh
   ```

   In Git Bash, set `MSYS_NO_PATHCONV=1` for the first. The second prints the
   client's secret. The realm is in the container, so repeat both after it is
   recreated. In a deployed realm, run the same script where `kcadm.sh` is
   logged in as an administrator, with the realm's name after the client's, and
   put the secret in your vault. The
   [realm gate](../../keycloak/README.md) finds the client by its permission and
   refuses a rollout onto one that is wider, so give it no second permission and
   leave its full scope off. A service that needs another permission has a
   second client for it.

3. **Let it reach Ordering.** The address is `http://ordering-api:8081`, an
   HTTP/2 port that no gateway route reaches. In a cluster the service runs in
   the platform's namespace, its pods labelled `app.kubernetes.io/name: routing`
   and `app.kubernetes.io/part-of: commerce`, and Ordering's network policy
   names it. Helm replaces a list whole, so repeat the two callers the chart
   ships:

   ```yaml
   ordering:
     networkPolicy:
       ingressFrom:
         - { workload: gateway, port: http }
         - { workload: shipping, port: grpc }
         - { workload: routing, port: grpc }
   ```

4. **Copy the contract**,
   [`delivery_addresses.proto`](../../../src/Services/Ordering/Ordering.Api/Protos/delivery_addresses.proto),
   at the version whose images you run, and generate a client from it. A later
   version only adds fields. Send a client-credentials token of the client from
   step 2 as `authorization: Bearer <token>`. Keycloak itself refuses a wrong
   secret, when the token is asked for.

5. **Read once per order**, after `OrderConfirmed` and from a row of your own
   and not inside the consumer, so that an Ordering that is down holds up no
   message. An order's address does not change after it is placed.

   | Answer | What it means | What to do |
   |---|---|---|
   | `OK` | The address | Save it with the reply's `customer_id` and the event's `ErasedUnder` and `OccurredAt` |
   | `NOT_FOUND` | No such order, a cancelled one, or a customer who has been erased | Stop, and delete any copy you have |
   | `UNAUTHENTICATED` | The token has expired, or it is not for `commerce-api` | Ask Keycloak for a new token and try once more; if that is refused too, tell somebody |
   | `PERMISSION_DENIED` | The client lacks the permission, in its scope or on its account | Tell somebody; a retry does not change it |
   | `INVALID_ARGUMENT` | `order_id` is not a GUID with its hyphens | Fix the caller |
   | Anything else | Ordering is down or slow | Try again later |

6. **Erase your copy.** On `PersonalDataDeleteRequested`, delete the addresses
   you hold for `SubjectId`, but for an order whose `ErasedUnder` lists the
   `RequestId`, which was placed after that request. Record the request in the
   same transaction, and then answer. Two more rules close the gaps between your
   read and the request:

   - After you save an address, ask that record whether the customer has been
     erased, and delete the address if so. Leave out the requests in the order's
     `ErasedUnder`, and those that `PersonalDataDeleteClosed` closed more than
     `PersonalDataErasure.ClockMargin` before the event's `OccurredAt`.
     `PersonalDataErasure`, in `Blueprint.Common.Domain`, is the platform's own
     form of the record, and keeps a hash and not the customer's id.
   - Delete an address once its delivery is over, on `OrderCancelled` or after a
     window you choose.

   The entry code and the courier's comment are personal data like the street:
   log none of them, and publish none on the broker.
