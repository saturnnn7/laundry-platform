-- Demo machines sim-0001 to sim-0004 for the cloud database.
--
-- The backend drops telemetry from a device it does not know, from a different
-- location or with a different kind. There are no write routes for machines yet,
-- so this script creates the machines by hand. It is run once with psql inside
-- the postgres container (see README.md in this folder).
--
-- The values are the same as the Development seed (Seed:Resources): location
-- 0f1e2d3c-4b5a-4968-8777-665544332211, kind Washer, names "Simulator 0001" ...
-- The kind is stored as the enum name ("Washer" or "Dryer").
--
-- Safe to run again: the unique index IX_machines_DeviceId makes a second run
-- insert nothing. A machine that already exists is not changed.
--
-- This script is temporary. P-BE-08 adds the machine routes and replaces it.

BEGIN;

INSERT INTO resources.machines ("Id", "LocationId", "DeviceId", "Kind", "Name")
VALUES
    (gen_random_uuid(), '0f1e2d3c-4b5a-4968-8777-665544332211', 'sim-0001', 'Washer', 'Simulator 0001'),
    (gen_random_uuid(), '0f1e2d3c-4b5a-4968-8777-665544332211', 'sim-0002', 'Washer', 'Simulator 0002'),
    (gen_random_uuid(), '0f1e2d3c-4b5a-4968-8777-665544332211', 'sim-0003', 'Washer', 'Simulator 0003'),
    (gen_random_uuid(), '0f1e2d3c-4b5a-4968-8777-665544332211', 'sim-0004', 'Washer', 'Simulator 0004')
ON CONFLICT ("DeviceId") DO NOTHING;

COMMIT;
