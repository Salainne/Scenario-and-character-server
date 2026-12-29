import { t, locale } from './i18n.js';
import { api, esc, rows, slots, weather } from './common.js';
import { icon } from './icons.js';
import { loadImages, sceneArtwork, scenePreview } from './images.js';
import { showDialog } from './forms.js';
import { openingDetails, participant } from './active.js';

function facts(entries) {
  return `<dl class="archive-facts">${entries.filter(([, value]) => value)
    .map(([key, value]) => `<dt>${esc(key)}</dt><dd>${esc(value)}</dd>`).join('')}</dl>`;
}

function archiveDetails(item, data, date) {
  const opening = item.opening;
  const clothing = item.activeClothing;
  const worn = rows(slots).map(([slot, label]) => [
    label, clothing?.slots[slot]?.map((layer) => layer.name || layer.id).join(' → '),
  ]);
  const hair = rows(item.activeHairstyles).map(([actor, style]) =>
    [data.characters[actor]?.name || actor, style.name || style.id]);
  return `${scenePreview(item.scene)}${facts([
    [t('Character'), data.characters[item.character]?.name || item.character],
    [t('Model ID'), item.model],
    [t('Chat ID'), item.chatId],
    [t('Started'), date(item.createdAt)],
    [t('Ended'), item.archivedAt && date(item.archivedAt)],
    [t('Time of day'), opening?.period],
    [t('Weather'), weather[opening?.weather] || opening?.weather],
  ])}
  <section><h3>${t('Opening scene')}</h3><p class="prose">${esc(item.scene.prompt)}</p></section>
  ${item.notes ? `<section><h3>${t('Latest developments')}</h3><p class="prose">${esc(item.notes)}</p></section>` : ''}
  ${openingDetails(item)}
  ${hair.length ? `<section><h3>${t('Hairstyles')}</h3>${facts(hair)}</section>` : ''}
  ${clothing ? `<section><h3>${t('Clothing at the end')}</h3>
    ${facts([[t('Original outfit'), clothing.outfitName], ...worn])}
    ${worn.some(([, value]) => value) ? '' : `<p>${t('No garments recorded.')}</p>`}</section>` : ''}`;
}

export async function listArchive(page, data, notify, query = '') {
  page.innerHTML = `<div class="heading"><div><h2>${t('Archive')}</h2>
    <p>${t('Review ended scenarios and notes here. The messages stay in Open WebUI.')}</p></div>
    <button class="outline" data-section="archive">${icon('refresh')}${t('Refresh')}</button></div>
    <div class="filters" hidden><label>${icon('search', 18)}
      <input type="search" aria-label="${t('Search archive')}" placeholder="${t('Search by title, character, model or chat ID')}"></label></div>
    <div id="archive-list"><p>${t('Loading scenarios …')}</p></div>`;
  const list = page.querySelector('#archive-list');
  const search = page.querySelector('input[type="search"]');
  search.value = query;
  const stamp = new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short', timeZone: data.timeZone });
  const date = (value) => stamp.format(new Date(value));

  async function view(id) {
    const { data: { item, hasActive } } = await api(`archive/${id}`);
    if (!list.isConnected || document.querySelector('#dialog').open) return;
    const finish = async (message) => {
      notify(message);
      await listArchive(page, data, notify, search.value);
    };
    const warning = hasActive
      ? `<p class="warning">${t('This chat already has an active scenario. End it before reactivating this one.')}</p>` : '';
    const form = showDialog(item.title, warning + archiveDetails(item, data, date), t('Reactivate'),
      async () => {
        if (hasActive) return false;
        await api(`archive/${id}/restore`, {});
        await finish(t('Scenario reactivated in its original chat.'));
      },
      async () => {
        await api(`archive/${id}`, undefined, undefined, 'DELETE');
        await finish(t('Archived scenario permanently deleted.'));
      }, true, t('Permanently delete “{title}” from the archive? This cannot be undone. The Open WebUI chat will remain.', { title: item.title }),
    );
    form.classList.add('archive-view');
    loadImages(form);
    form.querySelector('[type=submit]').disabled = hasActive;
    form.querySelector('footer [data-close]').textContent = t('Close');
    form.querySelector('[data-delete]').title = t('Delete permanently');
  }

  try {
    const { data: entries } = await api('archive');
    if (!entries.length) {
      list.innerHTML = `<div class="panel empty-active"><span class="tile night">${icon('archive', 24)}</span>
        <h3>${t('The archive is empty')}</h3><p>${t('End a scenario under Active scenarios to save it here.')}</p></div>`;
      return;
    }
    search.closest('.filters').hidden = false;
    function render() {
      const term = search.value.trim().toLocaleLowerCase(locale);
      const matches = entries.filter((entry) => [entry.title, entry.character, participant(entry, data),
        entry.chatId, entry.excerpt, date(entry.archivedAt ?? entry.createdAt)]
        .some((value) => value.toLocaleLowerCase(locale).includes(term)));
      list.innerHTML = matches.length ? `<div class="list">${matches.map((entry) => `
        <button class="library archive-row" data-archive="${esc(entry.archiveId)}">
          ${sceneArtwork(entry, entry.scenarioId == null ? 'clock' : 'archive')}
          <span><b>${esc(entry.title)}</b>
            <small>${entry.scenarioId == null ? t('Daily routine') + ' · ' : ''}${esc(participant(entry, data))}</small>
            <small class="excerpt">${esc(entry.excerpt)}</small></span>
          <span class="archive-stamp">${entry.archivedAt ? t('Ended') : t('Started')} · ${esc(date(entry.archivedAt ?? entry.createdAt))}</span>
          ${icon('right', 18)}
        </button>`).join('')}</div>` : `<div class="panel empty-active">${t('No matching scenarios.')}</div>`;
      loadImages(list);
    }
    search.oninput = render;
    list.onclick = async (event) => {
      const button = event.target.closest('[data-archive]');
      if (!button) return;
      button.disabled = true;
      try {
        await view(button.dataset.archive);
      } catch (error) {
        notify(error.message);
      } finally {
        button.disabled = false;
      }
    };
    render();
  } catch (error) {
    list.textContent = error.message;
  }
}
