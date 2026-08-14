const test = require('node:test');
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');

const extensionRoot = path.join(__dirname, '..', 'jable-chrome-extensions');

test('uses Manifest V3 with a service worker and least-privilege permissions', () => {
  const manifest = JSON.parse(
    fs.readFileSync(path.join(extensionRoot, 'manifest.json'), 'utf8'),
  );

  assert.equal(manifest.manifest_version, 3);
  assert.ok(Number(manifest.minimum_chrome_version) >= 111);
  assert.equal(manifest.background.service_worker, 'service-worker.js');
  assert.deepEqual([...manifest.permissions].sort(), ['nativeMessaging', 'storage']);
  assert.equal('web_accessible_resources' in manifest, false);
});

test('pins the unpacked extension to the installer-owned stable id', () => {
  const manifest = JSON.parse(fs.readFileSync(path.join(extensionRoot, 'manifest.json'), 'utf8'));
  assert.match(manifest.key, /^[A-Za-z0-9+/]+={0,2}$/u);
  assert.equal(manifest.homepage_url, 'https://github.com/zammel1987/jable-downloader');

  const digest = crypto.createHash('sha256')
    .update(Buffer.from(manifest.key, 'base64'))
    .digest()
    .subarray(0, 16);
  const extensionId = [...digest]
    .flatMap((byte) => [byte >> 4, byte & 0x0f])
    .map((value) => String.fromCharCode('a'.charCodeAt(0) + value))
    .join('');

  assert.equal(extensionId, 'pgbkhcpamgfoenkeofgnalckfedildgk');
});

test('separates the page bridge from the isolated extension content script', () => {
  const manifest = JSON.parse(
    fs.readFileSync(path.join(extensionRoot, 'manifest.json'), 'utf8'),
  );
  const main = manifest.content_scripts.find((entry) => entry.world === 'MAIN');
  const isolated = manifest.content_scripts.find((entry) => entry.world === 'ISOLATED');

  assert.deepEqual(main.js, ['page-bridge.js']);
  assert.equal(main.run_at, 'document_start');
  assert.deepEqual(isolated.js, ['shared/core.js', 'content.js']);
  assert.equal(isolated.run_at, 'document_idle');
});

test('extension package contains no legacy URL protocol or unsafe HTML sinks', () => {
  const files = fs.readdirSync(extensionRoot)
    .filter((name) => /\.(?:js|json|html)$/.test(name));
  const sharedFiles = fs.existsSync(path.join(extensionRoot, 'shared'))
    ? fs.readdirSync(path.join(extensionRoot, 'shared')).map((name) => `shared/${name}`)
    : [];

  for (const relativePath of [...files, ...sharedFiles]) {
    const source = fs.readFileSync(path.join(extensionRoot, relativePath), 'utf8');
    assert.doesNotMatch(source, /m3u8dl:\/\//i, relativePath);
    assert.doesNotMatch(source, /\.innerHTML\s*=/, relativePath);
    assert.doesNotMatch(source, /href\s*=\s*["']javascript:/i, relativePath);
  }
});
