// The browser softphone (Twilio Voice JavaScript SDK). One Device per browser tab, shared by the Contact centre page
// and every <CallButton>. The SDK is loaded only when someone starts the softphone. Tokens are never logged or stored.

import { useSyncExternalStore } from 'react';
import type { Call, Device } from '@twilio/voice-sdk';
import { errorMessage } from '../api';
import { callsApi } from './contactCentreApi';

export type SoftphoneStatus = 'off' | 'starting' | 'ready' | 'error';

export interface SoftphoneState {
  status: SoftphoneStatus;
  error: string | null;
  /** The call in the browser right now (talking or connecting). */
  active: { direction: 'incoming' | 'outgoing'; label: string; muted: boolean; startedAt: number; callRecordId: string | null } | null;
  /** A call ringing in the browser (a transfer to this person). */
  ringing: { from: string } | null;
}

let state: SoftphoneState = { status: 'off', error: null, active: null, ringing: null };
const listeners = new Set<() => void>();
let device: Device | null = null;
let activeCall: Call | null = null;
let ringingCall: Call | null = null;

function set(next: Partial<SoftphoneState>) {
  state = { ...state, ...next };
  listeners.forEach((l) => l());
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

function track(call: Call, direction: 'incoming' | 'outgoing', label: string, callRecordId: string | null) {
  activeCall = call;
  set({ active: { direction, label, muted: false, startedAt: Date.now(), callRecordId }, ringing: null });
  const end = () => {
    if (activeCall === call) {
      activeCall = null;
      set({ active: null });
    }
  };
  call.on('disconnect', end);
  call.on('cancel', end);
  call.on('reject', end);
  call.on('error', (e: { message?: string }) => {
    set({ error: e?.message ?? 'The call failed.' });
    end();
  });
  call.on('mute', (muted: boolean) => {
    if (state.active) set({ active: { ...state.active, muted } });
  });
}

export const softphone = {
  get state() {
    return state;
  },

  /** Fetches a token, loads the SDK and registers for incoming calls. Safe to call more than once. */
  async start(): Promise<boolean> {
    if (device && state.status === 'ready') return true;
    if (state.status === 'starting') return false;
    set({ status: 'starting', error: null });
    try {
      const [{ Device: DeviceClass }, token] = await Promise.all([import('@twilio/voice-sdk'), callsApi.token()]);
      device = new DeviceClass(token.token, { closeProtection: true });
      device.on('error', (e: { message?: string }) => set({ error: e?.message ?? 'The softphone had a problem.' }));
      device.on('tokenWillExpire', () => {
        callsApi
          .token()
          .then((t) => device?.updateToken(t.token))
          .catch((e) => set({ error: errorMessage(e) }));
      });
      device.on('incoming', (call: Call) => {
        ringingCall = call;
        set({ ringing: { from: call.parameters?.From ?? 'Kavanii' } });
        const clear = () => {
          if (ringingCall === call) {
            ringingCall = null;
            set({ ringing: null });
          }
        };
        call.on('cancel', clear);
        call.on('disconnect', clear);
        call.on('reject', clear);
      });
      await device.register();
      set({ status: 'ready' });
      return true;
    } catch (e) {
      device?.destroy();
      device = null;
      set({ status: 'error', error: errorMessage(e) });
      return false;
    }
  },

  stop() {
    device?.destroy();
    device = null;
    activeCall = null;
    ringingCall = null;
    set({ status: 'off', active: null, ringing: null });
  },

  /** Takes the next caller from a queue ("queue:support"), or a held call back ("queue:hold_..."). */
  async takeFromQueue(queue: string, label: string, callRecordId: string | null): Promise<void> {
    if (!(await softphone.start()) || !device) return;
    const call = await device.connect({ params: { To: queue } });
    track(call, 'incoming', label, callRecordId);
  },

  /** Calls a number from the sales number. The call record must come first (POST /api/calls/dial). */
  async dial(to: string, callRecordId: string, label: string): Promise<void> {
    if (!(await softphone.start()) || !device) return;
    const call = await device.connect({ params: { To: to, CallRecordId: callRecordId } });
    track(call, 'outgoing', label, callRecordId);
  },

  acceptRinging() {
    if (!ringingCall) return;
    const call = ringingCall;
    ringingCall = null;
    call.accept();
    track(call, 'incoming', state.ringing?.from ?? 'Transferred call', null);
  },

  rejectRinging() {
    ringingCall?.reject();
    ringingCall = null;
    set({ ringing: null });
  },

  toggleMute() {
    if (!activeCall) return;
    activeCall.mute(!activeCall.isMuted());
  },

  hangUp() {
    activeCall?.disconnect();
  },

  /** Keypad tones during a call (menus on the other end). */
  sendDigits(digits: string) {
    activeCall?.sendDigits(digits);
  },
};

export function useSoftphone(): SoftphoneState {
  return useSyncExternalStore(subscribe, () => state);
}
