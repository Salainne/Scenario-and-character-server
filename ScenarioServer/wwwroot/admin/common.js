import { labels, locale, serverMessage, t } from './i18n.js';
export const slots = labels({
  head: 'Head',
  body: 'Body',
  legs: 'Legs',
  hands: 'Hands',
  ring1: 'Ring 1',
  ring2: 'Ring 2',
  underwear: 'Underwear',
  shoes: 'Shoes',
});
export const weather = labels({
  clear: 'Clear',
  cloudy: 'Cloudy',
  fog: 'Fog',
  rain: 'Rain',
  snow: 'Snow',
  thunder: 'Thunder',
});
export const rows = (data) => Object.entries(data ?? {});
export const names = (data) => Object.fromEntries(rows(data).map(([id, v]) => [id, v.name || id]));
export const activities = (rule) =>
  (rule?.prompts ?? (rule?.prompt ? [rule.prompt] : [])).map((entry) =>
    typeof entry === 'string' ? { text: entry, enabled: true } : entry,
  );
export const weekdays = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday'];

export function dayName(day, format = 'short') {
  // 1 January 2024 was a Monday. Always format in UTC to avoid browser time zone offsets.
  return new Intl.DateTimeFormat(locale, { weekday: format, timeZone: 'UTC' })
    .format(new Date(Date.UTC(2024, 0, 1 + weekdays.indexOf(day))))
    .replace(/\.$/, '');
}

export function daySummary(rule) {
  const days = weekdays.filter((day) => rule?.weekdays?.includes(day));
  if (!days.length || days.length === 7) return '';
  if (days.join() === weekdays.slice(0, 5).join()) return t('Weekdays');
  if (days.join() === weekdays.slice(5).join()) return t('Weekend');
  return days.map((day) => dayName(day)).join(', ');
}

// Keep the calendar and the schedule on the server's calculation of movable dates.
const years = new Map();
export async function calendarYear(year, refresh = false) {
  if (refresh) years.clear();
  if (!years.has(year)) {
    const { data } = await api(`calendar?year=${year}`);
    years.set(year, data);
  }
  return years.get(year);
}

export function calendarEntries(data) {
  return data.specialDays ?? years.values().next().value?.entries ?? {};
}

function canApply(rule, day, date) {
  if (rule.specialDays?.only) {
    const year = years.get(Number(date.slice(0, 4)));
    if (!year || !rows(year.dates).some(([id, value]) => value === date && year.entries[id].enabled !== false &&
      (!rule.specialDays.ids || rule.specialDays.ids.includes(id)))) return false;
  }
  return (!rule.weekdays || rule.weekdays.includes(weekdays[day])) &&
    (rule.outfits?.length || rule.clothing || rule.extraLayers?.length || rule.hairstyle || rows(rule.weather).length ||
      (rule.specialDays && !activities(rule).length) || activities(rule).some((a) => a.enabled !== false));
}

const dayIndex = (date) => (new Date(date + 'T00:00:00Z').getUTCDay() + 6) % 7;

export function defaultActive(rule, date, periods) {
  const tickets = periods.reduce((sum, p) => sum + (p.active ? p.chance ?? 100 : 0), 0);
  return !!canApply(rule, dayIndex(date), date) && tickets < 100;
}
export const esc = (value) =>
  String(value ?? '').replace(
    /[&<>"']/g,
    (ch) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[ch],
  );

export function options(values, selected, empty) {
  return (
    (empty == null ? '' : `<option value="">${esc(empty)}</option>`) +
    rows(values)
      .map(
        ([id, name]) =>
          `<option value="${esc(id)}" ${id === selected ? 'selected' : ''}>${esc(name)}</option>`,
      )
      .join('')
  );
}

export function localNow(zone) {
  const parts = new Intl.DateTimeFormat('sv-SE', {
    timeZone: zone,
    dateStyle: 'short',
    timeStyle: 'short',
  }).formatToParts(new Date());
  const d = Object.fromEntries(parts.map((p) => [p.type, p.value]));
  return { date: `${d.year}-${d.month}-${d.day}`, time: `${d.hour}:${d.minute}` };
}

export function schedule(character, time, date) {
  const periods = character.periods.map((p, i) => ({ ...p, i })).sort((a, b) => a.from.localeCompare(b.from));
  const today = dayIndex(date);
  const startDay = (p) => time < p.from ? (today + 6) % 7 : today;
  const eligible = periods.filter((p) => canApply(p, startDay(p), date));
  const latest = eligible.findLast((p) => p.from <= time) ?? eligible.at(-1);
  const scheduled = periods.map((p) => {
    const day = startDay(p);
    const to = p.to ?? periods.find((s) => s.from > p.from && canApply(s, day, date))?.from ??
      periods.find((s) => s.from < p.from && canApply(s, (day + 1) % 7, date))?.from ?? p.from;
    const active = p.chance !== 0 && eligible.includes(p) && (p.to == null
      ? p.from === latest?.from
      : p.from < to ? time >= p.from && time < to : time >= p.from || time < to);
    return { ...p, to, active };
  });
  const hasActivities = (p) => activities(p).some((a) => a.enabled !== false);
  if (scheduled.some((p) => p.active && hasActivities(p)))
    for (const p of scheduled) p.active = p.active && hasActivities(p);
  return scheduled;
}

export async function api(path, payload, version, method, signal) {
  const headers = { 'X-Scenario-Admin': '1' };
  if (api.key) headers['X-Admin-Key'] = api.key;
  if (version) headers['If-Match'] = version;
  const upload = payload instanceof Blob;
  if (payload) headers['Content-Type'] = upload ? payload.type : 'application/json';
  const response = await fetch('/api/admin/' + path, {
    method: method ?? (version ? 'PUT' : payload ? 'POST' : 'GET'),
    headers,
    signal,
    body: upload ? payload : JSON.stringify(payload),
  });
  if (response.ok && ['image/png', 'image/jpeg', 'image/webp'].includes(response.headers.get('Content-Type')))
    return { data: await response.blob() };
  const data = response.status === 204 ? null : await response.json().catch(() => null);
  if (!response.ok) {
    const error = new Error(
      response.status === 401
        ? t('Incorrect admin key.')
        : typeof data === 'string'
          ? serverMessage(data)
          : serverMessage(data?.detail) || t('The server rejected the request. Check your entries.'),
    );
    error.status = response.status;
    error.upstreamStatus = data?.upstreamStatus;
    throw error;
  }
  return { data, version: response.headers.get('ETag') };
}
