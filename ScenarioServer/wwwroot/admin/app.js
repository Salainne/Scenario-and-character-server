import { showCalendar } from './calendar.js';
import { mountSheet } from './sheet.js';
import { mountProducts, setupProductEditor } from './products.js';
import { icon } from './icons.js';
import { categoryLabel } from './clothing.js';
import { activities, api, calendarYear, daySummary, defaultActive, esc, localNow, names, options, rows, schedule, slots, weather } from './common.js';
import { edit, preview, showDialog } from './forms.js';
import { startScenario } from './open-webui.js';
import { listActive } from './active.js';
import { listArchive } from './archive.js';
import { showDebug } from './debug.js';
import { loadImages, sceneArtwork, storedImage } from './images.js';
import { t, locale, languagePicker, setLanguage } from './i18n.js';

const sidebar = document.querySelector('#sidebar');
const toolbar = document.querySelector('#toolbar');
const page = document.querySelector('#page');
const notice = document.querySelector('#notice');
const tabs = {
  periods: ['Daily routine', 'clock'],
  wardrobe: ['Wardrobe', 'shirt'],
  appearance: ['Appearance', 'scissors'],
  sheet: ['Character sheet', 'sheet'],
  outfits: ['Outfits', 'hanger'],
  profile: ['Profile', 'person'],
};
const sections = {
  character: 'Characters',
  characters: 'Characters',
  scenarios: 'Scenario templates',
  active: 'Active scenarios',
  archive: 'Archive',
  calendar: 'Calendar',
  models: 'Models',
  debug: 'Debug',
};
const navIcons = { scenarios: 'scene', active: 'active', calendar: 'calendar', models: 'model', debug: 'pulse' };
let data,
  stopView,
  version,
  current,
  section = 'character',
  characterQuery = '',
  tab = 'periods',
  timer,
  lastTime;

function notify(message) {
  clearTimeout(timer);
  notice.textContent = message;
  notice.hidden = false;
  timer = setTimeout(() => (notice.hidden = true), 3200);
}

const currentYear = (catalog) => Number(localNow(catalog.timeZone).date.slice(0, 4));

function themePicker() {
  const selected = document.documentElement.dataset.themePreference;
  const choices = [
    ['light', 'sun', t('Light theme')],
    ['system', 'monitor', t('Use system theme')],
    ['dark', 'night', t('Dark theme')],
  ];
  return `<div class="theme-picker" role="group" aria-label="${t('Theme')}">
    <span>${t('Theme')}</span>
    <div class="view-switch">${choices.map(([value, symbol, label]) =>
      `<button type="button" data-set-theme="${value}" aria-pressed="${selected === value}"
        aria-label="${label}" title="${label}">${icon(symbol, 17)}</button>`).join('')}</div>
  </div>`;
}

const navigationKey = 'scenebook.navigation';

function restoreNavigation() {
  const people = data.characters;
  current = Object.keys(people)[0];
  try {
    const saved = JSON.parse(localStorage.getItem(navigationKey));
    if (!saved || typeof saved.section !== 'string' || !Object.hasOwn(sections, saved.section)) return;
    section = saved.section;
    if (typeof saved.current === 'string' && Object.hasOwn(people, saved.current)) {
      current = saved.current;
      if (typeof saved.tab === 'string' && Object.hasOwn(tabs, saved.tab)) tab = saved.tab;
    } else if (section === 'character') section = 'characters';
  } catch { /* Missing or blocked browser storage should never prevent sign-in. */ }
}

async function openCatalog() {
  const result = await api('catalog');
  await calendarYear(currentYear(result.data), true);
  ({ data, version } = result);
  restoreNavigation();
  render();
}

