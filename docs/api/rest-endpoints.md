# REST endpoints

Feature routes live under the base path `/api/v1`. So far the Identity, Machines (read and manage), Programs, Laundries, laundry member, laundry invite and join routes exist (below). This file grows with each Part.

## Routes that exist now

All four are anonymous and are outside `/api/v1`.

| Method | Path | Purpose | Success | Errors | Auth |
|---|---|---|---|---|---|
| GET | `/health` | Liveness: the process answers | 200, text `Healthy` | none | anonymous |
| GET | `/health/ready` | Readiness: checks PostgreSQL | 200, text `Healthy` | 503, text `Unhealthy` | anonymous |
| GET | `/openapi/v1.json` | OpenAPI document | 200, JSON | none | anonymous |
| GET | `/swagger` | Swagger UI; redirects (301) to `/swagger/index.html` | 200, HTML at `/swagger/index.html` | none | anonymous |

The health bodies are plain text only. They never show hosts, database names or exception text.

## Identity

Accounts, email confirmation and tokens. The routes below are under `/api/v1`.

| Method | Path | Purpose | Auth |
|---|---|---|---|
| POST | `/api/v1/auth/register` | Create an account | anonymous |
| POST | `/api/v1/auth/login` | Get an access token and a refresh token | anonymous |
| POST | `/api/v1/auth/refresh` | Trade a refresh token for a new pair | anonymous |
| POST | `/api/v1/auth/logout` | End a login (revoke its refresh tokens) | anonymous |
| GET | `/api/v1/auth/confirm-email` | Confirm the email with the link from the email | anonymous |
| POST | `/api/v1/auth/resend-confirmation` | Ask for a new confirmation email | anonymous |
| GET | `/api/v1/me` | Read the account of the token | token required |

Every other route needs a token unless it is marked anonymous.

### Rate limits

The routes below are limited per client address (an IPv6 address counts as its /64 prefix). A call over the limit answers
429 `too-many-requests` with the header `Retry-After`: the whole seconds until the window ends, at least 1. Health, the
OpenAPI document and Swagger are never limited. The numbers are fixed in code.

| Route | Calls | Window |
|---|---|---|
| register | 10 | 1 minute |
| login | 10 | 1 minute |
| confirm-email | 10 | 1 minute |
| resend-confirmation | 3 | 10 minutes |
| refresh and logout (one shared limit) | 30 | 1 minute |

Resend-confirmation also has a cooldown per account: one email a minute. It never changes the answer (see below).

The two join routes (see Joining) have their own limits, listed there.

### Token

- The token is a JWT signed with HS256. It is valid for 60 minutes. A refresh token (below) gets a new one without a password.
- Send it in the header `Authorization: Bearer <token>`.
- The account id is in the claim `sub`. The other claims are `iss` (`laundry-platform`), `aud` (`laundry-api`), `iat`, `nbf` and `exp`. There is no email and no role in the token.
- A missing, malformed, expired or wrongly signed token all give the same answer: 401 `unauthorized` with the header `WWW-Authenticate: Bearer`. The answer does not say why the token failed.
- The answers of login and refresh carry `Cache-Control: no-store`.
- Logout and a reused refresh token do not end an access token: it works until it expires.

### POST /api/v1/auth/register

Anonymous. Creates an account. The email is not confirmed. A confirmation email is sent (see below); register does not issue a token and does not fail when the email cannot be sent.

Request body (JSON):

| Field | Rule |
|---|---|
| `email` | Text. Trimmed and lower-cased. At most 254 characters. Exactly one `@`. The part before `@` has 1 to 64 characters. The part after `@` has a dot, no empty part and no part longer than 63 characters. No whitespace, control characters or any of `< > ( ) [ ] , ; : \ "`. |
| `password` | Text of 10 to 128 characters (counted as UTF-16 characters). No other rules. |

A missing or null `email` gives `email-invalid`. A missing, null or blank `password` gives `password-too-short`. The email is checked first.

Success: 201 with `application/json`. There is no `Location` header.

| Field | Type |
|---|---|
| `id` | text, a GUID |
| `email` | text, the trimmed and lower-cased email |
| `emailConfirmed` | boolean, always `false` here |

Errors:

| Status | `type` | When |
|---|---|---|
| 400 | `email-invalid` | The email breaks a rule above |
| 400 | `password-too-short` | The password is missing, blank or shorter than 10 characters |
| 400 | `password-too-long` | The password is longer than 128 characters |
| 400 | `bad-request` | The body is missing or is not valid JSON |
| 409 | `email-taken` | An account with this email exists (letter case does not matter) |
| 429 | `too-many-requests` | More than 10 calls from one client address in one minute. The header `Retry-After` gives the whole seconds until the window ends |

Example request:

```
POST /api/v1/auth/register
Content-Type: application/json

{ "email": "ana@example.com", "password": "<password of 10 to 128 characters>" }
```

Example response:

```
201 Created
Content-Type: application/json

{ "id": "0197c3a0-5b7e-7c2e-9f41-3a6d8b2c1e55", "email": "ana@example.com", "emailConfirmed": false }
```

Example error (the same email again):

```
409 Conflict
Content-Type: application/problem+json

{ "type": "email-taken", "title": "Conflict", "status": 409, "detail": "An account with this email already exists.", "traceId": "<trace-id>" }
```

### Confirmation email

Register sends one plain text email with the subject `Confirm your email address`. It holds a link
`<PublicBaseUrl>/api/v1/auth/confirm-email?userId=<id>&token=<token>`. The token is valid for 24 hours. If the
email cannot be sent, register still answers 201; the person asks for another one with resend-confirmation.

### GET /api/v1/auth/confirm-email

Anonymous. Query: `userId` and `token`, both from the link. Success: 200 `{ "emailConfirmed": true }`. It answers the
same when the account is already confirmed, because mail scanners often open links first.

Every failure gives the same answer: 400 `invalid-confirmation-token` (unknown or malformed user id, wrong, changed,
expired or missing token). There is no 404 for an unknown user.

This is a GET that changes state, on purpose: the link is opened from an email in a browser, which can only send a GET.
It needs the secret token and is limited per address (see Rate limits).

Errors:

| Status | `type` | When |
|---|---|---|
| 400 | `invalid-confirmation-token` | Any problem with the user id or the token, with the same body every time |
| 429 | `too-many-requests` | More than 10 calls from one client address in one minute (`Retry-After` is set) |

### POST /api/v1/auth/resend-confirmation

Anonymous. Request body (JSON): `email`. It always answers 202 `{ "status": "accepted" }`, whether the email is unknown,
already confirmed, waiting for its cooldown (one email per account per minute), or the sending failed. A new email goes out
only for a known, unconfirmed account that is not on cooldown. A malformed email is 400 `email-invalid`, like register.

Errors:

| Status | `type` | When |
|---|---|---|
| 400 | `email-invalid` | The email is missing or malformed |
| 400 | `bad-request` | The body is missing or is not valid JSON |
| 429 | `too-many-requests` | More than 3 calls from one client address in 10 minutes (`Retry-After` is set) |

### POST /api/v1/auth/login

Anonymous. Checks the email and password and returns an access token and a refresh token.

Request body (JSON): `email` and `password`, both text. The password rules of register are not applied here.

After 5 wrong passwords in a row the account is locked for 15 minutes. While it is locked every login answers like a wrong password (401 `invalid-credentials`, the same body, no `Retry-After`, no hint), even with the correct password. Attempts during the lockout are not counted and do not extend it. A correct login resets the count.

Success: 200 with `application/json`.

