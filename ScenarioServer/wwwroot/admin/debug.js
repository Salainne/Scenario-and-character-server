import { t, locale, labels, serverMessage } from './i18n.js';
import { api, esc } from './common.js';
import { icon } from './icons.js';

const isPrompt = (call) => call.path.toLowerCase().replace(/\/$/, '') === '/api/prompt';
const failedStart = (call) => call.prompt?.launchState && call.prompt.launchState !== 'started';
const filters = {
  all: {
    get label() {
      return t('All requests');
    },
    match: () => true,
  },
  prompt: {
    get label() {
      return t('Prompts');
    },
    match: isPrompt,
  },
  errors: {
    get label() {
      return t('Errors');
    },
    match: (call) => call.status >= 400 || failedStart(call),
  },
};

const chatSources = labels({
  direct: '__chat_id__',
  metadata: 'Filter metadata',
  request: 'Server metadata',
  'body-metadata': 'Message metadata',
  body: 'Request body',
  temporary: 'Temporary chat',
  channel: 'Channel',
  folder: 'Folder',
  missing: 'No ID from Open WebUI',
  invalid: 'Invalid chat ID',
});

const sceneUpdates = labels({
  full: 'Full scene',
  changes: 'Scene changes only',
  unchanged: 'No scene changes',
});

const launchStates = labels({
  approval: 'Tool approval required',
  started: 'Chat started',
  model: 'Model not found',
  models: 'Model list unavailable',
  folder: 'Folder unavailable',
  placement: 'Folder not confirmed',
  create: 'Chat creation failed',
  bind: 'Could not attach the scenario',
  complete: 'First completion failed',
  verify: 'First reply not verified',
  filter: 'No filter request',
});

function explanation(call) {
  if (call.prompt?.launchState) {
    const { launchState, webUiStatus } = call.prompt;
    return ['Open WebUI', webUiStatus && 'HTTP ' + webUiStatus, launchStates[launchState]].filter(Boolean).join(' · ');
  }
  if (call.prompt?.error) return serverMessage(call.prompt.error);
  if (call.status >= 500) return t('Server error');
  if (call.status === 401)
    return isPrompt(call) ? t('Access denied. Check the API key.') : t('Access denied');
  if (call.status === 404) return t('Address not found');
  if (call.status === 405) return t('Incorrect HTTP method');
  if (call.status === 415) return t('Incorrect content type');
  if (call.status === 400) return t('Invalid request');
  if (call.path === '/api/admin/preview') return t('Preview prompt');
  return sceneUpdates[call.prompt?.sceneUpdate] || '';
}

function identifier(call, key, index) {
  const id = call.prompt?.[key];
  const source = key === 'chatId' && chatSources[call.prompt?.chatSource];
  if (!id && source) return `<small>${esc(source)} · ${t('No active copy')}</small>`;
  if (!id) return isPrompt(call) && call.prompt ? `<small>${t('Not sent')}</small>` : '—';
  const label = key === 'model' ? t('model ID') : t('chat ID');
  return `<div class="debug-id"><code>${esc(id)}</code>
    <button class="mini" data-index="${index}" data-copy="${key}" aria-label="${t('Copy')} ${label}" title="${t('Copy')} ${label}">${icon('copy', 15)}</button></div>
    ${source ? `<small>${esc(source)}</small>` : ''}`;
}

