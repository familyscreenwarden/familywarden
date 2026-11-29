// Remote-desktop stream decoding, ported from Apex RMM's web/src/pages/RemoteVideo.ts so the viewer stays
// protocol-compatible with the helper the Windows agent bundles. Only the storage key is reskinned (apex -> fsw);
// the decode logic (WebCodecs H.264 and the ack handshake) is kept intact.
//
// Video message: 0x03 | u8 flags (1 = keyframe) | u32 seq | H.264 Annex B access unit

export type StreamSettings = {
  mode: 'auto' | 'images'; // auto = video when this browser and the device can do it
  fps: number; // 15 / 30 / 60 / 120
  bw: number; // kbit/s limit, 0 = automatic
  scale: number; // 1, 0.75, 0.5
};

export const DEFAULT_SETTINGS: StreamSettings = { mode: 'auto', fps: 30, bw: 0, scale: 1 };

export function loadSettings(): StreamSettings {
  try {
    const s = JSON.parse(localStorage.getItem('fsw-rd-stream') || '{}');
    return { ...DEFAULT_SETTINGS, ...s };
  } catch {
    return { ...DEFAULT_SETTINGS };
  }
}

export function saveSettings(s: StreamSettings) {
  try { localStorage.setItem('fsw-rd-stream', JSON.stringify(s)); } catch { /* ignore */ }
}

/** The "opt" message for the helper. vc = this viewer can decode H.264. Direct/clipboard are off (relay only). */
export function optMessage(s: StreamSettings, vc: boolean) {
  const q = s.bw === 0 ? 65 : s.bw < 3000 ? 40 : s.bw < 10000 ? 60 : 80; // JPEG quality for image mode
  return { t: 'opt', q, s: s.scale, fps: s.fps, v: 2, vc, bw: s.bw, mode: s.mode, clip: false };
}

let support: Promise<boolean> | null = null;
/** Whether this browser can decode H.264 with WebCodecs. */
export function h264Supported(): Promise<boolean> {
  if (!support) {
    support = (async () => {
      const VD = (window as unknown as { VideoDecoder?: unknown }).VideoDecoder as
        | { isConfigSupported(c: unknown): Promise<{ supported?: boolean }> }
        | undefined;
      if (!VD) return false;
      try {
        const r = await VD.isConfigSupported({ codec: 'avc1.42E033', optimizeForLatency: true });
        return !!r.supported;
      } catch {
        return false;
      }
    })();
  }
  return support;
}

// codecString reads profile/constraints/level from the first SPS in an Annex B buffer.
function codecString(b: Uint8Array): string | null {
  for (let i = 0; i + 4 < b.length; i++) {
    if (b[i] === 0 && b[i + 1] === 0 && b[i + 2] === 1 && (b[i + 3]! & 0x1f) === 7 && i + 6 < b.length) {
      const h = (x: number) => x.toString(16).padStart(2, '0');
      return 'avc1.' + h(b[i + 4]!) + h(b[i + 5]!) + h(b[i + 6]!);
    }
  }
  return null;
}

type Decoder = { state: string; configure(c: unknown): void; decode(c: unknown): void; close(): void; decodeQueueSize: number };

export class VideoSink {
  private dec: Decoder | null = null;
  private configured = '';
  private waitingKey = true;
  frames = 0; // frames painted (reset by the caller for fps)
  constructor(
    private canvas: () => HTMLCanvasElement | null,
    private onPainted: (seq: number) => void,
    private requestKey: () => void,
  ) {}

  /** A new stream (size change or switch to video): wait for the next keyframe. */
  reset() {
    this.waitingKey = true;
    try { this.dec?.close(); } catch { /* ignore */ }
    this.dec = null;
    this.configured = '';
  }

  private ensure(codec: string) {
    if (this.dec && this.dec.state === 'configured' && this.configured === codec) return;
    try { this.dec?.close(); } catch { /* ignore */ }
    const VD = (window as unknown as { VideoDecoder: new (o: unknown) => Decoder }).VideoDecoder;
    this.dec = new VD({
      output: (frame: { timestamp: number; close(): void }) => {
        const c = this.canvas();
        const ctx = c?.getContext('2d');
        if (ctx && c) ctx.drawImage(frame as unknown as CanvasImageSource, 0, 0, c.width, c.height);
        const seq = Math.round(frame.timestamp / 1000);
        frame.close();
        this.frames++;
        this.onPainted(seq);
      },
      error: () => {
        // Corrupt or unsupported data: start over from a keyframe.
        this.reset();
        this.requestKey();
      },
    });
    this.dec!.configure({ codec, optimizeForLatency: true, hardwareAcceleration: 'no-preference' });
    this.configured = codec;
  }

