const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const extensionRoot = path.join(__dirname, '..', 'jable-chrome-extensions');

function createEvent() {
  const listeners = [];
  return {
    addListener(listener) {
      listeners.push(listener);
    },
    emit(...args) {
      for (const listener of listeners) {
        listener(...args);
      }
    },
    listeners,
  };
}

function createHarness(options = {}) {
  const onMessage = createEvent();
  const onInstalled = createEvent();
  const onStartup = createEvent();
  const onClicked = createEvent();
  const storageCallbacks = [];
  const nativeRequests = [];
  const nativePorts = [];
  const tabMessages = [];
  let storageReads = 0;
  let nativeConnections = 0;
  let requestSequence = 0;

  function createNativePort() {
    const nativeMessages = createEvent();
    const nativeDisconnect = createEvent();
    const port = {
      onMessage: nativeMessages,
      onDisconnect: nativeDisconnect,
      postMessage(request) {
        nativeRequests.push(request);
        if (options.rejectProgressKind && request.kind === 'download-progress') {
          queueMicrotask(() => {
            nativeMessages.emit({
              protocolVersion: 1,
              requestId: request.requestId,
              kind: 'failed',
              ok: false,
              error: { code: 'INVALID_REQUEST', message: 'unsupported operation' },
            });
          });
          return;
        }
        if (options.autoAccept === false) {
          return;
        }
        queueMicrotask(() => {
          nativeMessages.emit({
            protocolVersion: 1,
            requestId: request.requestId,
            kind: 'accepted',
            ok: true,
          });
        });
      },
      disconnect() {},
    };
    nativePorts.push({ nativeDisconnect, nativeMessages });
    return port;
  }

  const chrome = {
    action: {
      onClicked,
    },
    tabs: {
      sendMessage(tabId, message, optionsOrCallback, maybeCallback) {
        const hasOptions = optionsOrCallback && typeof optionsOrCallback === 'object';
        const deliveryOptions = hasOptions ? optionsOrCallback : undefined;
        const callback = hasOptions ? maybeCallback : optionsOrCallback;

        tabMessages.push({ tabId, message, options: deliveryOptions });
        if (typeof callback === 'function') {
          queueMicrotask(callback);
        }
        return Promise.resolve();
      },
    },
    runtime: {
      id: 'test-extension-id',
      lastError: null,
      onInstalled,
      onMessage,
      onStartup,
      connectNative() {
        nativeConnections += 1;
        return createNativePort();
      },
      openOptionsPage() {},
    },
    storage: {
      local: {
        setAccessLevel() {
          return options.storagePolicy
            ? options.storagePolicy()
            : Promise.resolve();
        },
        get(_keys, callback) {
          storageReads += 1;
          if (options.delayStorage) {
            storageCallbacks.push(callback);
            return;
          }
          callback(Object.prototype.hasOwnProperty.call(options, 'storageItems')
            ? options.storageItems
            : { workDir: 'D:\\Downloads\\Jable' });
        },
      },
    },
  };

  const context = vm.createContext({
    URL,
    chrome,
    clearTimeout,
    console,
    crypto: {
      randomUUID() {
        requestSequence += 1;
        return `00000000-0000-4000-8000-${String(requestSequence).padStart(12, '0')}`;
      },
    },
    setTimeout,
  });

  context.importScripts = function importScripts(...relativePaths) {
    for (const relativePath of relativePaths) {
      const source = fs.readFileSync(path.join(extensionRoot, relativePath), 'utf8');
      vm.runInContext(source, context, { filename: relativePath });
    }
  };

  const workerSource = fs.readFileSync(path.join(extensionRoot, 'service-worker.js'), 'utf8');
  vm.runInContext(workerSource, context, { filename: 'service-worker.js' });

  function send(tabId = 1, documentId = `document-${tabId}`) {
    return new Promise((resolve) => {
      const keepChannelOpen = onMessage.listeners[0]({
        version: 1,
        type: 'DOWNLOAD_REQUEST',
        payload: {
          url: 'https://cdn.example/video.m3u8',
          title: 'Demo',
        },
      }, {
        documentId,
        frameId: 0,
        id: chrome.runtime.id,
        tab: {
          id: tabId,
          url: 'https://jable.tv/videos/demo/',
        },
      }, resolve);
      assert.equal(keepChannelOpen, true);
    });
  }

  return {
    get nativeConnections() {
      return nativeConnections;
    },
    get storageReads() {
      return storageReads;
    },
    nativeRequests,
    disconnectNative(index) {
      const port = index === undefined ? nativePorts.at(-1) : nativePorts[index];
      port.nativeDisconnect.emit();
    },
    emitNativeResponse(response, index) {
      const port = index === undefined ? nativePorts.at(-1) : nativePorts[index];
      port.nativeMessages.emit(response);
    },
    send,
    storageCallbacks,
    tabMessages,
  };
}

