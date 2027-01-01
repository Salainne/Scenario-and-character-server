import { t, locale, labels } from './i18n.js';
import { icon } from './icons.js';
import {
  categoryField,
  categoryLabel,
  clothingFields,
  manageCategories,
  readClothing,
  readSlots,
  setupClothingFields,
  slotFields,
} from './clothing.js';
import { imageFields, prepareImages } from './images.js';
import { setupComfySettings } from './comfyui.js';
import { artButton, setupArtwork } from './artwork.js';
import { galleryFields, prepareGallery } from './gallery.js';
import { activities, api, dayName, esc, localNow, names, options, rows, slots, weather, weekdays } from './common.js';

import {
  automationSettings, setupAutomation, toggle, permission, periodAutomation, characterAutomation,
  timeoutSettings, setupTimeouts, readTimeouts,
} from './automation.js';
import { specialDayFields, readSpecialDays } from './calendar.js';
import { showDialog } from './dialog.js';
import { setupModelTools, setupWebUiSettings, startScenario } from './open-webui.js';
import { openWriter, setupTextWriter, writingButton, writingField } from './writing.js';
export { showDialog };

const entity = labels({
  characters: 'character',
  periods: 'period',
  default: 'default',
  wardrobe: 'garment',
  hairstyles: 'hairstyle',
  outfits: 'outfit',
  scenarios: 'scenario',
  models: 'model',
});
const text = (label, name, value, attrs = 'required') =>
  `<label>${label}<input name="${name}" value="${esc(value)}" ${attrs}></label>`;
const area = (label, name, value, lines = 3, attrs = 'required') =>
  `<label>${label}<textarea name="${name}" rows="${lines}" ${attrs}>${esc(value)}</textarea></label>`;
const select = (label, name, values, value, empty) =>
  `<label>${label}<select name="${name}" ${empty == null ? 'required' : ''}>${options(values, value, empty)}</select></label>`;

function dayFields(rule) {
  return `<fieldset class="week-picker"><legend>${t('Days of the week')}</legend>
    <div class="week-presets">
      <button type="button" data-days="all">${t('Every day')}</button>
      <button type="button" data-days="work">${t('Weekdays')}</button>
      <button type="button" data-days="weekend">${t('Weekend')}</button>
    </div>
    <div class="week-days">${weekdays.map((day) => `<label title="${dayName(day, 'long')}">
      <input type="checkbox" name="weekdays" value="${day}" aria-label="${dayName(day, 'long')}" ${!rule.weekdays || rule.weekdays.includes(day) ? 'checked' : ''}>
      <span>${dayName(day)}</span></label>`).join('')}</div>
    <p>${t('For times spanning midnight, select the day the time window starts.')}</p>
  </fieldset>`;
}

function readDays(values) {
  const selected = values.getAll('weekdays');
  if (!selected.length) throw new Error(t('Select at least one day.'));
  return selected.length === weekdays.length ? undefined : selected;
}

function activity(value = {}) {
  return `<div class="activity"><textarea rows="2" name="activity" placeholder="${t('Describe a possible activity …')}" aria-label="${t('Activity')}">${esc(value.text)}</textarea>
    <div class="activity-weight">
      ${text(t('Tickets'), 'activityWeight', value.weight ?? 10, 'type="number" min="1" max="100" step="1" required')}
      <output aria-label="${t('Activity chance')}"></output>
    </div>
    ${toggle('activityEnabled', t('Enable activity'), value.enabled)}
    <button type="button" class="mini" aria-label="${t('Remove activity')}" data-remove>${icon('close', 17)}</button></div>`;
}

function updateActivityChances(list) {
  const format = new Intl.NumberFormat(locale, { style: 'percent', maximumSignificantDigits: 3 });
  const shares = [...list.children].map((row) => {
    const field = row.querySelector('[name=activityWeight]');
    const active = row.querySelector('textarea').value.trim() && row.querySelector('[name=activityEnabled]').checked;
    return { output: row.querySelector('output'), weight: active && field.validity.valid ? field.valueAsNumber : 0 };
  });
  const total = shares.reduce((sum, item) => sum + item.weight, 0);
  for (const { output, weight } of shares) output.value = weight ? format.format(weight / total) : '—';
}

function hairstyleChoice(character, name, selected, inherit) {
  const choices = names(character.hairstyles);
  if (!rows(choices).length && !selected) return '';
  const random = t('Random hairstyle');
  return `<div class="hair-choice">${select(
    t('Hairstyle'), name, inherit ? { '*': random, ...choices } : choices, selected, inherit || random,
  )}</div>`;
}

function weatherFields(rule) {
  return `<details class="weather-rules"><summary>${t('Weather rules')}</summary>
    <p>${t('Only the text matching the weather at chat start is added. Leave unused fields blank.')}</p>
    ${rows(weather).map(([key, label]) => area(label, key, rule.weather?.[key], 2, '')).join('')}</details>`;
}

function readWeather(get) {
  const rules = Object.keys(weather).map((key) => [key, get(key)]).filter(([, value]) => value);
  return rules.length ? Object.fromEntries(rules) : undefined;
}

