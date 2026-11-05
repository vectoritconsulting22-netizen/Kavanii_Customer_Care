import { createHash, randomUUID } from 'node:crypto';
import {
  NumberUnavailableError,
  UnknownSubaccountError,
  type InboundMessage,
  type MessagingProvider,
  type ModelGateway,
  type ModelRequest,
  type ModelResponse,
  type OutboundMessage,
  type OwnedNumber,
  type ProviderSubaccount,
  type SpeechStream,
  type SpeechToText,
  type TextToSpeech,
  type TranscriptSegment,
  type Unsubscribe,
  type VoiceCallEvent,
  type VoiceProvider,
} from './interfaces.js';

/** Simulator results show our own logic works. They are not evidence that a real vendor behaves this way. */

function subscribe<T>(listeners: Set<(value: T) => void>, listener: (value: T) => void): Unsubscribe {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

export class SimulatedVoiceProvider implements VoiceProvider {
  private readonly subaccounts = new Map<string, ProviderSubaccount>();
  private readonly owners = new Map<string, string>();
  private readonly listeners = new Set<(event: VoiceCallEvent) => void>();
  private nextNumber = 1000;

  createSubaccount(tenantRef: string): Promise<ProviderSubaccount> {
    const existing = [...this.subaccounts.values()].find((s) => s.tenantRef === tenantRef);
    if (existing) return Promise.resolve(existing);
    const subaccount = { id: `sim-sub-${randomUUID()}`, tenantRef };
    this.subaccounts.set(subaccount.id, subaccount);
    return Promise.resolve(subaccount);
  }

  searchAvailableNumbers(countryCode: string, limit: number): Promise<readonly string[]> {
    const found: string[] = [];
    while (found.length < limit) {
      // 02 7010 xxxx is an Australian range reserved for drama use, so a simulator number can't reach anyone.
      const candidate = `+${countryCode}27010${String(this.nextNumber++).padStart(4, '0')}`;
      if (!this.owners.has(candidate)) found.push(candidate);
    }
    return Promise.resolve(found);
  }

  async purchaseNumber(subaccountId: string, number: string): Promise<OwnedNumber> {
    if (!this.subaccounts.has(subaccountId)) throw new UnknownSubaccountError(subaccountId);
    const owner = this.owners.get(number);
    if (owner !== undefined && owner !== subaccountId) throw new NumberUnavailableError(number);
    this.owners.set(number, subaccountId);
    return { number, subaccountId };
  }

  async listNumbers(subaccountId: string): Promise<readonly OwnedNumber[]> {
    if (!this.subaccounts.has(subaccountId)) throw new UnknownSubaccountError(subaccountId);
    return [...this.owners]
      .filter(([, owner]) => owner === subaccountId)
      .map(([number]) => ({ number, subaccountId }));
  }

  hangUp(callId: string): Promise<void> {
    this.emit({ type: 'call.ended', callId });
    return Promise.resolve();
  }

  onCallEvent(listener: (event: VoiceCallEvent) => void): Unsubscribe {
    return subscribe(this.listeners, listener);
  }

  /** Test and demo control: a customer dials a number. */
  simulateInboundCall(from: string, to: string): string {
    const callId = `sim-call-${randomUUID()}`;
    this.emit({ type: 'call.inbound', callId, from, to });
    return callId;
  }

  private emit(event: VoiceCallEvent): void {
    for (const listener of this.listeners) listener(event);
  }
}

export class SimulatedMessagingProvider implements MessagingProvider {
  /** Messages accepted for delivery, in order. */
  readonly sent: OutboundMessage[] = [];
  private readonly byKey = new Map<string, string>();
  private readonly listeners = new Set<(message: InboundMessage) => void>();

  send(message: OutboundMessage, idempotencyKey: string): Promise<{ readonly providerMessageId: string }> {
    let providerMessageId = this.byKey.get(idempotencyKey);
    if (providerMessageId === undefined) {
      providerMessageId = `sim-msg-${randomUUID()}`;
      this.byKey.set(idempotencyKey, providerMessageId);
      this.sent.push(message);
    }
    return Promise.resolve({ providerMessageId });
  }

  onInbound(listener: (message: InboundMessage) => void): Unsubscribe {
    return subscribe(this.listeners, listener);
  }

  /** Test and demo control: a customer sends a message. */
  simulateInbound(message: OutboundMessage): void {
    const inbound = { ...message, providerMessageId: `sim-msg-${randomUUID()}` };
    for (const listener of this.listeners) listener(inbound);
  }
}

export class SimulatedSpeechToText implements SpeechToText {
  startStream(
    _options: { readonly language: string },
    onSegment: (segment: TranscriptSegment) => void,
  ): SpeechStream {
    let bytes = 0;
    let ended = false;
    return {
      write(audio) {
        if (ended) throw new Error('Stream has ended');
        bytes += audio.byteLength;
        onSegment({ text: `[simulated speech: ${bytes} bytes]`, isFinal: false });
      },
      end() {
        if (!ended) {
          ended = true;
          onSegment({ text: `[simulated speech: ${bytes} bytes]`, isFinal: true });
        }
        return Promise.resolve();
      },
    };
  }
}

export class SimulatedTextToSpeech implements TextToSpeech {
  synthesize(request: { readonly text: string; readonly language: string }) {
    if (request.text.length === 0) return Promise.reject(new Error('Text is required'));
    // One second of silence: 8 kHz, 8-bit mu-law, where 0xFF is silence.
    return Promise.resolve({ audio: new Uint8Array(8000).fill(0xff), contentType: 'audio/basic' });
  }
}

const EMBEDDING_DIMENSIONS = 16;

/** Deterministic and offline. Replies echo nothing from the conversation, so tests can't mistake it for a model. */
export class SimulatedModelGateway implements ModelGateway {
  complete(request: ModelRequest): Promise<ModelResponse> {
    const inputTokens = request.messages.reduce((sum, m) => sum + Math.ceil(m.content.length / 4), 0);
    const text = `[simulated reply to ${request.promptId}@${request.promptVersion}]`;
    return Promise.resolve({
      text,
      toolCalls: [],
      usage: { inputTokens, outputTokens: Math.min(Math.ceil(text.length / 4), request.maxOutputTokens) },
    });
  }

  embed(texts: readonly string[]): Promise<readonly (readonly number[])[]> {
    return Promise.resolve(
      texts.map((text) => {
        const digest = createHash('sha256').update(text).digest();
        return Array.from({ length: EMBEDDING_DIMENSIONS }, (_, i) => (digest[i] ?? 0) / 255);
      }),
    );
  }
}