test('fails closed when trusted-context storage policy cannot be applied', async () => {
  const harness = createHarness({
    storagePolicy() {
      return Promise.reject(new Error('policy unavailable'));
    },
  });

  assert.deepEqual(JSON.parse(JSON.stringify(await harness.send())), {
    ok: false,
    code: 'STORAGE_UNAVAILABLE',
  });
  assert.equal(harness.storageReads, 0);
  assert.equal(harness.nativeConnections, 0);
});

test('uses the host default directory when a fresh extension has no saved settings', async () => {
  const harness = createHarness({ storageItems: {} });

  const accepted = await harness.send(41, 'document-default-directory');
  assert.equal(accepted.ok, true);
  assert.equal(harness.nativeRequests[0].downloadRoot, '@default');
});

test('forwards a completed native response to only the initiating tab without native details', async () => {
  const harness = createHarness();

  const accepted = await harness.send(17);
  const requestId = harness.nativeRequests[0].requestId;
  assert.deepEqual(JSON.parse(JSON.stringify(accepted)), {
    ok: true,
    code: 'ACCEPTED',
    requestId,
  });

  harness.emitNativeResponse({
    protocolVersion: 1,
    requestId,
    kind: 'completed',
    ok: true,
    taskId: 'SENSITIVE_NATIVE_TASK_ID',
    exitCode: 0,
    mediaUrl: 'SENSITIVE_MEDIA_URL',
  });
  await new Promise((resolve) => setImmediate(resolve));

  assert.deepEqual(JSON.parse(JSON.stringify(harness.tabMessages)), [{
    tabId: 17,
    message: {
      version: 1,
      type: 'DOWNLOAD_STATUS',
      payload: {
        requestId,
        state: 'completed',
        code: 'COMPLETED',
      },
    },
    options: { documentId: 'document-17' },
  }]);
  assert.doesNotMatch(JSON.stringify(harness.tabMessages), /SENSITIVE_/u);
});

test('allows two sequential downloads to start and complete', async () => {
  const harness = createHarness();

  const firstAccepted = await harness.send(18, 'document-first');
  const firstRequestId = harness.nativeRequests[0].requestId;
  assert.equal(firstAccepted.ok, true);

  harness.emitNativeResponse({
    protocolVersion: 1,
    requestId: firstRequestId,
    kind: 'completed',
    ok: true,
  });
  await new Promise((resolve) => setImmediate(resolve));

  const secondAccepted = await harness.send(18, 'document-second');
  const secondRequestId = harness.nativeRequests[1].requestId;
  assert.equal(secondAccepted.ok, true);
  assert.notEqual(secondRequestId, firstRequestId);

  harness.emitNativeResponse({
    protocolVersion: 1,
    requestId: secondRequestId,
    kind: 'completed',
    ok: true,
  });
  await new Promise((resolve) => setImmediate(resolve));

  assert.deepEqual(JSON.parse(JSON.stringify(
    harness.tabMessages.map(({ message }) => message.payload),
  )), [
    {
      requestId: firstRequestId,
      state: 'completed',
      code: 'COMPLETED',
    },
    {
      requestId: secondRequestId,
      state: 'completed',
      code: 'COMPLETED',
    },
  ]);
});

test('forwards bounded progress without releasing the initiating tab slot', async () => {
  const harness = createHarness();

  const accepted = await harness.send(19, 'document-progress');
  const requestId = harness.nativeRequests[0].requestId;
  assert.equal(accepted.ok, true);

  harness.emitNativeResponse({
    protocolVersion: 1,
    requestId,
    kind: 'progress',
    ok: true,
    phase: 'downloading',
    percent: 42,
    taskId: 'SENSITIVE_NATIVE_TASK_ID',
    message: 'SENSITIVE_NATIVE_OUTPUT',
  });
  await new Promise((resolve) => setImmediate(resolve));

  assert.deepEqual(JSON.parse(JSON.stringify(harness.tabMessages)), [{
    tabId: 19,
    message: {
      version: 1,
      type: 'DOWNLOAD_STATUS',
      payload: {
        requestId,
        state: 'progress',
        code: 'DOWNLOADING',
        percent: 42,
      },
    },
    options: { documentId: 'document-progress' },
  }]);
  assert.doesNotMatch(JSON.stringify(harness.tabMessages), /SENSITIVE_/u);
  assert.deepEqual(JSON.parse(JSON.stringify(await harness.send(19, 'document-duplicate'))), {
    ok: false,
    code: 'BUSY',
  });
});

