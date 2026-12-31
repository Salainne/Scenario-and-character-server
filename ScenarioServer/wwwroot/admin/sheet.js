import { api, esc, slots } from './common.js';
import { t } from './i18n.js';
import { icon } from './icons.js';
import { productImages } from './products.js';

const endpoint = 'character-sheet';
const lineArt = {
  head: '<path d="M4 13v-2a8 8 0 0 1 16 0v2M3 13h18v5H3zM6 18v2m12-2v2M12 3v6"/>',
  legs: '<path d="M6 3h12l2 18h-6l-2-12-2 12H4L6 3Zm0 4h12M9 3v4m6-4v4"/>',
  shoes: '<path d="M5 3h10v5l-1 4 3 2 4 1 1 3v2H3v-6l2-4V3Zm0 4h10M4 17h17M13 11l-3 1m5 1-3 1"/>',
  hands: '<path d="M7 18c-1-3-4-5-4-8a1.5 1.5 0 0 1 3 0l1 1V5a1.5 1.5 0 0 1 3 0v4-6a1.5 1.5 0 0 1 3 0v6-5a1.5 1.5 0 0 1 3 0v6-3a1.5 1.5 0 0 1 3 0v6l-2 5M7 18h10v4H7z"/>',
  ring1: '<path d="m8 5 2-3h4l2 3-4 4zM8 5h8"/><path d="M9 8a7 7 0 1 0 6 0"/>',
  ring2: '<circle cx="12" cy="14" r="7"/><path d="m8 8-2-4h12l-2 4M8 15a4 4 0 0 0 4 3"/>',
  underwear: '<path d="M2 5h20l-1 7c-4 0-7 3-7 7h-4c0-4-3-7-7-7L2 5Zm1 4h18"/>',
};

function slotCard(key, layers, photos = []) {
  const symbol = key === 'body' ? icon('shirt', 24) :
    `<svg class="icon" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor"
      stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${lineArt[key]}</svg>`;
  const illustrated = photos.some(Boolean);
  return `<div class="gear-slot${layers.length ? '' : ' vacant'}${illustrated ? ' illustrated' : ''}">
    ${illustrated ? '' : `<span class="gear-symbol">${symbol}</span>`}
    <div><h4>${slots[key]}</h4>${layers.length ? `<ol>${layers.map((item, index) =>
      `<li title="${esc(item.description || item.name)}">
        ${illustrated ? `<span class="gear-symbol" data-photo="${esc(item.name)}" data-key="${esc(photos[index])}">${symbol}</span>` : ''}
        ${esc(item.name)}</li>`).join('')}</ol>` :
      `<span>${t('Empty slot')}</span>`}</div>
  </div>`;
}

function equipment(worn, photos) {
  const column = keys => `<div class="gear-column">${keys.map(key => slotCard(key, worn[key] || [], photos?.[key])).join('')}</div>`;
  return `${column(['head', 'body', 'legs', 'shoes'])}
    <div class="sheet-portrait">
      <div class="sheet-standin">${icon('sheet', 60)}</div>
      <img alt="" hidden>
      <span class="sheet-frame"></span>
      <p class="sheet-state" role="status"></p>
    </div>
    ${column(['hands', 'ring1', 'ring2', 'underwear'])}`;
}

export function sheetDialog(item) {
  const dialog = document.createElement('dialog');
  dialog.className = 'sheet-dialog';
  dialog.setAttribute('aria-label', t('Character sheet'));
  document.body.append(dialog);
  dialog.showModal();
  const dispose = mountSheet(dialog, item.character, item.chatId);
  dialog.addEventListener('close', () => { dispose(); dialog.remove(); }, { once: true });
}

