import { describe, expect, it } from 'vitest';
import {
  NumberUnavailableError,
  UnknownSubaccountError,
  type InboundMessage,
  type MessagingProvider,
  type ModelGateway,
  type SpeechToText,
  type TextToSpeech,
  type TranscriptSegment,
  type VoiceProvider,
} from '../interfaces.js';

/**
 * Contract suites (NFR-16). Each real adapter runs the same suite as its simulator, so the simulator can't drift
 * into promising behaviour a vendor doesn't have.
 */

export function voiceProviderContract(name: string, create: () => VoiceProvider | Promise<VoiceProvider>) {
  describe(`NFR-16 VoiceProvider contract: ${name}`, () => {
    it('VOI-10 a number bought by one tenant cannot be bought by another', async () => {
      const provider = await create();
      const a = await provider.createSubaccount('tenant-a');
      const b = await provider.createSubaccount('tenant-b');
      const [number] = await provider.searchAvailableNumbers('61', 1);
      await provider.purchaseNumber(a.id, number!);
      await expect(provider.purchaseNumber(b.id, number!)).rejects.toBeInstanceOf(NumberUnavailableError);
    });

    it("VOI-10 listing shows only the subaccount's own numbers", async () => {
      const provider = await create();
      const a = await provider.createSubaccount('tenant-a');
      const b = await provider.createSubaccount('tenant-b');
      const [first, second] = await provider.searchAvailableNumbers('61', 2);
      await provider.purchaseNumber(a.id, first!);
      await provider.purchaseNumber(b.id, second!);
      expect(await provider.listNumbers(a.id)).toEqual([{ number: first, subaccountId: a.id }]);
    });

    it('creates one subaccount per tenant', async () => {
      const provider = await create();
      const first = await provider.createSubaccount('tenant-a');
      const second = await provider.createSubaccount('tenant-a');
      const other = await provider.createSubaccount('tenant-b');
      expect(second.id).toBe(first.id);
      expect(other.id).not.toBe(first.id);
    });

    it('rejects an unknown subaccount', async () => {
      const provider = await create();
      await expect(provider.listNumbers('missing')).rejects.toBeInstanceOf(UnknownSubaccountError);
      await expect(provider.purchaseNumber('missing', '+61270101000')).rejects.toBeInstanceOf(
        UnknownSubaccountError,
      );
    });

    it('offers numbers in E.164 and honours the limit', async () => {
      const provider = await create();
      const numbers = await provider.searchAvailableNumbers('61', 3);
      expect(numbers).toHaveLength(3);
      for (const number of numbers) expect(number).toMatch(/^\+61\d{4,12}$/);
    });

    it('stops delivering call events after unsubscribing', async () => {
      const provider = await create();
      const seen: unknown[] = [];
      provider.onCallEvent((event) => seen.push(event))();
      await provider.hangUp('call-1');
      expect(seen).toEqual([]);
    });
  });
}

export function messagingProviderContract(
  name: string,
  create: () => MessagingProvider | Promise<MessagingProvider>,
) {
  describe(`NFR-16 MessagingProvider contract: ${name}`, () => {
    const message = { from: 'sender', to: 'recipient', body: 'hello' };

    it('returns the same ID for a repeated idempotency key', async () => {
      const provider = await create();
      const first = await provider.send(message, 'key-1');
      const second = await provider.send(message, 'key-1');
      expect(second.providerMessageId).toBe(first.providerMessageId);
    });

    it('returns different IDs for different idempotency keys', async () => {
      const provider = await create();
      const first = await provider.send(message, 'key-1');
      const second = await provider.send(message, 'key-2');
      expect(second.providerMessageId).not.toBe(first.providerMessageId);
    });

    it('allows unsubscribing from inbound messages', async () => {
      const provider = await create();
      const seen: InboundMessage[] = [];
      const unsubscribe = provider.onInbound((m) => seen.push(m));
      expect(() => unsubscribe()).not.toThrow();
      expect(seen).toEqual([]);
    });
  });
}

export function speechToTextContract(name: string, create: () => SpeechToText | Promise<SpeechToText>) {
  describe(`NFR-16 SpeechToText contract: ${name}`, () => {
    it('delivers a final segment before end() resolves', async () => {
      const provider = await create();
      const segments: TranscriptSegment[] = [];
      const stream = provider.startStream({ language: 'en-AU' }, (s) => segments.push(s));
      stream.write(new Uint8Array(160));
      await stream.end();
      expect(segments.at(-1)?.isFinal).toBe(true);
    });
  });
}

export function textToSpeechContract(name: string, create: () => TextToSpeech | Promise<TextToSpeech>) {
  describe(`NFR-16 TextToSpeech contract: ${name}`, () => {
    it('returns audio with a content type', async () => {
      const provider = await create();
      const result = await provider.synthesize({ text: 'Hello', language: 'en-AU' });
      expect(result.audio.byteLength).toBeGreaterThan(0);
      expect(result.contentType).toMatch(/^audio\//);
    });

    it('rejects empty text', async () => {
      const provider = await create();
      await expect(provider.synthesize({ text: '', language: 'en-AU' })).rejects.toThrow();
    });
  });
}

export function modelGatewayContract(name: string, create: () => ModelGateway | Promise<ModelGateway>) {
  describe(`NFR-16 ModelGateway contract: ${name}`, () => {
    const request = {
      promptId: 'contract-test',
      promptVersion: '1',
      messages: [{ role: 'user', content: 'Hello' }],
      maxOutputTokens: 200,
    } as const;

    it('reports token usage for metering', async () => {
      const gateway = await create();
      const { usage } = await gateway.complete(request);
      expect(usage.inputTokens).toBeGreaterThan(0);
      expect(usage.outputTokens).toBeGreaterThan(0);
      expect(usage.outputTokens).toBeLessThanOrEqual(request.maxOutputTokens);
    });

    it('never calls a tool when none are allowed', async () => {
      const gateway = await create();
      expect((await gateway.complete(request)).toolCalls).toEqual([]);
    });

    it('returns only allow-listed tools', async () => {
      const gateway = await create();
      const tools = [{ name: 'lookup_order', description: 'Look up an order', inputSchema: {} }];
      const { toolCalls } = await gateway.complete({ ...request, tools });
      for (const call of toolCalls) expect(call.name).toBe('lookup_order');
    });

    it('returns one equal-length embedding per input', async () => {
      const gateway = await create();
      const [a, b, ...rest] = await gateway.embed(['one', 'two']);
      expect(rest).toEqual([]);
      expect(a!.length).toBeGreaterThan(0);
      expect(b!.length).toBe(a!.length);
    });
  });
}
