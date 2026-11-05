import { Controller, Get, Inject, Res } from '@nestjs/common';
import type { Response } from 'express';
import { runProbes, type Probe, type ReadinessReport } from './readiness.js';

export const PROBES = Symbol('PROBES');

@Controller()
export class HealthController {
  constructor(@Inject(PROBES) private readonly probes: readonly Probe[]) {}

  /** Liveness: the process can answer. Checks no dependencies, so an outage elsewhere doesn't restart it. */
  @Get('health')
  health(): { status: 'ok' } {
    return { status: 'ok' };
  }

  /** Readiness: this instance can do useful work. */
  @Get('ready')
  async ready(@Res({ passthrough: true }) response: Response): Promise<ReadinessReport> {
    const report = await runProbes(this.probes);
    response.status(report.ready ? 200 : 503);
    return report;
  }
}