async function load() {
  try {
    await openCatalog();
  } catch (error) {
    if (error.status === 401) {
      showDialog(
        t('Open Scenebook'),
        `${languagePicker()}${themePicker()}<p>${t('Enter the server’s admin key. Without a key, only localhost has access.')}</p>
        <label>${t('Admin key')}<input type="password" name="key" autocomplete="current-password" required></label>`,
        t('Open'),
        async (form) => {
          api.key = form.elements.key.value;
          await openCatalog();
        },
        null,
        false,
      );
    } else {
      page.innerHTML = `<h2>${t('Could not load the catalog')}</h2><p>${esc(error.message)}</p><button data-action="retry">${t('Try again')}</button>`;
    }
  }
}

function avatar(id, large = false) {
  const art = id === 'agnes' || id === 'birk';
  return `<span class="avatar ${large ? 'portrait' : ''}" aria-hidden="true">${
    art ? `<img alt="" src="${id}.svg">` : esc((data.characters[id].name || id).slice(0, 1).toUpperCase())
  }${data.characters[id].portrait ? storedImage(data.characters[id].portrait, 'custom-avatar') : ''}</span>`;
}

function render() {
  stopView?.();
  try {
    localStorage.setItem(navigationKey, JSON.stringify({ section, current, tab }));
  } catch { /* Navigation still works without storage. */ }
  stopView = null;
  delete page.dataset.layout;
  const person = current && data.characters[current];
  const who = person?.name || current;
  const now = localNow(data.timeZone);
  lastTime = now.time;
  sidebar.innerHTML = `<div class="brand"><img src="book.svg" alt="">${t('Scenebook')}</div>
    <nav aria-label="${t('Library')}">
      <button class="nav-title ${section === 'characters' ? 'selected' : ''}" data-section="characters">
        ${icon('people', 20)} ${t('Characters')}${icon('grid', 16)}
      </button>
      <div class="cast">${rows(data.characters)
        .map(
          ([id, c]) =>
            `<button data-character="${esc(id)}" class="${section === 'character' && id === current ? 'selected' : ''}">${avatar(id)}<span>${esc(c.name || id)}</span></button>`,
        )
        .join('')}
      <button data-new="characters" class="new">${icon('plus', 17)} ${t('New character')}</button></div>
      <div class="nav-links">${rows(navIcons)
        .map(
          ([k, symbol]) =>
            `<button data-section="${k}" class="${section === k ? 'selected' : ''}">${icon(symbol, 20)}${t(sections[k])}</button>`,
        )
        .join('')}</div>
    </nav>
    <div class="bottom">
      <button data-section="archive" class="${section === 'archive' ? 'selected' : ''}">${icon('archive', 20)}${t('Archive')}</button>
      ${themePicker()}${languagePicker()}<button data-action="settings">${icon('settings', 20)}${t('Settings')}</button>
    <div class="zone"><i></i><span>${esc(data.timeZone)}</span><time>${now.time}</time></div></div>`;
  toolbar.innerHTML = `<button class="mini mobile" data-action="menu" aria-label="Menu">${icon('menu', 22)}</button>
    <div class="crumb">${section === 'character' && person
      ? `<button data-section="characters">${t('Characters')}</button>${icon('right', 15)} <b>${esc(who)}</b>`
      : t(sections[section])}</div>
    ${person ? `<button class="primary" data-action="preview">${icon('play', 16)} ${t('Preview prompt')}</button>` : ''}`;
  loadImages(sidebar);
  if (section === 'debug') {
    stopView = showDebug(page, data, notify, (model) => edit('models', null, data, current, save, model));
    return;
  }
  if (section === 'active') {
    stopView = listActive(page, data, notify);
    setupSceneViews(section);
    return;
  }
  if (section === 'calendar') {
    stopView = showCalendar(page, data, save);
    return;
  }
  if (section === 'archive') return listArchive(page, data, notify);
  if (section === 'scenarios' || section === 'models') {
    page.innerHTML = library(section);
    if (section === 'scenarios') {
      setupSceneViews(section);
      loadImages(page);
    }
    return;
  }
  if (!person) {
    page.innerHTML = `<h1>${t('Characters')}</h1><button class="primary" data-new="characters">${t('Create your first character')}</button>`;
    return;
  }
  if (section === 'characters') return characterOverview();
  if (tab === 'sheet') page.dataset.layout = 'sheet';
  page.innerHTML = `<section class="cover"><div class="banner">
    ${person.banner ? storedImage(person.banner, 'custom-banner') : ''}
    ${avatar(current, true)}
    <div><h1>${esc(who)}</h1><div>${esc(person.title || current)}</div></div>
    <button class="photo-button" data-edit="characters" data-id="${esc(current)}" title="${t('Change portrait and banner')}" aria-label="${t('Change portrait and banner')}">${icon('camera', 19)}</button></div>
    <div class="tabs">${rows(tabs)
      .map(
        ([key, [label, symbol]]) => `<button data-tab="${key}" class="${tab === key ? 'active' : ''}">
      ${icon(symbol)}${t(label)}${['wardrobe', 'outfits'].includes(key) ? `<span class="count">${rows(person[key]).length}</span>` : ''}</button>`,
      )
      .join('')}</div></section>
    ${tab === 'sheet' ? '<div data-sheet></div>' : tab === 'periods' ? periods(person, now) : tab === 'profile' ? profile(person) : tab === 'appearance' ? appearance(person) : collection(person)}`;
  if (tab === 'sheet') stopView = mountSheet(page.querySelector('[data-sheet]'), current);
  if (page.querySelector('[data-draw-all]')) stopView = mountProducts(page, current, tab, notify);
  loadImages(page);
}

