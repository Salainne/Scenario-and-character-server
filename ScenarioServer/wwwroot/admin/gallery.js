import { t } from './i18n.js';
import { api } from './common.js';
import { showDialog } from './dialog.js';
import { icon } from './icons.js';

export function galleryFields() {
  return `<section class="scene-gallery">
    <div class="writer-actions"><h3>${t('Scenario gallery')} <span class="count">0</span></h3>
      <button class="link" type="button" data-import>${icon('plus', 16)}${t('Add image')}</button>
      <input type="file" accept="image/png,image/jpeg,image/webp" hidden data-local-image></div>
    <p data-gallery-help></p>
    <p data-gallery-error hidden></p>
    <div class="gallery-grid"></div>
  </section>`;
}

// Re-encode without workflow metadata, preserving the complete frame and original dimensions.
async function fullImage(blob) {
  if (blob.size > 24 * 1024 * 1024 || !['image/png', 'image/jpeg', 'image/webp'].includes(blob.type))
    throw new Error(t('Choose a PNG, JPG or WebP up to 24 MB.'));
  const bitmap = await createImageBitmap(blob).catch(() => { throw new Error(t('Could not read the image.')); });
  try {
    if (bitmap.width > 8192 || bitmap.height > 8192 || bitmap.width * bitmap.height > 24000000)
      throw new Error(t('Use at most 24 megapixels and 8192 pixels per side.'));
    const canvas = document.createElement('canvas');
    canvas.width = bitmap.width;
    canvas.height = bitmap.height;
    canvas.getContext('2d').drawImage(bitmap, 0, 0);
    const png = await new Promise((resolve) => canvas.toBlob(resolve, 'image/png'));
    if (!png || png.size > 24 * 1024 * 1024) throw new Error(t('The full PNG exceeds 24 MB.'));
    return png;
  } finally { bitmap.close(); }
}

export function prepareGallery(form, scene, useCrop) {
  const panel = form.querySelector('.scene-gallery');
  const grid = panel.querySelector('.gallery-grid');
  const error = panel.querySelector('[data-gallery-error]');
  const file = panel.querySelector('[data-local-image]');
  const entries = new Map();
  const controller = new AbortController();
  const { signal } = controller;
  const path = () => 'gallery/' + encodeURIComponent(scene);
  let busy = false;

  function update() {
    panel.querySelector('.count').textContent = entries.size;
    panel.querySelector('[data-gallery-help]').textContent = scene
      ? t('Full images are saved and deleted immediately, independently of other changes.')
      : t('Full images will be saved when you create this scenario.');
  }
  function report(reason) {
    error.hidden = false;
    error.textContent = reason.message;
  }
  function remove(tile) {
    const entry = entries.get(tile);
    if (entry.url) URL.revokeObjectURL(entry.url);
    observer.unobserve(tile);
    entries.delete(tile);
    tile.remove();
    update();
  }
  function view(tile) {
    const entry = entries.get(tile);
    const preview = showDialog(t('Scenario gallery'), `<img class="gallery-preview" alt="${t('Full image')}">
      <label>${t('Use as')}<select name="target"><option value="portrait">${t('Portrait')}</option>
      <option value="banner">${t('Banner')}</option></select></label>`,
      t('Use image'), (f) => useCrop(f.elements.target.value, entry.blob),
      async () => {
        if (entry.id) await api(path() + '/' + entry.id, undefined, null, 'DELETE');
        remove(tile);
      }, true, t('Delete this gallery image permanently?'));
    preview.querySelector('img').src = entry.url;
    preview.closest('dialog').classList.add('gallery-viewer');
  }
  function loadImage(tile) {
    const entry = entries.get(tile);
    if (!entry || entry.blob || entry.loading) return;
    observer.unobserve(tile);
    entry.loading = true;
    tile.setAttribute('aria-busy', 'true');
    api(path() + '/' + entry.id, undefined, null, 'GET', signal)
      .then(({ data }) => {
        if (!signal.aborted && entries.has(tile)) showImage(tile, entry, data);
      }).catch((reason) => { if (!signal.aborted) report(reason); })
      .finally(() => {
        entry.loading = false;
        tile.removeAttribute('aria-busy');
      });
  }
  // Start loading just before the gallery scrolls into view. Keep off-screen tiles
  // keyboard accessible and allow a failed download to be retried.
  const observer = new IntersectionObserver((visible) => {
    for (const { target, isIntersecting } of visible) if (isIntersecting) loadImage(target);
  }, { root: form.querySelector('.fields'), rootMargin: '280px 0px' });
  function showImage(tile, entry, blob) {
    entry.blob = blob;
    entry.url = URL.createObjectURL(blob);
    tile.querySelector('img').src = entry.url;
    if (entry.open) view(tile);
  }
  function addTile(id, blob) {
    if (id && [...entries.values()].some((entry) => entry.id === id)) return;
    const tile = document.createElement('button');
    tile.type = 'button';
    tile.innerHTML = `<img alt="${t('View gallery image')}">`;
    const entry = { id };
    entries.set(tile, entry);
    tile.onclick = () => {
      if (entry.blob) return view(tile);
      error.hidden = true;
      entry.open = true;
      loadImage(tile);
    };
    if (blob) grid.prepend(tile);
    else grid.append(tile);
    if (blob) showImage(tile, entry, blob);
    else observer.observe(tile);
    update();
  }
  async function add(blob) {
    const png = await fullImage(blob);
    if (signal.aborted) return false;
    const id = scene ? (await api(path(), png, null, 'POST', signal)).data.id : null;
    if (signal.aborted) return false;
    addTile(id, png);
    return true;
  }
  form.closest('dialog').addEventListener('close', () => {
    controller.abort();
    observer.disconnect();
    for (const entry of entries.values()) if (entry.url) URL.revokeObjectURL(entry.url);
  }, { once: true });
  panel.querySelector('[data-import]').onclick = () => file.click();
  file.onchange = async () => {
    const picked = file.files[0];
    file.value = '';
    if (!picked || busy) return;
    error.hidden = true;
    busy = true;
    panel.querySelector('[data-import]').disabled = true;
    try { await add(picked); } catch (reason) { report(reason); }
    finally { busy = false; panel.querySelector('[data-import]').disabled = false; }
  };
  update();
  if (scene) api(path(), undefined, null, 'GET', signal).then(({ data }) => {
    if (!signal.aborted) data.forEach((id) => addTile(id));
  }).catch((reason) => { if (!signal.aborted) report(reason); });

  return {
    add,
    check() { if (busy) throw new Error(t('Wait for the gallery upload to finish.')); },
    async save(id) {
      scene = id;
      for (const [tile, entry] of entries) {
        if (entry.id) continue;
        const { data } = await api(path(), entry.blob);
        if ([...entries.values()].some((e) => e.id === data.id)) remove(tile);
        else entry.id = data.id;
      }
      update();
    },
  };
}
