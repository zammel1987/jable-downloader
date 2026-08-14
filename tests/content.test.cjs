const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const Core = require('../jable-chrome-extensions/shared/core.js');
const contentSource = fs.readFileSync(
  path.join(__dirname, '..', 'jable-chrome-extensions', 'content.js'),
  'utf8',
);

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
  };
}

class FakeElement {
  constructor(tagName) {
    this.tagName = tagName.toUpperCase();
    this.children = [];
    this.dataset = {};
    this.disabled = false;
    this.textContent = '';
  }

  addEventListener() {}

  append(...children) {
    this.children.push(...children);
  }

  setAttribute(name, value) {
    this[name] = value;
  }

  find(predicate) {
    if (predicate(this)) {
      return this;
    }
    for (const child of this.children) {
      if (child instanceof FakeElement) {
        const match = child.find(predicate);
        if (match) return match;
      }
    }
    return null;
  }

  querySelector(selector) {
    if (selector === '.jable-download-native__status') {
      return this.find((element) => element.className === 'jable-download-native__status');
    }
    if (selector === '[data-jable-download-action="download"]') {
      return this.find((element) => element.dataset.jableDownloadAction === 'download');
    }
    return null;
  }
}

function createContentHarness() {
  const runtimeMessages = createEvent();
  const heading = new FakeElement('h4');
  const documentElement = new FakeElement('html');

  const document = {
    documentElement,
    title: 'Demo',
    createElement(tagName) {
      return new FakeElement(tagName);
    },
    createTextNode(textContent) {
      return { textContent };
    },
    querySelector(selector) {
      if (selector === '.header-left h4') return heading;
      if (selector === 'meta[property="og:title"]') return null;
      if (selector === '[data-jable-download-extension="true"]') {
        return heading.find((element) => element.dataset.jableDownloadExtension === 'true');
      }
      if (selector === '.jable-download-native__status') {
        return heading.find((element) => element.className === 'jable-download-native__status');
      }
      if (selector === '[data-jable-download-action="download"]') {
        return heading.find((element) => element.dataset.jableDownloadAction === 'download');
      }
      return null;
    },
  };

  const window = {
    location: {
      href: 'https://jable.tv/videos/demo/',
      origin: 'https://jable.tv',
    },
    addEventListener() {},
    clearTimeout() {},
    postMessage() {},
    removeEventListener() {},
    setTimeout() {
      return 1;
    },
  };

  class FakeMutationObserver {
    disconnect() {}

    observe() {}
  }

  const chrome = {
    runtime: {
      lastError: null,
      onMessage: runtimeMessages,
      sendMessage() {},
    },
  };

  const context = vm.createContext({
    JableDownloadCore: Core,
    MutationObserver: FakeMutationObserver,
    Uint8Array,
    chrome,
    crypto: {
      randomUUID() {
        return '12345678-1234-4234-8234-123456789abc';
      },
    },
    document,
    window,
  });

  vm.runInContext(contentSource, context, { filename: 'content.js' });

  return {
    button: heading.find((element) => element.dataset.jableDownloadAction === 'download'),
    runtimeMessages,
    status: heading.find((element) => element.className === 'jable-download-native__status'),
  };
}

function terminalStatus(overrides) {
  return {
    version: 1,
    type: 'DOWNLOAD_STATUS',
    payload: {
      requestId: '12345678-1234-4234-8234-123456789abc',
      ...overrides,
    },
  };
}

test('a completed terminal status is ignored while no request is active', () => {
  const harness = createContentHarness();
  harness.status.textContent = '空闲';
  harness.status.dataset.state = 'idle';

  harness.runtimeMessages.emit(terminalStatus({
    state: 'completed',
    code: 'COMPLETED',
  }));

  assert.deepEqual({
    text: harness.status.textContent,
    state: harness.status.dataset.state,
    disabled: harness.button.disabled,
  }, {
    text: '空闲',
    state: 'idle',
    disabled: false,
  });
});

test('a failed terminal status is ignored while no request is active', () => {
  const harness = createContentHarness();
  harness.status.textContent = '空闲';
  harness.status.dataset.state = 'idle';

  harness.runtimeMessages.emit(terminalStatus({
    state: 'failed',
    code: 'DOWNLOAD_FAILED',
    message: 'raw failure detail containing a credential',
    mediaUrl: 'https://media.invalid/video.m3u8?token=do-not-render',
  }));

  assert.deepEqual({
    text: harness.status.textContent,
    state: harness.status.dataset.state,
    disabled: harness.button.disabled,
  }, {
    text: '空闲',
    state: 'idle',
    disabled: false,
  });
});

