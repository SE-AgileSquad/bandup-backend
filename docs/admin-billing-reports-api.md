# SuperAdmin purchase reports

## Access and source

Both endpoints require an active SuperAdmin checked against the database, including when a
stale token claims SuperAdmin for an ordinary Admin. Responses use Cache-Control: no-store.
The report reads existing billing.purchase_orders. Credit-ledger entries are not purchases:
manual grants, Writing charges and Writing credit refunds do not count as money received.
No database migration or write operation is introduced.

## Routes

GET /api/admin/billing/report?from=2026-01-02&to=2026-01-02&userId=UUID&timeZone=Asia/Tehran
GET /api/admin/billing/purchases?from=2026-01-02&to=2026-01-02&userId=UUID&page=1&pageSize=20

All filters are optional and shared by both endpoints:

| Input | Meaning |
|---|---|
| userId | Omit for all users; includes inactive accounts. Unknown user returns 404; empty UUID returns 400. |
| from | Gregorian YYYY-MM-DD, inclusive local start day. Convert Jalali input in the frontend. |
| to | Gregorian YYYY-MM-DD, inclusive local end day. Same from/to means ONE complete local day. |
| timeZone | IANA zone; default Asia/Tehran. Response echoes the normalized zone and UTC boundaries. |

Default to is today in the selected zone. Missing from means the preceding 30 inclusive days,
ending at to. from alone extends to today. At most 366 inclusive days are accepted; use adjacent
windows for longer history. Reversed/unrepresentable dates and unsupported zones return 400.
Never increment an inclusive date by 24 UTC hours in the frontend; local-day UTC boundaries
are returned as period.startUtc and period.endUtcExclusive.

The shared report timestamp is PaymentResolvedAt when resolved, otherwise CreatedAt. The
order list exposes this as reportedAt and sorts descending by it then order ID. Thus a payment
confirmed after midnight is counted on its confirmation day, even when its order was created
the previous day. No row after period.generatedAt is included. This is a current report of
resolved payments/unresolved orders, not a reconstruction of historical order-state changes.
Pending orders whose expiry has passed are reported as Expired without changing the database.
Creation-cohort funnel/conversion analytics are not implied by these status counts.

## Report output

- period: inclusive local dates, normalized zone, UTC boundaries and generatedAt.
- userId: applied account filter, or null for site-wide reporting.
- orders: all matching orders, including unsuccessful and unresolved orders.
- successfulPurchases: matching Succeeded payments only.
- buyers: distinct users with matching successful payments.
- statuses: all five statuses with counts, including zeros.
- sales: successful count, unique buyers, amountMinor, averageAmountMinor, fulfilledCredits,
  awaitingFulfillment, separately for every currency AND provider.
- packages: successful purchases grouped by historical package ID, name, credit quantity,
  unit price, currency and provider. Price/name changes remain separate rows. This works
  for retired packages and does not rely on the current catalog.
- daily: chart-ready local date, currency, provider, successful purchases, unique buyers
  and amountMinor. Zero-sale dates are filled for groups with sales in the selected period.
  A fully empty period returns daily: [], sales: [], packages: [] and zero status counts.

Amounts use exactly the stored AmountMinor/Currency convention. Do NOT infer tomans, divide
all currencies by 100 or sum different currencies. No exchange-rate conversion, monetary
refund/fee calculation or net-revenue claim is made. Providers are separate on purpose:
`mock` amounts are SIMULATED payments, not real cash revenue. The frontend must label/filter
mock groups separately when presenting financial totals. Distinct buyer counts cannot be
summed across dates, currencies or packages to obtain the period's distinct buyers.

fulfilledCredits counts only credits on successfully fulfilled orders. AwaitingFulfillment
flags successful payments not yet credited. Average amounts use decimal arithmetic; totals
are not narrowed to 32-bit integers. Report aggregates run in PostgreSQL and use one
Repeatable Read snapshot so separate counters/groups agree under concurrent payments.

## Purchase list output

Returns { period, userId, orders: { items, page, pageSize, totalCount } }.
Page defaults to 1, pageSize to 20 and is clamped to 1–100 by the existing PageRequest policy.
Rows contain purchase ID, user ID/current name/email, historical package ID/name/credits,
amountMinor, currency, provider, effective paymentStatus, isFulfilled, createdAt,
paymentResolvedAt, fulfilledAt and reportedAt. Provider payment references and secrets are
not returned. Totals and page rows share a single Repeatable Read snapshot.

## Frontend use

Use report alone for cards, pie/bar charts and daily charts. Fetch purchases only when the
operator opens the detailed table; carry the SAME filters and timezone to both requests.
To show a user's purchase history, supply userId; omit it for the whole site. A valid user
with no matching orders has an empty report, while a non-existent user returns 404.
Only expose these controls to SuperAdmin; the backend enforces the same restriction.
