// Takes the documentation screenshots from the running app, using the Edge already installed.
//
//   node scripts/capture-screenshots.mjs            (the app must be running on :4200)
//
// Set BROWSER to another Chromium executable if Edge is not where expected.

import { spawn } from 'node:child_process';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const APP = process.env.APP_URL ?? 'http://localhost:4200';
const BROWSER = process.env.BROWSER ?? 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe';
const OUT = join(dirname(fileURLToPath(import.meta.url)), '..', 'website', 'static', 'img', 'screens');
const PORT = 9333;
const SIZE = { width: 1366, height: 768 };

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

/** Clicks the first element matching the selector whose text contains `text`. */
const click = (selector, text = '') => `(() => {
  const match = [...document.querySelectorAll('${selector}')].find((e) => e.textContent.includes('${text}'));
  if (!match) throw new Error('nothing matches ${selector} ${text}');
  match.click();
})()`;

const SHOTS = [
  { name: 'sign-in', path: '/sign-in', signedOut: true, load: 9000 },
  { name: 'chat', path: '/chat' },
  { name: 'knowledge', path: '/knowledge' },
  { name: 'workflows', path: '/workflows' },
  { name: 'workflow-runs', path: '/workflows', before: click('[role=tab]', 'Runs') },
  { name: 'approvals', path: '/approvals' },
  { name: 'capabilities', path: '/capabilities' },
  { name: 'capabilities-compare', path: '/capabilities', before: click('[role=tab]', 'Compare') },
  { name: 'capabilities-detail', path: '/capabilities', before: click('app-access-lanes button', 'Cancel order') },
  { name: 'usage', path: '/usage' },
  { name: 'how-it-works', path: '/capabilities', before: click('button[aria-label^="How"]'), wait: 3500 },
];

async function connect() {
  for (let attempt = 0; attempt < 40; attempt++) {
    await sleep(500);
    try {
      const targets = await (await fetch(`http://127.0.0.1:${PORT}/json`)).json();
      const page = targets.find((target) => target.type === 'page');
      if (page) return new WebSocket(page.webSocketDebuggerUrl);
    } catch {
      // The browser is still starting.
    }
  }
  throw new Error('The browser did not open its debugging port.');
}

const profile = mkdtempSync(join(tmpdir(), 'workbench-shots-'));
const browser = spawn(BROWSER, [
  '--headless=new',
  `--remote-debugging-port=${PORT}`,
  `--user-data-dir=${profile}`,
  `--window-size=${SIZE.width},${SIZE.height}`,
  '--hide-scrollbars',
  'about:blank',
]);

try {
  const socket = await connect();
  await new Promise((resolve) => (socket.onopen = resolve));

  let id = 0;
  const waiting = new Map();
  socket.onmessage = ({ data }) => {
    const message = JSON.parse(data);
    waiting.get(message.id)?.(message);
  };
  const send = (method, params = {}) =>
    new Promise((resolve, reject) => {
      waiting.set(++id, (m) => (m.error ? reject(new Error(m.error.message)) : resolve(m.result)));
      socket.send(JSON.stringify({ id, method, params }));
    });
  const run = async (expression) => {
    const result = await send('Runtime.evaluate', { expression, awaitPromise: true });
    if (result.exceptionDetails) throw new Error(result.exceptionDetails.exception.description);
  };
  const open = async (path, wait = 2500) => {
    await send('Page.navigate', { url: APP + path });
    await sleep(wait);
  };

  await send('Page.enable');
  await send('Emulation.setDeviceMetricsOverride', { ...SIZE, deviceScaleFactor: 1, mobile: false });
  await send('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-color-scheme', value: 'dark' }] });
  mkdirSync(OUT, { recursive: true });

  let signedIn = false;
  for (const shot of SHOTS) {
    if (!shot.signedOut && !signedIn) {
      await open('/sign-in');
      await run(click('button', 'Approves actions'));
      await sleep(2000);
      signedIn = true;
    }
    await open(shot.path, shot.load);
    if (shot.before) {
      await run(shot.before);
      await sleep(shot.wait ?? 1200);
    }
    const { data } = await send('Page.captureScreenshot', { format: 'png' });
    writeFileSync(join(OUT, `${shot.name}.png`), Buffer.from(data, 'base64'));
    console.log(`saved ${shot.name}.png`);
  }
  socket.close();
} finally {
  browser.kill();
  await sleep(1000);
  rmSync(profile, { recursive: true, force: true, maxRetries: 3 });
}