class InteractiveElement extends FakeElement {
  constructor(tagName) {
    super(tagName);
    this.listeners = new Map();
  }

  addEventListener(type, listener) {
    const listeners = this.listeners.get(type) || [];
    listeners.push(listener);
    this.listeners.set(type, listeners);
  }

  dispatchEvent(type, event) {
    for (const listener of this.listeners.get(type) || []) {
      listener(event);
    }
  }
}

function createInteractiveContentHarness() {
  const runtimeMessages = createEvent();
  const heading = new InteractiveElement('h4');
  const documentElement = new InteractiveElement('html');
  const bridgeMessages = [];
  const windowListeners = new Map();
  const runtimeRequests = [];
  const scheduledTimeouts = new Map();
  let mutationCallback = null;
  let mutationObserverActive = false;
  let timeoutSequence = 0;

  const document = {
    documentElement,
    title: 'Demo',
    createElement(tagName) {
      return new InteractiveElement(tagName);
    },
    createTextNode(textContent) {
      return { textContent };
    },
    querySelector(selector) {
      if (selector === '.header-left h4') return heading;
      if (selector === 'meta[property="og:title"]') return null;
      if (selector === '[data-jable-download-extension="true"]') {
        return heading.find((element) => element.dataset.jableDownloadExtension === 'true');
      }
      if (selector === '.jable-download-native__status') {
        return heading.find((element) => element.className === 'jable-download-native__status');
      }
      if (selector === '[data-jable-download-action="download"]') {
        return heading.find((element) => element.dataset.jableDownloadAction === 'download');
      }
      return null;
    },
  };

  const window = {
    location: {
      href: 'https://jable.tv/videos/demo/',
      origin: 'https://jable.tv',
    },
    addEventListener(type, listener) {
      const listeners = windowListeners.get(type) || [];
      listeners.push(listener);
      windowListeners.set(type, listeners);
    },
    clearTimeout(timeoutId) {
      scheduledTimeouts.delete(timeoutId);
    },
    postMessage(message, targetOrigin) {
      bridgeMessages.push({ message, targetOrigin });
    },
    removeEventListener(type, listener) {
      const listeners = windowListeners.get(type) || [];
      windowListeners.set(type, listeners.filter((candidate) => candidate !== listener));
    },
    setTimeout(callback) {
      timeoutSequence += 1;
      scheduledTimeouts.set(timeoutSequence, callback);
      return timeoutSequence;
    },
  };

  class FakeMutationObserver {
    constructor(callback) {
      mutationCallback = callback;
    }

    disconnect() {
      mutationObserverActive = false;
    }

    observe() {
      mutationObserverActive = true;
    }
  }

  const chrome = {
    runtime: {
      lastError: null,
      onMessage: runtimeMessages,
      sendMessage(message, callback) {
        runtimeRequests.push({ message, callback });
      },
    },
  };

  const context = vm.createContext({
    JableDownloadCore: Core,
    MutationObserver: FakeMutationObserver,
    Uint8Array,
    chrome,
    crypto: {
      randomUUID() {
        return '12345678-1234-4234-8234-123456789abc';
      },
    },
    document,
    window,
  });

  vm.runInContext(contentSource, context, { filename: 'content.js' });

  return {
    get button() {
      return heading.find((element) => element.dataset.jableDownloadAction === 'download');
    },
    runtimeMessages,
    runtimeRequests,
    get status() {
      return heading.find((element) => element.className === 'jable-download-native__status');
    },
    accept(requestId, progressAvailable = true) {
      assert.equal(runtimeRequests.length, 1);
      runtimeRequests[0].callback({
        ok: true,
        code: 'ACCEPTED',
        requestId,
        progressAvailable,
      });
    },
    click() {
      this.button.dispatchEvent('click', { isTrusted: true });
    },
    removeUi() {
      heading.children = [];
    },
    remountUi() {
      assert.equal(typeof mutationCallback, 'function');
      if (!mutationObserverActive) {
        return false;
      }
      mutationCallback();
      return true;
    },
    runNextTimeout() {
      const next = scheduledTimeouts.entries().next();
      if (next.done) {
        return false;
      }
      const [timeoutId, callback] = next.value;
      scheduledTimeouts.delete(timeoutId);
      callback();
      return true;
    },
    get observerActive() {
      return mutationObserverActive;
    },
    respondToBridge(url = 'https://cdn.example/video.m3u8') {
      assert.equal(bridgeMessages.length, 1);
      const bridgeRequest = bridgeMessages[0].message;
      for (const listener of windowListeners.get('message') || []) {
        listener({
          source: window,
          origin: window.location.origin,
          data: {
            channel: Core.BRIDGE_CHANNEL,
            version: Core.PROTOCOL_VERSION,
            type: Core.MESSAGE_TYPE.READ_MEDIA_RESPONSE,
            requestId: bridgeRequest.requestId,
            url,
          },
        });
      }
    },
  };
}

