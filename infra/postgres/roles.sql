-- Cluster-level roles. Run once per cluster by an administrator, before migrations. Passwords are set separately.
-- kavanii_migrator owns the schema and runs migrations.
-- kavanii_app is what the API connects as. It must never own tables or bypass row-level security (PLT-01).
DO $$
BEGIN
  IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'kavanii_migrator') THEN
    CREATE ROLE kavanii_migrator LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS;
  END IF;
  IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'kavanii_app') THEN
    CREATE ROLE kavanii_app LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS;
  END IF;
END
$$;
