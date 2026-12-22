# SQL scripts for the cloud VM

## demo-machines.sql

The backend accepts telemetry only from a machine it knows, at the location and
with the kind stored for it. There are no routes to create machines yet, so
`demo-machines.sql` inserts `sim-0001` to `sim-0004` into `resources.machines`
by hand. The values match the Development seed. The script is temporary:
P-BE-08 adds the machine routes and replaces it.

The backend must have started once before, so that it has created the schema
(`Database__MigrateOnStartup` is on in `compose.cloud.yaml`).

### Run

Copy the file to `/opt/laundry/sql/` on the VM, then from `/opt/laundry`:

```
docker compose exec -T postgres psql -U laundry -d laundry -v ON_ERROR_STOP=1 < sql/demo-machines.sql
```

It runs in one transaction. Running it again changes nothing.

### Check

```
docker compose exec -T postgres psql -U laundry -d laundry -c 'SELECT "DeviceId", "LocationId", "Kind", "Name" FROM resources.machines ORDER BY "DeviceId"'
```

Expected: 4 rows, `sim-0001` to `sim-0004`, kind `Washer`.

### Remove

```
docker compose exec -T postgres psql -U laundry -d laundry -v ON_ERROR_STOP=1 -c "DELETE FROM resources.machines WHERE \"DeviceId\" IN ('sim-0001', 'sim-0002', 'sim-0003', 'sim-0004')"
```

### What the simulator must match

- Location id: pass `--location-id 0f1e2d3c-4b5a-4968-8777-665544332211`.
- Kind: the machines are washers. Use a washer scenario, or `--kind washer`.
  With `--kind dryer` the backend drops the messages.
- Device count: `--devices 4` at most. Ids above `sim-0004` are unknown and dropped.
- Certificates: one pair per device, `sim-0001.crt` and `sim-0001.key` to
  `sim-0004`, signed by the same CA as the broker, in the folder given by
  `--cert-dir`.