function characterOverview() {
  const people = rows(data.characters);
  page.innerHTML = `<div class="heading cast-heading">
    <h2>${t('Characters')} <span class="count" aria-live="polite">${people.length}</span></h2>
    <div class="filters"><label>${icon('search')}<input type="search" id="cast-search"
      placeholder="${t('Search characters')}" aria-label="${t('Search characters')}"></label></div>
    <button class="outline" data-new="characters">${icon('plus', 17)}${t('New character')}</button>
  </div>
  <div class="cards">${people.map(([id, person]) => {
    const description = (person.appearance || person.systemPrompt || '').replace(/\s+/g, ' ').trim();
    const excerpt = description.length > 180 ? description.slice(0, 179).trimEnd() + '…' : description;
    return `<button class="card character-card" data-character="${esc(id)}">
      <span class="cast-banner">${person.banner ? storedImage(person.banner, 'custom-banner') : ''}</span>
      ${avatar(id)}${icon('right', 18)}
      <span class="cast-name"><b>${esc(person.name || id)}</b> ${person.title ? `<small>${esc(person.title)}</small>` : ''}</span>
      ${excerpt ? `<span class="desc">${esc(excerpt)}</span>` : ''}
    </button>`;
  }).join('')}</div>
  <p class="empty" hidden>${t('No matching characters.')}</p>`;
  const search = page.querySelector('#cast-search');
  const cards = [...page.querySelectorAll('.character-card')].map((card) => ({
    card,
    label: (card.dataset.character + ' ' + card.textContent).replace(/\s+/g, ' ').toLocaleLowerCase(locale),
  }));
  function filter() {
    const query = search.value.trim().toLocaleLowerCase(locale);
    let count = 0;
    for (const { card, label } of cards) {
      card.hidden = !label.includes(query);
      if (!card.hidden) count++;
    }
    page.querySelector('.count').textContent = count;
    page.querySelector('.empty').hidden = count > 0;
  }
  search.value = characterQuery;
  search.oninput = () => {
    characterQuery = search.value;
    filter();
  };
  filter();

  // Load banners as each card approaches the viewport, including after a search.
  const observer = new IntersectionObserver((entries) => {
    for (const { target, isIntersecting } of entries) {
      if (!isIntersecting) continue;
      observer.unobserve(target);
      loadImages(target);
    }
  }, { rootMargin: '300px' });
  for (const { card } of cards) if (card.querySelector('[data-image]')) observer.observe(card);
  stopView = () => observer.disconnect();
}