async function flushAsyncWork() {
  await Promise.resolve();
  await new Promise((resolve) => setImmediate(resolve));
}

test('a terminal status received before ACCEPTED cannot be overwritten by the pending state', async () => {
  const harness = createInteractiveContentHarness();
  const requestId = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';

  harness.click();
  harness.respondToBridge();
  await flushAsyncWork();
  harness.runtimeMessages.emit(terminalStatus({
    requestId,
    state: 'completed',
    code: 'COMPLETED',
  }));
  harness.accept(requestId);
  await flushAsyncWork();

  assert.deepEqual({
    text: harness.status.textContent,
    state: harness.status.dataset.state,
    disabled: harness.button.disabled,
  }, {
    text: '\u4e0b\u8f7d\u5b8c\u6210',
    state: 'success',
    disabled: false,
  });
});

test('ACCEPTED keeps the button disabled until the matching terminal status arrives', async () => {
  const harness = createInteractiveContentHarness();
  const requestId = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';

  harness.click();
  harness.respondToBridge();
  await flushAsyncWork();
  harness.accept(requestId);
  await flushAsyncWork();
  const acceptedState = {
    state: harness.status.dataset.state,
    disabled: harness.button.disabled,
  };

  harness.runtimeMessages.emit(terminalStatus({
    requestId,
    state: 'completed',
    code: 'COMPLETED',
  }));
  const completedState = {
    text: harness.status.textContent,
    state: harness.status.dataset.state,
    disabled: harness.button.disabled,
  };

  assert.deepEqual({ acceptedState, completedState }, {
    acceptedState: {
      state: 'pending',
      disabled: true,
    },
    completedState: {
      text: '\u4e0b\u8f7d\u5b8c\u6210',
      state: 'success',
      disabled: false,
    },
  });
});

test('a matching failed status renders only a safe message and restores the button', async () => {
  const harness = createInteractiveContentHarness();
  const requestId = 'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee';

  harness.click();
  harness.respondToBridge();
  await flushAsyncWork();
  harness.accept(requestId);
  await flushAsyncWork();

  harness.runtimeMessages.emit(terminalStatus({
    requestId,
    state: 'failed',
    code: 'DOWNLOAD_FAILED',
    message: 'raw failure detail containing a credential',
    mediaUrl: 'https://media.invalid/video.m3u8?token=do-not-render',
  }));

  assert.deepEqual({
    text: harness.status.textContent,
    state: harness.status.dataset.state,
    disabled: harness.button.disabled,
  }, {
    text: Core.mapErrorToUiState('DOWNLOAD_FAILED'),
    state: 'error',
    disabled: false,
  });
  assert.doesNotMatch(
    harness.status.textContent,
    /credential|https?:|token=/iu,
  );
});

test('a progress status received before ACCEPTED replaces the generic pending state', async () => {
  const harness = createInteractiveContentHarness();
  const requestId = '99999999-9999-4999-8999-999999999999';

  harness.click();
  harness.respondToBridge();
  await flushAsyncWork();
  harness.runtimeMessages.emit(terminalStatus({
    requestId,
    state: 'progress',
    code: 'DOWNLOADING',
    percent: 17,
  }));
  harness.accept(requestId);
  await flushAsyncWork();

  assert.deepEqual({
    text: harness.status.textContent,
    state: harness.status.dataset.state,
    disabled: harness.button.disabled,
  }, {
    text: '正在下载 17%',
    state: 'pending',
    disabled: true,
  });
});

