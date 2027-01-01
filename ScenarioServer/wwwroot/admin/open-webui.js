import { api, esc } from './common.js';
import { showDialog } from './dialog.js';
import { t } from './i18n.js';

const endpoint = 'open-webui';

export function setupModelTools(form) {
  const { id, useModelTools, enableWebSearch } = form.elements;
  const panel = form.querySelector('[data-model-tools]');
  const check = panel.querySelector('button');
  const status = panel.querySelector('[role=status]');
  let attempt = 0;

  function reset() {
    attempt++;
    panel.hidden = !useModelTools.checked;
    check.disabled = !id.value.trim();
    status.replaceChildren();
    status.classList.remove('warning');
  }

  async function refresh() {
    reset();
    if (panel.hidden || check.disabled) return;
    const current = attempt;
    check.disabled = true;
    status.textContent = t('Loading…');
    try {
      const { data } = await api(endpoint + '/model-tools', {
        model: id.value.trim(), enableWebSearch: enableWebSearch.checked,
      });
      if (current !== attempt) return;
      const groups = [
        [t('Tools'), data.toolIds],
        [t('Skills'), data.skillIds],
        [t('Filters'), data.filterIds],
        [t('Features'), Object.keys(data.features)],
      ];
      status.innerHTML = `<dl>${groups.map(([label, ids]) =>
        `<dt>${label}</dt><dd>${esc(ids.join(' · ') || '—')}</dd>`).join('')}</dl>`;
      if (!data.webSearchAvailable) {
        status.insertAdjacentHTML('beforeend', `<p>${t('This model has web search disabled in Open WebUI.')}</p>`);
      }
    } catch (error) {
      if (current !== attempt) return;
      status.classList.add('warning');
      status.textContent = error.upstreamStatus
        ? t('Could not read /api/models (HTTP {code}). Check the API key permissions.', { code: error.upstreamStatus })
        : error.message;
    } finally {
      if (current === attempt) check.disabled = !id.value.trim();
    }
  }

  check.onclick = refresh;
  id.addEventListener('input', reset);
  useModelTools.onchange = enableWebSearch.onchange = refresh;
  refresh();
}

export function setupWebUiSettings(form) {
  const status = form.querySelector('.webui-connection [role=status]');
  async function refresh() {
    try {
      const { data } = await api(endpoint);
      status.textContent = data.configured
        ? t('Connection saved for {url}', { url: data.url })
        : t('Connect a user account to start chats from Scenebook.');
    } catch (error) {
      status.textContent = error.message;
    }
  }
  form.querySelector('#configure-webui').onclick = () => configureWebUi(refresh);
  refresh();
}

function configureWebUi(onSaved) {
  const form = showDialog(t('Open WebUI connection'), `
    <label>${t('Server URL')}<input type="url" name="url" autocomplete="off" placeholder="http://localhost:3000" required></label>
    <p class="hint">${t('Use the base address reachable from Scenebook and your browser, without /api.')}</p>
    <label>${t('Open WebUI API key')}<input type="password" name="apiKey" autocomplete="new-password" required></label>
    <p class="hint" data-secret></p>
    <label>${t('Scenario filter ID (optional)')}<input name="filterId" autocomplete="off" maxlength="200"></label>
    <p class="hint">${t('Leave blank for the standard Scenebook filter. Only switchable filters need an ID here.')}</p>
    <p role="status">${t('Loading…')}</p>`, t('Save connection'), async (f) => {
    const { url, apiKey, filterId } = f.elements;
    await api(endpoint, { url: url.value.trim(), apiKey: apiKey.value.trim(), filterId: filterId.value.trim() }, null, 'PUT');
    apiKey.value = '';
    onSaved();
  }, async () => {
    await api(endpoint, undefined, undefined, 'DELETE');
    onSaved();
  }, true, t('Remove the saved connection? Existing chats will remain.'));
  const status = form.querySelector('[role=status]');
  const remove = form.querySelector('[data-delete]');
  const submit = form.querySelector('[type=submit]');
  remove.textContent = t('Disconnect');
  remove.hidden = true;
  submit.disabled = true;
  const { url, apiKey, filterId } = form.elements;
  url.disabled = apiKey.disabled = filterId.disabled = true;
  api(endpoint).then(({ data }) => {
    url.value = data.url || '';
    filterId.value = data.filterId || '';
    status.hidden = true;
    remove.hidden = !data.configured;
    apiKey.required = !data.configured;
    url.oninput = () => { apiKey.required = !data.configured || url.value.trim() !== data.url; };
    form.querySelector('[data-secret]').textContent = data.configured
      ? t('A key is saved. Leave blank to keep it. A new URL requires a new key.')
      : t('New chats belong to the account that owns this key. Paste the key without Bearer.');
  }).catch((error) => { status.textContent = error.message; }).finally(() => {
    url.disabled = apiKey.disabled = filterId.disabled = submit.disabled = false;
  });
}

