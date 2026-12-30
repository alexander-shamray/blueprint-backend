# Procedure — moving a broker from RabbitMQ 4.1 to 4.4

**Do not start 4.4 on a volume that 4.1 wrote while orders are in flight.** It
starts, reports healthy, keeps its queues and accounts, and drops every pending
saga timeout without logging it. An order whose timeout is lost waits for ever.

A timeout is a message the delayed exchange holds
([ADR-021](../../../docs/backend-architecture/adr/ADR-021-saga-timeouts-are-scheduled-by-the-broker.md)).
The original plugin holds it in Mnesia, and the fork on 4.4 reads only its own
Leveled store
([ADR-438](../../../docs/backend-architecture/adr/ADR-438-the-broker-runs-rabbitmq-4-4-with-cloudamqps-delayed-exchange-3046.md)).
The fork's 4.2 build reads both and copies one into the other, so the way
through is 4.2.

**A local stack with nothing to keep needs none of this.** `docker compose -f
deploy/compose/docker-compose.yml down -v` removes the volume, with every other
store's data, and the next `up --build` starts clean.

## Before you start

- Rehearse the path on a copy of the volume. A timeout exists in one copy, on
  one node, and a step that goes wrong cannot be undone.
- Back up the volume with the broker stopped.
- **Never disable the plugin**, not even to swap its files: disabling it
  deletes what it holds.
- **Do not enable `khepri_db` on 4.1.** The fork migrates when that flag is
  enabled under it, and with the flag already on it starts from an empty store.
  If it is already on, stop publishing and let every pending timeout fire
  before going on.

## The steps

Each step keeps the node name and the volume. For Compose the name is the
`hostname` [§14.1](../../../docs/backend-architecture/14-local-development.md) fixes.

1. **On 4.1, enable the stable feature flags and count what is pending.** `all`
   leaves `khepri_db` off, which is what the next steps need.

   ```bash
   rabbitmqctl enable_feature_flag all
   rabbitmqctl list_feature_flags name state
   rabbitmqctl eval "[{element(4, element(2, E)), rabbit_delayed_message:messages_delayed(E)} || E <- rabbit_exchange:list(<<\"/\">>), element(3, E) =:= 'x-delayed-message']."
   ```

2. **Start 4.2 on the same volume, with the fork.** Build it from
   `deploy/compose/rabbitmq/Dockerfile` with three changes:

   | | |
   |---|---|
   | Base image | `rabbitmq:4.2-management-alpine` |
   | Archive | `v4.2.8/rabbitmq_delayed_message_exchange-4.2.8-erlang-26.zip` from the fork's releases |
   | SHA-256 | `e925128368ff19769a73a00960d166aabf4eff5a61cf6a5aa41f65685343bc8e` |

   **Take `load_definitions` out of `20-commerce.conf` for this step.** 4.2.9
   refuses a permission pattern over 1024 characters and does not start on this
   repository's `definitions.json`. The accounts and grants are already in the
   volume.

3. **Enable `khepri_db` on 4.2.** This is what copies the timeouts, and 4.4
   needs the flag. Count again: the number is the one from step 1, less what has
   fired since.

   ```bash
   rabbitmqctl enable_feature_flag all
   rabbitmqctl enable_feature_flag khepri_db
   ```

4. **Start 4.4 on the same volume**, from this repository's Dockerfile as it is,
   with `load_definitions` back. Count once more, then enable what 4.4 adds:

   ```bash
   rabbitmqctl enable_feature_flag all
   ```

There is no way back to an earlier line on the same volume after step 3. The
backup is the way back, and it loses what happened since.

## What was measured

Once, by hand, on 30 December 2026, on one node with a volume from this
repository's 4.1 image. Three messages were armed on 4.1 through an
`x-delayed-message` exchange, for 2 seconds, 75 seconds and 3 days. The first
fired on 4.1, so two were pending when the broker was stopped.

| Path | Pending on 4.4 | 78 s after arming |
|---|---|---|
| 4.1.8 → 4.2.9 with fork 4.2.8, `khepri_db` enabled → 4.4.2 with fork 4.4.1 | 2 | the 75 s message was delivered, the 3-day one still pending |
| 4.1.8 → 4.4.2 with fork 4.4.1 | **0** | nothing delivered |
| 4.1.8 → 4.2.9 with fork 4.2.8, `khepri_db` left off → 4.4.2 with fork 4.4.1 | **0** | nothing delivered |

All three brokers started, and none logged a loss. A cluster was not tried: the
fork's
[own procedure](https://github.com/cloudamqp/rabbitmq-delayed-message-exchange#upgrading-from-the-original-plugin)
covers one.
