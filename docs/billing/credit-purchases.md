# Credit purchases: complete mock billing flow

The current API supports the catalog, persistent purchase orders and simulated payment
completion with credit fulfillment. Mock checkout moves no money and has no hosted payment
page. All four phases are implemented, including learner balance and transaction history.
Creating an order does not grant credits. Phase 4 reuses the phase-2 schema and configuration.

## Setup

Keep existing database, authentication, CAPTCHA and email configuration. No new secret or
external account is required. Apply the additive migration explicitly from the repository root:

```bash
dotnet run --project src/BandUp.Api --launch-profile http -- --migrate
dotnet run --project src/BandUp.Api --launch-profile http
```

Development appsettings enables purchases with the three demo USD offers from ADR 0020.
Base settings disable purchases. Enabled Mock is permitted in Development/Testing by default.
Production, Staging and other environments require the explicit `AllowMockInProduction=true`
opt-in; without it, enabling purchases fails startup validation.
Disabled purchases map no billing routes and expose no billing paths in OpenAPI.
This includes the balance/history reads: the existing flag controls the whole billing group.

| Key | Default / behavior |
|---|---|
| `CreditPurchases:Enabled` | false; true in API Development settings |
| `CreditPurchases:Provider` | `Mock`, exact spelling |
| `CreditPurchases:AllowMockInProduction` | false; explicitly permits simulated payments outside Development/Testing |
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

## Hosted demo setup (Production or Staging)

This opt-in exposes simulated payment completion to signed-in active users for their own
orders. Choosing `Succeeded` grants the configured credits without charging money. Use it
for a hosted demo; a paid service needs a real payment adapter. Keep the host environment
as Production/Staging and retain the existing authentication and CAPTCHA settings.

The production Compose file already forwards these API settings, defaulting both flags to
false. Set the following in the deployment environment or `infra/env/prod.env`:

```dotenv
CreditPurchases__Enabled=true
CreditPurchases__Provider=Mock
CreditPurchases__AllowMockInProduction=true
CreditPurchases__OrderLifetimeMinutes=15
```

The existing GitHub Actions **staging environment** uses different variable names. Set these
under Settings → Environments → staging → Environment variables:

```dotenv
BILLING_ENABLED=true
BILLING_ALLOW_PRODUCTION_MOCK=true
BILLING_ORDER_LIFETIME_MINUTES=15
```

The workflow maps them to the API settings above and fixes the provider to Mock. Its values
override the server env file. The staging deployment script currently requires both billing
flags to be true. The workflow deploys `development` to staging; it does not deploy `main`
to production automatically.

Compose supplies Starter (10 credits / USD 5), Practice (25 / USD 10) and Intensive (50 / USD 18)
unless their `CreditPurchases__Packages__<index>__<field>` variables are overridden. A deployment
outside Compose must configure its own packages; base appsettings has an empty catalog.

Redeploy/recreate the API container after changing environment variables; restarting the
existing container does not replace its environment. The deployment scripts already apply
database migrations before rollout, including `AddCreditPurchaseOrders`. This flag needs no
new migration or Worker setting.

Use the authenticated flow below to verify packages, create an order and complete it twice.
The balance must increase once by the package quantity and history must contain one
`PurchaseGrant` for that order. `Enabled=false` removes the entire billing API even when
`AllowMockInProduction=true`.

## Swagger flow

Open `/swagger` on the same API origin used for requests. All seven billing operations require
an active user. Development Swagger supplies the existing
JSON/CSRF helper. Other cookie-based clients must send `X-Requested-With: bandup` with JSON POSTs.
The existing authentication middleware rejects deactivated accounts with 401. The Application
guard also checks active status, including again after the account lock has been acquired.

For a local Swagger run with the Development-only Fake CAPTCHA provider, register a test user
with `POST /api/auth/register` (201):

```json
{
  "email": "billing-tester@example.test",
  "password": "PurchaseTest123!",
  "displayName": "Billing Tester",
  "captchaToken": "fake-captcha-token"
}
```