| Field | Type |
|---|---|
| `accessToken` | text, the JWT |
| `tokenType` | text, always `Bearer` |
| `expiresAt` | text, UTC, ISO-8601 (ends with `Z`), 60 minutes after the login |
| `refreshToken` | text, a random secret, see POST /api/v1/auth/refresh |
| `refreshTokenExpiresAt` | text, UTC, ISO-8601, 7 days after the login |

The answer carries `Cache-Control: no-store`.

Errors:

| Status | `type` | When |
|---|---|---|
| 401 | `invalid-credentials` | Wrong password, unknown email, malformed email, a missing or empty password, or a locked account. All give the same answer, so it does not show whether an email exists or whether the account is locked |
| 400 | `bad-request` | The body is missing or is not valid JSON |
| 429 | `too-many-requests` | More than 10 calls from one client address in one minute. The header `Retry-After` gives the whole seconds until the window ends |

Example request:

```
POST /api/v1/auth/login
Content-Type: application/json

{ "email": "ana@example.com", "password": "<password>" }
```

Example response:

```
200 OK
Content-Type: application/json

{ "accessToken": "<token>", "expiresAt": "2027-01-01T10:00:00Z", "tokenType": "Bearer", "refreshToken": "<refresh-token>", "refreshTokenExpiresAt": "2027-01-08T09:00:00Z" }
```

Example error:

```
401 Unauthorized
Content-Type: application/problem+json

{ "type": "invalid-credentials", "title": "Unauthorized", "status": 401, "detail": "Email or password is wrong.", "traceId": "<trace-id>" }
```

### POST /api/v1/auth/refresh

Anonymous. Trades a refresh token for a new access token and a new refresh token. Request body (JSON): `refreshToken`, text.

Success: 200, the same body as login (`accessToken`, `tokenType`, `expiresAt`, `refreshToken`, `refreshTokenExpiresAt`) with
`Cache-Control: no-store`. The old refresh token stops working at once. The new one is valid for 7 days from now, so a client that
refreshes at least once a week stays signed in.

A refresh token is a secret: keep it out of logs and URLs, and use it once. Only its hash is stored on the server.

Reuse rule: if a token that was already used is shown again, the server ends the whole login. Every refresh token that
came from that login is revoked, including the newest one, and the answer is the same 401 `invalid-refresh-token`. The client
must log in again. There is no grace period, so a client must not retry a refresh call with the old token after a timeout:
if the first call reached the server, the retry logs the user out. Other logins of the same account are not touched.

Errors:

| Status | `type` | When |
|---|---|---|
| 400 | `bad-request` | The body is missing or is not valid JSON, or `refreshToken` is missing or empty |
| 401 | `invalid-refresh-token` | Unknown, expired, revoked or already used token, or the account is gone. All give the same answer, so it does not say why |
| 429 | `too-many-requests` | More than 30 calls from one client address in one minute. The header `Retry-After` gives the whole seconds until the window ends |

Example request and response:

```
POST /api/v1/auth/refresh
Content-Type: application/json

{ "refreshToken": "<refresh-token>" }

200 OK
{ "accessToken": "<token>", "expiresAt": "2027-01-01T11:00:00Z", "tokenType": "Bearer", "refreshToken": "<new-refresh-token>", "refreshTokenExpiresAt": "2027-01-08T10:00:00Z" }
```

### POST /api/v1/auth/logout

Anonymous (no access token is needed). Request body (JSON): `refreshToken`, text. It revokes the whole login that the token
belongs to: every refresh token of that login, whatever its state. Other logins of the same account are not touched.

Success: 204 with no body. It answers 204 for a known token, an unknown one, one already revoked and one already used, so it does
not show whether the token existed. An empty or missing `refreshToken` is 400 `bad-request`. It shares the limit of refresh
(30 calls a minute per address): 429 `too-many-requests`.

Logout does not touch the access token. It keeps working until its own expiry (at most 60 minutes).

### GET /api/v1/me

Needs a token. Returns the account of the token. There is no request body.

Success: 200 with `application/json`.

| Field | Type |
|---|---|
| `id` | text, a GUID, the same as `sub` |
| `email` | text |
| `emailConfirmed` | boolean, `false` until the link in the confirmation email is opened. It is read from the database on every call, so it changes without a new login |

Errors:

| Status | `type` | When |
|---|---|---|
| 401 | `unauthorized` | No token, an invalid or expired token, or a `sub` that is not a GUID |
| 404 | `account-not-found` | The token is valid but the account does not exist |

Example request:

```
GET /api/v1/me
Authorization: Bearer <token>
```

Example response:

```
200 OK
Content-Type: application/json

{ "id": "0197c3a0-5b7e-7c2e-9f41-3a6d8b2c1e55", "email": "ana@example.com", "emailConfirmed": false }
```

Example error (no token):

```
401 Unauthorized
WWW-Authenticate: Bearer
Content-Type: application/problem+json

{ "type": "unauthorized", "title": "Unauthorized", "status": 401, "detail": "Authentication is required.", "traceId": "<trace-id>" }
```

### Routes that need a confirmed email

A route that needs a confirmed email answers 403 `email-not-confirmed` (ProblemDetails, same shape as the other errors)
when the account is not confirmed. A caller without a valid token still gets 401 `unauthorized`. The check reads the account
on every request, so the same token works as soon as the email is confirmed. The token only holds the account id.

The three routes that create or join a laundry use it: `POST /api/v1/laundries`, `POST /api/v1/laundries/join` and `POST /api/v1/laundries/{id}/join`. The booking routes will.

### Identity error slugs

| `type` | Status | Route |
|---|---|---|
| `email-invalid` | 400 | register, resend-confirmation |
| `password-too-short` | 400 | register |
| `password-too-long` | 400 | register |
| `bad-request` | 400 | register, login, resend-confirmation, refresh, logout |
| `invalid-confirmation-token` | 400 | confirm-email |
| `invalid-credentials` | 401 | login |
| `invalid-refresh-token` | 401 | refresh |
| `unauthorized` | 401 | `/me` and every other protected route |
| `email-not-confirmed` | 403 | routes that need a confirmed email (`POST /api/v1/laundries`, the two join routes) |
| `account-not-found` | 404 | `/me` |
| `email-taken` | 409 | register |
| `too-many-requests` | 429 | register, login, confirm-email, resend-confirmation, refresh, logout |
| `internal-error` | 500 | any route, for a bug; the body has no details |

## Errors

Errors are ProblemDetails (`application/problem+json`). The `type` field is a short slug.

Slugs set by the framework, by status:

| Status | `type` |
|---|---|
| 400 | `bad-request` |
| 401 | `unauthorized` |
| 403 | `forbidden` |
| 404 | `not-found` |
| 405 | `method-not-allowed` |
| 409 | `conflict` |
| 429 | `too-many-requests` (set by the rate limiter, with `Retry-After`) |
| 500 | `internal-error` |
| other | `http-<code>` |

An unknown route gives 404 `not-found`. An unhandled exception gives 500 `internal-error` with no message or stack trace.

Errors made by the application use the error code as `type` (for example `email-not-confirmed`) and the error description as `detail`.
The status comes from the error kind: Validation 400, Unauthorized 401, Forbidden 403, NotFound 404, Conflict 409, Failure 500.

## Conventions

These rules apply from the first feature route that needs them.

- Routes are versioned: `/api/v1`.
- Timestamps are UTC, ISO-8601.
- Lists use cursor pagination: `{ items, nextCursor }`.
- POST requests that create bookings, holds and session starts take an `Idempotency-Key` header.
- Errors are ProblemDetails with a `type` slug, as above.

## Machines

