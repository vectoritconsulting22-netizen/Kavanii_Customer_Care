import { Socket } from 'node:net';
import pg from 'pg';

export interface Probe {
  readonly name: string;
  check(): Promise<void>;
}

export type ProbeState = 'up' | 'down';

export interface ReadinessReport {
  readonly ready: boolean;
  readonly checks: Readonly<Record<string, ProbeState>>;
}

const TIMEOUT_MS = 2000;

export async function runProbes(probes: readonly Probe[], timeoutMs = TIMEOUT_MS): Promise<ReadinessReport> {
  const results = await Promise.all(
    probes.map(async (probe): Promise<[string, ProbeState]> => {
      let timer: NodeJS.Timeout | undefined;
      const timeout = new Promise<never>((_, reject) => {
        timer = setTimeout(() => reject(new Error('Timed out')), timeoutMs);
      });
      try {
        await Promise.race([probe.check(), timeout]);
        return [probe.name, 'up'];
      } catch {
        return [probe.name, 'down'];
      } finally {
        clearTimeout(timer);
      }
    }),
  );
  return { ready: results.every(([, state]) => state === 'up'), checks: Object.fromEntries(results) };
}

export function postgresProbe(connectionString: string): Probe {
  return {
    name: 'postgres',
    async check() {
      const client = new pg.Client({ connectionString, connectionTimeoutMillis: TIMEOUT_MS });
      // A failed connection can also emit 'error'; without a listener that would crash the process.
      client.on('error', () => {});
      await client.connect();
      try {
        await client.query('SELECT 1');
      } finally {
        await client.end();
      }
    },
  };
}

/** Reachability only, until the module that first uses each service adds its real client. */
export function tcpProbe(name: string, url: string): Probe {
  const { hostname, port, protocol } = new URL(url);
  const resolvedPort = Number(port) || (protocol === 'https:' ? 443 : 80);
  return {
    name,
    check: () =>
      new Promise((resolve, reject) => {
        const socket = new Socket();
        socket.setTimeout(TIMEOUT_MS);
        socket.once('connect', () => {
          socket.destroy();
          resolve();
        });
        socket.once('timeout', () => {
          socket.destroy();
          reject(new Error('Timed out'));
        });
        socket.once('error', reject);
        socket.connect(resolvedPort, hostname);
      }),
  };
}
