import { api } from './common.js';
import { t } from './i18n.js';
import { showDialog } from './dialog.js';

export function setupComfySettings(form) {
  const summary = form.querySelector('#comfy-status');
  async function refresh() {
    try {
      const { data } = await api('comfyui');
      summary.textContent = data.configured
        ? t('Connection saved for {url}', { url: data.url })
        : t('Connect a local workflow to generate artwork.');
    } catch (error) { summary.textContent = error.message; }
  }
  form.querySelector('#configure-comfy').onclick = () => configureComfy(refresh);
  refresh();
}

export async function suggestModels(input, signal) {
  const { data } = await api('open-webui/models', undefined, null, 'GET', signal);
  if (!input.isConnected || signal.aborted) return;
  const list = input.list;
  list.replaceChildren(...data.models.map(({ name, id }) => new Option(name || id, id)));
  if (!input.value) {
    let saved;
    try { saved = localStorage.getItem('scenebook.writer.model.' + data.url); } catch { /* Optional. */ }
    if (data.models.some((m) => m.id === saved)) input.value = saved;
    else if (data.models.length === 1) input.value = data.models[0].id;
  }
}

export function configureComfy(onSaved) {
  let workflow, layout, load = 0;
  const form = showDialog(t('ComfyUI connection'), `
    <label>${t('Server URL')}<input type="url" name="url" required autocomplete="off" placeholder="http://localhost:8188"></label>
    <p class="hint">${t('Use an address reachable from the Scenebook server.')}</p>
    <label>${t('Open WebUI model for image prompts')}<input name="model" list="art-models" maxlength="512" placeholder="${t('Model ID')}"></label>
    <datalist id="art-models"></datalist>
    <label>${t('Workflow (API JSON)')}<input name="workflow" type="file" accept=".json,application/json"></label>
    <p class="hint" data-file>${t('Export in API format from ComfyUI. Only use workflows you trust.')}</p>
    <section class="comfy-nodes">
      <h3>${t('Workflow nodes')}</h3>
      <div class="split">
        <label>${t('Positive prompt node ID')}<input required name="promptNode" list="comfy-text-nodes" placeholder="6"></label>
        <label>${t('Input name')}<input required name="promptInput" list="comfy-fields" placeholder="text"></label>
      </div>
      <p data-node></p>
      <p>${t('The prompt replaces this field. Use {{PROMPT}} in the workflow to keep text around it.')}</p>
      <label>${t('Image output node ID')}<input name="outputNode" list="comfy-outputs" placeholder="${t('Automatic')}"></label>
      <p>${t('For example, the ID of a SaveImage node. Leave blank to use the first saved image.')}</p>
      <label class="writer-append"><input type="checkbox" name="randomSeed" checked>${t('Use a new seed for each image')}</label>
      <label>${t('Seed node ID (optional)')}<input name="seedNode" list="comfy-seeds" placeholder="${t('All numeric seed and noise_seed inputs')}"></label>
      <datalist id="comfy-text-nodes"></datalist><datalist id="comfy-fields"></datalist>
      <datalist id="comfy-outputs"></datalist><datalist id="comfy-seeds"></datalist>
    </section>
    <p role="status">${t('Loading…')}</p>`, t('Save connection'), async () => {
    if (!layout) throw new Error(t('Choose an API workflow.'));
    await api('comfyui', {
      url: url.value.trim(), model: model.value.trim(), workflow,
      promptNode: promptNode.value.trim(), promptInput: promptInput.value.trim(),
      outputNode: outputNode.value.trim(), randomSeed: randomSeed.checked,
      seedNode: randomSeed.checked ? seedNode.value.trim() : '',
    }, null, 'PUT');
    onSaved?.();
  }, async () => {
    await api('comfyui', undefined, null, 'DELETE');
    onSaved?.();
  }, true, t('Disconnect ComfyUI and remove the saved workflow? Gallery images will remain.'));
  const { url, model, workflow: file, promptNode, promptInput, outputNode, seedNode, randomSeed } = form.elements;
  const status = form.querySelector('[role=status]');
  const submit = form.querySelector('[type=submit]');
  const remove = form.querySelector('[data-delete]');
  const controller = new AbortController();
  form.closest('dialog').addEventListener('close', () => controller.abort(), { once: true });
  const { signal } = controller;
  remove.textContent = t('Disconnect');
  remove.hidden = true;
  file.disabled = submit.disabled = true;
  function showFields() {
    const node = layout?.nodes.find((n) => n.id === promptNode.value.trim());
    form.querySelector('[data-node]').textContent = node ? node.title + ' · ' + node.type : '';
    promptInput.list.replaceChildren(...(node?.fields ?? []).map((key) => new Option(key, key)));
  }
  function showNodes(value, current = {}) {
    layout = value;
    const nodes = value?.nodes ?? [];
    const choices = (input, entries) => input.list.replaceChildren(...entries.map((n) => new Option(n.title, n.id)));
    choices(promptNode, nodes.filter((n) => n.fields.length));
    choices(outputNode, [...nodes].sort((a, b) => Number(/SaveImage|PreviewImage/.test(b.type)) - Number(/SaveImage|PreviewImage/.test(a.type))));
    choices(seedNode, nodes.filter((n) => n.hasSeed));
    promptNode.value = current.promptNode ?? value?.promptNode ?? '';
    promptInput.value = current.promptInput ?? value?.promptInput ?? 'text';
    outputNode.value = current.outputNode ?? value?.outputNode ?? '';
    randomSeed.checked = current.randomSeed ?? true;
    seedNode.value = current.seedNode ?? '';
    seedNode.disabled = !randomSeed.checked;
    showFields();
    submit.disabled = !layout;
    status.textContent = layout ? t('{count} nodes loaded. Check the IDs before saving.', { count: nodes.length }) : '';
  }
  promptNode.oninput = () => {
    showFields();
    const fields = [...promptInput.list.options].map((option) => option.value);
    if (!fields.includes(promptInput.value))
      promptInput.value = ['text', 'prompt'].find((name) => fields.includes(name)) ??
        (fields.length === 1 ? fields[0] : '');
  };
  randomSeed.onchange = () => { seedNode.disabled = !randomSeed.checked; };
  api('comfyui', undefined, null, 'GET', signal).then(({ data }) => {
    url.value = data.url || '';
    model.value = data.model || '';
    suggestModels(model, signal).catch(() => { /* An explicit ID works with restricted API keys. */ });
    remove.hidden = !data.configured;
    file.required = !data.configured;
    if (data.configured) form.querySelector('[data-file]').textContent = t('A workflow is saved. Upload a new API JSON file to replace it or change the address.');
    showNodes(data.layout, data);
    file.disabled = false;
  }).catch((error) => { status.textContent = error.message; });

  file.onchange = async () => {
    const attempt = ++load;
    const picked = file.files[0];
    submit.disabled = true;
    layout = workflow = null;
    status.textContent = t('Loading…');
    try {
      if (!picked || picked.size > 2 * 1024 * 1024) throw new Error(t('Choose an API JSON file up to 2 MB.'));
      const source = await picked.text();
      const { data } = await api('comfyui/inspect', { workflow: source }, null, 'POST', signal);
      if (attempt !== load || signal.aborted) return;
      workflow = source;
      showNodes(data);
    } catch (error) {
      if (attempt === load) status.textContent = error.message;
    }
  };
}
