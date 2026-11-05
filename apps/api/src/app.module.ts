import { Module, type DynamicModule } from '@nestjs/common';
import { LoggerModule } from 'nestjs-pino';
import type { AppConfig } from './config.js';
import { HealthController, PROBES } from './health/health.controller.js';
import { postgresProbe, tcpProbe, type Probe } from './health/readiness.js';
import { correlationId } from './http/correlation.js';

export function defaultProbes(config: AppConfig): Probe[] {
  return [
    postgresProbe(config.DATABASE_URL),
    tcpProbe('redis', config.REDIS_URL),
    tcpProbe('nats', config.NATS_URL),
    tcpProbe('object-storage', config.S3_ENDPOINT),
  ];
}

@Module({})
export class AppModule {
  static register(config: AppConfig, probes: readonly Probe[] = defaultProbes(config)): DynamicModule {
    return {
      module: AppModule,
      imports: [
        LoggerModule.forRoot({
          pinoHttp: {
            level: config.LOG_LEVEL,
            genReqId: correlationId,
            // pino-http never logs bodies. Headers are limited here, so tokens and cookies stay out of logs too.
            serializers: {
              req: (req: { id: unknown; method: string; url: string }) => ({
                id: req.id,
                method: req.method,
                url: req.url.split('?')[0],
              }),
              res: (res: { statusCode: number }) => ({ statusCode: res.statusCode }),
            },
          },
        }),
      ],
      controllers: [HealthController],
      providers: [{ provide: PROBES, useValue: probes }],
    };
  }
}