The current state of washers and dryers, and the routes that register, rename and delete them. The two read routes come first; the management routes are under "Managing machines" below. All are under `/api/v1`, need a token, and are shown in Swagger under the tag `Machines`.

Who may read (the two read routes): the `locationId` of a machine is the id of its laundry. The laundry whose id equals the `locationId` decides.

| The laundry | Who may read |
|---|---|
| Does not exist | Nobody |
| `public` | Any signed-in account, member or not. A confirmed email is not needed |
| `private` | Only a member, with any role |

Everyone else gets 404, the same answer as for something that does not exist, so a caller cannot tell a hidden laundry or machine from a missing one. The two answers differ only in the ids and the trace id. Access is checked first, then the input: a hidden or unknown location with a bad `cursor` or `limit` is 404, not 400. Membership is read on every request, so a member who was removed loses access on the next call with the same token.

| Method | Path | Purpose | Auth |
|---|---|---|---|
| GET | `/api/v1/machines/{machineId}` | Read one machine with its current state | token required |
| GET | `/api/v1/locations/{locationId}/machines` | List the machines of a location, one page at a time | token required |

`machineId` and `locationId` are GUIDs. A value that is not a GUID does not match the route and gives the plain 404 `not-found`.

### The machine object

| Field | Type | Meaning |
|---|---|---|
| `machineId` | text, a GUID | |
| `locationId` | text, a GUID | |
| `deviceId` | text | the device id of the machine (`sim-0001`) |
| `name` | text or null | the name of the machine. `null` when it has none |
| `kind` | text | `washer` or `dryer` |
| `online` | boolean | `true` while the machine reports. It turns `false` when the device went offline or sent nothing for 30 s (running) or 180 s (idle, finished, fault) |
| `cycleState` | text | `unknown`, `idle`, `running`, `finished` or `fault`. It is `unknown` whenever `online` is `false` |
| `lastSeenAt` | text or null | UTC, ISO-8601 (ends with `Z`). When the last reading arrived. `null` if the machine never reported |
| `lastReading` | object or null | the last known readings, below. `null` if the machine never reported |

`lastReading` stays available when the machine is offline, so a client can show the last known values. Its fields:

| Field | Type |
|---|---|
| `step` | text or null: `fill`, `wash`, `rinse`, `spin`, `heat`, `dry` or `cool` |
| `programId` | text or null |
| `remainingSec` | whole number or null, in device time |
| `doorClosed` | boolean |
| `locked` | boolean |
| `vibration` | number or null, a unitless index |
| `currentA` | number or null, amperes |
| `temperatureC` | number or null, degrees Celsius |
| `faultCode` | text or null, set while the phase is `fault` |

### GET /api/v1/machines/{machineId}

Success: 200 with the machine object.

Errors:

| Status | `type` | When |
|---|---|---|
| 401 | `unauthorized` | No valid token |
| 404 | `machine-not-found` | No machine has this id, or the laundry of the machine does not exist, or it is `private` and the caller is not a member |

Example response for a running machine:

```
200 OK
Content-Type: application/json

{
  "machineId": "0197c3a0-5b7e-7c2e-9f41-3a6d8b2c1e55",
  "locationId": "0f1e2d3c-4b5a-4968-8777-665544332211",
  "deviceId": "sim-0001",
  "name": "Simulator 0001",
  "kind": "washer",
  "online": true,
  "cycleState": "running",
  "lastSeenAt": "2026-12-02T12:00:40.125Z",
  "lastReading": {
    "step": "wash",
    "programId": "cottons-40",
    "remainingSec": 1260,
    "doorClosed": true,
    "locked": true,
    "vibration": 1.42,
    "currentA": 2.31,
    "temperatureC": 39.8,
    "faultCode": null
  }
}
```

Example response for a machine that never reported:

```
200 OK
Content-Type: application/json

{
  "machineId": "0197c3a0-5b7e-7c2e-9f41-3a6d8b2c1e56",
  "locationId": "0f1e2d3c-4b5a-4968-8777-665544332211",
  "deviceId": "sim-0002",
  "name": "Simulator 0002",
  "kind": "washer",
  "online": false,
  "cycleState": "unknown",
  "lastSeenAt": null,
  "lastReading": null
}
```

### GET /api/v1/locations/{locationId}/machines

Lists the machines of one location ordered by `machineId`, with the same state as above. Pages use a cursor.

Query parameters:

| Parameter | Rule |
|---|---|
| `limit` | Whole number from 1 to 100. Default 50 |
| `cursor` | The `nextCursor` of the previous page. Leave it out for the first page. Treat it as opaque text |

Success: 200 with `application/json`.

| Field | Type |
|---|---|
| `items` | list of machine objects |
| `nextCursor` | text, or `null` on the last page |

Errors:

| Status | `type` | When |
|---|---|---|
| 400 | `invalid-limit` | `limit` is below 1 or above 100 |
| 400 | `invalid-cursor` | `cursor` is empty or is not a cursor of this API |
| 400 | `bad-request` | `limit` is not a number |
| 401 | `unauthorized` | No valid token |
| 404 | `location-not-found` | No laundry has this id, or it is `private` and the caller is not a member. This is checked before `limit` and `cursor` |

A laundry the caller may read that has no machines, and a page after the last machine, are not errors: the answer is 200 with no items and `nextCursor` `null`.

Example response:

```
200 OK
Content-Type: application/json

{
  "items": [ { "machineId": "0197c3a0-5b7e-7c2e-9f41-3a6d8b2c1e55", "deviceId": "sim-0001", "kind": "washer", "online": true, "cycleState": "running" } ],
  "nextCursor": "AZfDoFt-fC6fQTpteyweVQ"
}
```

The items in this example are shortened; each one has all the fields of the machine object.

### Managing machines

An Admin of a laundry registers, renames and deletes its machines. These routes need a token and are shown in Swagger under the tag `Machines`.

| Method | Path | Purpose | Success |
|---|---|---|---|
| POST | `/api/v1/laundries/{laundryId}/machines` | Register a machine in a laundry | 201 with a `Location` header |
| PATCH | `/api/v1/machines/{machineId}` | Rename a machine | 200 with the machine |
| DELETE | `/api/v1/machines/{machineId}` | Delete a machine | 204, no body |

The answer of POST and PATCH is the machine as registered, with these fields: `machineId` (a GUID, the same name as in the read routes), `locationId`, `deviceId`, `kind` (`washer` or `dryer`) and `name` (text, or `null` when the machine has no name). The state fields (`online`, `cycleState`, ...) are not part of it; read them with `GET /api/v1/machines/{machineId}`, which is also the `Location` of the new machine.

Who may do it: only an Admin of the laundry that owns the machine. The checks run in a fixed order:

| Route | 1. Not found (404) | 2. Not an Admin (403) | 3. Input (400) | 4. Conflict (409) |
|---|---|---|---|---|
| POST | `laundry-not-found`: the laundry does not exist, or it is `private` and the caller is not a member | `laundry-admin-required` | `device-id-invalid`, `machine-kind-invalid`, `machine-name-invalid`, in this order | `device-id-taken` |
| PATCH, DELETE | `machine-not-found`: no machine has this id, or its laundry does not exist, or it is `private` and the caller is not a member | `laundry-admin-required` | PATCH only: `machine-field-immutable`, then `machine-name-invalid` | none |

So a caller who may not see the laundry cannot tell it from a laundry that is not there, and a caller who is not an Admin never learns whether the input was right or the device id was taken. A member of a `public` laundry who is not an Admin, a member of a `private` laundry with the role Resident or Technician, and an Admin of another laundry only (in a `public` laundry) all get 403. A missing or invalid token gives 401 `unauthorized` on all three routes. A machine id or laundry id that is not a GUID does not match the route and gives the plain 404 `not-found`.

