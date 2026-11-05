import {
  Catch,
  HttpException,
  HttpStatus,
  Logger,
  type ArgumentsHost,
  type ExceptionFilter,
} from '@nestjs/common';
import type { ApiErrorBody } from '@kavanii/shared';
import type { Request, Response } from 'express';

/** Every error leaves the API in the standard shape (requirements section 5), and internals never leave at all. */
@Catch()
export class ApiExceptionFilter implements ExceptionFilter {
  private readonly logger = new Logger(ApiExceptionFilter.name);

  catch(exception: unknown, host: ArgumentsHost): void {
    const http = host.switchToHttp();
    const request = http.getRequest<Request & { id?: unknown }>();
    const response = http.getResponse<Response>();
    const correlationId = String(request.id ?? 'unknown');

    if (exception instanceof HttpException) {
      const status = exception.getStatus();
      const body: ApiErrorBody = {
        code: HttpStatus[status] ?? 'ERROR',
        message: exception.message,
        correlationId,
      };
      response.status(status).json(body);
      return;
    }

    this.logger.error({ correlationId, err: exception }, 'Unhandled exception');
    const body: ApiErrorBody = {
      code: 'INTERNAL_SERVER_ERROR',
      message: 'Something went wrong.',
      correlationId,
    };
    response.status(HttpStatus.INTERNAL_SERVER_ERROR).json(body);
  }
}
