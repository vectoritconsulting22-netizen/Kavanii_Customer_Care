import 'reflect-metadata';
import type { IncomingMessage, ServerResponse } from 'node:http';
import { NestFactory } from '@nestjs/core';
import type { Express } from 'express';
import { AppModule } from './app.module.js';
import { configureApp } from './app.setup.js';
import { loadConfig } from './config.js';

/**
 * Entrypoint for Vercel, which calls the exported handler for each request instead of letting the
 * app listen on a port. Local runs and other hosts start the API from main.ts.
 *
 * Vercel loads this file with require(), which rejects top-level await, so the app starts on the
 * first request and later requests reuse it.
 */
async function createHandler(): Promise<Express> {
  const app = await NestFactory.create(AppModule.register(loadConfig()), { bufferLogs: true });
  configureApp(app);
  await app.init();
  return app.getHttpAdapter().getInstance() as Express;
}

let handler: Promise<Express> | undefined;

export default async function vercelHandler(
  request: IncomingMessage,
  response: ServerResponse,
): Promise<void> {
  handler ??= createHandler().catch((error: unknown) => {
    // Let the next request try again instead of failing forever.
    handler = undefined;
    throw error;
  });
  const app = await handler;
  app(request, response);
}
