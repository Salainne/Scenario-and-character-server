import { api, esc } from './common.js';
import { showDialog } from './dialog.js';
import { t } from './i18n.js';
import { icon } from './icons.js';

export function writingButton(kind) {
  return `<button type="button" class="writer-button" data-write="${kind}">
    ${icon('spark', 17)}${kind === 'activities' ? t('Suggest activities with AI') : t('Expand with AI')}</button>`;
}

export function writingField(kind, label, name, value, required = true) {
  return `<div class="writer-actions"><label for="${kind}-prompt">${label}</label>
    ${writingButton(kind)}</div>
    <textarea class="writer-text" id="${kind}-prompt" name="${name}" rows="${kind === 'scenario' ? 3 : 6}"
      ${required ? 'required' : ''}>${esc(value)}</textarea>`;
}

export function setupTextWriter(form, getContext) {
  const button = form.querySelector('[data-write]');
  const field = form.querySelector('.writer-text');
  button.onclick = () => openWriter({
    kind: button.dataset.write,
    context: getContext().map((part) => part?.trim()).filter(Boolean).join(' · '),
    description: field.value.trim(),
    apply: ([draft], append) => {
      // Append locally so a model cannot drop instructions from the existing prompt.
      field.value = append ? field.value.trimEnd() + '\n\n' + draft : draft;
      field.dispatchEvent(new Event('input', { bubbles: true }));
      field.scrollTop = append ? field.scrollHeight : 0;
    },
  });
}

function preferences(kind, context, original, directions, slot) {
  const activities = kind === 'activities';
  const garments = kind === 'garments';
  const hint = {
    garments: slot === 'body' ? t('For example, summer dresses in light linen.') :
      slot === 'legs' ? t('For example, long wool skirts.') :
        t('For example, hard-wearing work clothes in dark colours.'),
    activities: t('For example, everyday tasks for a lighthouse keeper on a windy morning.'),
    scenario: t('For example, polish the text and bring out the magic of the book on the old wooden table.'),
    character: t('For example, explain how a shipwreck in her youth shaped her fear of fog.'),
    appearance: t('For example, describe the marks left on his face and hands by years at sea.'),
  }[kind];
  return `<fieldset class="writer-inputs" disabled>
    ${context ? `<p class="writer-context">${esc(context)}</p>` : ''}
    ${original}
    ${kind === 'character' && original ? `<label class="writer-append">
      <input type="checkbox" name="appendBackstory" checked>
      ${t('Keep the original prompt and add a new backstory paragraph')}</label>` : ''}
    <div class="writer-options">
      <label>${t('Open WebUI model')}<select name="model" required></select></label>
      ${activities || garments ? `<label>${t('Count')}<input type="number" name="count" value="5" min="1" max="10" required></label>` : ''}
    </div>
    <p class="hint" data-model-note hidden></p>
    <label>${garments ? t('Garment type and details (optional)') : activities ? t('What could the character do?') : t('Writing instructions')}
      <textarea name="instructions" maxlength="4000" rows="3" placeholder="${esc(hint)}" ${original || garments ? '' : 'required'}>${esc(directions)}</textarea></label>
    ${original && kind !== 'character' ? `<p class="hint">${t('Leave blank to expand the original. Add instructions to guide a rewrite.')}</p>` : ''}
    <div${garments ? '' : ' class="split"'}>
      ${garments ? '' : `<label>${activities ? t('Length per activity') : t('Length')}
        <select name="size">
          <option value="short" ${activities ? 'selected' : ''}>${activities ? t('1 sentence') : t('1–2 sentences')}</option>
          <option value="medium" ${activities ? '' : 'selected'}>${activities ? t('2–3 sentences') : t('3–5 sentences')}</option>
          <option value="long">${activities ? t('4–5 sentences') : t('6–9 sentences')}</option>
        </select></label>`}
      <label>${t('Language')}<select name="language">
        <option value="auto">${t('Match text')}</option><option value="da">Dansk</option><option value="en">English</option>
      </select></label>
    </div>
    <p class="hint">${kind === 'character' && original
      ? t('The selected model receives the full system prompt. You can review the draft before saving.')
      : t('Open WebUI receives the text above. Review the result before adding it. No chat is created.')}</p>
  </fieldset>`;
}