test('falls back to terminal-only download when an old host rejects progress opt-in', async () => {
  const harness = createHarness({ rejectProgressKind: true });

  const accepted = await harness.send(21, 'document-fallback');
  const requestId = harness.nativeRequests[0].requestId;

  assert.deepEqual(JSON.parse(JSON.stringify(accepted)), {
    ok: true,
    code: 'ACCEPTED',
    requestId,
    progressAvailable: false,
  });
  assert.deepEqual(harness.nativeRequests.map((request) => request.kind), [
    'download-progress',
    'download',
  ]);
  assert.equal(harness.nativeConnections, 2);

  harness.disconnectNative(0);
  assert.deepEqual(JSON.parse(JSON.stringify(await harness.send(21, 'document-duplicate'))), {
    ok: false,
    code: 'BUSY',
  });

  harness.emitNativeResponse({
    protocolVersion: 1,
    requestId,
    kind: 'completed',
    ok: true,
  }, 1);
  await new Promise((resolve) => setImmediate(resolve));
  assert.equal(harness.tabMessages.at(-1).message.payload.state, 'completed');

  const nextAccepted = await harness.send(21, 'document-after-fallback');
  assert.equal(nextAccepted.ok, true);
});

test('rejects progress that arrives before native acceptance', async () => {
  const harness = createHarness({ autoAccept: false });
  const responsePromise = harness.send(22, 'document-early-progress');
  await new Promise((resolve) => setImmediate(resolve));
  const requestId = harness.nativeRequests[0].requestId;

  harness.emitNativeResponse({
    protocolVersion: 1,
    requestId,
    kind: 'progress',
    ok: true,
    phase: 'downloading',
    percent: 12,
  });

  assert.deepEqual(JSON.parse(JSON.stringify(await responsePromise)), {
    ok: false,
    code: 'DOWNLOAD_REJECTED',
  });
  assert.deepEqual(harness.tabMessages, []);
});

test('forwards a failed native response as a generic safe status without raw error details', async () => {
  const harness = createHarness();

  const accepted = await harness.send(23);
  const requestId = harness.nativeRequests[0].requestId;
  assert.deepEqual(JSON.parse(JSON.stringify(accepted)), {
    ok: true,
    code: 'ACCEPTED',
    requestId,
  });

  harness.emitNativeResponse({
    protocolVersion: 1,
    requestId,
    kind: 'failed',
    ok: false,
    taskId: 'SENSITIVE_NATIVE_TASK_ID',
    mediaUrl: 'SENSITIVE_MEDIA_URL',
    error: {
      code: 'SENSITIVE_NATIVE_ERROR_CODE',
      message: 'SENSITIVE_NATIVE_ERROR_MESSAGE',
    },
  });
  await new Promise((resolve) => setImmediate(resolve));

  assert.deepEqual(JSON.parse(JSON.stringify(harness.tabMessages)), [{
    tabId: 23,
    message: {
      version: 1,
      type: 'DOWNLOAD_STATUS',
      payload: {
        requestId,
        state: 'failed',
        code: 'DOWNLOAD_FAILED',
      },
    },
    options: { documentId: 'document-23' },
  }]);
  assert.doesNotMatch(JSON.stringify(harness.tabMessages), /SENSITIVE_/u);
});

test('reports native host disconnects after acceptance instead of failing silently', async () => {
  const harness = createHarness();

  const accepted = await harness.send(29);
  const requestId = harness.nativeRequests[0].requestId;
  assert.deepEqual(JSON.parse(JSON.stringify(accepted)), {
    ok: true,
    code: 'ACCEPTED',
    requestId,
  });

  harness.disconnectNative();
  await new Promise((resolve) => setImmediate(resolve));

  assert.deepEqual(JSON.parse(JSON.stringify(harness.tabMessages)), [{
    tabId: 29,
    message: {
      version: 1,
      type: 'DOWNLOAD_STATUS',
      payload: {
        requestId,
        state: 'failed',
        code: 'HOST_UNAVAILABLE',
      },
    },
    options: { documentId: 'document-29' },
  }]);
});