#### POST /api/v1/laundries/{laundryId}/machines

Body:

| Field | Type | Rule |
|---|---|---|
| `deviceId` | text | Required. 3 to 64 characters: letters, digits, `_` and `-` (the pattern of the telemetry schema). Case-sensitive. Unique on the whole platform, in every laundry |
| `kind` | text | Required. `washer` or `dryer`, in any letter case |
| `name` | text | Optional. Trimmed, at most 40 characters, no control characters (a tab or a line break inside the text is one). Empty, blank, `null` or absent means no name |

Success: 201 with the machine and the header `Location: /api/v1/machines/{machineId}`.

Errors:

| Status | `type` | When |
|---|---|---|
| 400 | `device-id-invalid` | `deviceId` is missing or does not follow the pattern |
| 400 | `machine-kind-invalid` | `kind` is missing or is not `washer` or `dryer` |
| 400 | `machine-name-invalid` | `name` is too long or has a control character |
| 400 | `bad-request` | The body is not JSON, or a field has the wrong JSON type |
| 401 | `unauthorized` | No valid token |
| 403 | `laundry-admin-required` | The caller is not an Admin of the laundry |
| 404 | `laundry-not-found` | See the table above |
| 409 | `device-id-taken` | A machine with this `deviceId` exists, in this laundry or in another one. The database decides, so of several requests with the same `deviceId` at the same time exactly one succeeds |

Example:

```
POST /api/v1/laundries/0f1e2d3c-4b5a-4968-8777-665544332211/machines
{ "deviceId": "washer-07", "kind": "washer", "name": "Washer 7" }

201 Created
Location: /api/v1/machines/0197c3a0-5b7e-7c2e-9f41-3a6d8b2c1e57

{
  "machineId": "0197c3a0-5b7e-7c2e-9f41-3a6d8b2c1e57",
  "locationId": "0f1e2d3c-4b5a-4968-8777-665544332211",
  "deviceId": "washer-07",
  "kind": "washer",
  "name": "Washer 7"
}
```

#### PATCH /api/v1/machines/{machineId}

Only the name can change. Body:

| Field | Rule |
|---|---|
| `name` | Absent or `null`: the name stays as it is. An empty or blank text: the name is removed. Any other text: the new name, with the rules of POST |
| `deviceId`, `kind` | Cannot be changed. If the body has either field with a value (even the value the machine has now), the answer is 400 `machine-field-immutable` and nothing changes, the name included. A `null` counts as absent. To change them, delete the machine and register it again |

Other fields are ignored. An empty body `{}` changes nothing and answers 200.

Success: 200 with the machine.

Errors:

| Status | `type` | When |
|---|---|---|
| 400 | `machine-field-immutable` | The body has `deviceId` or `kind` |
| 400 | `machine-name-invalid` | `name` is too long or has a control character |
| 401 | `unauthorized` | No valid token |
| 403 | `laundry-admin-required` | The caller is not an Admin of the laundry |
| 404 | `machine-not-found` | See the table above, or the machine was deleted at the same time |

#### DELETE /api/v1/machines/{machineId}

A hard delete. Success: 204 with no body. The machine is gone at once: `GET /api/v1/machines/{machineId}` answers 404 `machine-not-found`, and a second DELETE answers 404 too.

Errors: 401 `unauthorized`, 403 `laundry-admin-required`, 404 `machine-not-found` (see the table above).

What happens to telemetry:

- A message of the device is dropped as coming from an unknown device, on every channel, from the moment of the delete. The tables of the Telemetry module are not touched: the old state, readings and events stay stored (readings are removed by the 3 day cleanup). Nothing of them is shown.
- If the same `deviceId` is registered again, in the same laundry or in another one, the machine gets a new `machineId` and starts with no state: `online` is `false`, `cycleState` is `unknown` and `lastReading` is `null` until the device reports, and no sequence number of the old machine is applied. Two stored keys are not tied to the machine and still match the old rows: a reading with the same boot id and `seq` as a stored reading of the old machine updates the state but is not stored again, and an event with the id of a stored event of the old machine is treated as a duplicate.

## Programs

The wash and dry programs of a laundry. Each laundry has its own set. A program is for one kind of machine (`washer` or `dryer`) and has a `key`, a `name` and the `minutes` of the cycle. The key is what a device sees as `programId` in the `start` command (`docs/api/contracts`). All routes are under `/api/v1`, need a token and are shown in Swagger under the tag `Programs`. A new laundry has no programs.

| Method | Path | Purpose | Success |
|---|---|---|---|
| POST | `/api/v1/laundries/{laundryId}/programs` | Create a program | 201, no `Location` header |
| GET | `/api/v1/laundries/{laundryId}/programs` | List the programs, one page at a time | 200 |
| PATCH | `/api/v1/laundries/{laundryId}/programs/{key}` | Change the name or the minutes | 200 with the program |
| DELETE | `/api/v1/laundries/{laundryId}/programs/{key}` | Delete a program | 204, no body |

There is no route to read one program (the list shows all fields), so the answer of POST has no `Location` header. A `laundryId` that is not a GUID does not match the route and gives the plain 404 `not-found`.

### The program object

| Field | Type | Rule |
|---|---|---|
| `key` | text | 1 to 64 characters, matching `^[a-z0-9]+(-[a-z0-9]+)*$`: lowercase letters and digits in groups joined by single hyphens (`cotton-40`). The schemas of the contract set only the maximum length (64) for `programId`, so this pattern is the rule of the API. Unique in the laundry across both kinds. Cannot be changed |
| `kind` | text | `washer` or `dryer`, in any letter case when sent; always lowercase in answers. Cannot be changed |
| `name` | text | Required. Trimmed, 1 to 40 characters, no control characters (a tab or a line break inside the text is one). A blank name is refused. The `start` command carries it as `programName` (at most 40) |
| `minutes` | whole number | 5 to 240, the range of the `start` command |

Who may do what: any signed-in account may read the programs of a `public` laundry, and a member of a `private` laundry with any role may read its programs. A confirmed email is not needed to read. Only an Admin of the laundry may create, change and delete (the same rule as for machines, see "Managing machines"). The order of the checks is fixed:

| Route | 1. Laundry (404) | 2. Role (403) | 3. Program (404) | 4. Input (400) | 5. Conflict (409) |
|---|---|---|---|---|---|
| POST | `laundry-not-found`: the laundry does not exist, or it is `private` and the caller is not a member | `laundry-admin-required` | none | `program-key-invalid`, `program-kind-invalid`, `program-name-invalid`, `program-minutes-invalid`, in this order | `program-key-taken` |
| PATCH | same | same | `program-not-found` | `program-field-immutable`, then `program-name-invalid`, then `program-minutes-invalid` | none |
| DELETE | same | same | `program-not-found` | none | none |
| GET | same, for every caller who may not read | none | none | `program-kind-invalid`, `invalid-limit`, `invalid-cursor`, in this order | none |

A caller who may not see the laundry cannot tell it from a laundry that is not there, and a caller who is not an Admin never learns whether a key exists. A missing or invalid token gives 401 `unauthorized`.

### POST /api/v1/laundries/{laundryId}/programs

Body: `key`, `kind`, `name` and `minutes`, all required, with the rules above. Success: 201 with the program object. The answer shows `key`, `kind`, `name` and `minutes` only.

