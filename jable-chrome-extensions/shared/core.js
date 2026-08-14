(function initJableDownloadCore(root, factory) {
  'use strict';

  const api = factory();
  if (typeof module === 'object' && module.exports) {
    module.exports = api;
  }
  if (root) {
    root.JableDownloadCore = api;
  }
}(typeof globalThis !== 'undefined' ? globalThis : this, function createCore() {
  'use strict';

  const BRIDGE_CHANNEL = 'jable-download-bridge';
  const PROTOCOL_VERSION = 1;
  const MESSAGE_TYPE = Object.freeze({
    READ_MEDIA_REQUEST: 'READ_MEDIA_REQUEST',
    READ_MEDIA_RESPONSE: 'READ_MEDIA_RESPONSE',
    DOWNLOAD_REQUEST: 'DOWNLOAD_REQUEST',
    DOWNLOAD_STATUS: 'DOWNLOAD_STATUS',
  });
  const MAX_MEDIA_URL_LENGTH = 8192;
  const MAX_TITLE_LENGTH = 160;
  const MAX_DIRECTORY_LENGTH = 240;
  const DEFAULT_DOWNLOAD_ROOT = '@default';

  function fail(code, message) {
    return { ok: false, error: { code, message } };
  }

  function normalizeTitle(value) {
    const normalized = typeof value === 'string'
      ? value.replace(/[\u0000-\u001f\u007f\u202a-\u202e\u2066-\u2069\s]+/gu, ' ').trim()
      : '';
    const points = Array.from(normalized || 'jable-video');
    return points.slice(0, MAX_TITLE_LENGTH).join('');
  }

  function isTrustedPageUrl(value) {
    try {
      const parsed = new URL(value);
      return parsed.protocol === 'https:'
        && parsed.hostname === 'jable.tv'
        && parsed.port === ''
        && /^\/videos\/[^/]+\/?$/.test(parsed.pathname);
    } catch (_error) {
      return false;
    }
  }

  function isPublicHostname(hostname) {
    const host = hostname.toLowerCase().replace(/\.$/, '');
    if (!host || host === 'localhost' || host.endsWith('.localhost') || !host.includes('.')) {
      return false;
    }

    if (/^\d+(?:\.\d+){3}$/.test(host)) {
      return false;
    }

    if (host.startsWith('[') && host.endsWith(']')) {
      return false;
    }

    return true;
  }

  function validateMediaPayload(payload) {
    if (!payload || typeof payload !== 'object' || Array.isArray(payload)) {
      return fail('INVALID_MEDIA', '媒体信息格式无效');
    }

    if (typeof payload.url !== 'string') {
      return fail('INVALID_URL', '未找到媒体地址');
    }

    const url = payload.url.trim();
    if (!url || url.length > MAX_MEDIA_URL_LENGTH) {
      return fail('INVALID_URL', '媒体地址为空或过长');
    }

    let parsed;
    try {
      parsed = new URL(url);
    } catch (_error) {
      return fail('INVALID_URL', '媒体地址格式无效');
    }

    if (parsed.protocol !== 'https:' || parsed.port !== ''
        || parsed.username || parsed.password || parsed.hash
        || !isPublicHostname(parsed.hostname)) {
      return fail('INVALID_URL', '媒体地址不符合安全策略');
    }

    return {
      ok: true,
      value: {
        url: parsed.href,
        title: normalizeTitle(payload.title),
      },
    };
  }

  function validateDownloadDirectory(value) {
    if (typeof value !== 'string') {
      return fail('INVALID_DIRECTORY', '下载目录格式无效');
    }

    const directory = value.trim().replace(/\//g, '\\').replace(/\\+$/, '');
    if (!directory || directory.length > MAX_DIRECTORY_LENGTH) {
      return fail('INVALID_DIRECTORY', '下载目录为空或过长');
    }

    if (!/^[A-Za-z]:\\/.test(directory) || /^\\\\/.test(directory)) {
      return fail('INVALID_DIRECTORY', '请输入本机磁盘上的绝对目录');
    }

    if (/^[A-Za-z]:$/.test(directory)) {
      return fail('INVALID_DIRECTORY', '不能使用磁盘根目录');
    }

    const components = directory.slice(3).split('\\');
    if (!components.length || components.some((part) => !part || part === '.' || part === '..')) {
      return fail('INVALID_DIRECTORY', '下载目录包含不安全的路径片段');
    }

    const invalidPart = /[<>:"|?*\u0000-\u001f]/u;
    const reservedPart = /^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\..*)?$/iu;
    if (components.some((part) => invalidPart.test(part) || reservedPart.test(part) || /[. ]$/.test(part))) {
      return fail('INVALID_DIRECTORY', '下载目录包含 Windows 不允许的名称');
    }

    return {
      ok: true,
      value: directory[0].toUpperCase() + directory.slice(1),
    };
  }

  function createDownloadRequest(payload) {
    const media = validateMediaPayload(payload);
    if (!media.ok) {
      throw new TypeError(media.error.message);
    }
    return {
      version: PROTOCOL_VERSION,
      type: MESSAGE_TYPE.DOWNLOAD_REQUEST,
      payload: media.value,
    };
  }

  function isRequestId(value) {
    return typeof value === 'string'
      && /^(?:[a-f0-9]{32}|[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12})$/i.test(value);
  }

  function isValidDownloadStatus(state, code, percent) {
    if (state === 'progress') {
      return ['PREPARING', 'DOWNLOADING', 'MERGING'].includes(code)
        && Number.isInteger(percent)
        && percent >= 0
        && percent <= 99;
    }
    return percent === undefined
      && ((state === 'completed' && code === 'COMPLETED')
        || (state === 'failed'
          && ['DOWNLOAD_FAILED', 'DOWNLOAD_TIMEOUT', 'HOST_UNAVAILABLE'].includes(code)));
  }

  function createDownloadStatus(input) {
    if (!input || !isRequestId(input.requestId)
        || !isValidDownloadStatus(input.state, input.code, input.percent)) {
      throw new TypeError('无法创建安全的下载状态消息');
    }
    const payload = {
      requestId: input.requestId,
      state: input.state,
      code: input.code,
    };
    if (input.state === 'progress') {
      payload.percent = input.percent;
    }
    return {
      version: PROTOCOL_VERSION,
      type: MESSAGE_TYPE.DOWNLOAD_STATUS,
      payload,
    };
  }

  function parseDownloadStatus(message) {
    const payload = message && message.payload;
    if (!message || typeof message !== 'object' || Array.isArray(message)
        || message.version !== PROTOCOL_VERSION
        || message.type !== MESSAGE_TYPE.DOWNLOAD_STATUS
        || !payload || typeof payload !== 'object' || Array.isArray(payload)
        || !isRequestId(payload.requestId)
        || !isValidDownloadStatus(payload.state, payload.code, payload.percent)) {
      return fail('INVALID_DOWNLOAD_STATUS', '扩展返回了无效的下载状态');
    }
    const value = {
      requestId: payload.requestId,
      state: payload.state,
      code: payload.code,
    };
    if (payload.state === 'progress') {
      value.percent = payload.percent;
    }
    return { ok: true, value };
  }

  function parseBridgeResponse(data, expectedRequestId) {
    if (!data || typeof data !== 'object' || Array.isArray(data)
        || data.channel !== BRIDGE_CHANNEL
        || data.version !== PROTOCOL_VERSION
        || data.type !== MESSAGE_TYPE.READ_MEDIA_RESPONSE
        || data.requestId !== expectedRequestId
        || !isRequestId(data.requestId)) {
      return fail('INVALID_BRIDGE_RESPONSE', '页面返回了无效的媒体信息');
    }

    if (data.url !== null && typeof data.url !== 'string') {
      return fail('INVALID_BRIDGE_RESPONSE', '页面返回了无效的媒体地址');
    }

    return { ok: true, value: data.url };
  }

  function createNativeRequest(input) {
    const media = validateMediaPayload(input && input.media);
    const requestedDirectory = input && input.downloadDirectory;
    const directory = requestedDirectory === undefined || requestedDirectory === null
      ? { ok: true, value: DEFAULT_DOWNLOAD_ROOT }
      : validateDownloadDirectory(requestedDirectory);
    if (!media.ok || !directory.ok || !isRequestId(input && input.requestId)
        || !isTrustedPageUrl(input && input.pageUrl)) {
      throw new TypeError('无法创建安全的原生下载请求');
    }

    return {
      protocolVersion: PROTOCOL_VERSION,
      requestId: input.requestId,
      kind: input.progress === true ? 'download-progress' : 'download',
      mediaUrl: media.value.url,
      title: media.value.title,
      pageUrl: new URL(input.pageUrl).href,
      downloadRoot: directory.value,
    };
  }

  function mapErrorToUiState(code) {
    const messages = {
      STORAGE_UNAVAILABLE: '\u6269\u5c55\u5b58\u50a8\u5b89\u5168\u7b56\u7565\u521d\u59cb\u5316\u5931\u8d25\uff0c\u8bf7\u91cd\u65b0\u52a0\u8f7d\u6269\u5c55',
      MEDIA_NOT_READY: '媒体地址尚未就绪，请先播放视频后重试',
      CONFIG_REQUIRED: '请先在扩展选项中设置下载目录',
      INVALID_DIRECTORY: '下载目录无效，请在扩展选项中重新设置',
      HOST_UNAVAILABLE: '原生组件未安装或未运行',
      DOWNLOAD_FAILED: '下载失败，请检查网络或媒体有效性后重试',
      DOWNLOAD_REJECTED: '下载请求被安全策略拒绝',
      DOWNLOAD_TIMEOUT: '下载超时，请稍后重试',
      BUSY: '下载任务已达 10 个上限，或当前页面已有任务正在处理',
    };
    return messages[code] || '下载请求失败，请稍后重试';
  }

  return Object.freeze({
    BRIDGE_CHANNEL,
    MESSAGE_TYPE,
    PROTOCOL_VERSION,
    createDownloadStatus,
    createDownloadRequest,
    createNativeRequest,
    isRequestId,
    isTrustedPageUrl,
    mapErrorToUiState,
    normalizeTitle,
    parseBridgeResponse,
    parseDownloadStatus,
    validateDownloadDirectory,
    validateMediaPayload,
  });
}));
