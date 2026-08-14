'use strict';

importScripts('shared/core.js');

const Core = globalThis.JableDownloadCore;
const HOST_NAME = 'io.github.lindaoling.jable_download';
const HOST_RESPONSE_TIMEOUT_MS = 30000;
const MAX_ACTIVE_DOWNLOADS = 10;
const activeTabs = new Map();
const activePorts = new Map();

function createRequestId() {
  return crypto.randomUUID();
}

function applyStoragePolicy() {
  return Promise.resolve().then(function setTrustedContextsOnly() {
    if (!chrome.storage.local || typeof chrome.storage.local.setAccessLevel !== 'function') {
      throw new Error('STORAGE_UNAVAILABLE');
    }
    return chrome.storage.local.setAccessLevel({ accessLevel: 'TRUSTED_CONTEXTS' });
  }).then(function storagePolicyApplied() {
    return { ok: true };
  }, function storagePolicyFailed() {
    return { ok: false };
  });
}

let storagePolicyReady = applyStoragePolicy();

function refreshStoragePolicy() {
  storagePolicyReady = applyStoragePolicy();
  return storagePolicyReady;
}

function storageGet(keys) {
  return new Promise(function readStorage(resolve, reject) {
    chrome.storage.local.get(keys, function onStorage(items) {
      if (chrome.runtime.lastError) {
        reject(new Error('CONFIG_REQUIRED'));
        return;
      }
      resolve(items || {});
    });
  });
}

function isTrustedSender(sender) {
  return Boolean(sender
    && sender.id === chrome.runtime.id
    && sender.frameId === 0
    && typeof sender.documentId === 'string'
    && sender.documentId.length > 0 && sender.documentId.length <= 128
    && sender.tab
    && Number.isInteger(sender.tab.id)
    && Core.isTrustedPageUrl(sender.tab.url));
}

function getNativeResponseKind(message, requestId) {
  if (!message || typeof message !== 'object' || Array.isArray(message)
      || message.protocolVersion !== Core.PROTOCOL_VERSION
      || message.requestId !== requestId
      || typeof message.kind !== 'string'
      || typeof message.ok !== 'boolean') {
    return null;
  }

  if (message.kind === 'accepted') {
    return message.ok ? 'accepted' : null;
  }
  if (message.kind === 'completed') {
    return message.ok ? 'completed' : null;
  }
  if (message.kind === 'progress') {
    return message.ok
      && ['preparing', 'downloading', 'merging'].includes(message.phase)
      && Number.isInteger(message.percent)
      && message.percent >= 0
      && message.percent <= 99
      ? 'progress'
      : null;
  }

  const error = message.error;
  if (message.kind === 'failed' && !message.ok
      && error && typeof error === 'object' && !Array.isArray(error)
      && typeof error.code === 'string'
      && /^[A-Z][A-Z0-9_]{0,63}$/.test(error.code)) {
    return 'failed';
  }
  return null;
}

function sendDownloadStatus(tabId, documentId, requestId, state, code, percent) {
  let status;
  try {
    status = Core.createDownloadStatus({ requestId, state, code, percent });
  } catch (_error) {
    return;
  }

  try {
    chrome.tabs.sendMessage(tabId, status, { documentId }, function statusDelivered() {
      void chrome.runtime.lastError;
    });
  } catch (_error) {
    // The initiating tab may have navigated away or closed.
  }
}

