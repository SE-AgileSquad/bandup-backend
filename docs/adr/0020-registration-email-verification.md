# ADR 0020: Verify registration email before creating an account

Date: 2026-11-30

Status: Accepted

## Context

The browser signup flow needs a registration-specific email code. Creating the user before
verification would allow password and OTP sign-in, password recovery and signup credits
before the email owner completes signup. Login and recovery codes have different purposes
and must not be accepted as registration credentials.

## Decision

`POST /api/auth/register` now returns `202` with a pending-registration challenge instead of
creating a user and returning `201`. It is the only registration start route, accepts the
full registration body and sends the verification email after the pending signup commits.
There is no email-only send endpoint that bypasses password validation or CAPTCHA.

Pending signup details are immutable: email, display name and BCrypt password hash. The
public ticket is a random GUID, separate from the internal database identifier. A six-digit
CSPRNG code is protected with HMAC-SHA256 bound to the registration purpose, ticket and
code version. The existing `OtpLogin:CodeProtectionKey` is a shared master key with distinct
purposes for registration/login code MACs and quota identifiers. There is no new required
secret. The existing OTP rate-limit provider selects Redis or single-process InMemory;
registration has its own Redis namespace and budgets.

Verification accepts only `verificationId` and `code`, creates the verified user, signup
credit account and ledger entry, consumes the ticket, invalidates other open tickets for the
same email and creates a normal refresh session in one database transaction. Only committed
success returns `200 { user }` with the normal HttpOnly cookies. Invalid-code outcomes commit
incorrect-guess counters before the API maps them to the generic public `422`.

PostgreSQL transaction advisory locks serialize operations by case-insensitive email before
row locks. Unique user-email and ticket indexes, constraints and xmin concurrency checks
provide additional integrity. Two simultaneous completions yield one account and one signup
bonus. Failed saves or commits roll back all account/session/credit/ticket changes and expose
no cookies. Email is staged through the existing post-commit queue.

## Policy

- Code lifetime: ten minutes, capped by the original thirty-minute registration lifetime.
- Five wrong guesses per ticket in total; resending does not reset guesses.
- Resend cooldown: sixty seconds, with fresh CAPTCHA. Rotating the code invalidates its
  predecessor and never changes the bound signup details.
- Starts and resends share fixed UTC hourly quotas: five admitted requests per email,
  twenty attempts per client IP. Verification quotas: twenty attempts per email and one
  hundred per client IP per fixed fifteen-minute window. Rejected/unknown requests also
  consume applicable quota. These policies are code constants, not environment settings.
- `422 INVALID_REGISTRATION_CODE` covers missing, wrong, expired, consumed, invalidated
  and exhausted tickets. Malformed JSON or fields use `400`; quotas/cooldown use
  `429 REGISTRATION_RATE_LIMITED`; existing account registration retains `409 EMAIL_TAKEN`.

## Consequences

This changes the signup response and requires coordinated frontend deployment. The frontend
uses six digits, keeps the returned ticket in memory and calls `/api/auth/register/email/verify`
or `/api/auth/register/email/resend` as needed. It does not first create an account and then
request another code. Signup verification automatically signs in; code errors do not trigger
refresh. Existing users continue to work
without forced verification. Their nullable `EmailVerifiedAt` is not backfilled with invented
proof. Trusted administrative account creation remains a separate workflow.

The new migration adds `identity.pending_registrations` and `identity.users.email_verified_at`.
Completed and invalidated tickets clear their password hash and code MAC. Expired pending rows
remain stored; automated cleanup/retention is not implemented in this slice. Losing a verify
response after commit requires normal login, because the code is single-use. Email delivery
remains asynchronous and best-effort in the current in-process queue, without durable retry.
Provider failures cannot create an unverified account, and `202` does not prove delivery.
