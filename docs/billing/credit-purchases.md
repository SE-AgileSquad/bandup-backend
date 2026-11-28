# Credit purchases: phase-2 integration

The current API supports the catalog and persistent purchase orders. Mock checkout moves no
money and has no hosted payment page. Payment completion and credit grants arrive in phase 3;
learner balance/history routes arrive in phase 4. Creating an order does not grant credits.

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
All four billing operations require an active user. Development Swagger supplies the existing
JSON/CSRF helper. Other cookie-based clients must send `X-Requested-With: bandup` with JSON POSTs.
The existing authentication middleware rejects deactivated accounts with 401. The Application
guard also checks active status, including again after the creation lock has been acquired.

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
6. `GET /api/auth/me`: the existing credit balance is unchanged. The mock completion endpoint
   is not implemented/mapped at this checkpoint.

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

Mock checkout derives its reference from the order GUID, without a process-local dictionary or
external call. Restarting the process retains order history and checkout identity. Its current
verification operation reports the persisted state, initially Pending, and rejects mismatched
references; it does not manufacture a successful payment. Phase 3 adds simulation and fulfillment.

Save/commit failures roll back order insertion. A gateway error returns the standard Application
error; it does not create a successful order response or alter credits. A future external adapter
must honor provider idempotency and handle delayed confirmations/reconciliation separately.

## Review order

Start with `BillingEndpoints`, then the create/list/get Application handlers. Follow
`CreatePurchaseOrderHandler` through active-user validation, account locking, replay lookup,
catalog snapshot and checkout validation. Infrastructure implements the catalog/settings,
gateway and EF interfaces; the behavior above explains those adapters without requiring their
source for a feature review. See ADR 0020 for the complete lifecycle and future fulfillment contract.
