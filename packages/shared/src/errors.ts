/** Standard API error body (requirements section 5). */
export interface ApiErrorBody {
  readonly code: string;
  readonly message: string;
  readonly details?: unknown;
  readonly correlationId: string;
}

export const CORRELATION_ID_HEADER = 'x-correlation-id';
