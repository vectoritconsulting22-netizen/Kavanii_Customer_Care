#!/bin/sh
# Runs once, when the local Compose database is first created.
set -eu

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" -f /kavanii/roles.sql

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" \
  -v migrator_password="$KAVANII_MIGRATOR_PASSWORD" \
  -v app_password="$KAVANII_APP_PASSWORD" <<'SQL'
ALTER ROLE kavanii_migrator PASSWORD :'migrator_password';
ALTER ROLE kavanii_app PASSWORD :'app_password';
CREATE DATABASE kavanii OWNER kavanii_migrator;
SQL
