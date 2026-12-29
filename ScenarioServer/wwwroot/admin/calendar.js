import { t, locale } from './i18n.js';
import { icon } from './icons.js';
import { calendarEntries, calendarYear, dayName, esc, localNow, options, rows, weekdays } from './common.js';
import { permission } from './automation.js';
import { showDialog } from './dialog.js';

export function specialDayFields(data, rule) {
  const setting = rule.specialDays;
  const when = (day) => day.date ? format(day.date, {
    day: 'numeric', month: 'short', year: day.annual === false ? 'numeric' : undefined,
  }) : '';
  const mode = !setting ? '' : setting.only ? 'only' : 'background';
  const choices = { background: t('Optional background'), only: t('Special days only') };
  const entries = rows(calendarEntries(data)).sort((a, b) => a[1].name.localeCompare(b[1].name, locale));
  return `<div class="occasion-fields">
    <label>${t('Special days')}<select name="dayMode">${options(choices, mode, t('Off'))}</select></label>
    <p class="day-background">${t('Include the three days before and after today. The character can mention them when relevant.')}</p>
    <p class="day-only">${t('Only start on a matching date. The opening includes the name and note. Place them with')} <code>[mærkedagsnavn]</code> ${t('and')} <code>[mærkedagstekst]</code>.</p>
    <details ${setting?.ids?.length ? 'open' : ''}>
      <summary>${t('Choose specific days')}</summary>
      <p>${t('Leave all unchecked to use every enabled day, including new ones.')}</p>
      <div class="occasion-picks">${entries.map(([key, day]) => `<label>
        <input type="checkbox" name="dayId" value="${esc(key)}" ${setting?.ids?.includes(key) ? 'checked' : ''}>
        <span>${esc(day.name)}${day.date ? ` · ${when(day)}` : ''}${day.enabled === false ? ` · ${t('Off')}` : ''}</span></label>`).join('')}</div>
    </details></div>`;
}

export function readSpecialDays(values) {
  const mode = values.get('dayMode');
  if (!mode) return undefined;
  const ids = values.getAll('dayId');
  return { only: mode === 'only', ids: ids.length ? ids : undefined };
}

const format = (date, fields) => new Intl.DateTimeFormat(locale, { ...fields, timeZone: 'UTC' })
  .format(new Date(date + 'T00:00:00Z'));
const two = (n) => String(n).padStart(2, '0');
let selected;

function editDay(data, save, date, id) {
  const entries = calendarEntries(data);
  const day = id ? entries[id] : {};
  const movable = day.easterOffset != null;
  const fields = `<label>${t('Name')}<input name="name" maxlength="120" required value="${esc(day.name)}"></label>
    <label>${t('Date')}<input type="date" name="date" required min="0001-01-01" max="9999-12-31"
      value="${esc(date)}" ${movable ? 'readonly' : ''}></label>
    ${movable ? `<p class="hint">${t('This date follows Easter and is calculated every year.')}</p>`
      : permission('annual', t('Repeat every year'), day.annual !== false)}
    <label>${t('Note for the character')}<textarea name="note" rows="3" maxlength="2000"
      placeholder="${t('For example, wish {{USER_NAME}} a happy birthday.')}">${esc(day.text)}</textarea></label>
    ${permission('enabled', t('Enable special day'), day.enabled !== false)}
    <p class="hint">${t('The calendar is shared by all characters and users. Only selected rules use it.')}</p>`;
  const persist = async (item) => {
    const draft = structuredClone(data);
    draft.specialDays = { ...entries };
    if (item) {
      const key = id ?? 'day-' + crypto.getRandomValues(new Uint32Array(2)).join('-');
      draft.specialDays[key] = item;
      selected = item.date ?? date;
    } else {
      const rules = [...Object.values(data.scenarios),
        ...Object.values(data.characters).flatMap((actor) => [actor.default, ...actor.periods])];
      if (rules.some((rule) => rule?.specialDays?.ids?.includes(id)))
        throw new Error(t('This day is in use. Disable it or deselect it in routines and scenarios first.'));
      delete draft.specialDays[id];
    }
    await save(draft);
  };
  showDialog(id ? t('Edit special day') : t('New special day'), fields, id ? t('Save changes') : t('Create'),
    (form) => {
      const v = new FormData(form);
      const name = v.get('name').trim();
      if (!name) throw new Error(t('Enter a name.'));
      return persist({
        ...day, name, text: v.get('note').trim() || undefined, enabled: v.has('enabled'),
        date: movable ? undefined : v.get('date'), annual: movable || v.has('annual'),
      });
    }, id ? () => persist(null) : null);
}