// Layout is local to this browser. Switching it keeps the current rows and active-chat polling intact.
function setupSceneViews(key) {
  const preference = 'scenebook.layout.' + key;
  const picker = document.createElement('div');
  picker.className = 'view-switch';
  picker.setAttribute('role', 'group');
  picker.setAttribute('aria-label', t('Scenario view'));
  picker.innerHTML = ['list', 'grid'].map((view) => {
    const label = view === 'list' ? t('List view') : t('Grid view');
    return `<button type="button" data-view="${view}" title="${label}" aria-label="${label}">${icon(view, 18)}</button>`;
  }).join('');
  page.querySelector('.heading .tools').prepend(picker);

  function select(view) {
    page.dataset.layout = view;
    for (const button of picker.children)
      button.setAttribute('aria-pressed', String(button.dataset.view === view));
  }
  let saved;
  try { saved = localStorage.getItem(preference); } catch { /* Storage is optional. */ }
  select(saved === 'grid' ? 'grid' : 'list');
  picker.onclick = (event) => {
    const view = event.target.closest('button')?.dataset.view;
    if (!view) return;
    select(view);
    try { localStorage.setItem(preference, view); } catch { /* Keep this view until navigation. */ }
  };
}

function heading(title, text, key, action) {
  const clothes = key === 'wardrobe' || key === 'outfits';
  return `<div class="heading ${clothes ? 'wardrobe-heading' : ''}"><div><h2>${title}</h2><p>${text}</p></div>
    <div class="tools">
      ${clothes && rows(data.characters[current][key]).length
        ? `<button class="outline product-all" data-draw-all disabled>${icon('spark',17)}${t('Draw all')}</button>` : ''}
      ${clothes ? `<button class="outline" data-new="categories">${icon('settings', 17)}${t('Categories')}</button>` : ''}
      ${action ? `<button class="outline" data-new="${key}">${icon('plus', 17)}${action}</button>` : ''}
    </div></div>`;
}

function periodRow(p, standard = false) {
  const hour = Number(p.from?.slice(0, 2));
  const symbol = standard
    ? 'fallback'
    : hour < 5 || hour >= 21
      ? 'night'
      : hour < 9
        ? 'dawn'
        : hour < 12
          ? 'sun'
          : hour < 17
            ? 'day'
            : 'dusk';
  const all = activities(p);
  const count = all.filter((entry) => entry.enabled !== false).length;
  const days = [daySummary(p), p.specialDays?.only && t('Special days only')].filter(Boolean).join(' · ');
  const outfits = p.outfits?.length ?? 0;
  const bySlot = p.clothing?.source === 'garments';
  const outfitLabel = p.clothing
    ? `${esc(categoryLabel(data, p.clothing.categories))}<small>${bySlot ? t('Random garments') : t('Random outfit')}</small>`
    : outfits + ' ' + (outfits === 1 ? t('outfit') : t('outfits'));
  return `<button class="period ${standard ? 'standard' : ''} ${p.active ? 'current' : ''}" data-edit="${standard ? 'default' : 'periods'}" data-id="${p.i ?? ''}">
    <span class="tile ${symbol}">${icon(symbol, 23)}</span>
    <span class="period-name"><strong>${esc(p.name || t('Default'))}</strong>
    ${p.active ? `<small class="live">${t('Active now')}</small>` : ''}
    ${days ? `<small class="period-days">${esc(days)}</small>` : ''}</span>
    <span class="range"><span>${standard ? t('If no period wins') : p.from + ' – ' + p.to}</span>
      <span class="period-chance" title="${standard ? t('Auto-start (%)') : t('Chance (%)')}">${
        standard && !p.autoStart ? '—' : new Intl.NumberFormat(locale, { style: 'percent' }).format((p.chance ?? 100) / 100)
      }</span></span>
    <span class="stat">${icon('shuffle', 16)}${count === all.length ? `${count} ${count === 1 ? t('activity') : t('activities')}` : t('{count}/{total} enabled', { count, total: all.length })}</span>
    <span class="stat">${icon(bySlot ? 'shirt' : 'hanger', 18)}<span class="outfit-label">${outfitLabel}${p.extraLayers?.length ? `<small>+ ${p.extraLayers.length} ${t(p.extraLayers.length === 1 ? 'layer' : 'layers')}</small>` : ''}</span></span>
    ${icon('right', 18)}</button>`;
}

