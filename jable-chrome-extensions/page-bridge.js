(function installJablePageBridge() {
  'use strict';

  const CHANNEL = 'jable-download-bridge';
  const VERSION = 1;
  const REQUEST_TYPE = 'READ_MEDIA_REQUEST';
  const RESPONSE_TYPE = 'READ_MEDIA_RESPONSE';
  const REQUEST_ID_PATTERN = /^[a-f0-9-]{16,64}$/i;

  window.addEventListener('message', function onBridgeRequest(event) {
    if (event.source !== window || event.origin !== window.location.origin) {
      return;
    }

    const message = event.data;
    if (!message || typeof message !== 'object' || Array.isArray(message)
        || message.channel !== CHANNEL
        || message.version !== VERSION
        || message.type !== REQUEST_TYPE
        || !REQUEST_ID_PATTERN.test(message.requestId)) {
      return;
    }

    const mediaUrl = typeof window.hlsUrl === 'string' ? window.hlsUrl : null;
    window.postMessage({
      channel: CHANNEL,
      version: VERSION,
      type: RESPONSE_TYPE,
      requestId: message.requestId,
      url: mediaUrl,
    }, window.location.origin);
  });
}());
