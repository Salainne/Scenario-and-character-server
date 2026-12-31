import { t, locale } from './i18n.js';
import { api, esc, names, options, rows } from './common.js';
import { readSlots, setupClothingFields, slotFields } from './clothing.js';
import { icon } from './icons.js';
import { loadImages, sceneArtwork, scenePreview } from './images.js';
import { activeAutomation, followUpStatus } from './automation.js';
import { showDialog } from './forms.js';
import { sheetDialog } from './sheet.js';

export function participant(item, data) {
  const name = data.characters[item.character]?.name || item.character;
  return name === item.model ? name : `${name} · ${item.model}`;
}

export function openingDetails({ opening, scene }) {
  if (!opening) return `<p>${t('This older chat has no saved opening activity, clothing or weather.')}</p>`;
  const lines = [opening.activity !== scene.prompt && opening.activity, opening.clothing,
    opening.hairstyle?.description || opening.hairstyle?.name, scene.weather?.[opening.weather]].filter(Boolean);
  if (!lines.length) return '';
  return `<details><summary>${t('Saved at the start')}</summary>
    <p class="prose">${esc(lines.join('\n'))}</p></details>`;
}

function hairFields(item, data) {
  const actors = new Set([item.character, ...Object.keys(item.scene.participants ?? {})]);
  return [...actors].map((actor) => {
    const character = data.characters[actor];
    const current = item.activeHairstyles?.[actor];
    const styles = names(character?.hairstyles);
    const hasChoices = rows(styles).length > 0;
    if (!current && !hasChoices) return '';
    const label = current ? t('Keep {name}', { name: current.name }) : t('Not specified');
    return `<label>${t('Hairstyle')} · ${esc(character?.name || actor)}
      <select data-hair-for="${esc(actor)}">
        <option selected>${esc(label)}</option>
        ${current ? `<option value="">${t('Clear hairstyle')}</option>` : ''}
        ${hasChoices ? options({ '*': t('Random hairstyle'), ...styles }) : ''}
      </select></label>`;
  }).join('');
}

function clothingFields(item, data) {
  const clothing = item.activeClothing;
  return `<details class="clothing"><summary>${t('Current clothing')}</summary>
    ${clothing?.outfitName ? `<p>${t('Original outfit')} · ${esc(clothing.outfitName)}</p>` : ''}
    ${slotFields(data, data.characters[item.character], clothing, true)}</details>`;
}

function editActive(item, data, notify, refresh) {
  const fields = `${scenePreview(item.scene)}<p class="chat-meta">${esc(item.model)} · ${esc(item.chatId)}</p>
    <label>${t('Title')}<input name="title" required value="${esc(item.title)}"></label>
    <label>${t('Opening scene')}<textarea rows="4" name="prompt" required>${esc(item.scene.prompt)}</textarea></label>
    ${openingDetails(item)}
    ${hairFields(item, data)}
    ${clothingFields(item, data)}
    <label>${t('Latest developments')}<textarea name="notes" rows="4" placeholder="${t('What has changed in this chat?')}">${esc(item.notes)}</textarea></label>
    <p>${t('Latest developments appear last in the context. Changes apply only to this chat.')}</p>
    ${activeAutomation(item, data)}
    <button type="button" class="danger" id="archive">${t('End scenario')}</button>`;
  let archive = false;
  const form = showDialog(t('Edit scenario'), fields, t('Save changes'), async (f) => {
    const closing = archive;
    const values = Object.fromEntries(new FormData(f));
    const hairChanges = [...f.querySelectorAll('[data-hair-for]')]
      .filter((field) => field.selectedIndex > 0)
      .map((field) => [field.dataset.hairFor, field.value]);
    if (hairChanges.length) values.hairstyles = Object.fromEntries(hairChanges);
    const changed = readSlots(f, item.activeClothing?.slots ?? {});
    if (Object.keys(changed).length) values.slots = changed;
    await api(`active/${item.id}${closing ? '/archive' : ''}`, {
      ...values,
      revision: item.revision,
      autoUpdate: f.elements.autoUpdate.checked,
    });
    notify(closing ? t('Scenario archived') : t('Changes applied to this chat'));
    await refresh();
  });
  loadImages(form);
  setupClothingFields(form, data);
  form.querySelector('#archive').onclick = () => {
    if (!confirm(t('Save your changes and archive this scenario? The next message in this chat will start a new scenario.')))
      return;
    archive = true;
    form.requestSubmit();
    archive = false;
  };
}

function chatLink(url, item) {
  if (!url || !item.chatId || item.chatId === '.' || item.chatId === '..') return '';
  const href = url + '/c/' + encodeURIComponent(item.chatId);
  return `<a class="open-chat" href="${esc(href)}" target="_blank" rel="noopener noreferrer"
    title="${t('Open chat in Open WebUI')}" aria-label="${t('Open chat in Open WebUI')} – ${esc(item.title)}">
    ${icon('external', 16)}<span>${t('Open chat')}</span></a>`;
}

