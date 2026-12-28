# Runbooks

Every alert has a runbook and every runbook an alert; two alerts share one
only where `SHARED_RUNBOOKS` in `deploy/observability/check.py` declares it.

[§13.9](../backend-architecture/13-observability.md) is the specification:
*"Every alert links to a runbook. An alert that fires at 03:00 with no procedure
attached is a page to somebody who will have to reason from scratch."* The
pairing is checked in both directions by
[`deploy/observability/check.py`](../../deploy/observability/check.py) — an
alert with no runbook and a runbook with no alert both fail the build.

**This file is not one of them.** `check.py` excludes exactly `README.md` and
declares that exclusion, so a second non-runbook file here has to be argued for
rather than added.

**A personal-data incident has its procedure elsewhere**, in
[`docs/personal-data-incident.md`](../personal-data-incident.md): it has no
alert, so the pairing would refuse it here, and
[ADR-053](../backend-architecture/adr/ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)
places it beside the personal-data extension. Its first line is the reporting
clock.

| Runbook | Alert | Loaded? |
|---|---|---|
| [`error-rate.md`](error-rate.md) | `ErrorRateGateway`, `ErrorRateService` | yes |
| [`latency.md`](latency.md) | `Latency` | yes |
| [`outbox-broker.md`](outbox-broker.md) | `OutboxBrokerLaneStalled` | yes |
| [`projection-lag.md`](projection-lag.md) | `OutboxLocalLaneStalled` | yes |
| [`outbox-growth.md`](outbox-growth.md) | `OutboxGrowth` | yes |
| [`outbox-abandoned.md`](outbox-abandoned.md) | `OutboxAbandonedRows` | yes |
| [`error-queue.md`](error-queue.md) | `ErrorQueueDepth` | yes |
| [`skipped-queue.md`](skipped-queue.md) | `SkippedQueueDepth` | yes |
| [`queue-backlog.md`](queue-backlog.md) | `QueueBacklogGrowing`, `DeliveryLagHigh`, `QueueWithoutConsumer` | yes |
| [`unattributed-order.md`](unattributed-order.md) | `UnattributedOrders` | yes |
| [`address-refused.md`](address-refused.md) | `AddressReadRefused` | yes |
| [`unscanned-shipment.md`](unscanned-shipment.md) | `UnscannedShipments` | yes |
| [`contact-refused.md`](contact-refused.md) | `ContactReadRefused` | yes |
| [`erasure-overdue.md`](erasure-overdue.md) | `ErasureRequestsOverdue` | yes |
| [`payment-pending.md`](payment-pending.md) | `PaymentPendingOverdue` | yes |
| [`payment-review.md`](payment-review.md) | `PaymentNeedsAPerson` | yes |
| [`payment-notifications-refused.md`](payment-notifications-refused.md) | `PaymentNotificationsRefused` | yes |
| [`payment-notifications-missing.md`](payment-notifications-missing.md) | `PaymentNotificationsMissing` | yes |
| [`payment-reconciliation-faults.md`](payment-reconciliation-faults.md) | `PaymentReconciliationFaulting` | yes |
| [`payment-refund-overdue.md`](payment-refund-overdue.md) | `PaymentRefundOverdue` | yes |
| [`payment-collection-overdue.md`](payment-collection-overdue.md) | `PaymentCollectionOverdue` | yes |
| [`payment-capture-failed.md`](payment-capture-failed.md) | `PaymentNotCaptured` | yes |
| [`migration-failure.md`](migration-failure.md) | `MigrationJobFailed` | yes |
| [`business-volume.md`](business-volume.md) | `BusinessVolumeDrop` | yes |
| [`default-tax-category.md`](default-tax-category.md) | `LinesTaxedByDefault` | yes |
| [`pricing-reservation-unsettled.md`](pricing-reservation-unsettled.md) | `PricingReservationsGivenUp` | yes |
| [`price-copy-late.md`](price-copy-late.md) | `PriceCopyLate` | yes |
| [`receipt-failed.md`](receipt-failed.md) | `ReceiptFailed` | yes |
| [`receipt-overdue.md`](receipt-overdue.md) | `ReceiptOverdue` | yes |
| [`exchange-import-stale.md`](exchange-import-stale.md) | `ExchangeImportStale` | yes |
| [`exchange-sales-unsent.md`](exchange-sales-unsent.md) | `ExchangeSalesUnsent` | yes |
| [`exchange-document-refused.md`](exchange-document-refused.md) | `ExchangeDocumentRefused` | yes |
| [`exchange-refusals-rising.md`](exchange-refusals-rising.md) | `ExchangeRefusalsRising` | yes |
| [`stuck-saga.md`](stuck-saga.md) | `StuckProcess` | yes |
| [`order-review.md`](order-review.md) | `OrdersAwaitingReview` | **no — signal owed** |
| [`redis-cold.md`](redis-cold.md) | `CacheHitRatioCollapse` | **no — signal owed** |

**Some alerts cannot fire yet**, because nothing publishes the instrument they
read. Their rules sit in `deploy/observability/alerts/awaiting-signal.yaml`,
unloaded, and each runbook opens by saying so. The procedures still work —
every query in them reads a table or a log that exists today — which is what
§13.9 means by *"write each one when the corresponding alert is created, not
after it first fires"*.

## Writing a new one

- **Open with what it means for a user**, not with what the metric did. The
  first paragraph is read at 03:00 by somebody deciding how alarmed to be.
- **Say what is *not* affected.** A broker-lane stall is a delivery failure and
  not a data-loss one, and knowing that is the difference between a calm hour
  and a panicked rollback.
- **Distinguish the fault from its lookalike.** Nearly every runbook here has
  one pair that fails identically on the graph and needs opposite responses.
- **Give the query, with the real table and column names.** A procedure that
  says "check the outbox" has not saved anybody anything.
- **Say how to close it**, and how to tell a fix from a quiet hour. Several of
  these alerts clear when traffic stops, which is not the same as recovery.

## Conventions

British spelling, prose wrapped at 120 columns, `§n.n` for blueprint
cross-references — the repository's conventions, and these files are inside the
one rule that says the blueprint and the code must not contradict each other.
Where a runbook and a chapter disagree, **the chapter wins**, exactly as §12
wins over `docs/testing.md`.
