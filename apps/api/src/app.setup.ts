import type { IncomingMessage, ServerResponse } from 'node:http';
import type { INestApplication } from '@nestjs/common';
import helmetImport, { type HelmetOptions } from 'helmet';
import { Logger } from 'nestjs-pino';
import { ApiExceptionFilter } from './http/api-exception.filter.js';

type Helmet = (
  options?: Readonly<HelmetOptions>,
) => (req: IncomingMessage, res: ServerResponse, next: (err?: unknown) => void) => void;

/**
 * helmet ships both CommonJS and ESM typings. Our tsc resolves the ESM ones, where the default import is the function;
 * Vercel's compiler resolves the CommonJS ones, where it's typed as the module object ("not callable", TS2349). At run
 * time it's the function either way, or the CommonJS module whose `.default` is the function. This works in all cases.
 */
const helmet: Helmet =
  (helmetImport as unknown as { default?: Helmet }).default ?? (helmetImport as unknown as Helmet);

/** Shared by main.ts and the tests, so tests exercise the same HTTP behaviour as production. */
export function configureApp(app: INestApplication): void {
  app.useLogger(app.get(Logger));
  app.use(helmet());
  app.setGlobalPrefix('api/v1', { exclude: ['health', 'ready'] });
  app.useGlobalFilters(new ApiExceptionFilter());
  app.enableShutdownHooks();
}
