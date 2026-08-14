(function installOptionsPage() {
  'use strict';

  const Core = globalThis.JableDownloadCore;
  const form = document.getElementById('settings-form');
  const input = document.getElementById('workDir');
  const status = document.getElementById('status');

  function setStatus(message, state) {
    status.textContent = message;
    status.dataset.state = state;
  }

  chrome.storage.local.get(['workDir'], function loadSettings(settings) {
    if (chrome.runtime.lastError) {
      setStatus('无法读取设置，请重新加载扩展', 'error');
      return;
    }
    input.value = settings && typeof settings.workDir === 'string' ? settings.workDir : '';
  });

  form.addEventListener('submit', function saveSettings(event) {
    event.preventDefault();
    const directory = Core.validateDownloadDirectory(input.value);
    if (!directory.ok) {
      setStatus(directory.error.message, 'error');
      input.focus();
      return;
    }

    chrome.storage.local.set({ workDir: directory.value }, function onSaved() {
      if (chrome.runtime.lastError) {
        setStatus('保存失败，请重新加载扩展后再试', 'error');
        return;
      }
      input.value = directory.value;
      setStatus('设置已保存', 'success');
    });
  });
}());
