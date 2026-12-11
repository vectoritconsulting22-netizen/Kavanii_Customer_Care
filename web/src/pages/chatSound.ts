import { useCallback, useEffect, useRef, useState } from 'react';
import type { ChatQueueRow } from './chatsApi';

const KEY = 'kbo.chatSound';

/** Whether the new-message sound is on (the default), remembered in this browser. */
export function useChatSound(): [boolean, (on: boolean) => void] {
  const [on, setOn] = useState(() => {
    try {
      return localStorage.getItem(KEY) !== 'off';
    } catch {
      return true;
    }
  });
  const set = useCallback((value: boolean) => {
    setOn(value);
    try {
      localStorage.setItem(KEY, value ? 'on' : 'off');
    } catch {
      // Private browsing: the choice lasts until the page is closed.
    }
    if (value) chime();
  }, []);
  return [on, set];
}

let audio: AudioContext | null = null;

/** A short, soft two-note chime, made in the browser (no sound file to load). */
export function chime() {
  try {
    const Ctx = window.AudioContext ?? (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
    if (!Ctx) return;
    audio ??= new Ctx();
    if (audio.state === 'suspended') void audio.resume();
    const start = audio.currentTime;
    [880, 1318.5].forEach((freq, i) => {
      const at = start + i * 0.13;
      const osc = audio!.createOscillator();
      const gain = audio!.createGain();
      osc.type = 'sine';
      osc.frequency.value = freq;
      gain.gain.setValueAtTime(0.0001, at);
      gain.gain.exponentialRampToValueAtTime(0.18, at + 0.02);
      gain.gain.exponentialRampToValueAtTime(0.0001, at + 0.35);
      osc.connect(gain).connect(audio!.destination);
      osc.start(at);
      osc.stop(at + 0.4);
    });
  } catch {
    // No sound available: the list and tab title still show new messages.
  }
}

/**
 * Chimes when something needs this person: a chat starts waiting for a person, or a customer writes in a chat that's
 * theirs or waiting. Not for their own replies, chats the assistant is handling, or what was there when the page opened.
 */
export function useNewMessageChime(items: ChatQueueRow[] | null, myId: string, on: boolean) {
  const seen = useRef<Map<string, { last: number; waiting: boolean }> | null>(null);
  useEffect(() => {
    if (!items) return;
    const before = seen.current;
    let ring = false;
    const next = new Map<string, { last: number; waiting: boolean }>();
    for (const c of items) {
      const last = c.lastMessageId ?? 0;
      const waiting = c.state === 'waiting' && c.handler === 'person';
      next.set(c.id, { last, waiting });
      if (!before) continue;
      const was = before.get(c.id);
      // A chat that's just started waiting for a person (new, or handed over by the assistant).
      if (waiting && !was?.waiting) ring = true;
      // The customer wrote in a chat that's waiting or theirs.
      else if ((waiting || (c.state === 'active' && c.agentId === myId)) && was && last > was.last && c.lastFromCustomer)
        ring = true;
    }
    seen.current = next;
    if (ring && on) chime();
  }, [items, myId, on]);
}
