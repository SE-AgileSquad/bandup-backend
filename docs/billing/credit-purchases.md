# Credit purchases: mock checkout and fulfillment

The current API supports the catalog, persistent purchase orders and simulated payment
completion with credit fulfillment. Mock checkout moves no money and has no hosted payment
page. Learner balance/history routes arrive in phase 4. Creating an order does not grant credits.

## Setup

Keep existing database, authentication, CAPTCHA and email configuration. No new secret or
external account is required. Apply the additive migration explicitly from the repository root:

```bash
dotnet run --project src/BandUp.Api --launch-profile http -- --migrate
dotnet run --project src/BandUp.Api --launch-profile http
```

Development appsettings enables purchases with the three demo USD offers from ADR 0020.
Base settings disable purchases. Enabled Mock is permitted only with the Development or
Testing environment; enabling it in Production, Staging or another environment fails validation.
Disabled purchases map no billing routes and expose no billing paths in OpenAPI.

| Key | Default / behavior |
|---|---|
| `CreditPurchases:Enabled` | false; true in API Development settings |
| `CreditPurchases:Provider` | `Mock`, exact spelling |
| `CreditPurchases:OrderLifetimeMinutes` | 15; valid range 1–60 |
| `CreditPurchases:Packages:<index>:Id` | Stable, unique, non-empty GUID |
| `...:Name` | Non-empty display name, up to 100 characters |
| `...:Credits` | Positive integer |
| `...:AmountMinor` | Positive 64-bit integer; cents for USD |
| `...:Currency` | USD; normalized from configured text |
| `...:Enabled` | true; false removes that offer from new purchases |

At most 100 offers are accepted. An empty/fully disabled catalog is allowed so order history
can remain available when sales are paused. Restart the API after configuration changes.
Use user secrets for overrides or environment-variable names with `__` separators. For example:

```bash
dotnet user-secrets set "CreditPurchases:OrderLifetimeMinutes" "20" --project src/BandUp.Api
```

The Worker does not need purchases enabled. Test hosts explicitly opt in; tests never use
personal credentials. Development fixture prices are not commercial pricing.

## Swagger flow

Open `/swagger`, sign in using the existing authentication flow, and keep its session cookies.
All five billing operations require an active user. Development Swagger supplies the existing
JSON/CSRF helper. Other cookie-based clients must send `X-Requested-With: bandup` with JSON POSTs.
The existing authentication middleware rejects deactivated accounts with 401. The Application
guard also checks active status, including again after the account lock has been acquired.

1. `GET /api/billing/packages`: returns the active offer array. Starter has ID
   `20000000-0000-0000-0000-000000000001`, 10 credits and `amountMinor: 500`, meaning USD 5.00.
2. `POST /api/billing/orders` with:

   ```json
   {
     "packageId": "20000000-0000-0000-0000-000000000001",
     "requestId": "30000000-0000-0000-0000-000000000001"
   }
   ```

   A new order returns `201`, a `Location` header and `{ order, checkout, isReplay: false }`.
   Its payment is Pending and `isFulfilled` is false. Checkout contains provider Mock,
   `checkoutUrl: null` and the order deadline. Copy `order.id` for the next operation.
3. Repeat the exact body: expect `200`, the same order/snapshot/deadline and `isReplay: true`.
   Reuse the request ID only for retries of that purchase. A new purchase needs a fresh GUID.
   Reusing it for another package returns `409 PURCHASE_REQUEST_CONFLICT`.
4. `GET /api/billing/orders/{orderId}`: inspect your order. Unknown/not-owned IDs both return
   `404 PURCHASE_ORDER_NOT_FOUND`.
5. `GET /api/billing/orders?page=1&pageSize=20`: newest-first purchase history with the standard
   `{ items, page, pageSize, totalCount }` response. Page size is capped at 100.
6. `POST /api/billing/mock/orders/{orderId}/complete`: use the copied `order.id` in the path
   and this body before the payment deadline:

   ```json
   { "outcome": "Succeeded" }
   ```

   Expect `200 PurchaseOrderDto` with `paymentStatus: "Succeeded"`, `isFulfilled: true`, and
   populated payment/fulfillment timestamps. The client sends no price, quantity or provider
   reference. The server verifies those values against the order's original snapshot.
