# Registration email verification

New signup is **start → receive email → verify → signed in**. No user, credit account,
signup bonus or session exists until verification succeeds. Existing accounts remain usable.
The API generates the code; Resend or Mailpit transports it. Registration, login OTP and
password-reset codes are separate flows and cannot substitute for each other.

## Run locally

Keep the existing database, Redis, RabbitMQ, JWT, OTP and recovery secrets. No new secret is
required: registration uses the configured `OtpLogin:CodeProtectionKey` with a distinct HMAC
purpose, and `OtpLogin:RateLimitProvider` with separate quotas. Keep that key stable across
API instances. Rotating it invalidates pending registration and login codes and changes
quota identifiers. Use Redis for a shared deployment; InMemory is local to each API process.

Follow [the local setup](auth-local-setup.md) for the dependency credentials and signing keys.
For an offline inbox, select Mailpit and start the optional compose profile:

```powershell
dotnet user-secrets set 'Captcha:Provider' 'Fake' --project src/BandUp.Api
dotnet user-secrets set 'Auth:RequireSecureCookies' 'false' --project src/BandUp.Api
dotnet user-secrets set 'Swagger:Enabled' 'true' --project src/BandUp.Api
dotnet user-secrets set 'Email:Provider' 'Mailpit' --project src/BandUp.Api
dotnet user-secrets set 'Email:MailpitBaseUrl' 'http://localhost:8025/' --project src/BandUp.Api
dotnet user-secrets set 'Email:FromEmail' 'no-reply@bandup.local' --project src/BandUp.Api
docker compose --env-file infra/env/dev.env -f infra/docker/docker-compose.dev.yml --profile recovery up -d --wait
dotnet run --project src/BandUp.Api --launch-profile http -- --migrate
dotnet run --project src/BandUp.Api --launch-profile http -- --urls http://localhost:18080
```

Stop the API before applying migrations. `--migrate` applies the pending migrations and
exits; normal startup deliberately does not apply them. Open `http://localhost:18080/ready`,
then `http://localhost:18080/swagger`. Mailpit is at `http://localhost:8025`.
InMemory delivery is test-only: there is no public endpoint for reading a code.

