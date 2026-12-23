# User profile API

The Profile page is available to every signed-in active account (User, Admin and SuperAdmin).
Identity always comes from the access cookie: no user ID is accepted as a target. All responses,
including validation, authentication and rate-limit errors, use `Cache-Control: no-store`.
Requests use the existing cookie authentication and `credentials: "include"` in the browser.
PATCH/POST require JSON and `X-Requested-With: bandup`.

## Read the page

`GET /api/profile` returns 200:

```json
{
  "id": "019b0000-0000-7000-8000-000000000001",
  "fullName": "Sara Rahimi",
  "email": "sara@example.com",
  "creditBalance": 3,
  "photo": null
}
```

`fullName` is the existing identity `displayName`, not a second stored name. Email and Writing
credit balance are read-only here. `creditBalance` is null if the account has no credit account;
show unavailable, not an invented zero. When photo is absent, initials/avatar circles are derived by the frontend.
`GET /api/auth/me` remains compatible, returning `displayName` and its existing fields.
Never send or expect password hashes or authentication tokens in profile JSON.

## Save the name

`PATCH /api/profile`:

```json
{ "fullName": "Sara Rahimi-Moradi" }
```

Success: 204 with no body. Re-read the profile or update local state and header initials.
The name is trimmed, must not be blank, and must be at most 60 characters after trimming.
Validation errors return 400 with `errors.fullName`. This operation cannot change email,
role, credits or any other user's information. Unknown body properties have no effect.
The frontend enables Save only when the name differs and disables it while saving.

## Change the password

`POST /api/profile/change-password`:

```json
{
  "currentPassword": "OldPassword123!",
  "newPassword": "NewPassword456!"
}
```

The shared application password policy is 10–128 characters, at least one letter and one digit.
The Figma text mentioning 8 characters/uppercase is sample text and is not the backend rule.
The new password must differ from the current password. Do not trim either password.
Wrong current password returns 400 with `errors.currentPassword`; invalid or reused new password
returns 400 with `errors.newPassword`. A wrong current password does not clear the session.
No email verification code is needed: the current session and current password authorize this action.

Success: 204, only after the database transaction commits. The backend hashes the new password,
revokes all of the user's refresh tokens, invalidates outstanding reset tokens/reset codes/OTP
login codes, blacklists the current access token, and clears both session cookies. The frontend
must clear cached user data and navigate to login. A best-effort password-change notification
email is queued after commit and never contains passwords.

Other devices' already-issued access tokens keep their normal expiry, matching the existing
password-reset session policy; their refresh tokens cannot renew them. This is not immediate
sign-out of every device. The current access token cannot be replayed after success.

At most 5 password-change requests per account per minute per API instance are allowed, with no
queue. Both successful and invalid requests count. A limit returns 429 with
`code: PASSWORD_CHANGE_RATE_LIMITED` and `Retry-After` seconds. It does not change credentials.
For multiple API replicas, an edge/shared rate limit may supplement this local throttle.

Redis access-token revocation has the same transaction boundary as existing logout: a failed
revocation aborts the SQL changes. A later SQL failure may still leave the current token revoked;
a 500 must not be presented as a successful password update. The user can sign in again if needed.

## Existing actions

- Sign out: `POST /api/auth/logout` with `{}` and `X-Requested-With: bandup`; success 204 clears cookies.
- View billing: frontend navigation; this feature does not add a billing endpoint or profile mutation.
- A missing, expired, revoked or inactive session returns 401; follow the existing refresh/login flow.

## Storage and deployment

Name/password updates use the existing user and session/recovery fields. Profile photos require
the AddUserProfilePhoto migration, which adds nullable identity.users.photo_id referencing
media.images. Apply it before deploying avatar support; see the linked photo contract.


## Profile photo

Upload, replace, read and remove your own avatar through `/api/profile/photo`. Profile and
`/api/auth/me` responses now include nullable `photo` metadata. See [profile photos](profile-photos-api.md)
for multipart requests, private downloads and the AddUserProfilePhoto migration.