function periodFields(data, current, v, fallback) {
  const chance = text(fallback ? t('Auto-start (%)') : t('Chance (%)'), 'chance', v.chance ?? 100,
    'required type="number" min="0" max="100" step="1" aria-describedby="period-help"');
  return (
    `<div class="split period-title">${text(t('Name'), 'name', v.name, fallback ? `placeholder="${t('Default')}"` : 'required')}${chance}</div>
    <p class="hint" id="period-help">${fallback
      ? t('This chance only applies to automatic starts outside scheduled periods. Manual chats use the default whenever no period wins.')
      : t('Over 100% in total, overlapping periods share the draw proportionally. If none wins, automatic starts are skipped and manual chats use the default if available.')}</p>` +
    (fallback ? '' : `<div class="split">${text(t('From'), 'from', v.from, 'type="time" required')}
    ${text(t('To'), 'to', v.to, 'type="time"')}</div><p class="hint">${t('Periods can overlap and span midnight. Leave the end time blank to use the next distinct start time.')}</p>`) +
    dayFields(v) + specialDayFields(data, v) +
    `<section><h3>${t('Activities')}</h3><p>${t('One activity is drawn within the winning period. More tickets increase its share. A scenario replaces the activity but keeps the clothing rules.')}</p>
      <div id="activities">${activities(v).map(activity).join('') || activity()}</div>
      <div class="writer-actions"><button class="link" type="button" id="more">${icon('plus', 16)}${t('Add activity')}</button>
        ${writingButton('activities')}</div></section>
    ${periodAutomation(v)}
    ${weatherFields(v)}
    <section><h3>${t('Clothing and hairstyle')}</h3>
      <p>${t('Choose specific outfits or select one or more categories. Leave the outfit list empty to let the scenario decide.')}</p>
      ${clothingFields(data, current, 'outfit', v.outfits, v.clothing, v.extraLayers)}
      ${hairstyleChoice(data.characters[current], 'hairstyle', v.hairstyle, t('Use the base outfit or choose at random'))}</section>`
  );
}

function sceneFields(data, v, creation) {
  return (
    `<div class="split scene-name">${text(t('Name'), 'name', v.name)}
      ${text(t('Chance (%)'), 'chance', v.chance ?? 100, 'required type="number" min="0" max="100" step="1" aria-describedby="chance-help"')}
      ${toggle('enabled', t('Enable scenario'), v.enabled)}</div>
    <p class="hint scenario-off">${t('Off for all new chats, including fixed and manual starts. Existing chats keep their opening.')}</p>
    <p class="hint" id="chance-help">${t('0% means manual or fixed starts only. The daily routine gets the remaining chance. Above 100% in total, eligible scenarios share the draw in proportion to their chances.')}</p>` +
    `<section class="automation">${permission('autoUpdate', t('Allow scenario automation'), v.autoUpdate)}
      <p>${t('Allow automatic starts and follow-ups for this template. Turning it off also pauses follow-ups in existing chats.')}</p>
      ${permission('useOpenWebUiFolder', t('Use a folder named after this scenario'), v.useOpenWebUiFolder ?? creation)}
      <p>${t('Scenebook creates or reuses a private folder in Open WebUI for new manual and automatic starts. Existing chats stay where they are.')}</p></section>` +
    imageFields(v) + artButton(data.characters) + galleryFields() +
    writingField('scenario', t('Scenario description'), 'prompt', v.prompt) +
    `<p class="hint">${t('This replaces the routine activity. Clothing still follows the period and the choices below.')}</p>` +
    dayFields(v) + specialDayFields(data, v) +
    `<section><h3>${t('Participants for automatic selection')}</h3>
    <p>${t('Select participants to see their outfits and hairstyles. Leave both times blank for all day. Times only apply at the start.')}</p>
    ${rows(data.characters)
      .map(([key, c], i) => {
        const when = Object.hasOwn(v.participants ?? {}, key) ? v.participants[key] : undefined;
        return `<div class="participant">
        <label><input type="checkbox" name="actor${i}" ${when ? 'checked' : ''}>${esc(c.name || key)}</label>
        ${text(t('From'), 'start' + i, when?.from, 'type="time"')}
        ${text(t('To'), 'end' + i, when?.to, 'type="time"')}</div>`;
      })
      .join('')}</section>` +
    `<section id="scene-outfits" hidden><h3>${t('Clothing and hairstyles')}</h3>
    <p>${t('Leave the list empty to use the daily routine. A random selection here overrides only the base clothing.')}</p>
    ${rows(data.characters)
      .map(
        ([key, c], i) => `<fieldset name="outfits${i}" disabled hidden>
        <legend>${esc(c.name || key)}</legend>
        ${clothingFields(
          data,
          key,
          'sets' + i,
          Object.hasOwn(v.outfits ?? {}, key) ? v.outfits[key] : [],
          Object.hasOwn(v.clothing ?? {}, key) ? v.clothing[key] : undefined,
          Object.hasOwn(v.extraLayers ?? {}, key) ? v.extraLayers[key] : undefined,
        )}
        ${hairstyleChoice(c, 'hair' + i, v.hairstyles?.[key], t('Follow the daily routine'))}
      </fieldset>`,
      )
      .join('')}</section>
    ${weatherFields(v)}`
  );
}

function makeId(value) {
  return (
    value
      .toLowerCase()
      .replaceAll('æ', 'ae')
      .replaceAll('ø', 'oe')
      .replaceAll('å', 'aa')
      .normalize('NFD')
      .replace(/[\u0300-\u036f]/g, '')
      .replace(/[^a-z0-9]+/g, '-')
      .replace(/^-|-$/g, '') || 'ny'
  );
}