function group(key, label, items, data, stamp, url) {
  const time = (value) => `<time datetime="${esc(value)}">${esc(stamp.format(new Date(value)))}</time>`;
  const rows = items.map((item) => `<div class="library template-row">
    ${sceneArtwork(item.scene, item.scenarioId == null ? 'clock' : 'active')}
    <span class="scene-copy"><b>${esc(item.title)}</b>
      <small>${item.scenarioId == null ? t('Daily routine') + ' · ' : ''}${esc(participant(item, data))}</small>
      <small class="excerpt">${esc(item.notes || item.scene.prompt)}</small>
      <small class="chat-times"><span>${t('Last activity')} · ${time(item.lastActivityAt)}</span>
        <span>${t('Created')} · ${time(item.createdAt)}</span>
        <span>${key === 'active' ? t('Inactive from') : t('Inactive since')} · ${time(item.inactiveAt)}</span>
        <span class="archive-deadline">${item.autoArchiveAt
          ? `${t('Auto-archive')} · ${time(item.autoArchiveAt)}`
          : t('Auto-archive starts with the next activity.')}</span></small>
      <small class="chat-id" title="${esc(item.chatId)}">Chat · ${esc(item.chatId)}</small>
      <small class="follow-up-status">${esc(followUpStatus(item, data))}</small></span>
    <span class="tools">${chatLink(url, item)}
      ${Object.hasOwn(data.characters, item.character) ? `<button type="button" class="mini" data-sheet-chat="${esc(item.id)}"
        title="${t('Character sheet')}" aria-label="${t('Character sheet')} – ${esc(item.title)}">${icon('sheet')}</button>` : ''}
      <button class="mini" data-chat="${esc(item.id)}" title="${t('Edit scenario')}"
        aria-label="${t('Edit scenario')} – ${esc(item.title)}">${icon('edit')}</button>
    </span></div>`).join('');
  return `<section class="chat-group" aria-labelledby="${key}-heading">
    <h3 id="${key}-heading">${label} <span class="count">${items.length}</span></h3>
    ${rows ? `<div class="list">${rows}</div>` : `<p>${t('None yet.')}</p>`}
  </section>`;
}

export function listActive(page, data, notify) {
  page.innerHTML = `<div class="heading chat-heading"><div><h2>${t('Active scenarios')}</h2>
    <p id="activity-hint"></p></div>
    <span class="tools"><button class="outline" data-section="active">${icon('refresh')}${t('Refresh')}</button></span></div>
    <div id="active-list"><p>${t('Loading scenarios …')}</p></div>`;
  const list = page.querySelector('#active-list');
  const stamp = new Intl.DateTimeFormat(locale, {
    dateStyle: 'medium',
    timeStyle: 'short',
    timeZone: data.timeZone,
  });
  let sequence = 0;
  let previous;
  let chats = new Map();
  list.onclick = (event) => {
    const sheet = event.target.closest('[data-sheet-chat]');
    if (sheet) return sheetDialog(chats.get(sheet.dataset.sheetChat));
    const button = event.target.closest('[data-chat]');
    if (button) editActive(chats.get(button.dataset.chat), data, notify, refresh);
  };

  async function refresh() {
    const request = ++sequence;
    try {
      const [{ data: overview }, url] = await Promise.all([
        api('active?grouped=true'),
        api('open-webui').then(({ data }) => data.url).catch(() => null),
      ]);
      if (request !== sequence || !list.isConnected) return;
      const { active, inactive } = overview;
      page.querySelector('#activity-hint').textContent = t(
        'A message or saved edit restarts the timers. Archived scenarios can be restored.',
      );
      chats = new Map([...active, ...inactive].map((item) => [item.id, item]));
      const html = chats.size
        ? (url ? '' : `<p>${t('Connect Open WebUI in Settings to open chats from this list.')}</p>`) +
          group('active', t('Active'), active, data, stamp, url) +
          group('inactive', t('Inactive'), inactive, data, stamp, url)
        : `<div class="panel empty-active"><span class="tile night">${icon('active', 24)}</span>
          <h3>${t('No active scenarios yet')}</h3><p>${t('Start a saved chat in Open WebUI with a linked model ID and the updated filter. Your first message creates a scenario here.')}</p></div>`;
      if (html !== previous) {
        list.innerHTML = html;
        previous = html;
        loadImages(list);
      }
    } catch (error) {
      if (request !== sequence || !list.isConnected) return;
      previous = null;
      list.textContent = error.message;
    }
  }

  function refreshIfVisible() {
    if (!document.hidden && !document.querySelector('dialog[open]')) refresh();
  }
  refresh();
  const timer = setInterval(refreshIfVisible, 60000);
  document.addEventListener('visibilitychange', refreshIfVisible);
  return () => {
    clearInterval(timer);
    document.removeEventListener('visibilitychange', refreshIfVisible);
  };
}
