const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const bridgeSource = fs.readFileSync(
  path.join(__dirname, '..', 'jable-chrome-extensions', 'page-bridge.js'),
  'utf8',
);

function createBridge(hlsUrl) {
  let messageHandler;
  const sent = [];
  const window = {
    hlsUrl,
    location: { origin: 'https://jable.tv' },
    addEventListener(type, handler) {
      if (type === 'message') messageHandler = handler;
    },
    postMessage(message, targetOrigin) {
      sent.push({ message, targetOrigin });
    },
  };
  vm.runInNewContext(bridgeSource, { window }, { filename: 'page-bridge.js' });
  return { messageHandler, sent, window };
}

function validRequest() {
  return {
    channel: 'jable-download-bridge',
    version: 1,
    type: 'READ_MEDIA_REQUEST',
    requestId: '12345678-1234-1234-1234-123456789abc',
  };
}

test('page bridge returns only the page media URL to the exact origin', () => {
  const bridge = createBridge('https://cdn.example/video.m3u8');
  bridge.messageHandler({
    source: bridge.window,
    origin: 'https://jable.tv',
    data: validRequest(),
  });

  assert.equal(bridge.sent.length, 1);
  assert.equal(bridge.sent[0].targetOrigin, 'https://jable.tv');
  assert.deepEqual(
    Object.keys(bridge.sent[0].message).sort(),
    ['channel', 'requestId', 'type', 'url', 'version'],
  );
  assert.equal(bridge.sent[0].message.url, 'https://cdn.example/video.m3u8');
});

test('page bridge ignores wrong origins and malformed request ids', () => {
  const bridge = createBridge('https://cdn.example/video.m3u8');
  bridge.messageHandler({
    source: bridge.window,
    origin: 'https://evil.example',
    data: validRequest(),
  });
  bridge.messageHandler({
    source: bridge.window,
    origin: 'https://jable.tv',
    data: { ...validRequest(), requestId: 'short' },
  });
  assert.equal(bridge.sent.length, 0);
});

test('page bridge reports a missing media value as null without accessing extension APIs', () => {
  const bridge = createBridge(undefined);
  bridge.messageHandler({
    source: bridge.window,
    origin: 'https://jable.tv',
    data: validRequest(),
  });
  assert.equal(bridge.sent[0].message.url, null);
});