// Write dictionary keys as own data properties, also for model IDs like "__proto__".
function put(dict, key, value) {
  Object.defineProperty(dict, key, { value, configurable: true, enumerable: true, writable: true });
}

// Start from the current form, even when the name for manual creation is still blank.
function setupGarmentWriter(form, data, current, save) {
  const button = document.createElement('button');
  button.type = 'button';
  button.className = 'writer-button';
  button.innerHTML = icon('spark', 17) + t('Create with AI');
  form.querySelector('footer').prepend(button);
  button.onclick = () => {
    const character = data.characters[current];
    const fields = new FormData(form);
    const slot = fields.get('slot');
    const categories = fields.getAll('categories');
    const garmentCategories = categories.length ? categoryLabel(data, categories) : undefined;
    const context = [character.name || current, character.title, slots[slot], garmentCategories]
      .filter(Boolean).join(' · ');
    openWriter({
      kind: 'garments', context, slot, garmentCategories,
      directions: [fields.get('name').trim(), fields.get('description').trim()].filter(Boolean).join('\n'),
      apply: async (items) => {
        const draft = structuredClone(data);
        const wardrobe = draft.characters[current].wardrobe ??= {};
        const normalize = (name) => name.trim().normalize().toLowerCase().replace(/\s+/g, ' ');
        const used = new Set(Object.values(wardrobe).filter((item) => item.slot === slot).map((item) => normalize(item.name)));
        for (const { name, description } of items) {
          if (!name) throw new Error(t('Enter a name.'));
          if (used.has(normalize(name)))
            throw new Error(t('“{name}” is already used in this slot. Rename it or uncheck it.', { name }));
          used.add(normalize(name));
          const base = makeId(name);
          let id = base;
          for (let n = 2; Object.hasOwn(wardrobe, id); n++) id = `${base}-${n}`;
          put(wardrobe, id, { name, slot, categories, description: description || undefined });
        }
        await save(draft);
        form.closest('dialog').close();
      },
    });
  };
}

function weatherLocation(latitude, longitude) {
  if (!latitude && !longitude) return undefined;
  if (!latitude || !longitude) throw new Error(t('Enter both latitude and longitude or clear both fields.'));
  function degrees(value, label, limit) {
    const decimal = value.replace(',', '.');
    if (!/^[+-]?(?:\d+\.?\d*|\.\d+)$/.test(decimal) || Math.abs(Number(decimal)) > limit)
      throw new Error(t('{label} must be a number between -{limit} and {limit}.', { label, limit }));
    return Number(decimal);
  }
  return {
    latitude: degrees(latitude, t('Latitude'), 90),
    longitude: degrees(longitude, t('Longitude'), 180),
  };
}

function coordinate(label, name, value, example) {
  const display = value?.toLocaleString(locale, { useGrouping: false, maximumFractionDigits: 15 });
  return text(
    label,
    name,
    display,
    `inputmode="decimal" placeholder="${t('e.g.')} ${locale === 'da-DK' ? example : example.replace(',', '.')}" autocomplete="off"`,
  );
}

