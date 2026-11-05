import { describe, expect, it } from 'vitest';
import {
  messagingProviderContract,
  modelGatewayContract,
  speechToTextContract,
  textToSpeechContract,
  voiceProviderContract,
} from './contracts/index.js';
import {
  SimulatedMessagingProvider,
  SimulatedModelGateway,
  SimulatedSpeechToText,
  SimulatedTextToSpeech,
  SimulatedVoiceProvider,
} from './simulators.js';

voiceProviderContract('simulator', () => new SimulatedVoiceProvider());
messagingProviderContract('simulator', () => new SimulatedMessagingProvider());
speechToTextContract('simulator', () => new SimulatedSpeechToText());
textToSpeechContract('simulator', () => new SimulatedTextToSpeech());
modelGatewayContract('simulator', () => new SimulatedModelGateway());

describe('simulator controls', () => {
  it('delivers a simulated inbound call to listeners', () => {
    const voice = new SimulatedVoiceProvider();
    const seen: unknown[] = [];
    voice.onCallEvent((event) => seen.push(event));
    const callId = voice.simulateInboundCall('+61400000000', '+61270101000');
    expect(seen).toEqual([{ type: 'call.inbound', callId, from: '+61400000000', to: '+61270101000' }]);
  });

  it('sends a repeated idempotency key only once', async () => {
    const messaging = new SimulatedMessagingProvider();
    const message = { from: 'a', to: 'b', body: 'hello' };
    await messaging.send(message, 'key');
    await messaging.send(message, 'key');
    expect(messaging.sent).toHaveLength(1);
  });

  it('delivers a simulated inbound message to listeners', () => {
    const messaging = new SimulatedMessagingProvider();
    const seen: string[] = [];
    messaging.onInbound((m) => seen.push(m.body));
    messaging.simulateInbound({ from: 'a', to: 'b', body: 'hello' });
    expect(seen).toEqual(['hello']);
  });

  it('gives the same text the same embedding', async () => {
    const gateway = new SimulatedModelGateway();
    const [first] = await gateway.embed(['same']);
    const [second] = await gateway.embed(['same']);
    expect(second).toEqual(first);
  });
});