test('a matching progress status renders a percentage and keeps the button disabled', async () => {
  const harness = createInteractiveContentHarness();
  const requestId = 'ffffffff-ffff-4fff-8fff-ffffffffffff';

  harness.click();
  harness.respondToBridge();
  await flushAsyncWork();
  harness.accept(requestId);
  await flushAsyncWork();

  harness.runtimeMessages.emit(terminalStatus({
    requestId,
    state: 'progress',
    code: 'DOWNLOADING',
    percent: 42,
  }));

  assert.deepEqual({
    text: harness.status.textContent,
    state: harness.status.dataset.state,
    disabled: harness.button.disabled,
  }, {
    text: '正在下载 42%',
    state: 'pending',
    disabled: true,
  });
});

test('an old host fallback explains why live progress is unavailable', async () => {
  const harness = createInteractiveContentHarness();
  const requestId = 'abababab-abab-4bab-8bab-abababababab';

  harness.click();
  harness.respondToBridge();
  await flushAsyncWork();
  harness.accept(requestId, false);
  await flushAsyncWork();

  assert.deepEqual({
    text: harness.status.textContent,
    state: harness.status.dataset.state,
    disabled: harness.button.disabled,
  }, {
    text: '正在下载（原生组件版本过旧，无法显示进度）…',
    state: 'pending',
    disabled: true,
  });
});

test('a remounted UI stays bound to the active request and cannot start a duplicate', async () => {
  const harness = createInteractiveContentHarness();
  const requestId = '12121212-1212-4212-8212-121212121212';

  harness.click();
  harness.respondToBridge();
  await flushAsyncWork();
  harness.accept(requestId);
  await flushAsyncWork();

  harness.removeUi();
  harness.remountUi();
  assert.equal(harness.button.disabled, true);

  harness.click();
  assert.equal(harness.runtimeRequests.length, 1);

  harness.runtimeMessages.emit(terminalStatus({
    requestId,
    state: 'progress',
    code: 'DOWNLOADING',
    percent: 63,
  }));
  assert.deepEqual({
    text: harness.status.textContent,
    state: harness.status.dataset.state,
    disabled: harness.button.disabled,
  }, {
    text: '正在下载 63%',
    state: 'pending',
    disabled: true,
  });
});

test('starting a download restores and retains DOM observation beyond the idle timeout', async () => {
  const harness = createInteractiveContentHarness();
  const requestId = '56565656-5656-4656-8656-565656565656';

  assert.equal(harness.runNextTimeout(), true);
  assert.equal(harness.observerActive, false);

  harness.click();
  assert.equal(harness.observerActive, true);
  harness.respondToBridge();
  await flushAsyncWork();
  harness.accept(requestId);
  await flushAsyncWork();

  assert.equal(harness.runNextTimeout(), true);
  assert.equal(harness.observerActive, true);
  harness.removeUi();
  assert.equal(harness.remountUi(), true);
  assert.equal(harness.button.disabled, true);
});

test('a terminal status settles the request even while the UI is detached', async () => {
  const harness = createInteractiveContentHarness();
  const requestId = '34343434-3434-4434-8434-343434343434';

  harness.click();
  harness.respondToBridge();
  await flushAsyncWork();
  harness.accept(requestId);
  await flushAsyncWork();

  harness.removeUi();
  harness.runtimeMessages.emit(terminalStatus({
    requestId,
    state: 'completed',
    code: 'COMPLETED',
  }));
  harness.remountUi();

  assert.deepEqual({
    text: harness.status.textContent,
    state: harness.status.dataset.state,
    disabled: harness.button.disabled,
  }, {
    text: '下载完成',
    state: 'success',
    disabled: false,
  });
});

test('a terminal status for a different request id is ignored', async () => {
  const harness = createInteractiveContentHarness();
  const requestId = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc';

  harness.click();
  harness.respondToBridge();
  await flushAsyncWork();
  harness.accept(requestId);
  await flushAsyncWork();

  harness.runtimeMessages.emit(terminalStatus({
    requestId: 'dddddddd-dddd-4ddd-8ddd-dddddddddddd',
    state: 'completed',
    code: 'COMPLETED',
  }));

  assert.deepEqual({
    state: harness.status.dataset.state,
    disabled: harness.button.disabled,
  }, {
    state: 'pending',
    disabled: true,
  });
});
