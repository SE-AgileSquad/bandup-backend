# ADR 0020: One-time credit purchases with a mock payment adapter

## Context and delivery boundary

Billing already owns credit accounts, signup grants, admin adjustments and the credit ledger.
Purchases reuse that balance and ledger. Payment processing is simulated while merchant
eligibility and a live provider remain undecided.

Phase 1 defined Domain models, Application contracts/interfaces, validation and policy.
Phase 2 implements packages and order create/get/list routes, configuration, persistence and
mock checkout. Apply `AddCreditPurchaseOrders` before using them. Phase 3 adds mock completion,
server verification and atomic credit fulfillment without a further schema migration.
Phase 4 adds learner credit balance/history queries and completes the seven routes below.
Order creation alone leaves payment Pending and does not change credits. Phases 3 and 4
reuse the phase-2 schema. See `docs/billing/credit-purchases.md` for the full Swagger flow.

## Offers and configuration

`CreditPackage` is an immutable catalog offer with a stable GUID, display name, positive
integer credit quantity, positive 64-bit `amountMinor` and normalized three-letter currency
code. The currency syntax check is not a complete ISO currency registry. The initial catalog
will use USD, with amounts in cents. The Infrastructure catalog must validate supported
currency and unique package IDs at startup. Requests cannot supply prices or credit quantities.

The following are development fixtures for the phase-2 catalog, not commercial prices:

| ID | Name | Credits | amountMinor | Currency |
|---|---|---:|---:|---|
| `20000000-0000-0000-0000-000000000001` | Starter | 10 | 500 | USD |
| `20000000-0000-0000-0000-000000000002` | Practice | 25 | 1000 | USD |
| `20000000-0000-0000-0000-000000000003` | Intensive | 50 | 1800 | USD |