// Render into a separate same-origin window. The admin key stays in this page's API client.
function popOut(character, chatId) {
  const url = new URL('sheet.html', location.href);
  const child = window.open(url.href, '_blank', 'popup,width=1080,height=820,resizable=yes,scrollbars=yes');
  if (!child) return false;
  function attach(event) {
    if (event.origin !== location.origin || event.source !== child || event.data !== 'scenebook.sheet.ready' ||
        child.location.href !== url.href) return;
    const doc = child.document;
    doc.title = t('Character sheet') + ' · ' + t('Scenebook');
    const dispose = mountSheet(doc.querySelector('[data-window-sheet]'), character, chatId);
    child.addEventListener('pagehide', dispose, { once: true });
  }
  function close() {
    window.removeEventListener('message', attach);
    window.removeEventListener('pagehide', close);
    clearInterval(watch);
    if (!child.closed) child.close();
  }
  const watch = setInterval(() => { if (child.closed) close(); }, 1500);
  window.addEventListener('message', attach);
  window.addEventListener('pagehide', close, { once: true });
  return true;
}

if (document.querySelector('[data-window-sheet]'))
  window.opener?.postMessage('scenebook.sheet.ready', location.origin);

export function mountSheet(root, character, chatId) {
  const query = new URLSearchParams({ character });
  if (chatId) query.set('chatId', chatId);
  const detached = root.ownerDocument !== document;
  const preference = 'scenebook.sheet.model.' + character;
  const controller = new AbortController();
  const { signal } = controller;
  const read = path => api(endpoint + path, undefined, null, 'GET', signal).then(result => result.data);
  let snapshot, imageUrl, timer, images, working = false;
  root.innerHTML = `<div class="character-sheet">
    <div class="sheet-head"><div class="sheet-title"><span class="set-photo" data-photo hidden></span><div><h2>${t('Character sheet')}</h2><p></p></div></div>
      <div class="sheet-actions">
        <button type="button" class="mini" data-refresh title="${t('Refresh')}" aria-label="${t('Refresh')}">${icon('refresh')}</button>
        ${detached ? '' : `<button type="button" class="outline" data-pop>${icon('external',16)}${t('Open in a new window')}</button>`}
        ${root.tagName === 'DIALOG' ? `<button class="mini" type="button" data-dismiss aria-label="${t('Close')}">${icon('close',21)}</button>` : ''}
      </div>
    </div>
    <div class="sheet-stage" hidden></div>
    <div class="sheet-bottom" hidden>
      <div class="sheet-hair">${icon('scissors',17)}<span></span></div>
      <label>${t('Open WebUI model')}<select data-model></select></label>
      <button type="button" class="primary" data-generate>${icon('spark',17)}${t('Generate new image')}</button>
    </div>
    <p class="sheet-message" role="alert" hidden></p>
  </div>`;
  const get = selector => root.querySelector(selector);
  const stage = get('.sheet-stage');
  const message = get('[role=alert]');
  const refresh = get('[data-refresh]');
  const generate = get('[data-generate]');
  const model = get('[data-model]');
  const info = text => {
    const state = get('.sheet-state');
    if (state) state.textContent = text;
    else get('.sheet-head p').textContent = text;
  };
  function error(reason) {
    if (signal.aborted) return;
    info('');
    message.textContent = reason.message;
    message.hidden = false;
    busy(false);
  }
  function busy(value) {
    working = value;
    stage.classList.toggle('busy', value);
    refresh.disabled = value;
    model.disabled = value || snapshot?.models.length < 2;
    generate.disabled = value || !snapshot?.connected || !model.value;
  }
  function display(data) {
    snapshot = data;
    const state = data.status;
    const inline = !chatId && !detached;
    get('h2').textContent = inline ? state.outfitName || t('Current clothing') : state.name;
    get('.sheet-head p').textContent = [data.chatTitle || t('Daily routine'), state.period, !inline && state.outfitName]
      .filter(Boolean).join(' · ');
    get('.sheet-hair span').textContent = t('Hairstyle') + ' · ' + (state.hairstyle?.name || t('Unspecified'));
    get('.sheet-hair').title = state.hairstyle?.description || '';
    let selected = data.preferredModel;
    if (!selected && !chatId) {
      try { selected = localStorage.getItem(preference); } catch { /* Optional. */ }
    }
    const ids = data.models;
    model.innerHTML = (ids.length > 1 ? `<option value="">${t('Choose a model')}</option>` : '') +
      ids.map(id => `<option value="${esc(id)}">${esc(id)}</option>`).join('');
    if (ids.includes(selected)) model.value = selected;
    model.parentElement.hidden = !ids.length;
    images?.dispose();
    images = productImages(root);
    const setPhoto = get('.set-photo');
    setPhoto.replaceChildren();
    setPhoto.hidden = !data.products?.outfit;
    if (!setPhoto.hidden) {
      setPhoto.dataset.photo = t('Outfit preview · {name}', { name: state.outfitName });
      images.show(setPhoto, data.products.outfit);
    }
    stage.innerHTML = equipment(state.slots, data.products?.garments);
    for (const host of stage.querySelectorAll('[data-key]'))
      if (host.dataset.key) images.show(host, host.dataset.key);
    get('.sheet-portrait img').alt = t('Full-length portrait of {name}', { name: state.name });
    stage.hidden = get('.sheet-bottom').hidden = false;
  }
  async function picture() {
    const blob = await read('/images/' + snapshot.look);
    if (signal.aborted) return;
    const next = URL.createObjectURL(blob);
    const img = get('.sheet-portrait img');
    img.src = next;
    img.hidden = false;
    get('.sheet-standin').hidden = true;
    if (imageUrl) URL.revokeObjectURL(imageUrl);
    imageUrl = next;
    snapshot.cached = true;
    info('');
  }
  async function follow(id) {
    const job = await read('/jobs/' + id);
    if (signal.aborted) return;
    if (job.stage === 'ready') {
      await picture();
      busy(false);
      return;
    }
    info(job.stage === 'queued' ? t('Queued for drawing…') :
      job.stage === 'writing' ? t('Writing the English prompt…') : t('Waiting for ComfyUI…'));
    timer = setTimeout(() => follow(id).catch(error), 1500);
  }
  async function draw(force) {
    busy(true);
    message.hidden = true;
    info(t('Writing the English prompt…'));
    const { data } = await api(endpoint + '/render', { character, chatId, model: model.value, look: snapshot.look, force },
      null, 'POST', signal);
    if (signal.aborted) return;
    if (data.id) return follow(data.id);
    await picture();
    busy(false);
  }
  async function load() {
    busy(true);
    message.hidden = true;
    info(t('Loading…'));
    const data = await read('?' + query);
    if (signal.aborted) return;
    display(data);
    if (data.cached) await picture();
    if (signal.aborted) return;
    if (data.job) return follow(data.job);
    if (!data.connected || !data.models.length) {
      message.textContent = !data.connected ? t('Connect Open WebUI and ComfyUI in Settings to generate images.') :
        t('Link a model to this character or set a prompt model in ComfyUI settings.');
      message.hidden = false;
    } else if (!data.cached) {
      if (model.value) return draw(false);
      info(t('Choose a model to draw the character.'));
    }
    busy(false);
  }
  model.onchange = () => {
    if (!chatId) {
      try { localStorage.setItem(preference, model.value); } catch { /* Optional. */ }
    }
    busy(false);
    if (!snapshot.cached && model.value) draw(false).catch(error);
  };
  refresh.onclick = () => { if (!working) load().catch(error); };
  generate.onclick = () => { if (!working) draw(true).catch(error); };
  if (get('[data-dismiss]')) get('[data-dismiss]').onclick = () => root.close();
  if (get('[data-pop]')) get('[data-pop]').onclick = () => {
    if (!popOut(character, chatId)) {
      message.textContent = t('Allow popups for Scenebook and try again.');
      message.hidden = false;
    }
  };
  load().catch(error);
  return () => {
    controller.abort();
    images?.dispose();
    clearTimeout(timer);
    if (imageUrl) URL.revokeObjectURL(imageUrl);
  };
}
