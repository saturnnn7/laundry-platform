# UC-01 Register and sign in

- Actor: Resident (any person).
- Goal: have an account and a token for the API.
- Status: register, login and "who am I" are built. Email confirmation, refresh tokens and Google sign-in are planned.

## Main flow

1. The person registers with an email and a password.
2. The platform stores a salted hash of the password, never the password.
3. (Planned) The platform sends a confirmation email and the person confirms the address.
4. The person logs in and receives an access token (valid 60 minutes).
5. The person sends the token with each request.

## Alternative flows and errors

- Wrong email or wrong password: the same error and about the same response time in both cases, so nobody can learn which emails exist.
- (Planned) Too many failed logins: the account is locked for a time.
- (Planned) Sign in with Google: the account arrives already confirmed.
- Until the email is confirmed (planned), the person can read the public catalog but cannot create or join a laundry, book, hold or start a machine.

## Result

The person has an account and can call the API.
