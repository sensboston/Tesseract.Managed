// Serves a published BrowserOcr wwwroot, opens it in headless Chrome, waits for the recognized text and compares it with
// the expected text file. Prints the sizes (raw and brotli) of the app and the timing shown by the page.
// Usage: node check.mjs <wwwroot> <expected.txt> [chrome-path] [image-in-wwwroot]
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import zlib from 'node:zlib';
import { chromium } from 'playwright-core';

const [root, expectedFile, chromePath, image] = process.argv.slice(2);
if (!root || !expectedFile) {
  console.error('Usage: node check.mjs <wwwroot> <expected.txt> [chrome-path]');
  process.exit(2);
}

const types = {
  '.html': 'text/html', '.js': 'text/javascript', '.mjs': 'text/javascript', '.json': 'application/json',
  '.wasm': 'application/wasm', '.png': 'image/png', '.css': 'text/css',
};

const server = http.createServer((req, res) => {
  const url = new URL(req.url, 'http://localhost');
  let file = path.join(root, decodeURIComponent(url.pathname));
  if (url.pathname.endsWith('/')) {
    file = path.join(file, 'index.html');
  }
  if (!file.startsWith(path.resolve(root)) || !fs.existsSync(file) || fs.statSync(file).isDirectory()) {
    res.writeHead(404);
    res.end();
    return;
  }
  res.writeHead(200, { 'Content-Type': types[path.extname(file)] ?? 'application/octet-stream' });
  fs.createReadStream(file).pipe(res);
});
await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
const port = server.address().port;

// Sizes: every file of the app, raw and brotli (the .br/.gz files the SDK writes are not counted twice).
let raw = 0;
let brotli = 0;
const walk = (dir) => {
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      walk(full);
    } else if (!full.endsWith('.br') && !full.endsWith('.gz')) {
      const data = fs.readFileSync(full);
      raw += data.length;
      brotli += zlib.brotliCompressSync(data).length;
    }
  }
};
walk(root);
const mb = (n) => (n / 1048576).toFixed(2) + ' MB';
console.log(`app size: raw ${mb(raw)}, brotli ${mb(brotli)}`);

const launch = chromePath ? { executablePath: chromePath } : { channel: 'chrome' };
const browser = await chromium.launch({ ...launch, headless: true, args: ['--no-sandbox'] });
let ok = false;
try {
  const page = await browser.newPage();
  page.on('console', (message) => console.log('[browser]', message.text()));
  page.on('response', (r) => { if (r.status() >= 400) console.log('[http]', r.status(), r.url()); });
  page.on('pageerror', (error) => console.log('[pageerror]', error.message));
  const started = Date.now();
  await page.goto(`http://127.0.0.1:${port}/` + (image ? `?image=${encodeURIComponent(image)}` : ''));
  const ticker = setInterval(async () => console.log('[wait]', Math.round((Date.now() - started) / 1000), 's', await page.textContent('#status').catch(() => '?')), 20000);
  await page.waitForFunction(() => ['done', 'error'].includes(document.querySelector('#status')?.textContent ?? ''), null, { timeout: Number(process.env.CHECK_TIMEOUT_MS ?? 600000) });
  clearInterval(ticker);
  const status = await page.textContent('#status');
  const text = await page.textContent('#out');
  const timing = await page.textContent('#timing');
  console.log(`status ${status}, ${timing}, page ready after ${Date.now() - started} ms`);
  const normalize = (s) => s.replace(/\r\n/g, '\n').trimEnd();
  const expected = fs.readFileSync(expectedFile, 'utf8');
  if (status !== 'done') {
    console.log(text);
  } else if (normalize(text) === normalize(expected)) {
    console.log(`TEXT EQUAL (${normalize(text).length} chars)`);
    ok = true;
  } else {
    console.log('TEXT DIFFERS');
    console.log('--- browser ---\n' + text + '\n--- expected ---\n' + expected);
  }
} finally {
  await browser.close();
  server.close();
}
process.exit(ok ? 0 : 1);