| Status | `type` | When |
|---|---|---|
| 400 | `program-key-invalid` | `key` is missing or breaks the pattern or the length |
| 400 | `program-kind-invalid` | `kind` is missing or is not `washer` or `dryer` |
| 400 | `program-name-invalid` | `name` is missing, blank, too long or has a control character |
| 400 | `program-minutes-invalid` | `minutes` is missing, null, below 5 or above 240 |
| 400 | `bad-request` | The body is not JSON, or a field has the wrong JSON type (for example `minutes` 10.5) |
| 401 | `unauthorized` | No valid token |
| 403 | `laundry-admin-required` | The caller is not an Admin of the laundry |
| 404 | `laundry-not-found` | See the table above |
| 409 | `program-key-taken` | The laundry has a program with this key, of either kind. The database decides, so of several requests with the same key at the same time exactly one succeeds. The same key in another laundry is not a conflict |

Example:

```
POST /api/v1/laundries/0f1e2d3c-4b5a-4968-8777-665544332211/programs
{ "key": "cotton-40", "kind": "washer", "name": "Cotton 40", "minutes": 95 }

201 Created

{ "key": "cotton-40", "kind": "washer", "name": "Cotton 40", "minutes": 95 }
```

### GET /api/v1/laundries/{laundryId}/programs

Lists the programs of the laundry ordered by creation. Query parameters:

| Parameter | Rule |
|---|---|
| `kind` | Optional. `washer` or `dryer`, in any letter case. An empty or other value is 400 `program-kind-invalid` |
| `limit` | Whole number from 1 to 100. Default 50. Otherwise 400 `invalid-limit` (400 `bad-request` when it is not a number) |
| `cursor` | The `nextCursor` of the previous page. Leave it out for the first page. Otherwise 400 `invalid-cursor`. Treat it as opaque text |

Success: 200 with `{ "items": [ program objects ], "nextCursor": text or null }`. A laundry with no programs, and a page after the last program, are not errors: the answer is 200 with no items and `nextCursor` `null`. Errors: 400 as above, 401 `unauthorized`, 404 `laundry-not-found`. Access is checked before the query parameters, so a hidden laundry with a bad `limit` is 404.

### PATCH /api/v1/laundries/{laundryId}/programs/{key}

Body: `name` and `minutes`, both optional. A field that is absent or `null` stays as it is. An empty or blank `name` is not a way to clear it: it is 400 `program-name-invalid`. If both fields are given and one is wrong, nothing changes.

`key` and `kind` cannot be changed. If the body has either with a value (even the value the program has now), the answer is 400 `program-field-immutable` and nothing changes, the name and the minutes included. A `null` counts as absent. To change them, delete the program and create it again. Other fields are ignored. An empty body `{}` changes nothing and answers 200. The `key` in the path is matched exactly (lowercase).

Success: 200 with the program object.

| Status | `type` | When |
|---|---|---|
| 400 | `program-field-immutable` | The body has `key` or `kind` |
| 400 | `program-name-invalid` | `name` is blank, too long or has a control character |
| 400 | `program-minutes-invalid` | `minutes` is below 5 or above 240 |
| 401 | `unauthorized` | No valid token |
| 403 | `laundry-admin-required` | The caller is not an Admin of the laundry |
| 404 | `laundry-not-found`, `program-not-found` | See the table above. `program-not-found` also covers a program deleted at the same time |

### DELETE /api/v1/laundries/{laundryId}/programs/{key}

A hard delete. Success: 204 with no body. The key can be used again afterwards, for either kind. A second delete answers 404 `program-not-found`. Other errors: 401 `unauthorized`, 403 `laundry-admin-required`, 404 `laundry-not-found`.

## Laundries

A laundry has a name, a city, a time zone, a currency, opening hours and a visibility. The first member is the account that creates it, and that account is its Admin. The routes are under `/api/v1`, need a token and are shown in Swagger under the tag `Laundries`.

| Method | Path | Purpose | Auth |
|---|---|---|---|
| GET | `/api/v1/laundries` | The catalog: list the Public laundries, with optional filters by name and city | token required |
| POST | `/api/v1/laundries` | Create a laundry; the caller becomes its Admin | token and a confirmed email |
| GET | `/api/v1/laundries/mine` | List the laundries the caller is a member of | token required |
| GET | `/api/v1/laundries/{id}` | Read one laundry with the role of the caller | token required |
| PATCH | `/api/v1/laundries/{id}` | Change the settings of a laundry | token required, Admin of the laundry |

`id` is a GUID. A value that is not a GUID does not match the route and gives the plain 404 `not-found`. The caller is always the account of the token. No request carries an account id.

### Roles and visibility

- The roles of a member are `resident`, `technician` and `admin`.
- A `public` laundry can be read by every signed-in account. A `private` laundry can be read only by its members.
- Only an Admin of the laundry can change it.
- The rules are written once, in the Laundries domain (`LaundryAccess` and `Laundry.RoleOf`). The read route and the update route both use them.
- A laundry that does not exist and a private laundry the caller is not a member of give the same 404 `laundry-not-found`, with the same body apart from `traceId`. The answer does not say which of the two it is.

### The laundry object

Returned by create, read and update.

| Field | Type | Notes |
|---|---|---|
| `id` | GUID | |
| `name` | text | 1 to 100 characters after trimming, no control characters |
| `city` | text | 1 to 100 characters after trimming, no control characters |
| `timeZone` | text | An IANA zone id, for example `Europe/Warsaw` |
| `currency` | text | Three capital letters, for example `PLN` |
| `opensAt` | text | `HH:mm`, 24 hours |
| `closesAt` | text | `HH:mm`, 24 hours, later than `opensAt` |
| `visibility` | text | `public` or `private` |
| `createdAt` | text | UTC instant, ends with `Z` |
| `role` | text or `null` | The role of the caller: `resident`, `technician` or `admin`. `null` when the caller is not a member |

### Request body of create and update

| Field | Type | Create | Update |
|---|---|---|---|
| `name` | text | required | optional |
| `city` | text | required | optional |
| `timeZone` | text | required | optional |
| `currency` | text | required | optional |
| `opensAt` | text, `HH:mm` | required | optional |
| `closesAt` | text, `HH:mm` | required | optional |
| `visibility` | `public` or `private` (any letter case) | required | optional |

`name` and `city` are trimmed. After trimming they must not contain a control character (a zero character, a tab, a line break and the like). `currency` is stored in capital letters. On update a field that is left out, or sent as `null`, keeps its value. The result is then checked as a whole, so changing `opensAt` alone is refused if the new time is not before the stored `closesAt`. A body of `{}` changes nothing and answers 200. Names are written in `camelCase`.

### POST /api/v1/laundries

Creates a laundry. Success: 201 with the laundry object and the header `Location: /api/v1/laundries/{id}`. The caller is its first member, with the role `admin`. A caller can create any number of laundries.

| Status | `type` | When |
|---|---|---|
| 400 | `laundry-name-invalid` | Empty (after trimming), longer than 100 characters, or contains a control character |
| 400 | `laundry-city-invalid` | Empty (after trimming), longer than 100 characters, or contains a control character |
| 400 | `laundry-time-zone-invalid` | Not an IANA zone id known to the server |
| 400 | `laundry-currency-invalid` | Not three letters |
| 400 | `laundry-time-format-invalid` | `opensAt` or `closesAt` is empty, missing or not `HH:mm` |
| 400 | `laundry-hours-invalid` | `opensAt` is not before `closesAt` |
| 400 | `laundry-visibility-invalid` | Not `public` or `private` |
| 400 | `bad-request` | The body is missing, is not JSON, or a field has the wrong JSON type |
| 401 | `unauthorized` | No valid token |
| 403 | `email-not-confirmed` | The email of the account is not confirmed |

