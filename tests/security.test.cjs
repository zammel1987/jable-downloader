const test = require('node:test');
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');

const extensionRoot = path.join(__dirname, '..', 'jable-chrome-extensions');

function walk(directory) {
  return fs.readdirSync(directory, { withFileTypes: true }).flatMap((entry) => {
    if (entry.isSymbolicLink()) {
      return [];
    }
    if (entry.isDirectory() && entry.name === '.git') {
      return [];
    }
    const absolute = path.join(directory, entry.name);
    return entry.isDirectory() ? walk(absolute) : [absolute];
  });
}

test('all files referenced by the manifest exist', () => {
  const manifest = JSON.parse(fs.readFileSync(path.join(extensionRoot, 'manifest.json'), 'utf8'));
  const referenced = new Set([
    manifest.background.service_worker,
    manifest.options_ui.page,
    ...Object.values(manifest.icons),
  ]);
  for (const script of manifest.content_scripts) {
    for (const file of [...(script.js || []), ...(script.css || [])]) referenced.add(file);
  }

  for (const relativePath of referenced) {
    assert.equal(fs.existsSync(path.join(extensionRoot, relativePath)), true, relativePath);
  }
});

test('extension sources avoid legacy protocols, wildcard bridges, and dynamic scripts', () => {
  const sources = walk(extensionRoot)
    .filter((file) => /\.(?:js|json|html|css)$/.test(file))
    .map((file) => ({ file, source: fs.readFileSync(file, 'utf8') }));

  for (const { file, source } of sources) {
    assert.doesNotMatch(source, /m3u8dl:\/\//i, file);
    assert.doesNotMatch(source, /N_m3u8DL-CLI/i, file);
    assert.doesNotMatch(source, /\.innerHTML\s*=/, file);
    assert.doesNotMatch(source, /createElement\s*\(\s*['"]script/i, file);
    assert.doesNotMatch(source, /postMessage\s*\([\s\S]{0,250},\s*['"]\*['"]\s*\)/i, file);
    assert.doesNotMatch(source, /console\.(?:log|debug|info)\s*\(/i, file);
  }
});

test('page-visible scripts cannot read the download directory or extension storage', () => {
  for (const relativePath of ['page-bridge.js', 'content.js']) {
    const source = fs.readFileSync(path.join(extensionRoot, relativePath), 'utf8');
    assert.doesNotMatch(source, /workDir|downloadRoot/, relativePath);
    assert.doesNotMatch(source, /chrome\.storage/, relativePath);
  }
});

test('storage reads request explicit keys', () => {
  for (const relativePath of ['service-worker.js', 'options.js']) {
    const source = fs.readFileSync(path.join(extensionRoot, relativePath), 'utf8');
    assert.doesNotMatch(source, /storage\.local\.get\s*\(\s*(?:function|\))/, relativePath);
  }
});

test('known legacy downloader binaries are not distributed anywhere', () => {
  const projectRoot = path.join(__dirname, '..');
  const legacyHashes = new Set([
    'b9e50e69e722b427d8bcafd1ecaa355d3ae79d9dae6b5fd87095fdb01bef8195',
    'b8033a449be3b0b6235b2bbef0837adf79ea3545a78300f81ba21510d231494d',
  ]);

  for (const executable of walk(projectRoot).filter((file) => file.toLowerCase().endsWith('.exe'))) {
    const hash = crypto.createHash('sha256').update(fs.readFileSync(executable)).digest('hex');
    assert.equal(legacyHashes.has(hash), false, path.relative(projectRoot, executable));
  }
});
