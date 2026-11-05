import 'reflect-metadata';
import { Controller, Get, type INestApplication } from '@nestjs/common';
import { Test } from '@nestjs/testing';
import request from 'supertest';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { AppModule } from '../src/app.module.js';
import { configureApp } from '../src/app.setup.js';
import { loadConfig, type AppConfig } from '../src/config.js';
import type { Probe } from '../src/health/readiness.js';

const SECRET_URL = 'postgres://kavanii_app:super-secret@db.internal:5432/kavanii';

const config: AppConfig = loadConfig({
  LOG_LEVEL: 'silent',
  DATABASE_URL: SECRET_URL,
  REDIS_URL: 'redis://localhost:6379',
  NATS_URL: 'nats://localhost:4222',
  S3_ENDPOINT: 'http://localhost:9000',
});

@Controller('boom')
class BoomController {
  @Get()
  boom(): never {
    throw new Error(`database exploded at ${SECRET_URL}`);
  }
}

async function appWith(probes: Probe[]): Promise<INestApplication> {
  const module = await Test.createTestingModule({
    imports: [AppModule.register(config, probes)],
    controllers: [BoomController],
  }).compile();
  const app = module.createNestApplication({ logger: false });
  configureApp(app);
  await app.init();
  return app;
}

const up: Probe = { name: 'postgres', check: () => Promise.resolve() };
const down: Probe = { name: 'redis', check: () => Promise.reject(new Error(`refused: ${SECRET_URL}`)) };

describe('health and readiness', () => {
  let app: INestApplication;
  beforeAll(async () => {
    app = await appWith([up]);
  });
  afterAll(() => app.close());

  it('NFR-01 GET /health answers without checking dependencies', async () => {
    const failing = await appWith([down]);
    const response = await request(failing.getHttpServer()).get('/health').expect(200);
    expect(response.body).toEqual({ status: 'ok' });
    await failing.close();
  });

  it('NFR-01 GET /ready is 200 when every dependency is up', async () => {
    const response = await request(app.getHttpServer()).get('/ready').expect(200);
    expect(response.body).toEqual({ ready: true, checks: { postgres: 'up' } });
  });

  it('NFR-01 GET /ready is 503 and names the failed dependency without leaking its address', async () => {
    const failing = await appWith([up, down]);
    const response = await request(failing.getHttpServer()).get('/ready').expect(503);
    expect(response.body).toEqual({ ready: false, checks: { postgres: 'up', redis: 'down' } });
    expect(JSON.stringify(response.body)).not.toContain('secret');
    await failing.close();
  });

  it('NFR-01 a probe that hangs counts as down', async () => {
    const { runProbes } = await import('../src/health/readiness.js');
    const hung: Probe = { name: 'hung', check: () => new Promise(() => {}) };
    expect(await runProbes([hung], 10)).toEqual({ ready: false, checks: { hung: 'down' } });
  });
});

describe('correlation IDs', () => {
  let app: INestApplication;
  beforeAll(async () => {
    app = await appWith([up]);
  });
  afterAll(() => app.close());

  it('NFR-13 issues an ID when the caller sends none', async () => {
    const response = await request(app.getHttpServer()).get('/health');
    expect(response.headers['x-correlation-id']).toMatch(/^[0-9a-f-]{36}$/);
  });

  it('NFR-13 reuses a valid caller ID', async () => {
    const response = await request(app.getHttpServer())
      .get('/health')
      .set('x-correlation-id', 'caller-supplied-id-1');
    expect(response.headers['x-correlation-id']).toBe('caller-supplied-id-1');
  });

  it('NFR-13 replaces a caller ID that is unsafe to log', async () => {
    const response = await request(app.getHttpServer())
      .get('/health')
      .set('x-correlation-id', 'bad id {"injected":true}');
    expect(response.headers['x-correlation-id']).toMatch(/^[0-9a-f-]{36}$/);
  });
});

describe('standard error body', () => {
  let app: INestApplication;
  beforeAll(async () => {
    app = await appWith([up]);
  });
  afterAll(() => app.close());

  it('INT-01 a missing route returns code, message and correlationId', async () => {
    const response = await request(app.getHttpServer()).get('/api/v1/nope').expect(404);
    expect(response.body).toMatchObject({ code: 'NOT_FOUND', message: expect.any(String) });
    expect(response.body.correlationId).toBe(response.headers['x-correlation-id']);
  });

  it('NFR-07 an unexpected error reveals nothing internal', async () => {
    const response = await request(app.getHttpServer()).get('/api/v1/boom').expect(500);
    expect(response.body).toEqual({
      code: 'INTERNAL_SERVER_ERROR',
      message: 'Something went wrong.',
      correlationId: response.headers['x-correlation-id'],
    });
  });

  it('NFR-07 sets security headers', async () => {
    const response = await request(app.getHttpServer()).get('/health');
    expect(response.headers['x-content-type-options']).toBe('nosniff');
    expect(response.headers['x-powered-by']).toBeUndefined();
  });
});

describe('configuration', () => {
  it('NFR-07 reports bad settings by name, without their values', () => {
    expect(() =>
      loadConfig({
        DATABASE_URL: 'not-a-url-with-s3cret',
        REDIS_URL: 'redis://x',
        NATS_URL: 'nats://x',
        S3_ENDPOINT: 'http://x',
      }),
    ).toThrow(/^Invalid configuration: DATABASE_URL$/);
  });
});
