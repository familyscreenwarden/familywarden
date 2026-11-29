/**
 * A stand-in for Apex's Windows desktop helper, for end-to-end testing here (there is no real Windows helper in
 * this environment). It joins the relay's HOST socket with a session token exactly as the real helper would
 * (windows/REMOTE.md), speaks the same wire protocol, and streams a simple moving test pattern the reused viewer
 * can decode:
 *
 *   - sends the `hello` JSON the viewer waits for;
 *   - on the viewer's `opt`, starts sending binary frames: protocol-2 tile updates (a solid-fill background plus a
 *     small JPEG tile that slides across), the same tile format Apex's viewer draws;
 *   - counts input it receives and echoes a `notice` back so a test can see input reached the host.
 *
 * Real helpers also do H.264 and file/clipboard transfer; this stub only needs to prove the relay + viewer path.
 */
import { WebSocket } from 'ws';

// A valid 64x64 JPEG (a green/periwinkle checker), generated once with Pillow.
const JPEG_B64 =
  '/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAYEBQYFBAYGBQYHBwYIChAKCgkJChQODwwQFxQYGBcUFhYaHSUfGhsjHBYWICwgIyYnKSopGR8tMC0oMCUoKSj/2wBDAQcHBwoIChMKChMoGhYaKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCgoKCj/wAARCABAAEADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDp681or0qva/5Ff97m+W339z4v/kT/AN/n+Vrff3CvNaK9Ko/5Ff8Ae5vlt9/cP+RP/f5/la339wrzWivSqP8AkV/3ub5bff3D/kT/AN/n+Vrff3CvNaK9Ko/5Ff8Ae5vlt9/cP+RP/f5/la339wrzWivSqP8AkV/3ub5bff3D/kT/AN/n+Vrff3CvNaK9Ko/5Ff8Ae5vlt9/cP+RP/f5/la339wrzWivSqP8AkV/3ub5bff3D/kT/AN/n+Vrff3CvNaK9Ko/5Ff8Ae5vlt9/cP+RP/f5/la339wrzWivSqP8AkV/3ub5bff3D/kT/AN/n+Vrff3CvNaK9Ko/5Ff8Ae5vlt9/cP+RP/f5/la339wrzWivSqP8AkV/3ub5bff3D/kT/AN/n+Vrff3CvNaK9Ko/5Ff8Ae5vlt9/cP+RP/f5/la339wrzWivSqP8AkV/3ub5bff3D/kT/AN/n+Vrff3CvNaK9Ko/5Ff8Ae5vlt9/cP+RP/f5/la339wrzWivSqP8AkV/3ub5bff3D/kT/AN/n+Vrff3CvNaK9Ko/5Ff8Ae5vlt9/cP+RP/f5/la339z//2Q==';
const JPEG = Buffer.from(JPEG_B64, 'base64');
const TILE = 64;

export function startStubHelper(url, { width = 640, height = 400, fps = 10 } = {}) {
  const ws = new WebSocket(url, { perMessageDeflate: false });
  const state = { inputs: 0, frames: 0, started: false, timer: null, pos: 0 };

  function sendSize() {
    ws.send(JSON.stringify({ t: 'size', w: width, h: height, scale: 1 }));
  }

  function frame() {
    // Protocol 2: 0x02 | u16 n | tiles. Tile kinds: 1 = solid fill (r,g,b), 0 = JPEG.
    state.pos = (state.pos + 16) % (width - TILE);
    const header = Buffer.alloc(3);
    header.writeUInt8(2, 0);
    header.writeUInt16BE(2, 1); // two tiles
    // Background fill over the whole canvas (dark navy, the dashboard window colour).
    const bg = Buffer.alloc(1 + 8 + 3);
    bg.writeUInt8(1, 0);
    bg.writeUInt16BE(0, 1); bg.writeUInt16BE(0, 3); bg.writeUInt16BE(width, 5); bg.writeUInt16BE(height, 7);
    bg.writeUInt8(4, 9); bg.writeUInt8(6, 10); bg.writeUInt8(15, 11);
    // The moving JPEG tile.
    const head = Buffer.alloc(1 + 8 + 4);
    head.writeUInt8(0, 0);
    head.writeUInt16BE(state.pos, 1); head.writeUInt16BE(Math.floor(height / 2 - TILE / 2), 3);
    head.writeUInt16BE(TILE, 5); head.writeUInt16BE(TILE, 7);
    head.writeUInt32BE(JPEG.length, 9);
    ws.send(Buffer.concat([header, bg, head, JPEG]), { binary: true });
    state.frames++;
  }

  ws.on('open', () => {
    ws.send(JSON.stringify({ t: 'hello', os: 'windows', displays: [{ name: 'Display 1', w: width, h: height, primary: true }], display: 0, files: false, video: '' }));
  });

  ws.on('message', (data, isBinary) => {
    if (isBinary) return;
    let m;
    try { m = JSON.parse(data.toString('utf8')); } catch { return; }
    if (m.t === 'opt') {
      if (!state.started) {
        state.started = true;
        sendSize();
        state.timer = setInterval(frame, Math.max(1, Math.round(1000 / fps)));
      }
      return;
    }
    if (m.t === 'ack' || m.t === 'vack' || m.t === 'key' || m.t === 'refresh' || m.t === 'display') return;
    // Any other message is input (mouse, keyboard, …): count it and let a test see it arrived.
    state.inputs++;
    try { ws.send(JSON.stringify({ t: 'notice', text: `input:${m.t}` })); } catch { /* closed */ }
  });

  const close = () => { if (state.timer) clearInterval(state.timer); try { ws.close(); } catch { /* ignore */ } };
  ws.on('close', () => { if (state.timer) clearInterval(state.timer); });

  return { ws, state, close, ready: new Promise((resolve, reject) => { ws.on('open', resolve); ws.on('error', reject); }) };
}

// CLI: node stub-helper.mjs "ws://host/api/remote/host?session=..&token=.."
if (import.meta.url === `file://${process.argv[1]}`) {
  const url = process.argv[2];
  if (!url) { console.error('usage: stub-helper.mjs <host-ws-url>'); process.exit(1); }
  const h = startStubHelper(url);
  h.ws.on('close', () => process.exit(0));
  h.ws.on('error', (e) => { console.error('stub error:', e.message); process.exit(1); });
  process.on('SIGINT', () => h.close());
}
