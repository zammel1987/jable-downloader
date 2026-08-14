const test = require('node:test');
const assert = require('node:assert/strict');

const {
  MESSAGE_TYPE,
  createDownloadStatus,
  createDownloadRequest,
  isRequestId,
  isTrustedPageUrl,
  parseDownloadStatus,
  validateDownloadDirectory,
  validateMediaPayload,
} = require('../jable-chrome-extensions/shared/core.js');

test('accepts only canonical UUID or 32-hex request ids', () => {
  assert.equal(isRequestId('00000000-0000-4000-8000-000000000001'), true);
  assert.equal(isRequestId('0123456789abcdef0123456789abcdef'), true);
  for (const value of [
    '----------------',
    '000000000000-4000-8000-000000000001',
    '00000000-0000-4000-8000-000000000001-',
    '0123456789abcdef',
  ]) {
    assert.equal(isRequestId(value), false, value);
  }
});

test('only accepts HTTPS Jable video pages', () => {
  assert.equal(isTrustedPageUrl('https://jable.tv/videos/demo/'), true);
  assert.equal(isTrustedPageUrl('https://jable.tv/videos/demo?from=test'), true);
  assert.equal(isTrustedPageUrl('http://jable.tv/videos/demo/'), false);
  assert.equal(isTrustedPageUrl('https://evil.jable.tv/videos/demo/'), false);
  assert.equal(isTrustedPageUrl('https://jable.tv/categories/demo/'), false);
});

test('accepts a bounded HTTPS media URL and normalizes the title', () => {
  const result = validateMediaPayload({
    url: ' https://cdn.example/video/master.m3u8?token=abc ',
    title: '  Demo\n  Video  ',
  });

  assert.deepEqual(result, {
    ok: true,
    value: {
      url: 'https://cdn.example/video/master.m3u8?token=abc',
      title: 'Demo Video',
    },
  });
});

test('rejects unsafe or malformed media URLs', () => {
  for (const url of [
    'http://cdn.example/video.m3u8',
    'https://cdn.example:8443/video.m3u8',
    'file:///C:/secret.m3u8',
    'https://user:password@cdn.example/video.m3u8',
    'https://cdn.example/video.m3u8#client-only-fragment',
    'not a url',
    '',
  ]) {
    assert.equal(validateMediaPayload({ url, title: 'Demo' }).ok, false, url);
  }
});

test('treats markup in a title as plain text data', () => {
  const result = validateMediaPayload({
    url: 'https://cdn.example/video.m3u8',
    title: '<img src=x onerror=alert(1)>',
  });

  assert.equal(result.ok, true);
  assert.equal(result.value.title, '<img src=x onerror=alert(1)>');
});

test('accepts a non-root absolute Windows download directory', () => {
  assert.deepEqual(validateDownloadDirectory(' D:/Downloads/Jable/ '), {
    ok: true,
    value: 'D:\\Downloads\\Jable',
  });
});

test('rejects command fragments, roots, relative paths, and UNC paths', () => {
  for (const directory of [
    'D:\\',
    '..\\Downloads',
    '\\\\server\\share',
    'D:\\Downloads" --save-name hacked',
    'D:\\Downloads\\..\\Windows',
    'D:\\Downloads\n--other-option',
    '',
  ]) {
    assert.equal(validateDownloadDirectory(directory).ok, false, directory);
  }
});

test('download request contains media only and never exposes a local path', () => {
  const request = createDownloadRequest({
    url: 'https://cdn.example/video.m3u8',
    title: 'Demo',
  });

  assert.deepEqual(request, {
    version: 1,
    type: MESSAGE_TYPE.DOWNLOAD_REQUEST,
    payload: {
      url: 'https://cdn.example/video.m3u8',
      title: 'Demo',
    },
  });
  assert.equal(JSON.stringify(request).includes('workDir'), false);
});

test('download status contract contains only bounded terminal state fields', () => {
  const requestId = '00000000-0000-4000-8000-000000000001';
  const status = createDownloadStatus({
    requestId,
    state: 'failed',
    code: 'DOWNLOAD_FAILED',
    mediaUrl: 'https://cdn.example/video.m3u8?token=secret',
    message: 'raw downloader output',
  });

  assert.deepEqual(status, {
    version: 1,
    type: MESSAGE_TYPE.DOWNLOAD_STATUS,
    payload: {
      requestId,
      state: 'failed',
      code: 'DOWNLOAD_FAILED',
    },
  });
  assert.deepEqual(parseDownloadStatus(status), {
    ok: true,
    value: {
      requestId,
      state: 'failed',
      code: 'DOWNLOAD_FAILED',
    },
  });
  assert.equal(JSON.stringify(status).includes('token=secret'), false);
  assert.equal(JSON.stringify(status).includes('raw downloader output'), false);
});

test('download status contract accepts only bounded progress fields', () => {
  const requestId = '00000000-0000-4000-8000-000000000001';
  const status = createDownloadStatus({
    requestId,
    state: 'progress',
    code: 'DOWNLOADING',
    percent: 42,
    message: 'raw downloader output with a secret URL',
  });

  assert.deepEqual(status, {
    version: 1,
    type: MESSAGE_TYPE.DOWNLOAD_STATUS,
    payload: {
      requestId,
      state: 'progress',
      code: 'DOWNLOADING',
      percent: 42,
    },
  });
  assert.deepEqual(parseDownloadStatus(status), {
    ok: true,
    value: {
      requestId,
      state: 'progress',
      code: 'DOWNLOADING',
      percent: 42,
    },
  });
  assert.doesNotMatch(JSON.stringify(status), /secret URL/u);
});

test('download status contract rejects invalid progress phases and percentages', () => {
  const requestId = '00000000-0000-4000-8000-000000000001';

  for (const payload of [
    { requestId, state: 'progress', code: 'UNKNOWN', percent: 42 },
    { requestId, state: 'progress', code: 'DOWNLOADING', percent: -1 },
    { requestId, state: 'progress', code: 'DOWNLOADING', percent: 100 },
    { requestId, state: 'progress', code: 'DOWNLOADING', percent: 1.5 },
    { requestId, state: 'progress', code: 'DOWNLOADING', percent: '42' },
  ]) {
    assert.equal(parseDownloadStatus({
      version: 1,
      type: MESSAGE_TYPE.DOWNLOAD_STATUS,
      payload,
    }).ok, false);
  }
});

test('download status contract rejects inconsistent or unknown terminal states', () => {
  const requestId = '00000000-0000-4000-8000-000000000001';

  for (const status of [
    { version: 1, type: 'DOWNLOAD_STATUS', payload: { requestId, state: 'completed', code: 'DOWNLOAD_FAILED' } },
    { version: 1, type: 'DOWNLOAD_STATUS', payload: { requestId, state: 'failed', code: 'COMPLETED' } },
    { version: 1, type: 'DOWNLOAD_STATUS', payload: { requestId, state: 'failed', code: 'RAW_NATIVE_ERROR' } },
  ]) {
    assert.equal(parseDownloadStatus(status).ok, false);
  }
});
