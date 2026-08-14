const test = require('node:test');
const assert = require('node:assert/strict');

const {
  createNativeRequest,
  parseBridgeResponse,
  validateMediaPayload,
} = require('../jable-chrome-extensions/shared/core.js');

test('rejects local, single-label, IP-literal, and credentialed media hosts', () => {
  for (const url of [
    'https://localhost/video.m3u8',
    'https://intranet/video.m3u8',
    'https://127.0.0.1/video.m3u8',
    'https://[::1]/video.m3u8',
    'https://user:secret@cdn.example/video.m3u8',
  ]) {
    assert.equal(validateMediaPayload({ url, title: 'Demo' }).ok, false, url);
  }
});

test('creates a versioned native request with no command or executable fields', () => {
  const request = createNativeRequest({
    requestId: '12345678-1234-1234-1234-123456789abc',
    media: { url: 'https://cdn.example/video.m3u8', title: 'Demo' },
    pageUrl: 'https://jable.tv/videos/demo/',
    downloadDirectory: 'D:\\Downloads\\Jable',
  });

  assert.deepEqual(request, {
    protocolVersion: 1,
    requestId: '12345678-1234-1234-1234-123456789abc',
    kind: 'download',
    mediaUrl: 'https://cdn.example/video.m3u8',
    title: 'Demo',
    pageUrl: 'https://jable.tv/videos/demo/',
    downloadRoot: 'D:\\Downloads\\Jable',
  });
  assert.doesNotMatch(JSON.stringify(request), /(?:command|executable|args)/i);
});

test('opts into native progress without adding command-capability fields', () => {
  const request = createNativeRequest({
    requestId: '12345678-1234-1234-1234-123456789abc',
    media: { url: 'https://cdn.example/video.m3u8', title: 'Demo' },
    pageUrl: 'https://jable.tv/videos/demo/',
    downloadDirectory: 'D:\\Downloads\\Jable',
    progress: true,
  });

  assert.equal(request.kind, 'download-progress');
  assert.deepEqual(Object.keys(request).sort(), [
    'downloadRoot',
    'kind',
    'mediaUrl',
    'pageUrl',
    'protocolVersion',
    'requestId',
    'title',
  ]);
});

test('uses the native host default download root when no custom directory is configured', () => {
  const request = createNativeRequest({
    requestId: '12345678-1234-1234-1234-123456789abc',
    media: { url: 'https://cdn.example/video.m3u8', title: 'Demo' },
    pageUrl: 'https://jable.tv/videos/demo/',
    progress: true,
  });

  assert.equal(request.downloadRoot, '@default');
});

test('bridge response must match the request id and protocol', () => {
  const expected = '12345678-1234-1234-1234-123456789abc';
  assert.equal(parseBridgeResponse({
    channel: 'jable-download-bridge',
    version: 1,
    type: 'READ_MEDIA_RESPONSE',
    requestId: expected,
    url: 'https://cdn.example/video.m3u8',
  }, expected).ok, true);

  assert.equal(parseBridgeResponse({
    channel: 'jable-download-bridge',
    version: 1,
    type: 'READ_MEDIA_RESPONSE',
    requestId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
    url: 'https://cdn.example/video.m3u8',
  }, expected).ok, false);
});