function periods(person, { time, date }) {
  const items = schedule(person, time, date);
  return (
    heading(
      t('Daily routine'),
      t('Periods can overlap. The period is drawn first, then one of its activities. Preview a prompt to see the actual chances.'),
      'periods',
      t('Add period'),
    ) +
    `<div class="list">${items.map((p) => periodRow(p)).join('') || `<p class="empty">${t('No periods yet.')}</p>`}</div>` +
    (person.default
      ? periodRow({ ...person.default, active: defaultActive(person.default, date, items) }, true)
      : `<button class="standard add" data-new="default">${icon('plus')} ${t('Set a default for the rest of the day')}</button>`)
  );
}

function appearance(c) {
  const styles = rows(c.hairstyles);
  return `<div class="heading"><h2>${t('Appearance')}</h2>
    <button class="outline" data-edit="appearance">${icon('edit')}${t('Edit appearance')}</button></div>
    <section class="panel">
      <h3>${t('Physical description')}</h3>
      <p class="prose">${esc(c.appearance || t('Describe permanent features such as eye colour, build and hair colour.'))}</p>
      <p class="appearance-note">${t('This text follows the fixed system prompt. Keep the current hairstyle separate.')}</p>
    </section>
    ${heading(t('Hairstyles'), t('By default, each new chat picks one hairstyle and keeps it.'), 'hairstyles', t('Add hairstyle'))}
    ${styles.length ? `<div class="cards">${styles.map(([id, style]) =>
      `<button class="card" data-edit="hairstyles" data-id="${esc(id)}">
        <span class="tile dusk">${icon('scissors', 22)}</span><span>${esc(style.name)}</span>${icon('edit', 16)}
        ${style.description ? `<span class="desc">${esc(style.description)}</span>` : ''}
      </button>`).join('')}</div>` : `<p class="panel empty">${t('No hairstyles yet. Without a hairstyle, the scene leaves the hair unspecified.')}</p>`}`;
}

function profile(c) {
  return `<div class="heading"><h2>${t('Profile')}</h2><button class="outline" data-edit="characters" data-id="${esc(current)}">${icon('edit')}${t('Edit character')}</button></div>
    <section class="panel"><h3>${t('System prompt')}</h3><p class="prose">${esc(c.systemPrompt)}</p><h3>${t('Character ID')}</h3><p>${esc(current)}</p>
    <h3>${t('Linked models')}</h3><p>${esc(
      rows(data.models)
        .filter(([, m]) => m.character === current)
        .map(([id]) => id)
        .join(', ') || t('None yet'),
    )}</p></section>`;
}