export function edit(kind, id, data, current, save, initialModelId) {
  if (kind === 'categories') return manageCategories(data, save, showDialog, makeId);
  let saveImages, gallery;
  let creation = id == null && kind !== 'settings';
  const c = data.characters[current];
  if (kind === 'appearance') {
    const fields = writingField('appearance', t('Physical description'), 'appearance', c.appearance, false) +
      `<p class="hint">${t('This text follows the fixed system prompt. Keep the current hairstyle separate.')}</p>`;
    const form = showDialog(t('Edit appearance'), fields, t('Save changes'), (f) => {
      const draft = structuredClone(data);
      draft.characters[current].appearance = f.elements.appearance.value.trim() || undefined;
      return save(draft);
    });
    setupTextWriter(form, () => [c.name || current, c.title]);
    return form;
  }
  const personal = ['periods', 'default', 'wardrobe', 'outfits', 'hairstyles'].includes(kind);
  const collection = (personal ? c : data)?.[kind];
  const value = creation ? {} : kind === 'default' ? c.default : collection?.[id] || {};
  let fields;
  switch (kind) {
    case 'settings':
      fields =
        text(t('Time zone'), 'zone', data.timeZone) +
        `<p>${t('Use a time zone such as Europe/Copenhagen. It sets periods and daily choices for all characters.')}</p>` +
        `<section class="webui-connection"><div><h3>Open WebUI</h3>
          <p role="status">${t('Loading…')}</p></div>
          <button type="button" class="outline" id="configure-webui">${icon('settings', 17)}${t('Connection')}</button></section>
        <section class="webui-connection"><div><h3>ComfyUI</h3>
          <p role="status" id="comfy-status">${t('Loading…')}</p></div>
          <button type="button" class="outline" id="configure-comfy">${icon('settings', 17)}${t('Connection')}</button></section>
        <section class="reply-formatting">
          <div><h3 id="formatting-label">${t('Reply formatting')}</h3>
            <button type="button" class="link" id="add-formatting-example">${icon('plus', 15)}${t('Add roleplay example')}</button></div>
          <p id="formatting-help">${t('These instructions follow the appearance in every character’s system prompt. Leave blank to use each character’s own style.')}</p>
          <textarea name="replyFormatting" rows="4" aria-labelledby="formatting-label"
            aria-describedby="formatting-help" placeholder="${t('For example, write actions in italics.')}">${esc(data.replyFormatting)}</textarea>
        </section>
        ${timeoutSettings(data.timeouts ?? {})}
        ${automationSettings(data.automation ?? {})}
        <section><h3>${t('Weather')}</h3><p id="weather-status" role="status"></p></section>
        <div class="split">
          ${coordinate(t('Latitude'), 'latitude', data.weatherLocation?.latitude, '55,68')}
          ${coordinate(t('Longitude'), 'longitude', data.weatherLocation?.longitude, '12,57')}
        </div>
        <p class="hint">${t('When you save, the server sends these coordinates to Open-Meteo to get live weather.')}
          <span id="weather-clear"></span></p>` +
        select(t('Fallback weather'), 'fallbackWeather', weather, data.fallbackWeather, t('Omit weather')) +
        `<p class="hint">${t('Used only when live weather and a fixed model setting are both unavailable.')}</p>`;
      break;
    case 'characters':
      fields =
        text(t('Name'), 'name', value.name || id) +
        text(t('Role or subtitle'), 'title', value.title, '') +
        imageFields(value) + artButton() +
        writingField('character', t('Fixed system prompt'), 'prompt', value.systemPrompt) +
        characterAutomation(data, id, value);
      break;
    case 'periods':
    case 'default':
      fields = periodFields(data, current, value, kind === 'default');
      break;
    case 'hairstyles':
      fields = text(t('Name'), 'name', value.name) +
        area(t('Prompt text'), 'description', value.description, 3,
          `placeholder="${t('For example, your hair is tied in a high ponytail.')}"`) +
        `<p class="hint">${t('Leave blank to use the name.')}</p>`;
      break;
    case 'wardrobe':
      fields =
        text(t('Name'), 'name', value.name) +
        select(t('Slot'), 'slot', slots, value.slot) +
        categoryField(data, value) +
        area(
          t('Prompt text'),
          'description',
          value.description,
          4,
          `placeholder="${t('For example, a navy sailor’s cap')}"`,
        ) +
        `<p class="hint">${t('Leave blank to use the name.')}</p>`;
      break;
    case 'outfits':
      fields =
        text(t('Outfit name'), 'name', value.name) + categoryField(data, value) + slotFields(data, c, value) +
        hairstyleChoice(c, 'hairstyle', value.hairstyle);
      break;
    case 'scenarios':
      fields = sceneFields(data, value, creation);
      break;
    case 'models':
      fields =
        text(t('Exact model ID in Open WebUI'), 'id', id ?? initialModelId) +
        select(t('Character'), 'character', names(data.characters), value.character) +
        select(
          t('Scenario'),
          'scenario',
          names(data.scenarios),
          value.scenario,
          t('Automatic at chat start'),
        ) +
        `<p class="hint">${t('Fixed scenarios ignore chances and hours. When switched off or unavailable on the selected day, they use the daily routine.')}</p>` +
        select(t('Fixed weather'), 'weather', weather, value.weather, t('Use server weather')) +
        `<section class="automation">
          ${permission('useModelTools', t('Use Open WebUI tools'), value.useModelTools)}
          <p>${t('Use the model’s current defaults at manual and automatic starts and on follow-ups. Writing assistance is unaffected.')}</p>
          <div class="model-tools" data-model-tools hidden>
            ${permission('enableWebSearch', t('Include web search even when off by default'), value.enableWebSearch)}
            <p>${t('Tools run with the API account’s permissions. Open WebUI controls access and approval. Browser-only tools are unavailable.')}</p>
            <button type="button" class="outline">${t('Refresh tools')}</button>
            <div role="status"></div>
          </div>
        </section>`;
      break;
  }
  if (creation && ['characters', 'scenarios'].includes(kind))
    fields += text(t('ID'), 'id', '', `placeholder="${t('Generated from the name')}"`);

  async function apply(form, deleting = false) {
    const draft = structuredClone(data);
    const owner = personal ? draft.characters[current] : draft;
    const group = kind === 'settings' || kind === 'default' ? null : (owner[kind] ??= {});
    const values = new FormData(form);
    const get = (key) => String(values.get(key) ?? '').trim();
    const name = get('name');
    let key = id;
    if (deleting) {
      if (kind === 'periods') group.splice(Number(id), 1);
      else if (kind === 'default') delete owner.default;
      else {
        if (kind === 'characters') {
          if (Object.values(draft.models).some((m) => m.character === id))
            throw new Error(t('Reassign or remove models that use this character first.'));
          for (const scene of Object.values(draft.scenarios)) {
            if (scene.outfits) delete scene.outfits[id];
            if (scene.hairstyles) delete scene.hairstyles[id];
            if (scene.clothing) delete scene.clothing[id];
            if (scene.extraLayers) delete scene.extraLayers[id];
            if (scene.participants) delete scene.participants[id];
          }
        }
        if (kind === 'scenarios' && Object.values(draft.models).some((m) => m.scenario === id))
          throw new Error(t('Reassign or remove models that use this scenario first.'));
        if (kind === 'hairstyles' && (
          [...c.periods, c.default, ...Object.values(c.outfits ?? {})].some((rule) => rule?.hairstyle === id) ||
          Object.values(data.scenarios).some((scene) => scene.hairstyles?.[current] === id)
        ))
          throw new Error(t('Remove this hairstyle from outfits, routines and scenarios first.'));
        if (kind === 'wardrobe' || kind === 'outfits') {
          const field = kind === 'wardrobe' ? 'garment' : 'outfit';
          const used = (layers) => layers?.some((entry) => entry[field] === id);
          if (
            [...c.periods, c.default].some((p) => used(p?.extraLayers)) ||
            Object.values(data.scenarios).some((s) => used(s.extraLayers?.[current]))
          )
            throw new Error(t('Remove this item from extra layers in routines and scenarios first.'));
        }
        if (
          kind === 'wardrobe' &&
          Object.values(c.outfits || {}).some((o) =>
            Object.values(o.slots).some((layers) => layers.includes(id)),
          )
        )
          throw new Error(t('Remove this garment from any outfits first.'));
        if (kind === 'models') {
          const actor = draft.characters[group[id].character];
          if (actor.autoStartModel === id) {
            delete actor.autoStartModel;
            actor.autoStart = false;
          }
        }
        delete group[id];
      }
      return save(draft);
    }
    if (kind === 'settings') {
      try {
        localNow(get('zone'));
      } catch {
        throw new Error(t('Invalid time zone.'));
      }
      draft.timeZone = get('zone');
      draft.replyFormatting = get('replyFormatting') || undefined;
      draft.timeouts = readTimeouts(form);
      draft.automation = {
        enabled: values.has('automationEnabled'),
        intervalMinutes: Number(get('intervalMinutes')),
        chance: Number(get('roundChance')),
        waitMinutes: Number(get('waitMinutes')),
        plannerModel: get('plannerModel') || undefined,
      };
      draft.weatherLocation = weatherLocation(get('latitude'), get('longitude'));
      draft.fallbackWeather = get('fallbackWeather') || undefined;
    } else if (kind === 'periods' || kind === 'default') {
      const rule = {
        name: name || undefined,
        chance: Number(get('chance')),
        autoStart: values.has('autoStart'),
        autoUpdate: values.has('autoUpdate'),
        weekdays: readDays(values),
        specialDays: readSpecialDays(values),
        weather: readWeather(get),
        prompts: [...form.querySelectorAll('#activities .activity')]
          .map((row) => ({
            text: row.querySelector('textarea').value.trim(),
            enabled: row.querySelector('[name=activityEnabled]').checked,
            weight: Number(row.querySelector('[name=activityWeight]').value),
          }))
          .filter((entry) => entry.text),
        ...readClothing(values, 'outfit'),
        hairstyle: get('hairstyle') || undefined,
      };
      if (kind === 'default') owner.default = rule;
      else
        group[creation ? group.length : Number(id)] = {
          ...rule,
          from: get('from'),
          to: get('to') || undefined,
        };
    } else {
      if (kind === 'models' || creation) {
        key = get('id') || makeId(name);
        if (kind === 'models' && !get('id')) throw new Error(t('Enter a model ID.'));
        if ((creation || key !== id) && Object.hasOwn(group, key))
          throw new Error(t('This ID is already in use. Choose another name or ID.'));
      }
      if (kind !== 'models' && !name) throw new Error(t('Enter a name.'));
      if (kind === 'characters')
        put(group, key, {
          ...value,
          ...(await saveImages()),
          name,
          title: get('title') || undefined,
          systemPrompt: get('prompt'),
          autoStart: values.has('autoStart'),
          autoStartModel: get('autoStartModel') || undefined,
          automationPrompt: get('automationPrompt') || undefined,
          periods: value.periods || [],
        });
      if (kind === 'wardrobe')
        put(group, key, {
          name,
          slot: get('slot'),
          categories: values.getAll('categories'),
          description: get('description') || undefined,
        });
      if (kind === 'hairstyles')
        put(group, key, { name, description: get('description') || undefined });
      if (kind === 'outfits')
        put(group, key, { name, categories: values.getAll('categories'), slots: readSlots(form),
          hairstyle: get('hairstyle') || undefined });
      if (kind === 'scenarios') {
        const participants = {};
        const outfits = {};
        const clothing = {};
        const extraLayers = {};
        const hairstyles = {};
        for (const [i, actor] of Object.keys(data.characters).entries()) {
          if (!values.has('actor' + i)) continue;
          put(participants, actor, { from: get('start' + i) || undefined, to: get('end' + i) || undefined });
          const choice = readClothing(values, 'sets' + i);
          if (get('hair' + i)) put(hairstyles, actor, get('hair' + i));
          if (choice.outfits?.length) put(outfits, actor, choice.outfits);
          if (choice.clothing) put(clothing, actor, choice.clothing);
          if (choice.extraLayers) put(extraLayers, actor, choice.extraLayers);
        }
        // Keep existing rules for fixed models outside the automatic participant list.
        for (const model of Object.values(data.models)) {
          const actor = model.character;
          if (
            creation ||
            model.scenario !== id ||
            Object.hasOwn(value.participants ?? {}, actor) ||
            Object.hasOwn(participants, actor)
          )
            continue;
          if (Object.hasOwn(value.outfits ?? {}, actor)) put(outfits, actor, value.outfits[actor]);
          if (Object.hasOwn(value.hairstyles ?? {}, actor)) put(hairstyles, actor, value.hairstyles[actor]);
          if (Object.hasOwn(value.clothing ?? {}, actor)) put(clothing, actor, value.clothing[actor]);
          if (Object.hasOwn(value.extraLayers ?? {}, actor))
            put(extraLayers, actor, value.extraLayers[actor]);
        }
        put(group, key, {
          ...(await saveImages()),
          name,
          prompt: get('prompt'),
          chance: Number(get('chance')),
          enabled: values.has('enabled'),
          autoUpdate: values.has('autoUpdate'),
          useOpenWebUiFolder: values.has('useOpenWebUiFolder'),
          weekdays: readDays(values),
          specialDays: readSpecialDays(values),
          participants,
          weather: readWeather(get),
          outfits,
          clothing: rows(clothing).length ? clothing : undefined,
          extraLayers: rows(extraLayers).length ? extraLayers : undefined,
          hairstyles: rows(hairstyles).length ? hairstyles : undefined,
        });
      }
      if (kind === 'models') {
        if (!creation) {
          const actor = draft.characters[group[id].character];
          if (actor.autoStartModel === id) {
            if (group[id].character === get('character')) actor.autoStartModel = key;
            else {
              delete actor.autoStartModel;
              actor.autoStart = false;
            }
          }
          if (key !== id) delete group[id];
        }
        put(group, key, {
          character: get('character'),
          scenario: get('scenario') || undefined,
          weather: get('weather') || undefined,
          useModelTools: values.has('useModelTools'),
          enableWebSearch: values.has('useModelTools') && values.has('enableWebSearch'),
        });
      }
    }
    gallery?.check();
    await save(draft, creation && kind === 'characters' ? key : null);
    if (gallery) {
      // A new gallery needs a saved scenario ID. If an upload fails, retry the same scenario.
      if (creation) {
        id = key;
        creation = false;
        form.elements.id.value = key;
        form.elements.id.readOnly = true;
      }
      data = draft;
      try { await gallery.save(key); }
      catch (error) { throw new Error(t('Scenario saved. Retry saving the remaining gallery images.') + ' ' + error.message); }
    }
  }

  const title = kind === 'settings' ? t('Settings') : (creation ? t('Create ') : t('Edit ')) + entity[kind];
  const form = showDialog(
    title,
    fields,
    creation ? t('Create') : t('Save changes'),
    apply,
    creation || kind === 'settings' ? null : (f) => apply(f, true),
  );
  const list = form.querySelector('#activities');
  for (const button of form.querySelectorAll('[data-days]')) {
    button.onclick = () => {
      const choice = button.dataset.days;
      form.querySelectorAll('[name=weekdays]').forEach((box, i) => {
        box.checked = choice === 'all' || (choice === 'work' ? i < 5 : i >= 5);
      });
    };
  }
  if (creation && kind === 'wardrobe') setupGarmentWriter(form, data, current, save);
  if (kind === 'models') setupModelTools(form);
  setupClothingFields(form, data);
  if (kind === 'characters' || kind === 'scenarios') {
    const images = prepareImages(form, value);
    saveImages = images.save;
    if (kind === 'scenarios') gallery = prepareGallery(form, id, images.use);
    setupArtwork(form, data, value, images, gallery);
  }
  if (kind === 'settings') {
    setupWebUiSettings(form);
    setupComfySettings(form);
    setupTimeouts(form);
    const formatting = form.elements.replyFormatting;
    const example = t('Italicize actions, gestures and facial expressions using Markdown. Write spoken dialogue as plain text without surrounding quotation marks. Use quotation marks only for direct quotes.');
    const addExample = form.querySelector('#add-formatting-example');
    const syncExample = () => { addExample.disabled = formatting.value.includes(example); };
    formatting.addEventListener('input', syncExample);
    syncExample();
    addExample.onclick = () => {
      const current = formatting.value.trimEnd();
      formatting.value = current ? current + '\n\n' + example : example;
      syncExample();
      formatting.focus();
    };
    setupAutomation(form);
    const el = form.querySelector('#weather-status');
    api('weather')
      .then(({ data: info }) => {
        el.textContent = statusText(info);
        form.querySelector('#weather-clear').textContent = info.hasServerLocation
          ? t('Clear both fields to use the server coordinates.')
          : t('Clear both fields to disable live weather.');
      })
      .catch((error) => (el.textContent = error.message));
  }
  if (kind === 'characters' || kind === 'scenarios') {
    setupTextWriter(form, () => [form.elements.name.value, form.elements.title?.value]);
  }
  if (kind === 'scenarios') {
    const outfits = form.querySelector('#scene-outfits');
    const participants = [...form.querySelectorAll('.participant')];
    const updateParticipants = () => {
      outfits.hidden = !form.querySelector('.participant input:checked');
      participants.forEach((row, i) => {
        const selected = form.elements['actor' + i].checked;
        row.querySelectorAll('[type=time]').forEach((input) => (input.disabled = !selected));
        const group = form.elements['outfits' + i];
        group.hidden = group.disabled = !selected;
      });
    };
    for (const row of participants) row.querySelector('[type=checkbox]').onchange = updateParticipants;
    updateParticipants();
  }
  if (list) {
    updateActivityChances(list);
    list.oninput = () => updateActivityChances(list);
    form.querySelector('[data-write]').onclick = () => {
      const { name, from, to } = form.elements;
      const hours = [from?.value, to?.value].filter(Boolean).join(' – ');
      openWriter({
        kind: 'activities',
        context: [c.name || current, c.title, name.value.trim(), hours].filter(Boolean).join(' · '),
        apply: (drafts) => {
          if (list.childElementCount === 1 && !list.querySelector('textarea').value.trim() &&
              list.querySelector('[name=activityEnabled]').checked) list.replaceChildren();
          list.insertAdjacentHTML('beforeend', drafts.map((value) => activity({ text: value })).join(''));
          updateActivityChances(list);
        },
      });
    };
    form.querySelector('#more').onclick = () => {
      list.insertAdjacentHTML('beforeend', activity());
      updateActivityChances(list);
      list.lastElementChild.querySelector('textarea').focus();
    };
    list.onclick = (event) => {
      const row = event.target.closest('[data-remove]')?.closest('.activity');
      if (!row) return;
      row.remove();
      updateActivityChances(list);
    };
  }
  return form;
}

