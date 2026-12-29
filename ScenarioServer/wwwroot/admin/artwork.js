import { t } from './i18n.js';
import { api, esc, names, options } from './common.js';
import { showDialog } from './dialog.js';
import { icon } from './icons.js';
import { configureComfy, suggestModels } from './comfyui.js';

export function artButton(characters) {
  return `<div class="art-controls">
    ${characters ? `<label>${t('Include character prompt')}<select data-art-character>
      ${options(names(characters), null, t('No character'))}</select></label>` : ''}
    <button class="writer-button" type="button" data-art>${icon('spark', 17)}${t('AI artwork')}</button>
  </div>`;
}

function delay(ms, signal) {
  return new Promise((resolve) => {
    const finish = () => {
      clearTimeout(timer);
      signal.removeEventListener('abort', finish);
      resolve();
    };
    const timer = setTimeout(finish, ms);
    signal.addEventListener('abort', finish, { once: true });
  });
}

export function setupArtwork(parent, data, owner, images, gallery) {
  parent.querySelector('[data-art]').onclick = () => {
    const actor = parent.querySelector('[data-art-character]')?.value;
    const character = actor && Object.hasOwn(data.characters, actor) ? data.characters[actor] : null;
    const source = [
      parent.elements.prompt.value.trim(),
      !gallery && owner.appearance,
      character && character.systemPrompt,
      character && character.appearance,
    ].filter(Boolean).join('\n\n');
    const subject = gallery ? 'Role-playing scenario, depict the setting and mood.' : 'Character illustration with a clear face and distinctive appearance.';
    openArtwork({ source, subject, name: parent.elements.name.value, gallery, images });
  };
}

function openArtwork({ source, subject, name, gallery, images }) {
  let picture, preview, working = false, configured = false;
  const controller = new AbortController();
  const { signal } = controller;
  const fields = `<div class="art-preview">
      <img hidden alt="${t('Generated image')}">
      <div class="art-placeholder">${icon('scene', 36)}</div>
      <p role="status">${t('Loading…')}</p>
    </div>
    <div class="art-editor">
      <div class="writer-actions"><label for="art-prompt">${t('English image prompt')}</label>
        <button type="button" class="link" data-draft>${icon('spark', 15)}${t('Rewrite from description')}</button></div>
      <textarea id="art-prompt" name="description" rows="5" maxlength="20000" placeholder="${t('Enter an English prompt or use the description.')}"></textarea>
      <div class="art-controls">
        <label>${t('Use as')}<select name="target">
          <option value="portrait">${t('Portrait')}</option><option value="banner">${t('Banner')}</option>
          ${gallery ? `<option value="gallery">${t('Gallery · full image')}</option>` : ''}
        </select></label>
        <button type="button" class="outline" data-render>${icon('refresh', 16)}${t('Generate again')}</button>
      </div>
      <p data-target-hint></p>
      <details class="art-source"><summary>${t('Prompt model and source')}</summary>
        <label>${t('Open WebUI model')}<input name="model" list="art-picker-models" maxlength="512"></label>
        <datalist id="art-picker-models"></datalist>
        <p class="prose">${esc(source || t('No description yet.'))}</p>
      </details>
      <button class="link" type="button" data-connect hidden>${t('Configure ComfyUI')}</button>
    </div>`;
  const form = showDialog(t('AI artwork'), fields, t('Use image'), async () => {
    if (!picture || working) return false;
    return target.value === 'gallery' ? gallery.add(picture) : images.use(target.value, picture);
  });
  const dialog = form.closest('dialog');
  dialog.classList.add('art-dialog');
  const { description, target, model } = form.elements;
  const img = form.querySelector('img');
  const status = form.querySelector('[role=status]');
  const error = form.querySelector('[role=alert]');
  const submit = form.querySelector('[type=submit]');
  const rewrite = form.querySelector('[data-draft]');
  const render = form.querySelector('[data-render]');
  const connect = form.querySelector('[data-connect]');
  const details = form.querySelector('details');
  const hint = form.querySelector('[data-target-hint]');
  const updateHint = () => {
    hint.textContent = target.value === 'gallery' ? t('Keep the full frame without cropping.') : t('Position and zoom the image in the next step.');
  };
  target.onchange = updateHint;
  updateHint();
  dialog.addEventListener('close', () => {
    controller.abort();
    if (preview) URL.revokeObjectURL(preview);
  }, { once: true });

  function controls() {
    submit.disabled = working || !picture;
    render.disabled = working || !configured || !description.value.trim();
    render.lastChild.textContent = picture ? t('Generate again') : t('Generate');
    rewrite.disabled = working || !configured || !source;
    model.disabled = description.disabled = working;
    connect.hidden = configured || working;
    form.querySelector('.art-preview').classList.toggle('generating', working);
  }
  description.oninput = controls;
  async function run(action) {
    if (working) return;
    working = true;
    error.hidden = true;
    controls();
    try { await action(); }
    catch (reason) {
      if (!signal.aborted) {
        status.textContent = '';
        error.textContent = reason.message + (reason.upstreamStatus ? ' (HTTP ' + reason.upstreamStatus + ')' : '');
        error.hidden = false;
      }
    } finally { working = false; controls(); }
  }
  async function generate() {
    status.textContent = t('Sending to ComfyUI…');
    const { data: job } = await api('comfyui/jobs', { prompt: description.value.trim() }, null, 'POST', signal);
    status.textContent = t('Waiting for ComfyUI…');
    while (!signal.aborted) {
      const { data } = await api('comfyui/jobs/' + job.id, undefined, null, 'GET', signal);
      if (data instanceof Blob) {
        const bitmap = await createImageBitmap(data).catch(() => { throw new Error(t('Could not read the image.')); });
        const dimensions = bitmap.width + ' × ' + bitmap.height;
        bitmap.close();
        if (signal.aborted) return;
        if (preview) URL.revokeObjectURL(preview);
        preview = URL.createObjectURL(data);
        img.src = preview;
        picture = data;
        img.hidden = false;
        form.querySelector('.art-placeholder').hidden = true;
        status.textContent = dimensions;
        return;
      }
      if (signal.aborted) return;
      await delay(1600, signal);
    }
  }
  async function translate() {
    if (!model.value.trim()) {
      details.open = true;
      status.textContent = t('Choose a model and use Rewrite from description.');
      return;
    }
    status.textContent = t('Writing the English prompt…');
    const { data } = await api('open-webui/write', {
      kind: 'artwork', model: model.value.trim(), description: source,
      context: [subject, name].filter(Boolean).join(' '), language: 'en',
    }, null, 'POST', signal);
    if (signal.aborted) return;
    description.value = data.description;
    await generate();
  }
  async function start() {
    const { data } = await api('comfyui', undefined, null, 'GET', signal);
    configured = data.configured;
    if (!configured) {
      status.textContent = t('Connect ComfyUI to generate artwork.');
      return;
    }
    model.value = data.model || '';
    if (!model.value) await suggestModels(model, signal).catch(() => {});
    else model.addEventListener('focus', () => suggestModels(model, signal).catch(() => {}), { once: true });
    if (signal.aborted) return;
    if (source) await translate();
    else status.textContent = t('Enter an English prompt to generate an image.');
  }
  render.onclick = () => run(generate);
  rewrite.onclick = () => run(translate);
  connect.onclick = () => configureComfy(() => run(start));
  run(start);
}
