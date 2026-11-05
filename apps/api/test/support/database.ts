import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import pg from 'pg';

const here = dirname(fileURLToPath(import.meta.url));
export const apiRoot = join(here, '..', '..');
const rolesSql = join(apiRoot, '..', '..', 'infra', 'postgres', 'roles.sql');

const ADMIN_PASSWORD = 'test-admin';
export const APP_PASSWORD = 'test-app';
const MIGRATOR_PASSWORD = 'test-migrator';

export interface TestDatabase {
  readonly adminUrl: string;
  readonly migratorUrl: string;
  readonly appUrl: string;
  stop(): Promise<void>;
}

function freePort(): Promise<number> {
  return new Promise((resolve, reject) => {
    const server = createServer();
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const address = server.address();
      const port = typeof address === 'object' && address ? address.port : 0;
      server.close(() => resolve(port));
    });
  });
}

interface Server {
  stop(): Promise<void>;
}

/** The library refuses to load on Windows on ARM, but its x64 binaries run there under emulation. */
function startWindowsArmServer(databaseDir: string, port: number): Server {
  const bin = join(apiRoot, 'node_modules', '@embedded-postgres', 'windows-x64', 'native', 'bin');
  const run = (tool: string, args: string[]) =>
    execFileSync(join(bin, `${tool}.exe`), args, { stdio: 'ignore' });
  const passwordFile = `${databaseDir}.pw`;
  writeFileSync(passwordFile, ADMIN_PASSWORD);
  run('initdb', [
    '-D',
    databaseDir,
    '-U',
    'postgres',
    '-A',
    'password',
    `--pwfile=${passwordFile}`,
    '-E',
    'UTF8',
  ]);
  rmSync(passwordFile);
  run('pg_ctl', ['-D', databaseDir, '-w', '-l', `${databaseDir}.log`, '-o', `-p ${port}`, 'start']);
  return {
    stop: () => {
      run('pg_ctl', ['-D', databaseDir, '-w', '-m', 'fast', 'stop']);
      rmSync(`${databaseDir}.log`, { force: true });
      return Promise.resolve();
    },
  };
}

async function startLibraryServer(databaseDir: string, port: number): Promise<Server> {
  const { default: EmbeddedPostgres } = await import('embedded-postgres');
  const server = new EmbeddedPostgres({
    databaseDir,
    port,
    user: 'postgres',
    password: ADMIN_PASSWORD,
    persistent: false,
    onLog: () => {},
    onError: () => {},
  });
  await server.initialise();
  await server.start();
  return server;
}

/** Real PostgreSQL binaries, so row-level security and role tests don't need Docker. */
export async function startTestDatabase(): Promise<TestDatabase> {
  const databaseDir = mkdtempSync(join(tmpdir(), 'kavanii-pg-'));
  const port = await freePort();
  const server =
    process.platform === 'win32' && process.arch === 'arm64'
      ? startWindowsArmServer(databaseDir, port)
      : await startLibraryServer(databaseDir, port);

  const url = (user: string, password: string, database: string) =>
    `postgres://${user}:${password}@127.0.0.1:${port}/${database}`;

  const admin = new pg.Client({ connectionString: url('postgres', ADMIN_PASSWORD, 'postgres') });
  await admin.connect();
  await admin.query(readFileSync(rolesSql, 'utf8'));
  await admin.query(`ALTER ROLE kavanii_migrator PASSWORD '${MIGRATOR_PASSWORD}'`);
  await admin.query(`ALTER ROLE kavanii_app PASSWORD '${APP_PASSWORD}'`);
  await admin.query('CREATE DATABASE kavanii OWNER kavanii_migrator');
  await admin.end();

  return {
    adminUrl: url('postgres', ADMIN_PASSWORD, 'kavanii'),
    migratorUrl: url('kavanii_migrator', MIGRATOR_PASSWORD, 'kavanii'),
    appUrl: url('kavanii_app', APP_PASSWORD, 'kavanii'),
    async stop() {
      await server.stop();
      rmSync(databaseDir, { recursive: true, force: true });
    },
  };
}

const prismaCli = createRequire(join(apiRoot, 'package.json')).resolve('prisma/build/index.js');

export function migrateUp(migratorUrl: string): void {
  execFileSync(process.execPath, [prismaCli, 'migrate', 'deploy'], {
    cwd: apiRoot,
    env: { ...process.env, DATABASE_MIGRATION_URL: migratorUrl },
    stdio: 'pipe',
  });
}

export function migrateDown(migratorUrl: string): void {
  execFileSync(process.execPath, [join(apiRoot, 'scripts', 'migrate-down.mjs')], {
    cwd: apiRoot,
    env: { ...process.env, DATABASE_MIGRATION_URL: migratorUrl },
    stdio: 'pipe',
  });
}

export async function query<T extends pg.QueryResultRow>(
  connectionString: string,
  sql: string,
): Promise<T[]> {
  const client = new pg.Client({ connectionString });
  await client.connect();
  try {
    return (await client.query<T>(sql)).rows;
  } finally {
    await client.end();
  }
}
