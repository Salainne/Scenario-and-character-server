import { api, esc } from './common.js';
import { showDialog } from './dialog.js';
import { icon } from './icons.js';
import { t } from './i18n.js';

const endpoint = 'character-sheet/products';

function enlarge(button) {
  const doc = button.ownerDocument;
  const dialog = doc.createElement('dialog');
  dialog.className = 'product-preview';
  dialog.setAttribute('aria-label', button.title);
  dialog.innerHTML = `<div class="modal-head"><h2>${esc(button.title)}</h2>
    <button class="mini" aria-label="${t('Close')}">${icon('close', 20)}</button></div>`;
  dialog.append(button.querySelector('img').cloneNode());
  dialog.onclick = event => {
    if (event.target === dialog || event.target.closest('button')) dialog.close();
  };
  dialog.onclose = () => dialog.remove();
  doc.body.append(dialog);
  dialog.showModal();
}

// Fetch only visible products through the authenticated admin client. Each view owns its blob URLs.
export function productImages(root) {
  const controller = new AbortController();
  const live = new Map();
  const observer = new root.ownerDocument.defaultView.IntersectionObserver(entries => {
    for (const { target, isIntersecting } of entries) {
      if (!isIntersecting) continue;
      observer.unobserve(target);
      const entry = live.get(target);
      if (entry) load(target, entry);
    }
  }, { rootMargin: '150px' });

  async function load(host, entry) {
    try {
      const { data } = await api('character-sheet/images/' + entry.key, undefined, null, 'GET', controller.signal);
      if (live.get(host) !== entry) return;
      const button = host.ownerDocument.createElement('button');
      button.type = 'button';
      button.className = 'product-photo';
      button.title = host.dataset.photo;
      button.setAttribute('aria-label', t('View image · {name}', { name: button.title }));
      button.innerHTML = '<img alt="">';
      button.onclick = () => enlarge(button);
      entry.url = URL.createObjectURL(data);
      button.firstChild.src = entry.url;
      await button.firstChild.decode();
      if (live.get(host) === entry) host.append(button);
    } catch { /* The original slot icon remains available. */ }
  }

  function show(host, key, revision) {
    const old = live.get(host);
    if (old?.key === key && old?.revision === revision) return;
    if (old?.url) URL.revokeObjectURL(old.url);
    host.querySelector('.product-photo')?.remove();
    observer.unobserve(host);
    live.delete(host);
    if (!key) return;
    live.set(host, { key, revision });
    observer.observe(host);
  }

  function dispose() {
    controller.abort();
    observer.disconnect();
    for (const entry of live.values()) if (entry.url) URL.revokeObjectURL(entry.url);
    live.clear();
  }
  return { show, dispose };
}

// The list owns the image URL. Mirror its button even if drawing finishes while editing.
export function setupProductEditor(form, character, kind, card) {
  const outfit = kind === 'outfits';
  const fields = form.querySelector('.fields');
  const details = document.createElement('div');
  details.className = 'product-details';
  details.append(...fields.children);
  fields.classList.add('product-editor');
  fields.innerHTML = `<div class="product-art">
    <div data-photo class="tile ${outfit ? 'dusk' : 'day'}">
      <span>${icon(outfit ? 'hanger' : 'shirt', 52)}${t('No image yet')}</span>
    </div>
    <p>${t('Saved image')}</p>
  </div>`;
  fields.append(details);

  const dialog = form.closest('dialog');
  const source = card?.querySelector('[data-photo]');
  if (source) {
    const preview = fields.querySelector('[data-photo]');
    function sync() {
      const photo = source.querySelector('.product-photo')?.cloneNode(true);
      preview.querySelector('.product-photo')?.remove();
      if (photo) {
        photo.onclick = () => enlarge(photo);
        preview.append(photo);
      }
    }
    const observer = new MutationObserver(sync);
    observer.observe(source, { childList: true });
    dialog.addEventListener('close', () => observer.disconnect(), { once: true });
    sync();
  }
  if (outfit) setupLayerImages(form, character);
}

function setupLayerImages(form, character) {
  const images = productImages(form);
  const controller = new AbortController();
  form.closest('dialog').addEventListener('close', () => {
    controller.abort();
    images.dispose();
  }, { once: true });

  const keys = new Map();
  function update(select) {
    const host = select.parentElement.querySelector('[data-photo]');
    const id = select.value.startsWith('item:') ? select.value.slice(5) : null;
    host.dataset.photo = select.selectedOptions[0]?.textContent ?? '';
    host.firstElementChild.innerHTML = icon(select.value === 'random' ? 'shuffle' : 'shirt', 18);
    images.show(host, keys.get(id));
  }

  // New rows come from the layer template. Only fixed choices have a known image.
  form.addEventListener('change', ({ target }) => {
    if (target.matches('.outfit-slot select')) update(target);
  });
  form.addEventListener('click', ({ target }) => {
    const remove = target.closest('[data-layer-action="remove"]');
    if (remove) images.show(remove.closest('.layer-row').querySelector('[data-photo]'), null);
  }, true);
  form.querySelectorAll('.outfit-slot select').forEach(update);
  const query = new URLSearchParams({ character, kind: 'wardrobe' });
  api(endpoint + '?' + query, undefined, null, 'GET', controller.signal).then(({ data }) => {
    if (controller.signal.aborted) return;
    for (const item of data.items) if (item.image) keys.set(item.id, item.image);
    form.querySelectorAll('.outfit-slot select').forEach(update);
  }).catch(() => { /* Keep the editor usable without illustrations. */ });
}

