/**
 * Every third party sits behind one of these interfaces. Each has a simulator here, so the product runs locally
 * with no external accounts, and a contract suite in ./contracts that real adapters must also pass.
 *
 * M0 defines the minimum shape. The modules that use each interface extend it: VoiceProvider in M6, the others in
 * Phases 2 and 3.
 */

export type Unsubscribe = () => void;

// ---- Voice

export interface ProviderSubaccount {
  readonly id: string;
  readonly tenantRef: string;
}

export interface OwnedNumber {
  /** E.164 */
  readonly number: string;
  readonly subaccountId: string;
}

export type VoiceCallEvent =
  | { readonly type: 'call.inbound'; readonly callId: string; readonly from: string; readonly to: string }
  | { readonly type: 'call.ended'; readonly callId: string };

export interface VoiceProvider {
  /** One subaccount per tenant keeps numbers, usage and billing separate. Idempotent per tenantRef. */
  createSubaccount(tenantRef: string): Promise<ProviderSubaccount>;
  searchAvailableNumbers(countryCode: string, limit: number): Promise<readonly string[]>;
  /** Rejects with NumberUnavailableError if another subaccount holds the number (VOI-10). */
  purchaseNumber(subaccountId: string, number: string): Promise<OwnedNumber>;
  listNumbers(subaccountId: string): Promise<readonly OwnedNumber[]>;
  hangUp(callId: string): Promise<void>;
  onCallEvent(listener: (event: VoiceCallEvent) => void): Unsubscribe;
}

export class NumberUnavailableError extends Error {
  constructor(number: string) {
    super(`Number is not available: ${number}`);
    this.name = 'NumberUnavailableError';
  }
}

export class UnknownSubaccountError extends Error {
  constructor(subaccountId: string) {
    super(`Unknown subaccount: ${subaccountId}`);
    this.name = 'UnknownSubaccountError';
  }
}

// ---- Messaging

export interface OutboundMessage {
  readonly from: string;
  readonly to: string;
  readonly body: string;
}

export interface InboundMessage extends OutboundMessage {
  readonly providerMessageId: string;
}

export interface MessagingProvider {
  /** Same idempotency key returns the same provider ID and does not send twice. */
  send(message: OutboundMessage, idempotencyKey: string): Promise<{ readonly providerMessageId: string }>;
  onInbound(listener: (message: InboundMessage) => void): Unsubscribe;
}

// ---- Speech

export interface TranscriptSegment {
  readonly text: string;
  readonly isFinal: boolean;
}

export interface SpeechStream {
  write(audio: Uint8Array): void;
  /** Resolves after the final segment has been delivered. */
  end(): Promise<void>;
}

export interface SpeechToText {
  startStream(
    options: { readonly language: string },
    onSegment: (segment: TranscriptSegment) => void,
  ): SpeechStream;
}

export interface TextToSpeech {
  synthesize(request: { readonly text: string; readonly language: string }): Promise<{
    readonly audio: Uint8Array;
    readonly contentType: string;
  }>;
}

// ---- AI

export interface ModelMessage {
  readonly role: 'user' | 'assistant';
  readonly content: string;
}

export interface ToolDefinition {
  readonly name: string;
  readonly description: string;
  readonly inputSchema: Readonly<Record<string, unknown>>;
}

export interface ModelRequest {
  readonly promptId: string;
  readonly promptVersion: string;
  readonly messages: readonly ModelMessage[];
  /** The allow-list. A response must never name a tool outside it. */
  readonly tools?: readonly ToolDefinition[];
  readonly maxOutputTokens: number;
}

export interface ToolCall {
  readonly name: string;
  readonly input: Readonly<Record<string, unknown>>;
}

export interface ModelResponse {
  readonly text: string;
  readonly toolCalls: readonly ToolCall[];
  readonly usage: { readonly inputTokens: number; readonly outputTokens: number };
}

export interface ModelGateway {
  complete(request: ModelRequest): Promise<ModelResponse>;
  embed(texts: readonly string[]): Promise<readonly (readonly number[])[]>;
}