If the account already exists, skip registration. Then `POST /api/auth/login` (200):

```json
{
  "email": "billing-tester@example.test",
  "password": "PurchaseTest123!",
  "captchaToken": "fake-captcha-token"
}
```

Use the account's actual current password if it has changed. Fake CAPTCHA is only for the
configured local/test provider; Turnstile requires a real widget token. Login sets the existing
HttpOnly session cookies; do not paste a token into Swagger's Authorize dialog. Local HTTP
needs the existing `Auth:RequireSecureCookies=false` setting; HTTPS can use secure cookies.
These billing changes require no new auth, email, CAPTCHA or payment secrets.

Before creating an order, call `GET /api/billing/credits` with no body. A newly registered
account returns `200 { "balance": 3 }`. `GET /api/billing/credits/transactions` shows one
`SignupBonus` entry with delta 3. Existing accounts may have a different balance/history.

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
7. `GET /api/billing/credits`: balance increases by 10 for Starter. A fresh signup goes from
   3 to 13. `GET /api/billing/credits/transactions?page=1&pageSize=20` shows the `PurchaseGrant`
   entry with `delta: 10` and `referenceId` equal to the order ID. `GET /api/auth/me` agrees
   through its existing `creditBalance` field. Repeat completion: the response remains identical,
   the balance remains 13, and history contains only one grant for that order. Replaying after
   later spending does not restore spent credits.
8. To test other results, create a new order with a fresh request GUID, then complete it with
   `{ "outcome": "Failed" }` or `{ "outcome": "Cancelled" }`. Expect 200, that final payment
   status, `isFulfilled: false`, and no added credits. Repeating the same outcome is harmless;
   choosing a different outcome on any completed order returns `409 PURCHASE_ORDER_CLOSED`.

For a fresh account immediately after buying Starter, a history response has this shape
(IDs and timestamps are illustrative; the API supplies the actual values):

```json
{
  "items": [
    {
      "id": "40000000-0000-0000-0000-000000000002",
      "delta": 10,
      "reason": "PurchaseGrant",
      "referenceId": "50000000-0000-0000-0000-000000000001",
      "createdAt": "2026-11-28T09:05:00Z"
    },
    {
      "id": "40000000-0000-0000-0000-000000000001",
      "delta": 3,
      "reason": "SignupBonus",
      "referenceId": null,
      "createdAt": "2026-11-28T09:00:00Z"
    }
  ],
  "page": 1,
  "pageSize": 20,
  "totalCount": 2
}
```

Both credit GETs have no request body or user-ID parameter. The server selects the signed-in
owner. History includes all recorded credit activity, including existing admin adjustments;
it is not a list of payment orders. Writing charge/refund reason names already exist in Domain,
but this branch adds no writing charge/refund use case. History can display those entries
when their corresponding feature records them. Positive delta means credits added; negative
means credits deducted. `totalCount` counts all matching
ledger entries; do not derive the balance by summing one page. Admin notes and admin actor IDs
are excluded. The authorized admin history retains its existing full response.

Pages default to 1/20 and cap size at 100; nonpositive values clamp to 1. Large pages return
an empty array with the actual total count. Invalid text or numbers beyond Int32 return 400.
Ties in `createdAt` are broken by ID descending for deterministic pagination. Each request
reads committed database values independently; concurrent activity can change later pages.
No reads update payment state, create accounts, grant credits or write ledger entries.
These responses carry `Cache-Control: no-store`.

Expected checks for the credit reads:

| Check | Result |
|---|---|
| Existing account at zero | 200 with `balance: 0`; history remains available |
| Missing account | 409 `CREDIT_ACCOUNT_NOT_FOUND` for either credit read |
| Signed out or deactivated account | 401 |
| Another user signs in | Only that user's balance/history |
| Failed, cancelled, expired or Pending purchase | No purchase grant in history |
| Replay a successful purchase | Same single grant; no balance increase |
| Authorized admin adjustment | Balance and public delta update; private metadata stays hidden |
| Feature disabled | 404 for all billing URLs; absent from OpenAPI |