Phase 2 binds `CreditPurchases:Enabled`, `CreditPurchases:Provider`,
`CreditPurchases:OrderLifetimeMinutes` and `CreditPurchases:Packages` through Infrastructure
options. Purchases default to disabled. The hosted-demo extension also binds
`CreditPurchases:AllowMockInProduction` (default false): Development/Testing needs no override,
while other hosts require that explicit opt-in. Selecting Mock or hiding its routes from
Swagger alone does not permit hosted mock payments. No new API key is needed. See the
[deployment guide](../billing/credit-purchases.md#hosted-demo-setup-production-or-staging).

The Application `CreditPurchasePolicy` accepts a supplied lifetime of 1–60 minutes; the planned
default is 15 minutes. It calculates the expiry from a caller-supplied UTC clock. Domain takes
the resulting deadline and never reads configuration or the system clock. No configuration
binding was active in phase 1. Phase 2 binds the supplied value through options. Existing
orders retain their original deadlines after a setting changes.

## Order and payment lifecycle

An order contains its owner, client request GUID, package snapshot, selected provider, UTC
creation/update times and exclusive payment deadline. Catalog edits or offer removal do not
change an existing order's credits, price, currency or package name.

Payment starts Pending. The server attaches one provider payment reference; retries cannot
replace it. Provider evidence must match the selected provider, stored reference, amount and
currency. Application also verifies the returned order ID. A redirect's query string or
client-supplied success flag is not evidence for a live provider.

Pending may become Succeeded, Failed, Cancelled or Expired. Identical terminal confirmations
are replays; contradictory terminal outcomes are conflicts. At the deadline, a Pending order
is effectively Expired even if its row has not been updated. Projections never mutate it.
Only pending orders before their deadline admit a new outcome. Expiry is server-controlled,
not a mock outcome accepted from client JSON. Timestamps must be UTC and writes cannot move
backwards relative to the order's last update.

The initial mock policy rejects a new payment result processed at/after expiry. An already
recorded success can still be replayed and fulfilled after expiry. Before adding a live gateway,
define reconciliation for delayed confirmations or funds received for an expired order; a new
adapter alone does not resolve those cases.

## Credit fulfillment and persistence requirements

Payment Succeeded and credit fulfillment are separate facts. A successful order may be
unfulfilled while a failed database operation is retried. Fulfillment requires a ledger line
with the order's owner, positive purchased credit quantity, `PurchaseGrant` reason and order
ID as `ReferenceId`. The order records that line's ID and fulfillment time. It cannot be
fulfilled by a second line. Failed, cancelled, pending and expired payments cannot be fulfilled.

Phase 3 updates the credit balance, inserts the ledger line and marks fulfillment within
one database transaction. Use write locks and the existing unique ledger `(Reason, ReferenceId)`
index; the Domain model alone does not provide cross-request concurrency protection. A purchase
must use its own credit-service operation, not impersonate an admin adjustment. Existing signup
and admin operations retain their behavior. Purchased credits share the existing balance and
have no separate expiry in this scope. Completion takes the credit-account lock before the
order lock, rechecks active status after waiting, and verifies the payment against the stored
snapshot. Different orders for one owner also serialize on the account, preventing lost updates.
The command pipeline commits payment, balance, ledger and fulfillment together. Save/commit
failures roll back all four; a retry can simulate the result again.

Fulfillment looks up `PurchaseGrant` by order ID before adding credits. An existing matching
grant can restore a missing order link without incrementing the balance; an already fulfilled
order remains unchanged even after subsequent spending. Missing or mismatched ledger data for
a fulfilled order is an invariant failure, never permission to grant again. Exceeding the
integer balance limit returns `409 CREDIT_BALANCE_LIMIT` and rolls back the payment transition.

Phase 2 enforces unique `(UserId, RequestId)` order creation and unique non-null
`(Provider, PaymentReference)` identities. The existing credit-account row is locked before
replay lookup, serializing creation per owner in the command transaction. This also rejects
missing accounts without creating them. Replaying the same request for the same user/package
recovers the original order, snapshot, deadline and checkout; a different package with that
request ID conflicts, even if the original order is closed. The same request GUID used by
another user is a separate identity. Concurrent creation needs locking or unique-violation
recovery, not just a read-before-insert check.

`IPaymentGateway.StartCheckoutAsync` uses OrderId as provider idempotency identity. A gateway
call is not rolled back by a database failure. Checkout retries must recover the same provider
payment. Mock will use durable order state; API restart must not erase purchase history.
Mock has no hosted payment UI: `checkoutUrl` is null and Swagger invokes the simulation route.
The scoped mock adapter stages the chosen result only for that request's exact order/reference,
then returns server-built evidence through `VerifyAsync`. Without staging, verification reads
the persisted order state. There is no external money movement or independently durable mock
payment side effect. A successful transaction persists the result; rollback/restart discards
only an uncommitted simulation. Both simulator and gateway interfaces share that scoped adapter.

## HTTP contract

All learner routes require an authenticated, active user and owner-scoped reads. Session
cookies and the existing JSON/CSRF rules apply. Another user's order returns the same 404 as
an unknown order. List routes use the existing paginated response and limits.

| Method and path | Input | Success |
|---|---|---|
| `GET /api/billing/packages` | None | `200` array of `CreditPackageDto` |
| `POST /api/billing/orders` | `packageId`, `requestId` | `201 CreatePurchaseOrderResult`; `200` for a matching replay |
| `GET /api/billing/orders/{orderId}` | Order GUID | `200 PurchaseOrderDto` |
| `GET /api/billing/orders` | `page`, `pageSize` | `200 PagedResult<PurchaseOrderDto>` |
| `GET /api/billing/credits` | None | `200 CreditBalanceDto` |
| `GET /api/billing/credits/transactions` | `page`, `pageSize` | `200 PagedResult<CreditTransactionDto>` |
| `POST /api/billing/mock/orders/{orderId}/complete` | Explicit `outcome`: `Succeeded`, `Failed`, `Cancelled` | `200 PurchaseOrderDto` |

The simulation route requires purchases enabled and Mock selected, plus Development/Testing
or the explicit `AllowMockInProduction` hosted-demo opt-in.
It must process through payment verification and the shared fulfillment path. Missing, null
or undefined outcomes fail validation; omission must not default to success. A repeated
identical completion returns the recorded state without granting credits again.

Creation returns `{ order, checkout, isReplay }`. Checkout contains the provider, optional
hosted URL and deadline; it is null for a closed order. Public orders expose package snapshot,
payment status and `isFulfilled`/`fulfilledAt`, but not owner ID, internal provider reference
or fulfillment ledger ID. A projected Expired status can have null `paymentResolvedAt` until
an explicit command records expiry. Balance is an integer; a missing account is a conflict,
not a fabricated zero. Public credit history excludes internal admin notes and actor IDs.

Both credit reads derive ownership from the authenticated current user, never a route/body
user ID. They use `ICreditQueries` and SQL projections without tracking, writes or a command
transaction. Balance reads the existing account value; it does not calculate a page's sum.
An existing zero balance returns 200; either read returns `409 CREDIT_ACCOUNT_NOT_FOUND`
when no account exists. History includes all ledger reasons, not just purchases. It is ordered
by `CreatedAt DESC, Id DESC` and uses the standard default 20 / maximum 100 page size. Numeric
out-of-range page values are clamped; malformed/out-of-Int32 query values return 400. Large
page offsets are computed as 64-bit values before applying SQL Skip/Take. Public items contain
exactly `id`, `delta`, `reason`, `referenceId`, `createdAt`; an order reference can link a
`PurchaseGrant` to the corresponding purchase. Admin notes/actors remain available only to
the existing authorized admin history. Credit responses use `Cache-Control: no-store`.

The existing `CreditPurchases:Enabled` gate continues to control the whole billing group,
including these reads. With the feature disabled, no billing routes are mapped, even with
the hosted-demo opt-in enabled. This scope does not add a live provider, hosted checkout,
refund workflow, subscriptions or a new spending API.

| Error code | HTTP |
|---|---:|
| `VALIDATION_ERROR` | 400 |
| Existing authentication/authorization errors | 401 / 403 |
| `CREDIT_PACKAGE_NOT_FOUND`, `PURCHASE_ORDER_NOT_FOUND` | 404 |
| `PURCHASE_REQUEST_CONFLICT`, `PURCHASE_ORDER_CLOSED`, `PURCHASE_ORDER_EXPIRED`, `CREDIT_ACCOUNT_NOT_FOUND`, `CREDIT_BALANCE_LIMIT` | 409 |
| `PAYMENT_VERIFICATION_FAILED` | 422 |
| `PAYMENT_GATEWAY_UNAVAILABLE` | 502 |

Rejected state transitions must be mapped to expected Application errors before calling
Domain mutators. Domain exceptions represent violated invariants, not normal HTTP outcomes.

## Verification

`BILL-01`: package snapshots, valid money/identifiers, supplied expiry policy.
`BILL-02`: creation request validation, owner/idempotency contracts, adapter boundaries.
`BILL-03`: explicit mock outcomes, matched evidence, replays and contradictory results.
`BILL-04`: expiry boundaries and monotonic UTC timestamps.
`BILL-05`: payment/fulfillment separation and the exact purchase ledger link.
`BILL-06`: owner-scoped credit reads, missing/zero accounts, public history and stable bounded pagination.

Phase-1 tests cover pure Domain behavior, JSON contracts and validator registration. Phase-2
integration tests exercise PostgreSQL uniqueness, concurrent creation/replays, rollback,
owner isolation, active-user checks, expiry projections, configuration gates and OpenAPI.
Phase-3 tests exercise successful/unsuccessful completion, matched verification, concurrent
identical and competing results, separate concurrent orders, expiry after asynchronous work,
durable replays/recovery, overflow, and save/commit rollback of payment and all credit writes.
Phase-4 tests cover the learner balance and history through HTTP and PostgreSQL, signup and
purchase grants, negative ledger deltas, authorized admin adjustments with private metadata,
owner isolation, access guards, no-tracking reads, page boundaries, feature gates and OpenAPI.