function collection(c) {
  const clothes = tab === 'wardrobe';
  const items = rows(c[tab]);
  return (
    heading(
      clothes ? t('Wardrobe') : t('Outfits'),
      clothes
        ? t('Each garment fits one slot in an outfit.')
        : t('Combine garments into outfits for periods and scenarios.'),
      tab,
      clothes ? t('Add garment') : t('New outfit'),
    ) +
    (clothes && items.length
      ? `<div class="filters"><label>${icon('search')}<input type="search" id="search" placeholder="${t('Search wardrobe')}" aria-label="${t('Search wardrobe')}"></label><select aria-label="${t('Filter by slot')}" id="slot">${options(slots, null, t('All slots'))}</select></div>`
      : '') +
    `<div data-art-progress role="status" hidden><progress></progress><span></span></div>
    <div class="cards">${items
      .map(([id, v]) => {
        const pieces = rows(v.slots).flatMap(([slot, layers]) =>
          layers.map((layer) => {
            if (typeof layer === 'string') return c.wardrobe[layer].name;
            const choice = layer.categories.includes('*')
              ? t('Random')
              : t('Random · {category}', { category: categoryLabel(data, layer.categories) });
            return `${slots[slot]} (${choice})`;
          }),
        );
        const detail = clothes
          ? slots[v.slot]
          : pieces.length + ' ' + (pieces.length === 1 ? t('item') : t('items'));
        return `<div class="card product-card" data-id="${esc(id)}" data-name="${esc(v.name)}" data-slot="${esc(v.slot)}">
          <span data-photo="${esc(v.name)}" class="tile ${clothes ? 'day' : 'dusk'}">${icon(clothes ? 'shirt' : 'hanger', 26)}</span>
          <div><b>${esc(v.name)}</b><small>${esc([detail, categoryLabel(data, v.categories)].join(' · '))}</small></div>
          <div class="product-actions">
            <button class="mini" data-edit="${tab}" data-id="${esc(id)}" aria-label="${t('Edit')} · ${esc(v.name)}">${icon('edit', 16)}</button>
            <button class="mini" data-draw disabled title="${t('Draw with AI')}">${icon('spark', 17)}</button>
          </div>
          <span class="desc">${esc(clothes ? v.description || v.name : pieces.join(' · '))}</span>
          <button data-draw-state hidden></button>
        </div>`;
      })
      .join(
        '',
      )}</div><p class="empty" id="no-items" ${items.length ? 'hidden' : ''}>${items.length ? t('No matching items.') : clothes ? t('The wardrobe is empty.') : t('No outfits yet.')}</p>`
  );
}

function scenarioSummary(scene, percent) {
  const cast = rows(scene.participants).map(
    ([actor, when]) =>
      (data.characters[actor].name || actor) + (when.from ? ' ' + when.from + '–' + when.to : t(' all day')),
  );
  if (scene.chance === 0 && scene.enabled !== false) cast.unshift(t('Manual or fixed only'));
  if (!cast.length) cast.push(t('Fixed selection only'));
  const days = daySummary(scene);
  if (days) cast.unshift(days);
  if (scene.specialDays?.only) cast.unshift(t('Special days only'));
  const status = scene.enabled === false ? `<b class="off-badge">${t('Off')}</b> ` : '';
  return `<small class="cast-summary">${status}<strong>${percent.format((scene.chance ?? 100) / 100)}</strong> · ${esc(cast.join(' · '))}</small>`;
}

function library(key) {
  const scene = key === 'scenarios';
  const percent = new Intl.NumberFormat(locale, { style: 'percent' });
  return (
    heading(
      t(sections[key]),
      scene
        ? t('Only scenarios available to the character at chat start enter the draw. Preview a prompt to see the actual chances.')
        : t(
            'Link a model to a character. Pick a scenario or let the server choose at the start of each chat.',
          ),
      key,
      scene ? t('New scenario') : t('New model'),
    ) +
    `<div class="list">${
      rows(data[key])
        .map(
          ([id, v]) => {
            if (!scene) return `<button class="library" data-edit="models" data-id="${esc(id)}">
              <span class="tile night">${icon('model', 22)}</span>
              <span><b>${esc(v.name || id)}</b><small>${esc([names(data.characters)[v.character], v.scenario ? names(data.scenarios)[v.scenario] : t('Automatic at chat start'), weather[v.weather], v.useModelTools && t('Tools')].filter(Boolean).join(' · '))}</small></span>
              ${icon('edit')}</button>`;
            const name = esc(v.name || id);
            return `<div class="library template-row">
              ${sceneArtwork(v, 'scene', 'day')}
              <span class="scene-copy"><b>${name}</b><small class="excerpt-text">${esc(v.prompt)}</small>${scenarioSummary(v, percent)}</span>
              <span class="tools">
                <button class="mini launch" data-start="${esc(id)}" ${v.enabled === false ? 'disabled' : ''}
                  title="${t('Start scenario')}" aria-label="${t('Start scenario')} – ${name}">${icon('play', 17)}</button>
                <button class="mini" data-edit="scenarios" data-id="${esc(id)}"
                  title="${t('Edit scenario')}" aria-label="${t('Edit scenario')} – ${name}">${icon('edit')}</button>
              </span></div>`;
          },
        )
        .join('') || `<p class="empty">${t('None yet.')}</p>`
    }</div>`
  );
}