Existing session refresh and logout are unchanged: `POST /api/auth/refresh` and
`POST /api/auth/logout` use `{}`. After logout, either credit GET returns 401.

Omitted/null/undefined mock outcomes return 400. Unknown/not-owned order IDs return the same 404.
A new completion at/after the deadline returns `409 PURCHASE_ORDER_EXPIRED`; it cannot be
used to revive a Pending order. A previously recorded terminal result remains replayable
after the deadline, including fulfillment recovery for an already recorded success.

An expired Pending order reads as Expired, without changing the row during a GET. Replaying it
returns the original order with `checkout: null`; it does not extend its deadline or create a
replacement. Likewise, replay lookup precedes the current catalog: disabling/repricing an
offer cannot invalidate or alter an already created order.

## Frontend integration

Load the balance when opening the dashboard or billing screen, and load history with its
own page parameters. Cross-origin browser clients use the existing credentialed CORS setup
and `credentials: "include"`; neither GET needs the CSRF header. JSON POSTs with session
cookies still require the existing header. Derive the current owner from the session rather
than adding a user ID to requests.

Refresh balance/history after successful purchase fulfillment or a known credit adjustment.
Treat the returned balance as authoritative; neither creating checkout nor clicking a mock
success button is enough to add credits in client state. Retry the same order/outcome after
an uncertain response rather than creating another purchase. For a transaction with reason
`PurchaseGrant`, its `referenceId` can open the owner-scoped order detail route.

The mock completion call is a simulated demo/test interaction, including explicitly opted-in
hosted demos. This feature adds no live payment
service or new endpoint for spending credits. Signup grants, purchase fulfillment and admin
adjustments use the shared credit service; writing billing integration remains separate.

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
with purchases enabled and Mock selected, in Development/Testing or with the explicit
`AllowMockInProduction` opt-in; it is not live payment proof.

Save/commit failures roll back order insertion or the entire payment/credit/fulfillment update.
The mock choice has no independent side effect to undo; retry it after fixing the database
failure. Verification mismatch returns 422; gateway unavailability returns 502. Neither grants
credits. Phases 3 and 4 need no new secrets or migration beyond `AddCreditPurchaseOrders`.
A future external adapter must honor provider idempotency and handle delayed confirmations
and reconciliation separately.

`ICreditQueries` reads only the authenticated owner's account and ledger rows. The balance
query selects a nullable integer so a missing account stays distinguishable from zero. History
filters ownership before counting/ordering/paging in SQL, selects only the five public fields,
and uses no entity tracking. The existing pagination helper calculates offsets with a 64-bit
integer to avoid overflow for very large pages. Both handlers check active-user access and
return a conflict for a missing account. They are queries, so no command transaction is opened.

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

For phase 4, follow the two new GET mappings in `BillingEndpoints` into `GetCreditBalanceHandler`
and `ListCreditTransactionsHandler`. Then review `PurchaseUserAccess`, `ICreditQueries`,
`CreditBalanceDto`, `CreditTransactionDto` and the existing pagination types. The Infrastructure
behavior above covers the adapter without requiring its source. No Domain changes were needed:
the existing credit account, ledger and purchase invariants remain responsible for writes.

## Verification commands

From the backend repository root:

```bash
dotnet build -c Release --no-restore
dotnet test -c Release --no-build
dotnet ef migrations has-pending-model-changes --project src/BandUp.Infrastructure --startup-project src/BandUp.Api --configuration Release --no-build
git diff --check
```

Integration tests use disposable PostgreSQL/Redis/RabbitMQ containers with synthetic configuration.
They require Docker Desktop's Linux engine and do not use the development database or secrets.
The credit read/write tests belong to `CreditPurchaseTests`; `BILL-06` identifies phase-4 cases.
