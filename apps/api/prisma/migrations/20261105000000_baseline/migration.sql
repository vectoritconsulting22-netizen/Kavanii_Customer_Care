-- Baseline: no tables yet. Gives the application role data access, but no schema changes, on everything
-- the migrator creates from here on. Tables with row-level security arrive in M1.
GRANT USAGE ON SCHEMA public TO kavanii_app;
ALTER DEFAULT PRIVILEGES FOR ROLE kavanii_migrator IN SCHEMA public
  GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO kavanii_app;
ALTER DEFAULT PRIVILEGES FOR ROLE kavanii_migrator IN SCHEMA public
  GRANT USAGE, SELECT ON SEQUENCES TO kavanii_app;