async function save(draft, focusId) {
  const lastYear = currentYear(data);
  const result = await api('catalog', draft, version);
  data = draft;
  version = result.version;
  if (section === 'calendar' || currentYear(data) !== lastYear) {
    try {
      await calendarYear(currentYear(data), true);
    } catch (error) {
      notify(error.message);
      render();
      return;
    }
  }
  if (focusId) {
    current = focusId;
    section = 'character';
    characterQuery = '';
    tab = 'periods';
  }
  if (!Object.hasOwn(data.characters, current)) {
    current = Object.keys(data.characters)[0];
    tab = 'periods';
    if (section === 'character') section = 'characters';
  }
  render();
  notify(t('Changes saved'));
}

document.addEventListener('click', (event) => {
  const button = event.target.closest('button');
  if (button?.dataset.language) {
    setLanguage(button.dataset.language);
    if (data) render();
    else {
      document.querySelector('dialog').close();
      load();
    }
    return;
  }
  if (button?.dataset.action === 'menu') return document.body.classList.toggle('menu');
  if (document.body.classList.contains('menu')) {
    document.body.classList.remove('menu');
    if (!sidebar.contains(event.target)) return;
  }
  if (!button || button.closest('dialog')) return;
  const d = button.dataset;
  if (d.action === 'retry') return load();
  if (d.start) return startScenario(data, d.start);
  if (d.action === 'preview') return preview(data, current);
  if (d.action === 'settings') return edit('settings', null, data, current, save);
  if (d.edit || d.new) {
    const kind = d.edit || d.new;
    const form = edit(kind, d.id, data, current, save);
    if (kind === 'wardrobe' || kind === 'outfits')
      setupProductEditor(form, current, kind, button.closest('.product-card'));
    return;
  }
  if (d.character) {
    current = d.character;
    section = 'character';
    tab = 'periods';
  }
  if (d.section) section = d.section;
  if (d.tab) tab = d.tab;
  if (d.character || d.tab || d.section === 'characters') window.scrollTo(0, 0);
  if (d.section || d.tab || d.character) render();
});

page.addEventListener('input', () => {
  const search = document.querySelector('#search');
  if (!search) return;
  const slot = document.querySelector('#slot').value;
  const cards = [...page.querySelectorAll('.product-card')];
  const query = search.value.trim().toLowerCase();
  cards.forEach(
    (el) =>
      (el.hidden = !!(
        (slot && slot !== el.dataset.slot) ||
        !el.textContent.toLowerCase().includes(query)
      )),
  );
  document.querySelector('#no-items').hidden = cards.some((el) => !el.hidden);
});

setInterval(async () => {
  if (!data) return;
  const { time } = localNow(data.timeZone);
  if (lastTime === time || document.querySelector('dialog').open) return;
  lastTime = time;
  sidebar.querySelector('time').textContent = time;
  if (section === 'character' && tab === 'periods') {
    try {
      await calendarYear(currentYear(data));
      render();
    } catch (error) {
      notify(error.message);
    }
  }
}, 10000);
load();