function monthGrid(today, dates, entries) {
  const prefix = selected.slice(0, 8);
  const first = new Date(prefix + '01T00:00:00Z');
  const blanks = (first.getUTCDay() + 6) % 7;
  const last = new Date(first);
  last.setUTCMonth(first.getUTCMonth() + 1, 0);
  const labels = weekdays.map((day) => `<span>${dayName(day)}</span>`).join('');
  const grid = Array.from({ length: last.getUTCDate() }, (_, i) => {
    const date = prefix + two(i + 1);
    const names = rows(dates).filter(([id, value]) => value === date && entries[id].enabled !== false)
      .map(([id]) => entries[id].name);
    const label = [format(date, { dateStyle: 'long' }), ...names].join(' · ');
    return `<button data-date="${date}" aria-label="${esc(label)}" title="${esc(label)}"
      aria-pressed="${date === selected}" ${date === today ? 'aria-current="date"' : ''}
      class="${names.length ? 'marked' : ''}">${i + 1}</button>`;
  }).join('');
  const months = Object.fromEntries(Array.from({ length: 12 }, (_, i) => [two(i + 1),
    format('2000-' + two(i + 1) + '-01', { month: 'long' })]));
  return `<div class="month-nav">
    <button class="mini" data-move="-1" aria-label="${t('Previous month')}">${icon('left')}</button>
    <select aria-label="${t('Month')}">${options(months, selected.slice(5, 7))}</select>
    <input type="number" aria-label="${t('Year')}" min="1" max="9999" value="${selected.slice(0, 4)}">
    <button class="mini" data-move="1" aria-label="${t('Next month')}">${icon('right')}</button>
  </div><div class="month-grid">${labels}${'<i></i>'.repeat(blanks)}${grid}</div>`;
}

export function showCalendar(page, data, save) {
  const today = localNow(data.timeZone).date;
  selected ??= today;
  let revision = 0;
  async function render(date) {
    const year = Number(date.slice(0, 4));
    if (year < 1 || year > 9999) return;
    const token = ++revision;
    let calendar;
    try {
      calendar = await calendarYear(year);
    } catch (error) {
      if (token === revision) page.innerHTML = `<p>${esc(error.message)}</p>`;
      return;
    }
    if (token !== revision) return;
    selected = date;
    const { entries, dates } = calendar;
    const all = rows(entries).sort(([a], [b]) =>
      (dates[a] ?? entries[a].date).localeCompare(dates[b] ?? entries[b].date));
    const current = all.filter(([id]) => dates[id]);
    const other = all.filter(([id]) => !dates[id]);
    const onDay = current.filter(([id]) => dates[id] === selected);
    const row = ([id, day]) => {
      const when = dates[id] ?? day.date;
      const label = day.holiday ? t('Public holiday') : day.annual === false ? t('Once') : t('Every year');
      return `<button class="occasion-row" data-occasion="${esc(id)}">
        <time datetime="${when}"><strong>${Number(when.slice(-2))}</strong>${format(when, { month: 'short' })}</time>
        <span><strong>${esc(day.name)}</strong>
          <small>${day.enabled === false ? `<b class="off-badge">${t('Off')}</b> ` : ''}${label}${!dates[id] ? ' · ' + when.slice(0, 4) : ''}${day.text ? ' · ' + esc(day.text) : ''}</small>
        </span>${icon('edit', 16)}</button>`;
    };
    page.innerHTML = `<div class="heading calendar-heading"><div><h2>${t('Special days')}</h2>
      <p>${t('Choose which days to use in a daily routine or scenario template.')}</p></div>
      <button class="outline" data-today>${icon('calendar')}${t('Today')}</button></div>
      <div class="calendar-layout"><section class="month-panel">${monthGrid(today, dates, entries)}
        <div class="day-detail">
          <h3>${format(selected, { dateStyle: 'long' })}</h3>
          ${onDay.map(row).join('') || `<p>${t('No special days on this date.')}</p>`}
          <button class="primary" data-add-day>${icon('plus', 16)}${t('New special day')}</button>
        </div></section>
        <section class="agenda"><h3>${t('Calendar')} · ${year} <span class="count">${current.length}</span></h3>
        ${current.map(row).join('') || `<p>${t('No special days this year.')}</p>`}
        ${other.length ? `<details><summary>${t('Other years')} (${other.length})</summary>${other.map(row).join('')}</details>` : ''}
        </section></div>`;
    const view = page.querySelector('.calendar-layout');
    page.querySelector('[data-today]').onclick = () => render(today);
    view.querySelector('select').onchange = (e) => render(selected.slice(0, 5) + e.target.value + '-01');
    view.querySelector('input').onchange = (e) => {
      const value = e.target.valueAsNumber;
      if (Number.isInteger(value) && value >= 1 && value <= 9999)
        render(String(value).padStart(4, '0') + selected.slice(4, 8) + '01');
      else e.target.value = year;
    };
    view.onclick = (event) => {
      const button = event.target.closest('button');
      if (!button) return;
      const { date, move, occasion } = button.dataset;
      if (date) return render(date);
      if (move) {
        const first = new Date(selected.slice(0, 8) + '01T00:00:00Z');
        first.setUTCMonth(first.getUTCMonth() + Number(move));
        if (first.getUTCFullYear() > 0 && first.getUTCFullYear() < 10000)
          render(first.toISOString().slice(0, 10));
      } else if (occasion) editDay(data, save, dates[occasion] ?? entries[occasion].date, occasion);
      else if (button.hasAttribute('data-add-day')) editDay(data, save, selected);
    };
  }
  render(selected);
  return () => { revision++; };
}