7. `GET /api/auth/me`: `creditBalance` increases by 10 for Starter. A fresh signup goes from
   3 to 13. Repeat the completion: the response remains identical and the balance remains 13.
   Replaying after later spending does not restore spent credits.
8. To test other results, create a new order with a fresh request GUID, then complete it with
   `{ "outcome": "Failed" }` or `{ "outcome": "Cancelled" }`. Expect 200, that final payment
   status, `isFulfilled: false`, and no added credits. Repeating the same outcome is harmless;
   choosing a different outcome on any completed order returns `409 PURCHASE_ORDER_CLOSED`.

Omitted/null/undefined outcomes return 400. Unknown/not-owned order IDs return the same 404.
A new completion at/after the deadline returns `409 PURCHASE_ORDER_EXPIRED`; it cannot be
used to revive a Pending order. A previously recorded terminal result remains replayable
after the deadline, including fulfillment recovery for an already recorded success.

An expired Pending order reads as Expired, without changing the row during a GET. Replaying it
returns the original order with `checkout: null`; it does not extend its deadline or create a
replacement. Likewise, replay lookup precedes the current catalog: disabling/repricing an
offer cannot invalidate or alter an already created order.

## Infrastructure behavior

The existing transaction pipeline saves/commits before the endpoint returns success. Creation
locks the owner's credit-account row before checking `(userId, requestId)`. Concurrent matching
requests therefore recover the same committed order; different owners have independent request
identities. PostgreSQL unique indexes backstop both request identities and provider references.

Orders store their immutable package snapshot and provider identity in `billing.purchase_orders`.
UTC creation/deadline timestamps are calculated at PostgreSQL microsecond precision so persisted
replays match the first response exactly. Read projections filter ownership in SQL and paginate
in SQL. The store's write-lock operation refreshes persisted values and the `xmin` concurrency
token; it requires an open transaction and refuses to discard pending tracked changes.

Completion locks the account first and the owner-scoped order second. Concurrent requests
therefore see the committed final state, and two different purchases cannot overwrite one
another's balance increase. On verified success, the credit service checks for an existing
`PurchaseGrant` ledger entry whose reference is the order ID. It either reuses that exact
entry or adds the purchased quantity to the balance and creates one entry. Domain checks
the owner, quantity, reason and reference before linking fulfillment. The existing unique
ledger index is the database backstop. A fulfilled purchase with inconsistent ledger data
fails rather than being granted again. `CREDIT_BALANCE_LIMIT` (409) rejects integer overflow.

Mock checkout derives its reference from the order GUID, without an external call. Restarting
the process retains order history and checkout identity. The completion command stages a mock
choice in the current request's adapter, then verifies through the gateway interface. The
evidence is constructed from the persisted order, with the simulated status bound to that
exact order/reference. A separate scope cannot see an uncommitted choice. Ordinary verification
without staging reports persisted status, initially Pending. This simulation is available only
in Development/Testing with purchases enabled and Mock selected; it is not live payment proof.

Save/commit failures roll back order insertion or the entire payment/credit/fulfillment update.
The mock choice has no independent side effect to undo; retry it after fixing the database
failure. Verification mismatch returns 422; gateway unavailability returns 502. Neither grants
credits. Phase 3 needs no new secrets or migration beyond `AddCreditPurchaseOrders`.
A future external adapter must honor provider idempotency and handle delayed confirmations
and reconciliation separately.

## Review order

Start with `BillingEndpoints`, then the create/list/get Application handlers. Follow
`CreatePurchaseOrderHandler` through active-user validation, account locking, replay lookup,
catalog snapshot and checkout validation. Infrastructure implements the catalog/settings,
gateway and EF interfaces; the behavior above explains those adapters without requiring their
source for a feature review.

For phase 3, review the completion endpoint, `CompleteMockPaymentHandler`,
`PurchasePaymentProcessor`, `ICreditService.FulfillPurchaseAsync`/`CreditService`, then the
existing `PurchaseOrder.RecordPaymentOutcome` and `MarkFulfilled` guards. The handler owns
access checks, lock order and simulation/verification; the processor checks evidence and
applies the payment; the credit service owns balance and ledger changes. The transaction
pipeline commits the whole operation. See ADR 0020 for the lifecycle and future provider limits.