When a body has several faults, the answer names the first one in this order: `opensAt`, `closesAt`, `visibility`, then `name`, `city`, `timeZone`, `currency` and the hours.

Example request and response:

```
POST /api/v1/laundries
Content-Type: application/json

{ "name": "Campus Laundry", "city": "Warsaw", "timeZone": "Europe/Warsaw", "currency": "PLN", "opensAt": "08:00", "closesAt": "22:00", "visibility": "public" }

201 Created
Location: /api/v1/laundries/0197c3a0-5b7e-7c2e-9f41-3a6d8b2c1e55

{ "id": "0197c3a0-5b7e-7c2e-9f41-3a6d8b2c1e55", "name": "Campus Laundry", "city": "Warsaw", "timeZone": "Europe/Warsaw", "currency": "PLN", "opensAt": "08:00", "closesAt": "22:00", "visibility": "public", "createdAt": "2027-01-10T12:00:00Z", "role": "admin" }
```

The hours have whole minutes because `HH:mm` cannot carry seconds. So the domain slug `laundry-hours-not-whole-minutes` cannot be reached through the API.

### GET /api/v1/laundries

The catalog. Lists the `public` laundries, ordered by laundry `id`. Any signed-in account can call it; a confirmed email is not needed. A `private` laundry is never listed, not even for its own members. Nothing about members is returned, and there is no role.

Query parameters:

| Parameter | Rule |
|---|---|
| `name` | Optional. Matches a part of the laundry name, ignoring letter case |
| `city` | Optional. Matches a part of the city, ignoring letter case |
| `limit` | Whole number from 1 to 100. Default 50 |
| `cursor` | The `nextCursor` of the previous page. Leave it out for the first page. Treat it as opaque text |

How the filters work:

- Both filters together mean AND: a laundry is listed only when its name matches `name` and its city matches `city`.
- A filter is trimmed first. A blank filter (empty, or only spaces) means no filter.
- A filter is plain text. The characters `%`, `_` and backslash match only themselves. They are not wildcards.
- After trimming, a filter longer than 100 characters, or one that contains a control character, gives 400 `invalid-filter`.
- The match runs in the database (`ILIKE`), so PostgreSQL folds the letter case: a city saved with capital Polish letters is found by its lower-case form. How letters that are not ASCII are folded depends on the locale of the database; the official PostgreSQL image uses `en_US.utf8`.

Success: 200 with `application/json`.

| Field | Type |
|---|---|
| `items` | list of items |
| `nextCursor` | text, or `null` on the last page |

Each item has `id`, `name`, `city`, `timeZone`, `currency`, `opensAt` and `closesAt`, written as in the laundry object. A catalog with nothing to show is 200 with an empty list. Pages work as in `GET /api/v1/laundries/mine`: the cursor holds the id of the last item, and a page that ends exactly at the last laundry has no cursor.

| Status | `type` | When |
|---|---|---|
| 400 | `invalid-limit` | `limit` is below 1 or above 100 |
| 400 | `invalid-cursor` | `cursor` is empty or is not a cursor of this API |
| 400 | `invalid-filter` | `name` or `city` is longer than 100 characters or has a control character |
| 400 | `bad-request` | `limit` is not a number |
| 401 | `unauthorized` | No valid token |

When several values are wrong, the answer names the first in this order: `limit`, `cursor`, `name`, `city`.

To read the machines of a laundry from the catalog, take its `id` and call `GET /api/v1/locations/{id}/machines` (see Machines).

Example:

```
GET /api/v1/laundries?city=warsaw&limit=20

200 OK

{ "items": [ { "id": "0197c3a0-5b7e-7c2e-9f41-3a6d8b2c1e55", "name": "Campus Laundry", "city": "Warsaw", "timeZone": "Europe/Warsaw", "currency": "PLN", "opensAt": "08:00", "closesAt": "22:00" } ], "nextCursor": null }
```

### GET /api/v1/laundries/{id}

Success: 200 with the laundry object. Any signed-in account can call it. A confirmed email is not needed.

| Status | `type` | When |
|---|---|---|
| 401 | `unauthorized` | No valid token |
| 404 | `laundry-not-found` | No such laundry, or a private laundry and the caller is not a member |

### PATCH /api/v1/laundries/{id}

Changes the settings of a laundry. Success: 200 with the whole laundry object after the change. The checks run in this order, and the first one that fails gives the answer:

1. The laundry does not exist, or it is private and the caller is not a member: 404 `laundry-not-found`.
2. The caller is not an Admin of the laundry: 403 `laundry-admin-required`.
3. The values are not valid: 400 with the slug of the first fault.

So a caller who may not see a private laundry gets 404 even when the body is invalid, and a member who is not an Admin gets 403 even when the body is invalid.

| Status | `type` | When |
|---|---|---|
| 400 | `laundry-name-invalid`, `laundry-city-invalid`, `laundry-time-zone-invalid`, `laundry-currency-invalid`, `laundry-time-format-invalid`, `laundry-hours-invalid`, `laundry-visibility-invalid` | The result is not valid; the slugs are the same as for create |
| 400 | `bad-request` | The body is missing, is not JSON, or a field has the wrong JSON type |
| 401 | `unauthorized` | No valid token |
| 403 | `laundry-admin-required` | The caller can see the laundry but is not its Admin |
| 404 | `laundry-not-found` | See check 1 above |
| 409 | `concurrent-update` | Another request changed the laundry (its settings or its members) after this one read it. Nothing was changed; read the laundry and send the change again. Two updates that start from the same state can never both be saved, even if they change different fields |

### GET /api/v1/laundries/mine

Lists the laundries the caller is a member of, in any role, ordered by laundry `id`. The account is the one in the token. A caller with no laundries gets 200 with an empty list. A confirmed email is not needed.

Query parameters:

| Parameter | Rule |
|---|---|
| `limit` | Whole number from 1 to 100. Default 50 |
| `cursor` | The `nextCursor` of the previous page. Leave it out for the first page. Treat it as opaque text |

Success: 200 with `application/json`.

| Field | Type |
|---|---|
| `items` | list of items |
| `nextCursor` | text, or `null` on the last page |

Each item has `id`, `name`, `city`, `visibility` and `role` (the role of the caller, never `null` here).

How the pages work: the server reads one row more than `limit`. If that extra row exists, `nextCursor` is the cursor of the last item of the page; if not, `nextCursor` is `null`, so a page that ends exactly at the last laundry has no cursor. The cursor holds only the id of the last item and the next page is every laundry with a larger id, so laundries added meanwhile do not move or repeat items already read. The same cursor works the same way for any account.

| Status | `type` | When |
|---|---|---|
| 400 | `invalid-limit` | `limit` is below 1 or above 100 |
| 400 | `invalid-cursor` | `cursor` is empty or is not a cursor of this API |
| 400 | `bad-request` | `limit` is not a number |
| 401 | `unauthorized` | No valid token |

When both `limit` and `cursor` are wrong, the answer is `invalid-limit`.

Example response:

```
200 OK

{ "items": [ { "id": "0197c3a0-5b7e-7c2e-9f41-3a6d8b2c1e55", "name": "Campus Laundry", "city": "Warsaw", "visibility": "public", "role": "admin" } ], "nextCursor": null }
```

### Members

The member routes are under `/api/v1/laundries/{id}/members`. They need a token. A confirmed email is not needed. They are shown in Swagger under the tag `Members`.

