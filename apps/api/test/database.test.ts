import { existsSync, readdirSync } from 'node:fs';
import { join } from 'node:path';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { postgresProbe } from '../src/health/readiness.js';
import {
  apiRoot,
  migrateDown,
  migrateUp,
  query,
  startTestDatabase,
  type TestDatabase,
} from './support/database.js';

describe('database roles and migrations', () => {
  let db: TestDatabase;

  beforeAll(async () => {
    db = await startTestDatabase();
    migrateUp(db.migratorUrl);
  });
  afterAll(() => db?.stop());

  it('PLT-01 the application role cannot bypass row-level security', async () => {
    const [role] = await query<{ rolsuper: boolean; rolbypassrls: boolean; rolcreaterole: boolean }>(
      db.adminUrl,
      "SELECT rolsuper, rolbypassrls, rolcreaterole FROM pg_roles WHERE rolname = 'kavanii_app'",
    );
    expect(role).toEqual({ rolsuper: false, rolbypassrls: false, rolcreaterole: false });
  });

  it('PLT-01 the application role cannot change the schema', async () => {
    await expect(query(db.appUrl, 'CREATE TABLE should_fail (id int)')).rejects.toThrow(/permission denied/);
  });

  it('PLT-01 the application role gets data access, without ownership, on new tables', async () => {
    await query(db.migratorUrl, 'CREATE TABLE grant_check (id int)');
    await query(db.appUrl, 'INSERT INTO grant_check VALUES (1)');
    expect(await query(db.appUrl, 'SELECT id FROM grant_check')).toEqual([{ id: 1 }]);
    await expect(query(db.appUrl, 'DROP TABLE grant_check')).rejects.toThrow(/must be owner/);
    await query(db.migratorUrl, 'DROP TABLE grant_check');
  });

  it('PLT-01 the application role cannot read or alter migration history', async () => {
    await expect(query(db.appUrl, 'SELECT * FROM _prisma_migrations')).rejects.toThrow(/permission denied/);
  });

  it('every migration can be rolled back and reapplied', async () => {
    // The baseline's effect: whether the app role can read a table the migrator creates.
    const appCanReadNewTable = async (): Promise<boolean> => {
      await query(db.migratorUrl, 'CREATE TABLE rollback_check (id int)');
      try {
        await query(db.appUrl, 'SELECT id FROM rollback_check');
        return true;
      } catch {
        return false;
      } finally {
        await query(db.migratorUrl, 'DROP TABLE rollback_check');
      }
    };
    const applied = 'SELECT count(*)::int AS n FROM _prisma_migrations';

    expect(await appCanReadNewTable()).toBe(true);

    migrateDown(db.migratorUrl);
    expect(await appCanReadNewTable()).toBe(false);
    expect(await query(db.adminUrl, applied)).toEqual([{ n: 0 }]);

    migrateUp(db.migratorUrl);
    expect(await appCanReadNewTable()).toBe(true);
    expect(await query(db.adminUrl, applied)).toEqual([{ n: 1 }]);
  });

  it('every migration has a down.sql', () => {
    const root = join(apiRoot, 'prisma', 'migrations');
    const migrations = readdirSync(root, { withFileTypes: true }).filter((entry) => entry.isDirectory());
    expect(migrations.length).toBeGreaterThan(0);
    for (const migration of migrations) expect(existsSync(join(root, migration.name, 'down.sql'))).toBe(true);
  });

  it('NFR-01 the readiness probe works against real PostgreSQL', async () => {
    await expect(postgresProbe(db.appUrl).check()).resolves.toBeUndefined();
  });

  it('NFR-01 the readiness probe fails on bad credentials', async () => {
    const wrong = db.appUrl.replace('test-app', 'wrong-password');
    await expect(postgresProbe(wrong).check()).rejects.toThrow();
  });
});
