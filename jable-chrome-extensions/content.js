(function installJableDownloadUi() {
  'use strict';

  const Core = globalThis.JableDownloadCore;
  if (!Core || !Core.isTrustedPageUrl(window.location.href)) {
    return;
  }

  const MOUNT_SELECTOR = '[data-jable-download-extension="true"]';
  const BRIDGE_TIMEOUT_MS = 3000;
  const MOUNT_TIMEOUT_MS = 15000;
  let activeRequestId = null;
  let downloadRequestPending = false;
  let pendingDownloadStatus = null;
  let downloadUiMessage = '';
  let downloadUiState = 'idle';
  let mountObserver = null;
  let mountObserverActive = false;
  let mountObserverStopTimeoutId = null;

  function createRequestId() {
    if (typeof crypto.randomUUID === 'function') {
      return crypto.randomUUID();
    }
    const bytes = new Uint8Array(16);
    crypto.getRandomValues(bytes);
    return Array.from(bytes, function toHex(value) {
      return value.toString(16).padStart(2, '0');
    }).join('');
  }

  function readPageMediaUrl() {
    return new Promise(function requestBridge(resolve, reject) {
      const requestId = createRequestId();
      let timeoutId;

      function cleanup() {
        window.removeEventListener('message', onBridgeResponse);
        window.clearTimeout(timeoutId);
      }

      function onBridgeResponse(event) {
        if (event.source !== window || event.origin !== window.location.origin) {
          return;
        }
        const parsed = Core.parseBridgeResponse(event.data, requestId);
        if (!parsed.ok) {
          return;
        }
        cleanup();
        resolve(parsed.value);
      }

      window.addEventListener('message', onBridgeResponse);
      timeoutId = window.setTimeout(function onBridgeTimeout() {
        cleanup();
        reject(new Error('MEDIA_NOT_READY'));
      }, BRIDGE_TIMEOUT_MS);

      window.postMessage({
        channel: Core.BRIDGE_CHANNEL,
        version: Core.PROTOCOL_VERSION,
        type: Core.MESSAGE_TYPE.READ_MEDIA_REQUEST,
        requestId,
      }, window.location.origin);
    });
  }

  function readTitle() {
    const metaTitle = document.querySelector('meta[property="og:title"]');
    return metaTitle ? metaTitle.getAttribute('content') : document.title;
  }

  function sendRuntimeMessage(message) {
    return new Promise(function send(resolve, reject) {
      chrome.runtime.sendMessage(message, function onResponse(response) {
        if (chrome.runtime.lastError) {
          reject(new Error('HOST_UNAVAILABLE'));
          return;
        }
        resolve(response);
      });
    });
  }

  function isDownloadBusy() {
    return downloadRequestPending || activeRequestId !== null;
  }

  function renderDownloadUi() {
    const statusElement = document.querySelector('.jable-download-native__status');
    const button = document.querySelector('[data-jable-download-action="download"]');
    if (!statusElement || !button) {
      return false;
    }
    statusElement.textContent = downloadUiMessage;
    statusElement.dataset.state = downloadUiState;
    button.disabled = isDownloadBusy();
    return true;
  }

  function setDownloadUi(message, state) {
    downloadUiMessage = message;
    downloadUiState = state;
    renderDownloadUi();
  }

  function keepMountObserverActive() {
    if (!mountObserver) {
      return;
    }
    if (!mountObserverActive) {
      mountObserver.observe(document.documentElement, { childList: true, subtree: true });
      mountObserverActive = true;
    }
    if (mountObserverStopTimeoutId !== null) {
      window.clearTimeout(mountObserverStopTimeoutId);
    }
    mountObserverStopTimeoutId = window.setTimeout(function stopObservingWhenIdle() {
      mountObserverStopTimeoutId = null;
      if (isDownloadBusy()) {
        keepMountObserverActive();
        return;
      }
      mountObserver.disconnect();
      mountObserverActive = false;
    }, MOUNT_TIMEOUT_MS);
  }

  function applyDownloadStatus(status) {
    if (status.requestId !== activeRequestId) {
      return false;
    }

    if (status.state === 'progress') {
      const progressMessages = {
        PREPARING: '正在准备下载…',
        DOWNLOADING: `正在下载 ${status.percent}%`,
        MERGING: '正在合并视频…',
      };
      setDownloadUi(progressMessages[status.code], 'pending');
      return true;
    }

    activeRequestId = null;
    downloadRequestPending = false;
    pendingDownloadStatus = null;
    if (status.state === 'completed') {
      setDownloadUi('下载完成', 'success');
    } else {
      setDownloadUi(Core.mapErrorToUiState(status.code), 'error');
    }
    return true;
  }

  function handleDownloadStatus(message) {
    const parsed = Core.parseDownloadStatus(message);
    if (!parsed.ok) {
      return false;
    }

    if (activeRequestId !== null) {
      applyDownloadStatus(parsed.value);
    } else if (downloadRequestPending
        && (!pendingDownloadStatus
          || pendingDownloadStatus.state === 'progress'
          || parsed.value.state !== 'progress')) {
      pendingDownloadStatus = parsed.value;
    }
    return false;
  }

  chrome.runtime.onMessage.addListener(handleDownloadStatus);

  async function onDownloadClick(event, button) {
    if (!event.isTrusted || button.disabled || isDownloadBusy()) {
      return;
    }

    downloadRequestPending = true;
    pendingDownloadStatus = null;
    keepMountObserverActive();
    let accepted = false;
    setDownloadUi('正在读取媒体信息…', 'pending');

    try {
      const url = await readPageMediaUrl();
      const media = Core.validateMediaPayload({ url, title: readTitle() });
      if (!media.ok) {
        throw new Error('MEDIA_NOT_READY');
      }
      const response = await sendRuntimeMessage(Core.createDownloadRequest(media.value));
      if (!response || !response.ok) {
        throw new Error(response && response.code ? response.code : 'DOWNLOAD_REJECTED');
      }
      if (!Core.isRequestId(response.requestId)) {
        throw new Error('DOWNLOAD_REJECTED');
      }

      activeRequestId = response.requestId;
      downloadRequestPending = false;
      accepted = true;
      const earlyStatus = pendingDownloadStatus;
      pendingDownloadStatus = null;
      if (!earlyStatus || !applyDownloadStatus(earlyStatus)) {
        const pendingMessage = response.progressAvailable === false
          ? '正在下载（原生组件版本过旧，无法显示进度）…'
          : '正在下载…完成后会提示';
        setDownloadUi(pendingMessage, 'pending');
      }
    } catch (error) {
      const code = error && typeof error.message === 'string' ? error.message : 'DOWNLOAD_REJECTED';
      setDownloadUi(Core.mapErrorToUiState(code), 'error');
    } finally {
      if (!accepted) {
        activeRequestId = null;
        downloadRequestPending = false;
        pendingDownloadStatus = null;
        renderDownloadUi();
      }
    }
  }

  function mountButton() {
    if (document.querySelector(MOUNT_SELECTOR)) {
      return true;
    }
    const heading = document.querySelector('.header-left h4');
    if (!heading) {
      return false;
    }

    const container = document.createElement('span');
    container.className = 'jable-download-native';
    container.dataset.jableDownloadExtension = 'true';
    const button = document.createElement('button');
    button.dataset.jableDownloadAction = 'download';
    button.className = 'jable-download-native__button';
    button.type = 'button';
    button.textContent = '下载';
    const status = document.createElement('span');
    status.className = 'jable-download-native__status';
    status.setAttribute('role', 'status');
    status.setAttribute('aria-live', 'polite');
    button.addEventListener('click', function handleClick(event) {
      onDownloadClick(event, button);
    });
    container.append(button, status);
    heading.append(document.createTextNode(' '), container);
    renderDownloadUi();
    return true;
  }

  mountButton();
  mountObserver = new MutationObserver(function onMutation() {
    mountButton();
  });
  keepMountObserverActive();
}());