| Method | Path | Purpose | Who |
|---|---|---|---|
| GET | `/api/v1/laundries/{id}/members` | List the members, one page at a time | Admin of the laundry |
| PATCH | `/api/v1/laundries/{id}/members/{accountId}` | Change the role of a member | Admin of the laundry |
| DELETE | `/api/v1/laundries/{id}/members/{accountId}` | Remove a member | Admin of the laundry |
| DELETE | `/api/v1/laundries/{id}/members/me` | Leave the laundry | Any member |

`id` and `accountId` are GUIDs. A value that is not a GUID (other than `me` in the last route) does not match the route and gives the plain 404 `not-found`.

The role is read from the database on every request. A member who was demoted or removed loses the rights on the very next request, with the same token.

Order of the checks. The first one that fails gives the answer:

1. The laundry does not exist, or it is private and the caller is not a member: 404 `laundry-not-found`. It is the same answer as for the laundry routes above.
2. The route needs an Admin and the caller is not one: 403 `laundry-admin-required`. (Leave has no such check.)
3. The input is not valid: 400.
4. The account is not a member of this laundry: 404 `member-not-found`.
5. The change would leave the laundry without an Admin: 409 `last-admin`.

Leaving a public laundry the caller is not a member of gives 404 `member-not-found`. Leaving a private laundry the caller is not a member of gives 404 `laundry-not-found`, as step 1 says. A save that loses a race gives 409 `concurrent-update` and changes nothing.

The last Admin cannot be demoted, removed or leave. Setting the only Admin to `admin` again is not a demotion and answers 200. When a second Admin exists, the first one can be demoted, removed or leave.

#### The member object

| Field | Type | Notes |
|---|---|---|
| `accountId` | GUID | |
| `email` | text or `null` | The email of the account. `null` when the Identity module does not know the account |
| `role` | text | `resident`, `technician` or `admin` |
| `joinedAt` | text | UTC instant, ends with `Z` |

#### GET /api/v1/laundries/{id}/members

Lists the members ordered by `accountId`. The pages work like those of `GET /api/v1/laundries/mine`: `limit` is 1 to 100 (default 50), `cursor` is the `nextCursor` of the previous page, and the server reads one row more than `limit` to know whether `nextCursor` is `null`. The cursor holds only the account id of the last item, so members who join or leave meanwhile do not move or repeat the items already read.

Success: 200 with `{ "items": [ member objects ], "nextCursor": text or null }`.

| Status | `type` | When |
|---|---|---|
| 400 | `invalid-limit` | `limit` is below 1 or above 100 |
| 400 | `invalid-cursor` | `cursor` is empty or is not a cursor of this API |
| 400 | `bad-request` | `limit` is not a number |
| 401 | `unauthorized` | No valid token |
| 403 | `laundry-admin-required` | The caller can see the laundry but is not its Admin |
| 404 | `laundry-not-found` | See check 1 above |

When both `limit` and `cursor` are wrong, the answer is `invalid-limit`.

Example response:

```
200 OK

{ "items": [ { "accountId": "0197c3a0-5b7e-7c2e-9f41-3a6d8b2c1e01", "email": "anna@example.com", "role": "admin", "joinedAt": "2027-01-10T12:00:00Z" } ], "nextCursor": null }
```

#### PATCH /api/v1/laundries/{id}/members/{accountId}

Body: `{ "role": "technician" }`. The role is `resident`, `technician` or `admin`, in any letter case. Success: 200 with the member object after the change. Setting the role the member already has is not an error and changes nothing.

| Status | `type` | When |
|---|---|---|
| 400 | `role-invalid` | `role` is missing, `null`, empty or not one of the three words |
| 400 | `bad-request` | The body is missing, is not JSON, or `role` is not text |
| 401 | `unauthorized` | No valid token |
| 403 | `laundry-admin-required` | The caller can see the laundry but is not its Admin |
| 404 | `laundry-not-found` | See check 1 above |
| 404 | `member-not-found` | `accountId` is not a member of this laundry |
| 409 | `last-admin` | The member is the only Admin and the new role is not `admin` |
| 409 | `concurrent-update` | A save that lost a race |

#### DELETE /api/v1/laundries/{id}/members/{accountId}

Removes the member. Success: 204 with no body. An Admin may remove themselves here if another Admin exists.

| Status | `type` | When |
|---|---|---|
| 401 | `unauthorized` | No valid token |
| 403 | `laundry-admin-required` | The caller can see the laundry but is not its Admin |
| 404 | `laundry-not-found` | See check 1 above |
| 404 | `member-not-found` | `accountId` is not a member of this laundry |
| 409 | `last-admin` | The member is the only Admin |
| 409 | `concurrent-update` | A save that lost a race |

#### DELETE /api/v1/laundries/{id}/members/me

The caller leaves the laundry. Any member may call it, in any role. Success: 204 with no body.

| Status | `type` | When |
|---|---|---|
| 401 | `unauthorized` | No valid token |
| 404 | `laundry-not-found` | See check 1 above |
| 404 | `member-not-found` | The laundry is public and the caller is not a member |
| 409 | `last-admin` | The caller is the only Admin |
| 409 | `concurrent-update` | A save that lost a race |

### Invites

An Admin makes an invite code. A person who has the code can join the laundry with it (see Joining below). The routes are under `/api/v1/laundries/{id}/invites`, need a token (a confirmed email is not needed) and are shown in Swagger under the tag `Invites`.

| Method | Path | Purpose | Who |
|---|---|---|---|
| POST | `/api/v1/laundries/{id}/invites` | Create an invite and get its code | Admin of the laundry |
| GET | `/api/v1/laundries/{id}/invites` | List the invites, one page at a time | Admin of the laundry |
| DELETE | `/api/v1/laundries/{id}/invites/{inviteId}` | Revoke an invite | Admin of the laundry |

`id` and `inviteId` are GUIDs. A value that is not a GUID does not match the route and gives the plain 404 `not-found`.

Order of the checks, the same as for the member routes. The first one that fails gives the answer:

1. The laundry does not exist, or it is private and the caller is not a member: 404 `laundry-not-found`.
2. The caller is not an Admin of the laundry: 403 `laundry-admin-required`.
3. The input is not valid: 400.
4. The invite is not in this laundry: 404 `invite-not-found`.

#### The code

- The code has 10 characters from `23456789ABCDEFGHJKLMNPQRSTUVWXYZ` (no `0`, `1`, `I` or `O`). Each character is drawn from a cryptographic random generator without bias, so a code has 50 bits of randomness.
- The code is in the answer of the create route only. It cannot be read again. No other route, list or log shows it.
- The server keeps only the SHA-256 hash of the code, written as 64 lower-case hex characters. The hash is made from the normalized code: trimmed and in upper case. So a code typed as ` ab3k... ` meets the same hash. The join route uses the same normalizing and hashing.
- The answer of the create route has `Cache-Control: no-store`.

#### The invite object

The list shows these fields. The create answer adds `code` after `id`.

| Field | Type | Notes |
|---|---|---|
| `id` | GUID | |
| `code` | text | Only in the create answer |
| `role` | text | The role the new member gets: `resident` or `technician` |
| `maxUses` | whole number | 1 to 1000 |
| `uses` | whole number | How many times the code was used |
| `expiresAt` | text | UTC instant, ends with `Z` |
| `state` | text | `active`, `expired`, `revoked` or `used-up` |
| `createdAt` | text | UTC instant, ends with `Z` |

The state is worked out on every read. When several apply, the first of these wins: `revoked`, `used-up`, `expired`, `active`. An invite is `expired` from the instant `expiresAt`. Revoked and expired invites stay in the list.

#### POST /api/v1/laundries/{id}/invites

Body: `{ "role": "technician", "maxUses": 5, "expiresAt": "2027-01-20T12:00:00Z" }`.

