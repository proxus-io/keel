-- Keel role bootstrap for the local stack (runs once, on an empty data directory, as the superuser).
-- Equivalent to `keel bootstrap-roles` (Keel.Data.Postgres.Ddl.PgBootstrap.Script("keel", ...)) with the local dev passwords;
-- the command is idempotent and can be re-run at any time (scripts/dev-stack.sh does).
--   keel_owner: owns the schema, runs migrations (NOSUPERUSER, NOBYPASSRLS ⇒ subject to FORCEd RLS).
--   keel_app:   the application role (NOSUPERUSER, NOBYPASSRLS, NOINHERIT, never a table owner ⇒ always subject to RLS).
--   keel_dispatcher: the outbox dispatcher (granted on keel.outbox only, by the migrations).
DO $keel$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'keel_owner') THEN CREATE ROLE keel_owner; END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'keel_app') THEN CREATE ROLE keel_app; END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'keel_dispatcher') THEN CREATE ROLE keel_dispatcher; END IF;
END
$keel$;
ALTER ROLE keel_owner WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD 'keel-owner-dev';
ALTER ROLE keel_app WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD 'keel-app-dev';
GRANT CONNECT, CREATE, TEMPORARY ON DATABASE "keel" TO keel_owner;
ALTER ROLE keel_dispatcher WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT PASSWORD 'keel-dispatcher-dev';
GRANT CONNECT ON DATABASE "keel" TO keel_app;
GRANT CONNECT ON DATABASE "keel" TO keel_dispatcher;
REVOKE CREATE ON SCHEMA public FROM keel_dispatcher;
REVOKE CREATE ON SCHEMA public FROM keel_app;
