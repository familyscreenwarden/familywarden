import type { WebSocket } from 'ws';

export interface StubHelper {
  ws: WebSocket;
  state: { inputs: number; frames: number; started: boolean; pos: number };
  close(): void;
  ready: Promise<unknown>;
}

export function startStubHelper(url: string, opts?: { width?: number; height?: number; fps?: number }): StubHelper;