function resultText({ state, model, chatId, suggestion }) {
  if (state === 'model') {
    if (chatId) return t('Open WebUI could not find “{model}” or its base model. The chat already exists. Check the model settings in Open WebUI.', { model });
    const note = t('No chat was created. Check the exact ID “{model}” in Models and the account’s access.', { model });
    return suggestion ? note + ' ' + t('Check whether “{id}” is the right ID.', { id: suggestion }) : note;
  }
  return ({
    models: t('Could not check the model list. No chat was created. Check the Open WebUI connection.'),
    approval: t('Open the chat in Open WebUI to review a tool request.'),
    started: t('The first reply is saved. Continue the conversation in Open WebUI.'),
    folder: t('Could not open or create the private folder. No chat was created. Check folder permissions and access to /api/v1/folders/.'),
    placement: t('Open WebUI did not confirm the requested folder. Check the empty chat before trying again.'),
    create: t('Could not confirm chat creation. Check the URL, API permissions and chat list before trying again.'),
    bind: t('The chat exists, but Scenebook could not attach the selected scenario. No message was sent.'),
    complete: t('The chat exists, but the first completion failed or timed out. Check this chat before starting another.'),
    verify: t('The chat exists, but its first reply could not be verified. Check the chat and API read access.'),
    filter: t('A reply was saved, but Scenebook saw no prompt request for this model. Check the scenario filter and Debug.'),
  })[state];
}