For Resend, retain `Email:Provider=Resend`, `Email:ResendApiKey`, `Email:FromEmail` and
`Email:FromName` instead of the Mailpit overrides above. Follow the existing
[Resend setup](auth-local-setup.md#7-use-resend-and-a-real-inbox-in-swagger). Enter a real
receiving email in the start body. Never send the provider key to Swagger or the frontend.
Resend sender/domain authorization remains provider configuration; there is no new adapter.

## Swagger requests and responses

### 1. Start registration

Call `POST /api/auth/register`. This is the only registration start endpoint and sends the
verification email as part of starting the pending signup:

```json
{
  "email": "registration-tester@example.com",
  "password": "ExamplePass123!",
  "displayName": "Registration Tester",
  "captchaToken": "fake-captcha-token"
}
```

`fake-captcha-token` works only in local Fake mode. Production start/resend calls need a
fresh Turnstile token from the frontend widget for each request. Password policy remains
10–128 characters with a letter and digit; display name is required, at most sixty characters.

Expect `202` and a response shaped like this (times and ticket are examples):

```json
{
  "verificationId": "9e94fbb5-4276-44b3-ae03-705062b1ab96",
  "maskedEmail": "r***@example.com",
  "codeLength": 6,
  "expiresAt": "2026-11-30T10:10:00+00:00",
  "resendAvailableAt": "2026-11-30T10:01:00+00:00"
}
```

Copy the **actual returned verificationId**, then read the six-digit code from the message
with subject `Verify your BandUp registration`. A `202` means the pending request committed,
not that delivery succeeded. Password login is rejected while this signup is only pending.
Login OTP and forgot-password requests also cannot turn a pending signup into an account.

### 2. Verify and sign in

Call `POST /api/auth/register/email/verify`:

```json
{
  "verificationId": "9e94fbb5-4276-44b3-ae03-705062b1ab96",
  "code": "012345"
}
```

Replace both examples with the returned ticket and received code. Preserve leading zeroes:
the code is a string of exactly six ASCII digits. Do not send email/password again here.

Expect `200`:

```json
{
  "user": {
    "id": "1301bfd6-e491-4e36-98a8-fbd228f19413",
    "email": "registration-tester@example.com",
    "displayName": "Registration Tester",
    "role": "User",
    "creditBalance": 3
  }
}
```

The response sets the normal access/refresh HttpOnly cookies. Raw tokens and the password
are absent from JSON. Account, verified-email timestamp, three signup credits, ledger and
session commit together. `GET /api/auth/me` now returns `200`. `POST /api/auth/refresh` with
`{}` renews the session; `POST /api/auth/logout` with `{}` ends it. Password and OTP login
remain available afterward. If a successful verify response was lost, sign in normally;
replaying a consumed code does not issue another session or signup bonus.

### 3. Resend when needed

After `resendAvailableAt`, call `POST /api/auth/register/email/resend`:

```json
{
  "verificationId": "9e94fbb5-4276-44b3-ae03-705062b1ab96",
  "captchaToken": "fake-captcha-token"
}
```

Expect `202` with the **same verificationId**, new expiry and cooldown. Use the new email
code; the old code is invalid immediately. Resend preserves the original email, name,
password hash, total thirty-minute signup deadline and five-guess budget. A ten-minute
expired code can be resent while its ticket remains open. After thirty minutes, consumption,
invalidation or five wrong guesses, start a new signup, subject to quotas.

## Errors and browser integration

| Situation | Response | Client action |
|---|---|---|
| Invalid fields/missing CAPTCHA/wrong code shape | `400 VALIDATION_ERROR` | Correct the fields |
| Invalid or unavailable CAPTCHA | `422 CAPTCHA_FAILED` / `422 CAPTCHA_UNAVAILABLE` | Get a fresh widget token / retry later |
| Email already belongs to a user | `409 EMAIL_TAKEN` | Offer normal login/recovery |
| Wrong/unknown/expired/consumed/invalidated/exhausted ticket/code | `422 INVALID_REGISTRATION_CODE` | Show generic error; resend or restart as appropriate |
| Cooldown or quota exhausted | `429 REGISTRATION_RATE_LIMITED` | Respect cooldown; otherwise wait for quota window |
| Database/Redis failure | Generic `500 INTERNAL_ERROR` | Retry later; no partial account or cookie changes |
| Provider accepts request but delivery fails | Start/resend remains `202` | Check provider/inbox, then resend after cooldown |

Starts/resends share five admitted requests per email/hour and twenty attempts/IP/hour.
Verification permits twenty attempts/email and one hundred/IP per fixed fifteen-minute
window, in addition to five wrong guesses per ticket. Production proxy IP forwarding must
be configured correctly; a shared unknown/proxy address shares its quota. Lifetimes/limits
are constants in `RegistrationPolicy` and `PendingRegistration`, not user-secret overrides.

For browser requests use JSON, `credentials: 'include'` and `X-Requested-With: bandup`.
Development Swagger supplies the header automatically. The normal SameSite, HTTPS/Secure
and configured CORS rules still apply. Start/resend/failure responses do not alter cookies.
Do not automatically call refresh for registration `400`/`409`/`422`/`429` errors.

**Frontend handoff:** replace the old create-account-then-email sequence with one call to
`POST /api/auth/register` containing all signup fields; keep the ticket in memory; show six
code boxes/digits; call
`/api/auth/register/email/verify` and read `response.user`; use `/email/resend` with the same
ticket and fresh CAPTCHA. The path `/auth/register/verify` and five-digit codes are not this
contract. The redundant `/api/auth/register/email/send` route has been removed and returns
`404`; clients must use `/api/auth/register` to start signup. This backend change does not
edit the separate frontend repository. Deploy the frontend and the changed registration
contract together.

The migration preserves existing users and does not fabricate verification dates. Completed
and superseded pending tickets clear their password hash and code MAC; other expired tickets
remain stored until operational cleanup. Email still uses the existing asynchronous,
in-process, best-effort queue, without durable retry. See [ADR 0020](adr/0020-registration-email-verification.md).