test('reserves all ten global download slots before asynchronous storage reads', async () => {
  const harness = createHarness({ delayStorage: true });

  const acceptedRequests = Array.from({ length: 10 }, (_value, index) => harness.send(index + 1));
  const rejectedRequest = harness.send(11);
  await new Promise((resolve) => setImmediate(resolve));

  assert.equal(harness.storageCallbacks.length, 10);
  assert.deepEqual(JSON.parse(JSON.stringify(await rejectedRequest)), {
    ok: false,
    code: 'BUSY',
  });

  for (const callback of harness.storageCallbacks) {
    callback({ workDir: 'D:\\Downloads\\Jable' });
  }
  const responses = await Promise.all(acceptedRequests);
  assert.equal(responses.every((response) => response.ok), true);
  assert.equal(harness.nativeConnections, 10);
  assert.equal(harness.nativeRequests.length, 10);
});

test('reuses a global download slot after one of ten tasks completes', async () => {
  const harness = createHarness();

  const responses = await Promise.all(
    Array.from({ length: 10 }, (_value, index) => harness.send(index + 1)),
  );
  assert.equal(responses.every((response) => response.ok), true);
  assert.deepEqual(JSON.parse(JSON.stringify(await harness.send(11))), {
    ok: false,
    code: 'BUSY',
  });

  harness.emitNativeResponse({
    protocolVersion: 1,
    requestId: harness.nativeRequests[0].requestId,
    kind: 'completed',
    ok: true,
  }, 0);
  await new Promise((resolve) => setImmediate(resolve));

  const replacement = await harness.send(11, 'document-replacement');
  assert.equal(replacement.ok, true);
  assert.equal(harness.nativeConnections, 11);
});

test('maps the native timeout code without forwarding raw native details', async () => {
  const harness = createHarness();

  const accepted = await harness.send(31, 'document-timeout');
  const requestId = harness.nativeRequests[0].requestId;
  assert.deepEqual(JSON.parse(JSON.stringify(accepted)), {
    ok: true,
    code: 'ACCEPTED',
    requestId,
  });

  harness.emitNativeResponse({
    protocolVersion: 1,
    requestId,
    kind: 'failed',
    ok: false,
    error: {
      code: 'DOWNLOAD_TIMEOUT',
      message: 'SENSITIVE_NATIVE_TIMEOUT_DETAIL',
    },
  });
  await new Promise((resolve) => setImmediate(resolve));

  assert.deepEqual(JSON.parse(JSON.stringify(harness.tabMessages)), [{
    tabId: 31,
    message: {
      version: 1,
      type: 'DOWNLOAD_STATUS',
      payload: {
        requestId,
        state: 'failed',
        code: 'DOWNLOAD_TIMEOUT',
      },
    },
    options: { documentId: 'document-timeout' },
  }]);
  assert.doesNotMatch(JSON.stringify(harness.tabMessages), /SENSITIVE_/u);
});

test('rejects a completed response that arrives before native acceptance', async () => {
  const harness = createHarness({ autoAccept: false });
  const responsePromise = harness.send(37, 'document-before-accept');
  await new Promise((resolve) => setImmediate(resolve));
  const requestId = harness.nativeRequests[0].requestId;

  harness.emitNativeResponse({
    protocolVersion: 1,
    requestId,
    kind: 'completed',
    ok: true,
  });

  assert.deepEqual(JSON.parse(JSON.stringify(await responsePromise)), {
    ok: false,
    code: 'DOWNLOAD_REJECTED',
  });
  assert.deepEqual(harness.tabMessages, []);
});

test('fails closed and releases the slot for invalid native response states', async () => {
  const invalidResponses = [
    { kind: 'unexpected', ok: true },
    { kind: 'accepted', ok: false },
    { kind: 'accepted', ok: true },
  ];

  for (const invalidResponse of invalidResponses) {
    const harness = createHarness();
    const accepted = await harness.send(41, 'document-invalid');
    const requestId = harness.nativeRequests[0].requestId;
    assert.deepEqual(JSON.parse(JSON.stringify(accepted)), {
      ok: true,
      code: 'ACCEPTED',
      requestId,
    });

    harness.emitNativeResponse({
      protocolVersion: 1,
      requestId,
      ...invalidResponse,
    });
    await new Promise((resolve) => setImmediate(resolve));

    assert.deepEqual(JSON.parse(JSON.stringify(harness.tabMessages)), [{
      tabId: 41,
      message: {
        version: 1,
        type: 'DOWNLOAD_STATUS',
        payload: {
          requestId,
          state: 'failed',
          code: 'DOWNLOAD_FAILED',
        },
      },
      options: { documentId: 'document-invalid' },
    }]);

    const secondAccepted = await harness.send(42, 'document-next');
    const secondRequestId = harness.nativeRequests[1].requestId;
    assert.deepEqual(JSON.parse(JSON.stringify(secondAccepted)), {
      ok: true,
      code: 'ACCEPTED',
      requestId: secondRequestId,
    });
  }
});