- `role` is `resident` or `technician`, in any letter case. `admin` is not allowed.
- `maxUses` is a whole number from 1 to 1000.
- `expiresAt` is an ISO-8601 date and time that ends with `Z` or an offset such as `+02:00`. A time without one is refused. It must be after now and at most 30 days from now.

Success: 201 with the invite object and the code. There is no `Location` header, because there is no route that reads one invite.

| Status | `type` | When |
|---|---|---|
| 400 | `invite-role-invalid` | `role` is missing, `null`, `admin` or not a known word |
| 400 | `invite-max-uses-invalid` | `maxUses` is missing, `null`, below 1 or above 1000 |
| 400 | `invite-expiry-invalid` | `expiresAt` is not after now, or is more than 30 days from now |
| 400 | `invite-expires-at-format-invalid` | `expiresAt` is missing, empty or not ISO-8601 with `Z` or an offset |
| 400 | `bad-request` | The body is missing, is not JSON, or a field has the wrong JSON type |
| 401 | `unauthorized` | No valid token |
| 403 | `laundry-admin-required` | The caller can see the laundry but is not its Admin |
| 404 | `laundry-not-found` | See check 1 above |

When a body has several faults, the answer names the first one in this order: `role`, `maxUses`, the range of `expiresAt`, then the format of `expiresAt`.

Example:

```
POST /api/v1/laundries/0197c3a0-5b7e-7c2e-9f41-3a6d8b2c1e55/invites
Content-Type: application/json

{ "role": "resident", "maxUses": 5, "expiresAt": "2027-01-20T12:00:00Z" }

201 Created
Cache-Control: no-store

{ "id": "0197c3a1-0000-7000-8000-00000000a001", "code": "K7WQ3M9XHD", "role": "resident", "maxUses": 5, "uses": 0, "expiresAt": "2027-01-20T12:00:00Z", "state": "active", "createdAt": "2027-01-13T09:30:00Z" }
```

#### GET /api/v1/laundries/{id}/invites

Lists the invites of the laundry, oldest first. They are ordered by invite `id`, which starts with the time of creation, so the order is the order of creation to the millisecond. The pages work like those of `GET /api/v1/laundries/mine`: `limit` is 1 to 100 (default 50), `cursor` is the `nextCursor` of the previous page, and `nextCursor` is `null` on the last page. The cursor holds only the id of the last item.

Success: 200 with `{ "items": [ invite objects without the code ], "nextCursor": text or null }`.

| Status | `type` | When |
|---|---|---|
| 400 | `invalid-limit` | `limit` is below 1 or above 100 |
| 400 | `invalid-cursor` | `cursor` is empty or is not a cursor of this API |
| 400 | `bad-request` | `limit` is not a number |
| 401 | `unauthorized` | No valid token |
| 403 | `laundry-admin-required` | The caller can see the laundry but is not its Admin |
| 404 | `laundry-not-found` | See check 1 above |

When both `limit` and `cursor` are wrong, the answer is `invalid-limit`.

#### DELETE /api/v1/laundries/{id}/invites/{inviteId}

Revokes the invite. Success: 204 with no body. Revoking an invite that is already revoked answers 204 again and keeps the first time. An expired or used-up invite can be revoked too; it is then listed as `revoked`. A person who joined with the invite before stays a member.

| Status | `type` | When |
|---|---|---|
| 401 | `unauthorized` | No valid token |
| 403 | `laundry-admin-required` | The caller can see the laundry but is not its Admin |
| 404 | `laundry-not-found` | See check 1 above |
| 404 | `invite-not-found` | No such invite, or the invite belongs to another laundry |

### Joining

Two routes add the caller to a laundry. Both need a token and a confirmed email (403 `email-not-confirmed` otherwise), and both answer 200 with the laundry as the caller sees it. Joining does not change the settings or the version of the laundry.

| Method | Path | Purpose |
|---|---|---|
| POST | `/api/v1/laundries/join` | Join with an invite code, Private or Public laundry; the role comes from the invite |
| POST | `/api/v1/laundries/{id}/join` | Join a Public laundry directly, as a Resident; no body |

The answer has the fields `id`, `name`, `city`, `visibility` and `role` (the new role of the caller, `resident` or `technician`).

```
200 OK

{ "id": "0197c3a0-5b7e-7c2e-9f41-3a6d8b2c1e55", "name": "Campus Laundry", "city": "Warsaw", "visibility": "private", "role": "technician" }
```

#### POST /api/v1/laundries/join

Body: `{ "code": "K7WQ3M9XHD" }`. The code is trimmed and read in upper case, so ` k7wq3m9xhd ` works. The checks run in this order, and the first one that fails gives the answer:

1. `code` is missing, `null`, empty or only spaces: 400 `invite-code-required`.
2. The code is not live: 404 `invite-not-found`. An unknown code, an expired one, a revoked one and one with no uses left give the same status, the same `type` and the same body, apart from the `traceId`.
3. The caller is a member of the laundry already: 409 `already-member`. No use of the invite is spent.
4. The caller joins. The role is the role of the invite.

| Status | `type` | When |
|---|---|---|
| 400 | `invite-code-required` | See check 1 |
| 400 | `bad-request` | The body is missing, is not JSON, or `code` is not text |
| 401 | `unauthorized` | No valid token |
| 403 | `email-not-confirmed` | The email of the account is not confirmed |
| 404 | `invite-not-found` | See check 2, and also when the last use was taken by someone else a moment earlier |
| 409 | `already-member` | See check 3, and also when the same account joined twice at the same time |
| 429 | `too-many-requests` | A limit below was reached |

A member who was removed, or who left, can join again with a code that is live.

#### POST /api/v1/laundries/{id}/join

No body. A Public laundry only. The checks run in this order:

1. The laundry does not exist, or it is private and the caller is not a member: 404 `laundry-not-found`. A private laundry can be joined only with an invite code.
2. The caller is a member already, in any role: 409 `already-member`.
3. The caller joins as a Resident.

| Status | `type` | When |
|---|---|---|
| 401 | `unauthorized` | No valid token |
| 403 | `email-not-confirmed` | The email of the account is not confirmed |
| 404 | `laundry-not-found` | See check 1 |
| 409 | `already-member` | See check 2, and also when the same account joined twice at the same time |
| 429 | `too-many-requests` | A limit below was reached |

An `id` that is not a GUID does not match the route and gives the plain 404 `not-found`.

#### How the use counter works

An invite has `maxUses` uses. A join takes one with a single conditional statement in the database: it adds 1 to the counter only where the counter is below `maxUses`, the invite is not revoked and it has not expired (an invite is expired from the instant `expiresAt`). If the statement changes no row, the answer is 404 `invite-not-found`. The statement and the new membership are in one transaction. If the membership cannot be saved because the account is a member already (two joins of the same account at the same time), the whole transaction is rolled back, the use is given back and the answer is 409 `already-member`. So when 10 accounts join at once with an invite of 3 uses, exactly 3 succeed and 7 get 404, and the counter is 3.

#### Limits

Both routes share these limits. A call over a limit answers 429 `too-many-requests` with the header `Retry-After`, as the other limited routes do. Every call counts, whatever its answer is.

| Limit | Calls | Window | Counted by |
|---|---|---|---|
| Join, per address | 20 | 1 minute | client address (an IPv6 address counts as its /64 prefix); both routes together |
| Join, per account | 5 | 1 minute | the account of the token; both routes together |

The limit per address runs before the token is read, so it also counts calls without a valid token. The limit per account runs after the sign-in and the email check, so a call that is answered 401 or 403 does not count against the account.
