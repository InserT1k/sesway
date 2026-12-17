import { colors,state } from './ui.js';
import { highlightOn } from './resources.js';

// Color only text the server has echoed on a conventional prompt. Never rewrite PTY bytes,
// intercept password input, or paint over ANSI output and full-screen applications.
export function highlight(tab) {
  const term = tab.term;
  let marker,frame;
  function draw() {
    marker?.dispose();
    marker = null;
    const buffer = term.buffer.active;
    if (!highlightOn() || buffer.type !== 'normal' || !tab.pane.isConnected) return;
    const line = buffer.getLine(buffer.baseY+buffer.cursorY);
    const raw = line?.translateToString(true);
    if (!raw || line.isWrapped || raw.length > 512 || /[^\x20-\x7e]/.test(raw)) return;
    const prompt = /^(?:[^$#>%]*[$#>%])\s+/.exec(raw);
    if (!prompt) return;
    let x = prompt[0].length;
    for (let i=x;i<raw.length;i++) if (!line.getCell(i)?.isFgDefault()) return;
    const palette = colors[state.darkTerminal ? 'dark' : state.theme];
    const accent = palette.accent;
    const command = raw.slice(x);
    let first = true;
    CodeMirror.runMode(command,tab.profile.powerShell ? 'powershell' : 'shell',(token,style) => {
      const shade = style?.includes('string') ? palette.ansi[3] : style === 'comment' ? palette['text.muted'] :
        first || style === 'builtin' || style === 'keyword' ? accent :
        style === 'variable-2' || token.startsWith('-') ? palette.ansi[4] : null;
      if (shade && token.trim()) {
        marker ??= term.registerMarker(0);
        term.registerDecoration({ marker,x,width:token.length,foregroundColor:shade });
      }
      if (token.trim()) first = false;
      x += token.length;
    });
  }
  const queue = () => { cancelAnimationFrame(frame); frame = requestAnimationFrame(draw); };
  const parsed = term.onWriteParsed(queue);
  window.addEventListener('highlightChanged',queue);
  tab.cleanHighlight = () => {
    cancelAnimationFrame(frame);
    parsed.dispose();
    marker?.dispose();
    window.removeEventListener('highlightChanged',queue);
  };
}