function statusText(info) {
  return {
    disabled: t('Live weather is off. No coordinates are set.'),
    waiting: t('Waiting for the first weather update.'),
    unavailable: t('No recent reading. The weather service will retry.'),
    live: `${t('Live weather from Open-Meteo')} · ${weather[info.current]}`,
  }[info.status];
}

export function preview(data, current) {
  const now = localNow(data.timeZone);
  // Keep all saved start models valid, even if a real model uses the preview ID.
  let previewModel = 'preview';
  while (Object.hasOwn(data.models, previewModel)) previewModel += ':';
  let routineKey = ':routine';
  while (Object.hasOwn(data.scenarios, routineKey)) routineKey += ':';
  const sceneOptions = { [routineKey]: t('Daily routine'), ...names(data.scenarios) };
  const profile = {
    USER_NAME: t('User name'),
    USER_GENDER: t('Gender'),
    USER_BIRTH_DATE: t('Date of birth'),
    USER_LOCATION: t('Location'),
  };
  function initialScene(actor) {
    const bindings = Object.values(data.models).filter((m) => m.character === actor);
    return bindings.some((m) => !m.scenario) ? '' : bindings[0]?.scenario || '';
  }
  const fields = `<div class="split">
    ${select(t('Character'), 'actor', names(data.characters), current)}
    ${select(t('Scenario'), 'scene', sceneOptions, initialScene(current), t('Automatic at chat start'))}
    ${text(t('Date'), 'date', now.date, 'type="date" required')}
    ${text(t('Local time'), 'time', now.time, 'type="time" required')}
    </div>${select(t('Weather'), 'weather', weather, null, t('Automatic'))}
    <details class="preview-variables">
      <summary>${t('Open WebUI variables')}</summary>
      <p>${t('Use sample values for this preview. The server calculates {{USER_AGE}} from the date of birth and the selected date.')}</p>
      <div class="split">${rows(profile)
        .map(([key, label]) =>
          text(
            `${label}<code>{{${key}}}</code>`,
            key,
            '',
            key === 'USER_BIRTH_DATE'
              ? 'type="date" autocomplete="off"'
              : 'maxlength="512" autocomplete="off"',
          ),
        )
        .join('')}</div>
      <p>${t('The date and time above supply {{CURRENT_WEEKDAY}} and {{CURRENT_DATETIME}}.')}</p>
    </details>
    <button type="button" class="outline" id="draw">${icon('shuffle')}${t('Try a new chat')}</button>
    <section id="preview" aria-live="polite"></section>`;
  const form = showDialog(t('Preview prompt'), fields, t('Close'), () => true);
  const launch = form.querySelector('footer [data-close]');
  launch.removeAttribute('data-close');
  launch.className = 'outline';
  launch.innerHTML = icon('play', 16) + t('Start scenario');
  launch.disabled = true;
  const output = form.querySelector('#preview');
  const draw = form.querySelector('#draw');
  let requestId = 0;
  let previewChat = 0;
  let drawnScene;
  async function update(keepScene = false) {
    if (!keepScene) drawnScene = undefined;
    launch.disabled = true;
    const serial = ++requestId;
    const fd = new FormData(form);
    const actor = fd.get('actor');
    const choice = fd.get('scene');
    const scene = choice === routineKey ? '' : choice;
    const c = data.characters[actor];
    const hairOptions = rows(c.hairstyles).length > 1;
    const binding = rows(data.models).find(([, m]) => m.character === actor && (m.scenario || '') === scene);
    const model = binding?.[0] ?? previewModel;
    const catalog = binding
      ? data
      : { ...data, models: { ...data.models, [model]: { character: actor, scenario: scene || undefined } } };
    const previewDraw = previewChat;
    const request = {
      model,
      chatId: `preview-${previewDraw}`,
      scenario: drawnScene,
      routineOnly: choice === routineKey || drawnScene === null,
      localDate: fd.get('date'),
      localTime: fd.get('time'),
      weather: fd.get('weather') || null,
      variables: Object.fromEntries(
        Object.keys(profile)
          .filter((key) => fd.get(key))
          .map((key) => [key, fd.get(key)]),
      ),
    };
    if (!form.checkValidity()) {
      output.textContent = t('Choose a valid date and time.');
      return;
    }
    try {
      const [{ data: result }, { data: info }] = await Promise.all([
        api('preview', { catalog, request }),
        api('weather'),
      ]);
      if (serial !== requestId) return;
      const periods = result.previewPeriodChances ?? [];
      const periodTotal = periods.reduce((sum, item) => sum + item.tickets, 0);
      drawnScene = result.scenario;
      // Use the exact selection that produced this response, even after rapid form changes.
      const opening = { localDate: request.localDate, localTime: request.localTime, previewDraw };
      launch.onclick = () => startScenario(data, result.scenario, actor, opening);
      launch.disabled = !!scene && drawnScene !== scene;
      const selected = result.scenario == null ? {} : data.scenarios[result.scenario];
      const chances = !choice && result.previewChances;
      const rule = result.period == null ? null : c.periods[result.previewPeriodIndex] ?? c.default;
      const hair = selected.hairstyles?.[actor] ?? rule?.hairstyle ?? c.outfits?.[result.outfit]?.hairstyle;
      const randomHair = hairOptions && (!hair || hair === '*');
      const canRedrawActivity = result.scenario == null && activities(rule).filter((a) => a.enabled !== false).length > 1;
      draw.hidden = periods.length < 2 && !canRedrawActivity && !randomHair && (!chances || chances.length < 2);
      const total = chances && chances.reduce((sum, entry) => sum + entry.tickets, 0);
      const percent = new Intl.NumberFormat(locale, { style: 'percent', maximumSignificantDigits: 4 });
      const weatherSource = request.weather
        ? t('Selected in preview')
        : binding?.[1]?.weather
          ? t('Fixed on model')
          : info.current
            ? t('Live weather')
            : t('Fallback weather');
      const weatherRules = result.scenario == null ? rule?.weather : selected.weather;
      const missingWeather = result.scenario == null
        ? t(' · The daily routine has no description for this weather.')
        : t(' · This scenario has no description for this weather.');
      const weatherNote = !result.weather
        ? statusText(info) + t(' Choose the weather here or go to Settings → Weather.')
        : `${weather[result.weather]} · ${weatherSource}${weatherRules?.[result.weather] ? '' : missingWeather}`;
      const conflict = !result.outfit && rule?.outfits?.length && selected.outfits?.[actor]?.length;
      const random = selected.clothing?.[actor] || (!selected.outfits?.[actor]?.length && rule?.clothing);
      const worn = rows(result.slots).filter(([, layers]) => layers.length);
      const sceneExtras = Object.hasOwn(selected.extraLayers ?? {}, actor) ? selected.extraLayers[actor] : [];
      const extras = [...(rule?.extraLayers ?? []), ...sceneExtras];
      const base = result.outfitName || (random?.source === 'garments' && t('Random garments'));
      const outfitLabels = extras.map((entry) =>
        entry.outfit ? c.outfits[entry.outfit].name : c.wardrobe[entry.garment].name,
      );
      output.innerHTML = `<div class="preview-info">${esc(
        [
          binding?.[0] ?? (rows(data.models).some(([, m]) => m.character === actor)
            ? t('Choose a model at launch') : t('No model')),
          result.scenario == null ? t('Daily routine') : selected.name || result.scenario,
          rule && !rule.name ? t('Default') : result.period,
          [base, ...outfitLabels].filter(Boolean).join(' + '),
          result.hairstyle?.name,
        ]
          .filter(Boolean)
          .join(' · '),
      )}</div>
        ${scene && result.scenario == null ? `<p class="warning">${t('This scenario is off or unavailable on this day. Showing the daily routine.')}</p>` : ''}
        ${chances ? `<div class="start-chances">
          <strong>${t('Start chances at {time}', { time: esc(request.localTime) })}</strong>
          <ul>${chances.map(({ scenario, tickets }) =>
            `<li><span>${esc(sceneOptions[scenario ?? routineKey])}</span><b>${percent.format(tickets / total)}</b></li>`
          ).join('')}</ul></div>` : ''}
        ${periods.length > 1 ? `<div class="start-chances period-chances">
          <strong>${t('Period chances for a manual chat')}</strong>
          <ul>${periods.map(({ index, isDefault, tickets }) => {
            const name = isDefault ? c.default.name || t('Default') : c.periods[index]?.name || t('No period');
            return `<li><span>${esc(name)}</span><b>${percent.format(tickets / periodTotal)}</b></li>`;
          }).join('')}</ul></div>` : ''}
        <p class="weather-note">${icon('day')}<span>${esc(weatherNote)}</span></p>
        ${conflict ? `<p class="warning">${t('The period and scenario have no outfits in common. No base outfit was selected.')}</p>` : ''}
        ${!result.outfit && random?.source === 'outfits' && worn.length ? `<p class="warning">${t('No base outfit matched. Only extra layers are worn.')}</p>` : ''}
        ${!worn.length && (random || result.outfit || extras.length) ? `<p class="warning">${t('No matching clothing for this selection.')}</p>` : ''}
        ${
          worn.length
            ? `<details><summary>${t('Current clothing')}</summary>
          ${worn.map(([slot, layers]) => `<p>${slots[slot]} · ${esc(layers.map((item) => item.name).join(' → '))}</p>`).join('')}</details>`
            : ''
        }
        <h3>${t('Current context')}</h3><p class="prose">${esc(result.context)}</p>
        <details><summary>${t('Fixed system prompt')}</summary><p class="prose">${esc(result.systemPrompt)}</p></details>`;
    } catch (error) {
      if (serial === requestId) output.textContent = error.message;
    }
  }
  // An explicit choice belongs to the preview, even when comparing several characters.
  let sceneChosen = false;
  form.onchange = (event) => {
    if (event.target.name === 'scene') sceneChosen = true;
    if (event.target.name === 'actor' && !sceneChosen) {
      form.elements.scene.value = initialScene(event.target.value);
    }
    update(event.target.name === 'weather' || Object.hasOwn(profile, event.target.name));
  };
  draw.onclick = () => {
    previewChat++;
    update();
  };
  update();
}