function connectToNativeHost(nativeRequest, tabId, documentId) {
  return new Promise(function connect(resolve) {
    let port;
    let initialResponseSent = false;
    let acceptedByHost = false;
    let terminalResponseReceived = false;
    let preserveReservation = false;
    let timeoutId;

    function resolveInitial(response) {
      if (initialResponseSent) {
        return;
      }
      initialResponseSent = true;
      clearTimeout(timeoutId);
      resolve(response);
    }

    function cleanup(releaseReservation = true) {
      if (activePorts.get(nativeRequest.requestId) === port) {
        activePorts.delete(nativeRequest.requestId);
      }
      if (releaseReservation && activeTabs.get(tabId) === nativeRequest.requestId) {
        activeTabs.delete(tabId);
      }
    }

    function failNativeProtocol() {
      if (terminalResponseReceived) {
        return;
      }
      terminalResponseReceived = true;
      if (acceptedByHost) {
        sendDownloadStatus(tabId, documentId, nativeRequest.requestId, 'failed', 'DOWNLOAD_FAILED');
      }
      cleanup();
      resolveInitial({ ok: false, code: 'DOWNLOAD_REJECTED' });
      port.disconnect();
    }

    try {
      port = chrome.runtime.connectNative(HOST_NAME);
    } catch (_error) {
      cleanup();
      resolve({ ok: false, code: 'HOST_UNAVAILABLE' });
      return;
    }

    activePorts.set(nativeRequest.requestId, port);

    port.onMessage.addListener(function onNativeMessage(message) {
      if (terminalResponseReceived) {
        return;
      }

      const nativeKind = getNativeResponseKind(message, nativeRequest.requestId);
      if (!nativeKind) {
        failNativeProtocol();
        return;
      }

      if (nativeKind === 'accepted') {
        if (acceptedByHost) {
          failNativeProtocol();
          return;
        }
        acceptedByHost = true;
        resolveInitial({ ok: true, code: 'ACCEPTED', requestId: nativeRequest.requestId });
        return;
      }

      if (nativeKind === 'completed' && !acceptedByHost) {
        failNativeProtocol();
        return;
      }

      if (nativeKind === 'progress') {
        if (!acceptedByHost) {
          failNativeProtocol();
          return;
        }
        const phaseCodes = {
          preparing: 'PREPARING',
          downloading: 'DOWNLOADING',
          merging: 'MERGING',
        };
        sendDownloadStatus(
          tabId,
          documentId,
          nativeRequest.requestId,
          'progress',
          phaseCodes[message.phase],
          message.percent,
        );
        return;
      }

      if (nativeKind === 'failed' && !acceptedByHost) {
        const nativeCode = message.error.code === 'BUSY' ? 'BUSY' : 'DOWNLOAD_REJECTED';
        preserveReservation = nativeRequest.kind === 'download-progress'
          && message.error.code === 'INVALID_REQUEST';
        terminalResponseReceived = true;
        cleanup(!preserveReservation);
        const rejection = {
          ok: false,
          code: nativeCode,
        };
        if (preserveReservation) {
          rejection.retryWithoutProgress = true;
        }
        resolveInitial(rejection);
        port.disconnect();
        return;
      }

      const state = nativeKind === 'completed' ? 'completed' : 'failed';
      let code = 'COMPLETED';
      if (nativeKind === 'failed') {
        code = message.error.code === 'DOWNLOAD_TIMEOUT'
          ? 'DOWNLOAD_TIMEOUT'
          : 'DOWNLOAD_FAILED';
      }
      sendDownloadStatus(tabId, documentId, nativeRequest.requestId, state, code);
      terminalResponseReceived = true;
      cleanup();
      port.disconnect();
    });

    port.onDisconnect.addListener(function onNativeDisconnect() {
      void chrome.runtime.lastError;
      if (terminalResponseReceived) {
        cleanup(!preserveReservation);
        return;
      }
      if (acceptedByHost && !terminalResponseReceived) {
        sendDownloadStatus(tabId, documentId, nativeRequest.requestId, 'failed', 'HOST_UNAVAILABLE');
      }
      cleanup();
      resolveInitial({ ok: false, code: 'HOST_UNAVAILABLE' });
    });

    timeoutId = setTimeout(function onHostTimeout() {
      cleanup();
      resolveInitial({ ok: false, code: 'HOST_UNAVAILABLE' });
      port.disconnect();
    }, HOST_RESPONSE_TIMEOUT_MS);

    try {
      port.postMessage(nativeRequest);
    } catch (_error) {
      cleanup();
      resolveInitial({ ok: false, code: 'HOST_UNAVAILABLE' });
      port.disconnect();
    }
  });
}

async function handleDownloadRequest(message, sender) {
  if (!isTrustedSender(sender)) {
    return { ok: false, code: 'DOWNLOAD_REJECTED' };
  }

  const media = Core.validateMediaPayload(message.payload);
  if (!media.ok) {
    return { ok: false, code: 'DOWNLOAD_REJECTED' };
  }

  const tabId = sender.tab.id;
  const documentId = sender.documentId;
  if (activeTabs.has(tabId) || activeTabs.size >= MAX_ACTIVE_DOWNLOADS) {
    return { ok: false, code: 'BUSY' };
  }

  const requestId = createRequestId();
  activeTabs.set(tabId, requestId);

  function releaseReservation() {
    if (activeTabs.get(tabId) === requestId) {
      activeTabs.delete(tabId);
    }
  }

  try {
    const storagePolicy = await storagePolicyReady;
    if (!storagePolicy.ok) {
      releaseReservation();
      return { ok: false, code: 'STORAGE_UNAVAILABLE' };
    }

    const settings = await storageGet(['workDir']);
    const hasCustomDirectory = typeof settings.workDir === 'string' && settings.workDir.length > 0;
    const directory = hasCustomDirectory
      ? Core.validateDownloadDirectory(settings.workDir)
      : { ok: true, value: undefined };
    if (!directory.ok) {
      releaseReservation();
      return { ok: false, code: 'INVALID_DIRECTORY' };
    }

    const nativeRequest = Core.createNativeRequest({
      requestId,
      media: media.value,
      pageUrl: sender.tab.url,
      downloadDirectory: directory.value,
      progress: true,
    });

    const response = await connectToNativeHost(nativeRequest, tabId, documentId);
    if (!response.retryWithoutProgress) {
      return response;
    }

    const fallbackRequest = Object.assign({}, nativeRequest, { kind: 'download' });
    const fallbackResponse = await connectToNativeHost(fallbackRequest, tabId, documentId);
    return fallbackResponse.ok
      ? Object.assign({}, fallbackResponse, { progressAvailable: false })
      : fallbackResponse;
  } catch (error) {
    releaseReservation();
    throw error;
  }
}

chrome.runtime.onInstalled.addListener(refreshStoragePolicy);
chrome.runtime.onStartup.addListener(refreshStoragePolicy);
chrome.action.onClicked.addListener(function openOptions() {
  chrome.runtime.openOptionsPage();
});

chrome.runtime.onMessage.addListener(function onExtensionMessage(message, sender, sendResponse) {
  if (!message
      || message.version !== Core.PROTOCOL_VERSION
      || message.type !== Core.MESSAGE_TYPE.DOWNLOAD_REQUEST) {
    return false;
  }

  handleDownloadRequest(message, sender).then(sendResponse, function onFailure(error) {
    const code = error && error.message === 'CONFIG_REQUIRED'
      ? 'CONFIG_REQUIRED'
      : 'DOWNLOAD_REJECTED';
    sendResponse({ ok: false, code });
  });
  return true;
});