  push(buf: ArrayBuffer) {
    const v = new DataView(buf);
    const key = (v.getUint8(1) & 1) === 1;
    const seq = v.getUint32(2);
    const data = new Uint8Array(buf, 6);
    if (this.waitingKey) {
      if (!key) {
        this.onPainted(seq); // keep the helper's flow control moving
        return;
      }
      this.waitingKey = false;
    }
    if (key) {
      const codec = codecString(data);
      if (codec) this.ensure(codec);
    }
    if (!this.dec || this.dec.state !== 'configured') return;
    if (this.dec.decodeQueueSize > 30) { // hopelessly behind: resync
      this.reset();
      this.requestKey();
      return;
    }
    const Chunk = (window as unknown as { EncodedVideoChunk: new (o: unknown) => unknown }).EncodedVideoChunk;
    this.dec.decode(new Chunk({ type: key ? 'key' : 'delta', timestamp: seq * 1000, data }));
  }

  close() {
    try { this.dec?.close(); } catch { /* ignore */ }
    this.dec = null;
  }
}

/**
 * Draw a JPEG-tile frame onto the canvas. Ported from Apex's drawFrame.
 *   Protocol 1: 0x01 | u16 n | n * (u16 x,y,w,h | u32 len | jpeg)
 *   Protocol 2: 0x02 | u16 n | n * (u8 kind | u16 x,y,w,h | kind 0: u32 len | jpeg; kind 1: r,g,b;
 *               kind 2: u16 srcX,srcY — copy from the screen as it was before this message, i.e. scrolling)
 */
export async function drawTileFrame(canvas: HTMLCanvasElement | null, buf: ArrayBuffer): Promise<void> {
  const v = new DataView(buf);
  const ver = v.getUint8(0);
  if (ver !== 1 && ver !== 2) return;
  const n = v.getUint16(1);
  let off = 3;
  const tiles: { x: number; y: number; blob: Blob }[] = [];
  const fills: { x: number; y: number; w: number; h: number; c: string }[] = [];
  const copies: { x: number; y: number; w: number; h: number; sx: number; sy: number }[] = [];
  for (let i = 0; i < n; i++) {
    const kind = ver === 2 ? v.getUint8(off++) : 0;
    const x = v.getUint16(off), y = v.getUint16(off + 2), w = v.getUint16(off + 4), h = v.getUint16(off + 6);
    off += 8;
    if (kind === 1) {
      fills.push({ x, y, w, h, c: `rgb(${v.getUint8(off)},${v.getUint8(off + 1)},${v.getUint8(off + 2)})` });
      off += 3;
      continue;
    }
    if (kind === 2) {
      copies.push({ x, y, w, h, sx: v.getUint16(off), sy: v.getUint16(off + 2) });
      off += 4;
      continue;
    }
    const len = v.getUint32(off);
    off += 4;
    tiles.push({ x, y, blob: new Blob([new Uint8Array(buf, off, len)], { type: 'image/jpeg' }) });
    off += len;
  }
  const c = canvas;
  const before = copies.length && c ? await createImageBitmap(c) : null;
  const bitmaps = await Promise.all(tiles.map((t) => createImageBitmap(t.blob)));
  const ctx = c?.getContext('2d');
  if (!ctx) return;
  if (before) {
    for (const k of copies) ctx.drawImage(before, k.sx, k.sy, k.w, k.h, k.x, k.y, k.w, k.h);
    before.close();
  }
  for (const f of fills) {
    ctx.fillStyle = f.c;
    ctx.fillRect(f.x, f.y, f.w, f.h);
  }
  bitmaps.forEach((b, i) => {
    ctx.drawImage(b, tiles[i]!.x, tiles[i]!.y);
    b.close();
  });
}
