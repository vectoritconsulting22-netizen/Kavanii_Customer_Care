// Rolls back the newest applied migration using its down.sql. Prisma Migrate has no rollback of its own (docs/adr/0003).
import { existsSync, readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import pg from 'pg';

const url = process.env.DATABASE_MIGRATION_URL;
if (!url) throw new Error('DATABASE_MIGRATION_URL is required');

const migrations = join(dirname(fileURLToPath(import.meta.url)), '..', 'prisma', 'migrations');
const client = new pg.Client({ connectionString: url });
await client.connect();
try {
  const { rows } = await client.query(
    `SELECT migration_name FROM _prisma_migrations
     WHERE finished_at IS NOT NULL AND rolled_back_at IS NULL
     ORDER BY migration_name DESC LIMIT 1`,
  );
  const name = rows[0]?.migration_name;
  if (!name) {
    console.log('No applied migrations to roll back.');
  } else {
    const file = join(migrations, name, 'down.sql');
    if (!existsSync(file)) throw new Error(`${name} has no down.sql`);
    await client.query('BEGIN');
    await client.query(readFileSync(file, 'utf8'));
    await client.query('DELETE FROM _prisma_migrations WHERE migration_name = $1', [name]);
    await client.query('COMMIT');
    console.log(`Rolled back ${name}`);
  }
} catch (error) {
  await client.query('ROLLBACK').catch(() => {});
  throw error;
} finally {
  await client.end();
}
