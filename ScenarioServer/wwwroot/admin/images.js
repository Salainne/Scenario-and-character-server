import { t, labels } from './i18n.js';
import { api, esc } from './common.js';
import { icon } from './icons.js';
import { cropImage } from './crop.js';

const files = new Map();
const types = labels({ portrait: 'Portrait', banner: 'Banner' });
export const storedImage = (id, css = '') => `<img hidden class="${css}" alt="" data-image="${esc(id)}">`;

// Templates, active chats and archives each carry their own image references.
export function sceneArtwork(scene, symbol, tone = 'night') {
  const banner = scene.banner ? storedImage(scene.banner, 'scene-strip') : '';
  const portrait = scene.portrait ? storedImage(scene.portrait, 'custom-avatar') : '';
  const badge = symbol || portrait
    ? `<span class="tile ${tone} scene-emblem">${symbol ? icon(symbol, 22) : ''}${portrait}</span>`
    : '';
  return banner + badge;
}

export function scenePreview(scene) {
  return scene.banner || scene.portrait ? `<div class="scene-preview">${sceneArtwork(scene)}</div>` : '';
}

function imageFile(id) {
  if (!/^[0-9a-f]{64}$/.test(id)) return Promise.reject(new Error(t('Could not read the image.')));
  if (!files.has(id))
    files.set(
      id,
      api('images/' + id)
        .then(({ data }) => ({ blob: data, url: URL.createObjectURL(data) }))
        .catch((error) => {
          files.delete(id);
          throw error;
        }),
    );
  return files.get(id);
}

export function loadImages(root) {
  for (const img of root.querySelectorAll('img[data-image]')) {
    const id = img.dataset.image;
    imageFile(id)
      .then(({ url }) => {
        if (img.dataset.image === id) {
          img.src = url;
          img.hidden = false;
        }
      })
      .catch(() => { /* Keep the placeholder if an image is unavailable. */ });
  }
}

export function imageFields(owner) {
  return `<section class="image-fields">${Object.entries(types)
    .map(
      ([key, label]) =>
        `<div><h3>${label}</h3><div class="image-picker ${key}-picker">
      ${icon('camera', 24)}${storedImage(owner[key] || '')}
      <label><input type="file" name="${key}" accept="image/png,image/jpeg,image/webp" aria-label="${t('Choose')} ${label.toLowerCase()}">
        <span>${t('Choose image')}</span></label></div>
      <div class="image-actions" ${owner[key] ? '' : 'hidden'}>
        <button type="button" class="link" data-crop="${key}" aria-label="${t('Adjust crop')} – ${label}">${t('Adjust crop')}</button>
        <button type="button" class="link" data-reset="${key}" aria-label="${t('Remove image')} – ${label}">${t('Remove image')}</button>
      </div></div>`,
    )
    .join('')}<p>${t('PNG, JPG or WebP up to 12 MB. Choose an image to position and zoom it.')}</p></section>`;
}

export function prepareImages(form, owner) {
  const changes = {};
  const editors = {};
  const dialog = form.closest('dialog');
  for (const key of Object.keys(types)) {
    const field = form.elements[key];
    const adjust = form.querySelector(`[data-crop="${key}"]`);
    const image = field.closest('.image-picker').querySelector('img');
    if (!owner[key]) delete image.dataset.image;
    let preview;

    function releasePreview() {
      if (preview) URL.revokeObjectURL(preview);
      preview = undefined;
    }
    dialog.addEventListener('close', releasePreview, { once: true });

    async function edit(file, view) {
      const crop = await cropImage(file, key === 'portrait', view);
      if (!crop || !dialog.open || !form.isConnected) return false;
      changes[key] = crop;
      delete image.dataset.image;
      releasePreview();
      preview = URL.createObjectURL(crop.blob);
      image.src = preview;
      image.hidden = adjust.parentElement.hidden = false;
      return true;
    }
    editors[key] = edit;

    field.onchange = () => {
      const file = field.files[0];
      field.value = ''; // Allow choosing the same file again after cancelling.
      if (file) edit(file);
    };
    adjust.onclick = () => {
      const crop = changes[key];
      edit(crop?.original ?? imageFile(owner[key]).then(({ blob }) => blob), crop?.view);
    };
    form.querySelector(`[data-reset="${key}"]`).onclick = () => {
      releasePreview();
      delete image.dataset.image;
      image.removeAttribute('src');
      image.hidden = adjust.parentElement.hidden = true;
      changes[key] = null;
    };
  }
  loadImages(form);
  async function save() {
    const updated = { portrait: owner.portrait, banner: owner.banner };
    for (const [key, crop] of Object.entries(changes)) {
      updated[key] = crop ? (await api('images', crop.blob)).data.id : undefined;
    }
    return updated;
  }
  return { save, use: (key, file) => editors[key](file) };
}
