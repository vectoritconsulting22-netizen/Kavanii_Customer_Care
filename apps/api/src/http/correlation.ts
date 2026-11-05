import { randomUUID } from 'node:crypto';
import { CORRELATION_ID_HEADER } from '@kavanii/shared';
import type { IncomingMessage, ServerResponse } from 'node:http';

const VALID = /^[A-Za-z0-9._-]{8,128}$/;

/** Reuses a caller's ID only if it is safe to write to logs; otherwise issues a new one. Echoed on every response. */
export function correlationId(request: IncomingMessage, response: ServerResponse): string {
  const supplied = request.headers[CORRELATION_ID_HEADER];
  const id = typeof supplied === 'string' && VALID.test(supplied) ? supplied : randomUUID();
  response.setHeader(CORRELATION_ID_HEADER, id);
  return id;
}
