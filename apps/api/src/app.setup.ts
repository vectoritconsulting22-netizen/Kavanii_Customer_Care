import type { INestApplication } from '@nestjs/common';
import helmet from 'helmet';
import { Logger } from 'nestjs-pino';
import { ApiExceptionFilter } from './http/api-exception.filter.js';

/** Shared by main.ts and the tests, so tests exercise the same HTTP behaviour as production. */
export function configureApp(app: INestApplication): void {
  app.useLogger(app.get(Logger));
  app.use(helmet());
  app.setGlobalPrefix('api/v1', { exclude: ['health', 'ready'] });
  app.useGlobalFilters(new ApiExceptionFilter());
  app.enableShutdownHooks();
}