export function mountProducts(root, character, kind, notify) {
  const all = root.querySelector('[data-draw-all]');
  const progress = root.querySelector('[data-art-progress]');
  const cards = new Map([...root.querySelectorAll('.product-card')].map(card => [card.dataset.id, card]));
  const images = productImages(root);
  const preference = 'scenebook.sheet.model.' + character;
  const controller = new AbortController();
  const { signal } = controller;
  const query = new URLSearchParams({ character, kind });
  let current, timer, requestNumber = 0;
  const busy = item => ['queued', 'writing', 'drawing'].includes(item.stage);

  function display(data) {
    current = data;
    const pending = data.items.filter(busy).length;
    const failed = data.items.filter(item => item.stage === 'failed').length;
    const available = data.items.filter(item => item.available).length;
    all.disabled = !available || pending > 0;
    all.title = available ? '' : t('No matching garments for this outfit.');
    const ready = data.items.filter(item => item.image && !busy(item)).length;
    progress.hidden = !pending && !failed;
    progress.querySelector('span').textContent = [
      t('{ready} of {total} illustrated', { ready, total: available }),
      pending && t('{count} in progress', { count: pending }),
      failed && t('{count} failed', { count: failed })
    ].filter(Boolean).join(' · ');
    const bar = progress.querySelector('progress');
    bar.max = available || 1;
    bar.value = ready;
    bar.hidden = !pending;
    for (const item of data.items) {
      const card = cards.get(item.id);
      if (!card) continue;
      const draw = card.querySelector('[data-draw]');
      const state = card.querySelector('[data-draw-state]');
      draw.disabled = busy(item) || !item.available;
      const label = !item.available ? t('No matching garments for this outfit.') :
        item.image ? t('Redraw with AI') : t('Draw with AI');
      draw.title = label;
      draw.setAttribute('aria-label', label + ' · ' + card.dataset.name);
      draw.onclick = () => choose(item);
      card.classList.toggle('drawing', busy(item));
      const failed = item.stage === 'failed';
      state.hidden = !failed && !busy(item) && item.available;
      state.disabled = !failed;
      state.textContent = state.hidden ? '' : !item.available ? t('No matching garments for this outfit.') :
        failed ? t('Drawing failed · Show error') :
        item.stage === 'drawing' ? t('Waiting for ComfyUI…') :
        item.stage === 'writing' ? t('Writing the English prompt…') : t('Queued for drawing…');
      state.onclick = () => api('character-sheet/jobs/' + item.job).catch(error => notify(error.message));
      images.show(card.querySelector('[data-photo]'), item.image, item.stage === 'ready' ? item.job : null);
    }
    if (pending) timer = setTimeout(refresh, 1800);
  }

  async function refresh() {
    const number = ++requestNumber;
    try {
      const { data } = await api(endpoint + '?' + query, undefined, null, 'GET', signal);
      if (!signal.aborted && number === requestNumber) display(data);
    } catch (error) {
      if (!signal.aborted && number === requestNumber) {
        notify(error.message);
        if (!error.status || error.status >= 500) timer = setTimeout(refresh, 5000);
      }
    }
  }

  async function start(item, model, force) {
    const { data } = await api(endpoint + '/render', { character, kind, model, id: item?.id, all: !item, force });
    if (signal.aborted) return;
    try { localStorage.setItem(preference, model); } catch { /* Model choice is optional. */ }
    clearTimeout(timer);
    ++requestNumber;
    display(data);
    notify(t('Image request accepted.'));
  }

  function choose(item) {
    if (!current.connected) return notify(t('Connect Open WebUI and ComfyUI in Settings to generate images.'));
    const models = current.models;
    if (!models.length) return notify(t('Link a model to this character or set a prompt model in ComfyUI settings.'));
    if (item && !item.image && models.length === 1) {
      const draw = cards.get(item.id).querySelector('[data-draw]');
      draw.disabled = true;
      return start(item, models[0], false).catch(error => { draw.disabled = false; notify(error.message); });
    }
    let selected;
    try { selected = localStorage.getItem(preference); } catch { /* Optional. */ }
    const items = current.items.filter(row => row.available);
    const missing = items.filter(row => !row.image).length;
    const title = item ? (item.image ? t('Redraw with AI') : t('Draw with AI')) : t('Draw all');
    const form = showDialog(title, `<p>${item ? esc(cards.get(item.id).dataset.name) :
      t('The whole list contains {count} drawable items. Each image is generated separately.', { count: items.length })}</p>
      ${kind === 'outfits' ? `<p>${t('Random layers use a stable example from the wardrobe.')}</p>` : ''}
      <label>${t('Open WebUI model')}<select name="model" required>
      ${models.length > 1 ? `<option value="">${t('Choose a model')}</option>` : ''}
      ${models.map(id => `<option value="${esc(id)}" ${id === selected ? 'selected' : ''}>${esc(id)}</option>`).join('')}
      </select></label>
      ${!item && missing < items.length ? `<label class="product-replace"><input type="checkbox" name="replace">
        ${t('Also redraw existing images')}</label>` : ''}`,
      title, f => start(item, f.elements.model.value, !!item || !!f.elements.replace?.checked));
    if (!item) {
      const replace = form.elements.replace;
      const submit = form.querySelector('button[type=submit]');
      function count() {
        const total = replace?.checked ? items.length : missing;
        submit.textContent = t('Draw images ({count})', { count: total });
        submit.disabled = !total;
      }
      if (replace) replace.onchange = count;
      count();
    }
  }
  all.onclick = () => choose();
  refresh();
  return () => {
    controller.abort();
    clearTimeout(timer);
    images.dispose();
  };
}
