import 'reflect-metadata';
import { NestFactory } from '@nestjs/core';
import type { Express } from 'express';
import { AppModule } from './app.module.js';
import { configureApp } from './app.setup.js';
import { loadConfig } from './config.js';

/**
 * Entrypoint for Vercel, which calls the exported request handler for each request instead of
 * letting the app listen on a port. Local runs and other hosts start the API from main.ts.
 */
const app = await NestFactory.create(AppModule.register(loadConfig()), { bufferLogs: true });
configureApp(app);
await app.init();

const handler = app.getHttpAdapter().getInstance() as Express;
export default handler;