function garmentDraft(item, i) {
  return `<div class="writer-item">
    <input type="checkbox" checked aria-label="${t('Include suggestion {n}', { n: i + 1 })}">
    <fieldset class="garment-draft">
      <label>${t('Name')}<input name="garmentName" required value="${esc(item.name)}"></label>
      <label>${t('Prompt text')}<textarea rows="2">${esc(item.description)}</textarea></label>
    </fieldset>
  </div>`;
}

export function openWriter({ kind, context, description, slot, garmentCategories, directions = '', apply }) {
  const garments = kind === 'garments';
  const multiple = kind === 'activities' || garments;
  const character = kind === 'character';
  const title = {
    garments: t('Create garments with AI'),
    activities: t('Suggest activities with AI'),
    scenario: t('Expand with AI'),
    character: t('Character backstory'),
    appearance: t('Physical description'),
  }[kind];
  const original = description ? `<details><summary>${character ? t('Original system prompt') : t('Original description')}</summary>
    <p class="prose">${esc(description)}</p></details>` : '';
  const controls = preferences(kind, context, original, directions, slot);
  const fields = `${controls}<p role="status">${t('Loading models…')}</p>
    <div class="writer-review" hidden>
      <div class="writer-actions"><h3>${multiple ? t('Review suggestions') : t('Review draft')}</h3>
        <button type="button" class="link" data-revise>${icon('edit', 16)}${t('Adjust request')}</button></div>
      ${garments ? `<p class="writer-context">${esc(context)}</p>` : ''}
      <div data-drafts></div>
    </div>`;
  const generate = icon('spark', 17) + t('Generate');
  const form = showDialog(title, fields, generate, () => {
    if (review.hidden) {
      // Keep Cancel usable while the model is working.
      if (!submit.disabled) requestDraft();
      return false;
    }
    if (garments) {
      const items = [...drafts.querySelectorAll('.garment-draft:not(:disabled)')].map((row) => ({
        name: row.querySelector('input').value.trim(),
        description: row.querySelector('textarea').value.trim(),
      }));
      if (!items.length) throw new Error(t('Select at least one non-empty suggestion.'));
      return apply(items);
    }
    const selected = [...drafts.querySelectorAll('textarea:enabled')].map((el) => el.value.trim());
    if (!selected.length || selected.some((s) => !s)) throw new Error(t('Select at least one non-empty suggestion.'));
    apply(selected, appendBackstory?.checked);
  });
  form.classList.add('writer');
  const controller = new AbortController();
  form.closest('dialog').addEventListener('close', () => controller.abort(), { once: true });
  const inputs = form.querySelector('fieldset');
  const review = form.querySelector('.writer-review');
  const drafts = form.querySelector('[data-drafts]');
  const submit = form.querySelector('[type=submit]');
  const status = form.querySelector('[role=status]');
  const error = form.querySelector('[role=alert]');
  const { instructions, count, size, language, appendBackstory } = form.elements;
  let model = form.elements.model;
  let preferenceKey;
  submit.disabled = true;

  function showError(reason) {
    if (controller.signal.aborted) return;
    status.hidden = true;
    error.hidden = false;
    error.textContent = reason.message + (reason.upstreamStatus ? ' (HTTP ' + reason.upstreamStatus + ')' : '');
  }

  async function loadModels() {
    try {
      const { data } = await api('open-webui/models', undefined, null, 'GET', controller.signal);
      if (controller.signal.aborted) return;
      preferenceKey = 'scenebook.writer.model.' + data.url;
      let saved;
      try { saved = localStorage.getItem(preferenceKey); } catch { /* Optional browser preference. */ }
      if (data.restricted) {
        const input = document.createElement('input');
        input.name = 'model';
        input.required = true;
        input.value = saved || '';
        model.replaceWith(input);
        model = input;
        const note = form.querySelector('[data-model-note]');
        note.hidden = false;
        note.textContent = t('Model list unavailable. Enter the exact Open WebUI model ID.');
      } else {
        if (!data.models.length) throw new Error(t('No models are available to this Open WebUI account.'));
        if (data.models.length > 1) model.add(new Option(t('Choose a model'), ''));
        for (const { id, name } of data.models)
          model.add(new Option(name && name !== id ? name + ' · ' + id : id, id));
        if (data.models.some((m) => m.id === saved)) model.value = saved;
      }
      inputs.disabled = submit.disabled = false;
      status.hidden = true;
      (model.value ? instructions : model).focus();
    } catch (reason) { showError(reason); }
  }

  function showReview(result) {
    inputs.hidden = inputs.disabled = true;
    review.hidden = false;
    const append = appendBackstory?.checked;
    const label = append ? t('New paragraph') : character ? t('New system prompt') : t('New description');
    drafts.innerHTML = garments ? result.garments.map(garmentDraft).join('') :
      multiple ? result.activities.map((item, i) => `
      <div class="writer-item">
        <input type="checkbox" checked aria-label="${t('Include suggestion {n}', { n: i + 1 })}">
        <textarea rows="2" aria-label="${t('Suggestion {n}', { n: i + 1 })}">${esc(item)}</textarea>
      </div>`).join('') :
      `<label>${label}<textarea rows="8" required>${esc(result.description)}</textarea></label>${original}`;
    if (description && !append) {
      const variables = new Set(description.match(/\{\{[^{}\n]+\}\}/g));
      const draft = drafts.querySelector('textarea');
      const warning = document.createElement('p');
      warning.className = 'warning';
      draft.parentElement.after(warning);
      draft.oninput = () => {
        const missing = [...variables].filter((variable) => !draft.value.includes(variable));
        warning.hidden = !missing.length;
        warning.textContent = t('The draft omits {variables} from the original.', { variables: missing.join(', ') });
      };
      draft.oninput();
    }
    function selection() {
      const checked = drafts.querySelectorAll('input:checked').length;
      submit.disabled = multiple && checked === 0;
      submit.textContent = garments ? t('Save selected ({count})', { count: checked })
        : multiple ? t('Add selected ({count})', { count: checked })
        : append ? t('Add paragraph') : character ? t('Use system prompt') : t('Use description');
    }
    drafts.onchange = (event) => {
      if (event.target.type !== 'checkbox') return;
      event.target.nextElementSibling.disabled = !event.target.checked;
      selection();
    };
    selection();
    form.querySelector('.fields').scrollTop = 0;
    drafts.querySelector('input, textarea').focus({ preventScroll: true });
  }

  async function requestDraft() {
    submit.disabled = inputs.disabled = true;
    submit.textContent = t('Writing…');
    status.textContent = t('Writing… You can cancel while you wait.');
    status.hidden = false;
    const payload = {
      kind, model: model.value.trim(), context, description, appendBackstory: appendBackstory?.checked,
      instructions: instructions.value.trim(), count: multiple ? count.valueAsNumber : 1,
      slot, garmentCategories, length: size?.value, language: language.value,
    };
    try {
      const { data } = await api('open-webui/write', payload, null, 'POST', controller.signal);
      if (controller.signal.aborted) return;
      try { localStorage.setItem(preferenceKey, payload.model); } catch { /* Optional browser preference. */ }
      status.hidden = true;
      showReview(data);
    } catch (reason) {
      inputs.disabled = submit.disabled = false;
      submit.innerHTML = generate;
      showError(reason);
    }
  }

  form.querySelector('[data-revise]').onclick = () => {
    review.hidden = error.hidden = true;
    drafts.replaceChildren();
    inputs.hidden = inputs.disabled = submit.disabled = false;
    submit.innerHTML = generate;
    instructions.focus();
  };
  loadModels();
}
