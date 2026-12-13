# UC-02 Create a laundry and invite members

- Actor: Laundry Admin (any confirmed account).
- Goal: run a laundry on the platform and decide who can use it.
- Status: planned.

## Main flow

1. The account creates a laundry with a name, city, time zone, currency, opening hours and visibility (public or private). The account becomes its Admin.
2. The Admin adds machines and wash programs.
3. The Admin creates an invite code with a role (Resident or Technician), a maximum number of uses and an expiry date.
4. A person enters the code and joins the laundry with that role.

## Alternative flows and errors

- Expired code or no uses left: the join is refused.
- The Admin blocks an account: the laundry disappears from its catalog and every route of that laundry answers 404 for it. Its future bookings and holds are cancelled and refunded; a running cycle finishes.
- Removing a member is different from blocking: a removed member can join again with a new invite.

## Result

The laundry exists, has machines, and its members have roles.