export function startScenario(data, scenario, character, preview) {
  const title = scenario == null ? t('Daily routine') : data.scenarios[scenario]?.name || scenario;
  const selection = { scenario, routineOnly: scenario == null, character, ...preview };
  const actor = data.characters[character]?.name || character;
  const opening = preview && t('Opening for {name} · {date} at {time} ({zone})', {
    name: actor, date: preview.localDate, time: preview.localTime, zone: data.timeZone,
  });
  const hint = preview
    ? t('The opening uses the preview date and time. The chat uses the API key owner’s profile and the normal weather settings.')
    : t('The chat belongs to the API key owner. Opening details use the current time and weather. Sample profile values stay in the preview.');
  let choices = [];
  let finished = false;
  const form = showDialog(t('Start scenario'), `<h3>${esc(title)}</h3>
    ${opening ? `<p data-opening>${esc(opening)}</p>` : ''}
    <p role="status">${t('Loading…')}</p>
    <p class="warning" data-model-warning hidden></p>
    <button class="outline" type="button" data-connect hidden>${t('Open WebUI connection')}</button>
    <label hidden>${t('Character and Open WebUI model')}<select name="model" required></select></label>
    <strong data-destination hidden></strong>
    <p data-hint hidden>${esc(hint)}</p>`,
    t('Start scenario'), async () => {
      if (finished) return;
      const choice = choices.find((c) => c.model === model.value);
      if (!choice) return false;
      status.textContent = t('Starting the chat and waiting for the first reply…');
      submit.disabled = true;
      let result;
      try {
        result = (await api(endpoint + '/start', { ...selection, model: choice.model, character: choice.character })).data;
      } catch (error) {
        status.textContent = '';
        submit.disabled = false;
        throw error;
      }
      finished = true;
      const note = resultText(result);
      fields.innerHTML = `<h3>${esc(title)}</h3>
        <p role="status" class="${result.state === 'started' ? '' : 'warning'}">${esc(note)}${result.status ? ' (HTTP ' + esc(result.status) + ')' : ''}</p>
        ${result.url ? `<a href="${esc(result.url)}" target="_blank" rel="noopener noreferrer">${t('Open chat in Open WebUI')} ↗</a>
        <p class="hint">${esc(choice.model)} · ${esc(result.chatId)}</p>` : ''}`;
      submit.textContent = t('Close');
      submit.disabled = false;
      form.querySelector('footer [data-close]').hidden = true;
      return false;
    });
  const fields = form.querySelector('.fields');
  fields.classList.add('webui-fields');
  const status = fields.querySelector('[role=status]');
  const connect = fields.querySelector('[data-connect]');
  const warning = fields.querySelector('[data-model-warning]');
  const destination = fields.querySelector('[data-destination]');
  const model = form.elements.model;
  const submit = form.querySelector('[type=submit]');
  connect.onclick = () => configureWebUi(load);
  async function load() {
    submit.disabled = true;
    model.disabled = true;
    destination.hidden = warning.hidden = connect.hidden = true;
    model.parentElement.hidden = fields.querySelector('[data-hint]').hidden = true;
    status.textContent = t('Loading…');
    try {
      const { data: options } = await api(endpoint + '/options', selection);
      choices = options.choices;
      connect.hidden = !!options.url;
      if (!options.url) {
        status.textContent = t('Connect Open WebUI to start a chat.');
        return;
      }
      if (options.modelCheck === 'failed') {
        status.textContent = resultText({ state: 'models' }) + (options.status ? ' (HTTP ' + options.status + ')' : '');
        connect.hidden = false;
        return;
      }
      status.textContent = options.url;
      if (options.modelCheck === 'restricted') {
        warning.textContent = choices.some(c => data.models[c.model]?.useModelTools)
          ? t('Tool-enabled models require read access to /api/models. Check the API key before starting.')
          : t('Cannot read /api/models. Verify the exact model ID before starting to avoid an empty chat.');
        warning.hidden = false;
      } else if (options.unavailable?.length) {
        const ids = options.unavailable.map(({ model }) => '“' + model + '”').join(', ');
        const hints = options.unavailable.filter((item) => item.suggestion)
          .map((item) => t('Check whether “{id}” is the right ID.', { id: item.suggestion }));
        warning.textContent = [t('Open WebUI does not list {ids}. Check the exact spelling in Models.', { ids }), ...hints].join(' ');
        warning.hidden = false;
      }
      if (!choices.length) {
        if (options.unavailable?.length) return;
        const participant = data.scenarios[scenario]?.participants?.[character];
        if (preview && !Object.values(data.models).some(m => m.character === character))
          status.textContent = t('Link an Open WebUI model to {name} in Models.', { name: actor });
        else if (preview && scenario && !participant)
          status.textContent = t('Add {name} as a participant in this scenario.', { name: actor });
        else if (preview && options.outsideWindow)
          status.textContent = t('{name} can start between {from} and {to}. Change the time in the preview.', {
            name: actor, from: options.outsideWindow.from, to: options.outsideWindow.to,
          });
        else status.textContent = t('No model can start here now. Check Models, participants, weekdays, special days and hours.');
        return;
      }
      destination.textContent = options.folderName
        ? t('Open WebUI folder · {name}', { name: options.folderName })
        : t('Open WebUI · Outside folders');
      destination.hidden = false;
      model.replaceChildren();
      if (choices.length > 1) model.add(new Option(t('Choose a model'), ''));
      for (const choice of choices) model.add(new Option(choice.name + ' · ' + choice.model, choice.model));
      model.parentElement.hidden = fields.querySelector('[data-hint]').hidden = false;
      model.disabled = false;
      model.onchange = () => {
        submit.disabled = !model.value || (options.modelCheck === 'restricted' && !!data.models[model.value]?.useModelTools);
      };
      model.onchange();
    } catch (error) {
      status.textContent = error.message;
      connect.hidden = false;
    }
  }
  load();
}
