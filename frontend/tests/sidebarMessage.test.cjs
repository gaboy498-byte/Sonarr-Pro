const assert = require('node:assert/strict');
const { execFileSync } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const test = require('node:test');

test('sidebar messages wrap long tokens and keep navigation visible', (context) => {
  const browser = [
    process.env.CHROME_BIN,
    'C:/Program Files/Google/Chrome/Application/chrome.exe',
    'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
    '/usr/bin/chromium',
    '/usr/bin/google-chrome',
    '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome'
  ].find((candidate) => candidate && fs.existsSync(candidate));
  if (!browser) {
    context.skip('Set CHROME_BIN to run the real-browser layout regression');
    return;
  }
  const css = fs.readFileSync(path.join(
    __dirname, '../src/Components/Page/Sidebar/Messages/Message.css'
  ), 'utf8');
  const directory = fs.mkdtempSync(path.join(os.tmpdir(), 'sonarr-message-layout-'));
  const html = path.join(directory, 'message.html');
  try {
    fs.writeFileSync(html, `<!DOCTYPE html>
      <style>
        ${css}
        * { box-sizing: border-box; }
        .sidebar { width: 180px; font-family: sans-serif; }
      </style>
      <aside class="sidebar">
        <nav>Series · Calendar · Activity · Settings</nav>
        <div class="message"><div class="iconContainer">!</div><div class="text"></div></div>
      </aside>
      <pre id="result"></pre>
      <script>
        const results = [];
        const sidebar = document.querySelector('.sidebar');
        const message = document.querySelector('.message');
        const text = document.querySelector('.text');
        const samples = [
          'Magnet metadata resolution timed out. See logs for details.',
          'Stages=' + 'x'.repeat(3000),
          ('Reason=Timeout; TrackerStats=Unavailable; Cleanup=Succeeded; ').repeat(40)
        ];
        for (const width of [180, 220, 320]) {
          sidebar.style.width = width + 'px';
          for (const sample of samples) {
            text.textContent = sample;
            const bounds = sidebar.getBoundingClientRect();
            const actual = text.getBoundingClientRect();
            results.push({
              fits: actual.right <= bounds.right && text.scrollWidth <= text.clientWidth,
              bounded: message.getBoundingClientRect().height <= 110,
              navVisible: document.querySelector('nav').getBoundingClientRect().height > 0
            });
          }
        }
        document.getElementById('result').textContent = JSON.stringify(results);
      </script>`);
    const output = execFileSync(browser, [
      '--headless=new', '--disable-gpu', '--disable-extensions', '--no-first-run',
      '--no-default-browser-check', '--no-proxy-server',
      `--user-data-dir=${path.join(directory, 'profile')}`,
      '--dump-dom', pathToFileURL(html).href
    ], { encoding: 'utf8', timeout: 30000, stdio: ['ignore', 'pipe', 'pipe'] });
    const match = output.match(/<pre id="result">(.+?)<\/pre>/);
    assert.ok(match, 'Browser did not render test results');
    const results = JSON.parse(match[1]);
    assert.equal(results.length, 9);
    for (const result of results) {
      assert.equal(result.fits, true, 'A long message overflows the sidebar');
      assert.equal(result.bounded, true, 'A long message obscures navigation');
      assert.equal(result.navVisible, true);
    }
  } finally {
    assert.equal(path.dirname(directory), os.tmpdir());
    assert.ok(path.basename(directory).startsWith('sonarr-message-layout-'));
    fs.rmSync(directory, { recursive: true, force: true, maxRetries: 3, retryDelay: 100 });
  }
});