export function showDebug(page, catalog, notify, addModel) {
  page.innerHTML = `<section class="debug">
    <div class="heading"><div><h2>${t('Server requests')}</h2>
      <p id="debug-state" role="status">${t('Loading requests …')}</p></div>
      <div class="tools"><button class="outline" id="debug-pause">${icon('pause', 16)}${t('Pause')}</button>
      <button class="outline" id="debug-clear" disabled>${icon('trash', 16)}${t('Clear log')}</button></div>
    </div>
    <div class="debug-controls">
      <div role="group" aria-label="${t('Show requests')}">${Object.entries(filters)
        .map(
          ([key, f]) =>
            `<button data-filter="${key}" aria-pressed="${key === 'all'}">${f.label}<span class="count">0</span></button>`,
        )
        .join('')}</div>
      <label>${icon('search', 17)}<input type="search" placeholder="${t('Search by model ID, chat ID or path')}" aria-label="${t('Search requests')}"></label>
    </div>
    <div class="debug-hint" hidden>${icon('pulse', 22)}
      <div><b>${t('No prompt requests logged yet')}</b>
      <p>${t('Send a message in Open WebUI. When the filter calls')} <code>POST /api/prompt</code>${t(', the model ID and chat ID will appear here.')}</p></div>
    </div>
    <div class="list">
      <table aria-label="${t('Server requests')}" hidden>
        <thead><tr><th>${t('Time')}</th><th>${t('Request')}</th><th>${t('Model ID')}</th><th>${t('Chat ID')}</th><th>${t('Response')}</th></tr></thead>
        <tbody></tbody>
      </table>
      <p class="empty" hidden></p>
    </div>
    <p class="debug-foot"></p>
  </section>`;
  const root = page.querySelector('.debug');
  const find = (selector) => root.querySelector(selector);
  const state = find('#debug-state');
  const pause = find('#debug-pause');
  const clear = find('#debug-clear');
  const search = find('input');
  const timeZone = catalog.timeZone;
  const time = new Intl.DateTimeFormat(locale, { timeStyle: 'medium', timeZone });
  const date = new Intl.DateTimeFormat(locale, { day: 'numeric', month: 'short', timeZone });
  const elapsed = new Intl.NumberFormat(locale, { maximumFractionDigits: 2 });
  let calls = [],
    version,
    filter = 'all',
    paused = false,
    pending = false,
    clearing = false;

  function row(call, index) {
    const when = new Date(call.at);
    const p = call.prompt;
    const match =
      p?.character &&
      [
        catalog.characters[p.character]?.name || p.character,
        p.scenario == null ? t('Daily routine') : catalog.scenarios[p.scenario]?.name || p.scenario,
      ].join(' · ');
    const unknown =
      call.status === 404 && p?.model && p.model.length <= 512 && !Object.hasOwn(catalog.models, p.model);
    const status = call.status >= 400 ? 'error' : call.status >= 300 ? 'redirect' : 'success';
    return `<tr>
      <td><time datetime="${esc(call.at)}">${time.format(when)}</time><small>${date.format(when)}</small></td>
      <td><strong>${esc(call.method)}</strong> <code>${esc(call.path)}</code>
        ${p?.filterVersion ? `<small>Filter ${esc(p.filterVersion)}</small>` : ''}
        <small class="${status === 'error' || failedStart(call) ? 'warning' : ''}">${esc(explanation(call))}</small></td>
      <td data-label="${t('Model ID')}">${identifier(call, 'model', index)}
        ${match ? `<small>${esc(match)}</small>` : ''}
        ${unknown ? `<button class="link" data-bind="${index}">${icon('plus', 14)}${t('Link model')}</button>` : ''}</td>
      <td data-label="${t('Chat ID')}">${identifier(call, 'chatId', index)}</td>
      <td><span class="http-status ${status}">${call.status}</span><small>${elapsed.format(call.durationMs)} ms</small></td>
    </tr>`;
  }

  function render() {
    for (const button of root.querySelectorAll('[data-filter]')) {
      const key = button.dataset.filter;
      button.setAttribute('aria-pressed', key === filter);
      button.querySelector('.count').textContent = calls.filter(filters[key].match).length;
    }
    const query = search.value.trim().toLowerCase();
    const html = calls
      .map((c, index) => {
        if (!filters[filter].match(c)) return '';
        const p = c.prompt;
        if (
          query &&
          ![
            c.method,
            c.path,
            c.status,
            p?.model,
            p?.chatId,
            p?.character,
            p?.scenario,
            p?.filterVersion,
            chatSources[p?.chatSource],
            explanation(c),
          ]
            .join(' ')
            .toLowerCase()
            .includes(query)
        )
          return '';
        return row(c, index);
      })
      .join('');
    find('.debug-hint').hidden = !!query || filter === 'errors' || calls.some(isPrompt);
    find('tbody').innerHTML = html;
    find('table').hidden = !html;
    const empty = find('.empty');
    empty.hidden = !!html || !find('.debug-hint').hidden;
    empty.textContent = query
      ? t('No matching requests.')
      : filter === 'errors'
        ? t('No errors in the log.')
        : t('No requests yet.');
    find('.list').hidden = !html && empty.hidden;
    clear.disabled = clearing || !calls.length;
  }

  function showState(message) {
    state.classList.toggle('online', !message && !paused);
    state.classList.toggle('warning', !!message);
    const label =
      message ||
      (paused ? t('View paused. The server is still logging requests.') : t('Updates every 2 seconds'));
    if (state.textContent !== label) state.textContent = label;
  }

  async function refresh() {
    if (paused || pending || clearing || document.hidden) return;
    pending = true;
    const previous = version;
    try {
      const { data } = await api(version ? `debug?version=${version}` : 'debug');
      if (!root.isConnected || paused || clearing || previous !== version) return;
      showState();
      if (!data) return;
      version = data.version;
      calls = data.calls;
      find('.debug-foot').textContent = t(
        'The last {count} requests stay in memory until restart. Times are shown in {zone}.',
        { count: data.capacity, zone: timeZone },
      );
      render();
    } catch (error) {
      showState(t('Could not load the log. ') + error.message);
    } finally {
      pending = false;
    }
  }

  search.oninput = render;
  root.onclick = async (event) => {
    const button = event.target.closest('button');
    if (!button) return;
    const d = button.dataset;
    if (d.filter) {
      filter = d.filter;
      render();
    } else if (d.copy) {
      try {
        await navigator.clipboard.writeText(calls[d.index].prompt[d.copy]);
        notify(d.copy === 'model' ? t('Model ID copied') : t('Chat ID copied'));
      } catch {
        notify(t('Select the ID and copy it manually.'));
      }
    } else if (d.bind != null) {
      addModel(calls[d.bind].prompt.model);
    } else if (button === pause) {
      paused = !paused;
      pause.innerHTML = paused ? icon('play', 16) + t('Resume') : icon('pause', 16) + t('Pause');
      showState();
      if (!paused) refresh();
    } else if (
      button === clear &&
      confirm(t('Clear the server log? Your chats and scenarios will be preserved.'))
    ) {
      clearing = clear.disabled = true;
      try {
        await api('debug/clear', {});
        version = undefined;
        calls = [];
        render();
        notify(t('Log cleared'));
      } catch (error) {
        notify(error.message);
      } finally {
        clearing = false;
        clear.disabled = !calls.length;
      }
    }
  };
  refresh();
  const timer = setInterval(refresh, 2000);
  return () => clearInterval(timer);
}
