import { t, locale } from './i18n.js';
import { api, esc, options, rows } from './common.js';

export function toggle(name, label, enabled) {
  return `<label class="switch" title="${label}">
    <input type="checkbox" role="switch" aria-label="${label}" name="${name}" ${enabled !== false ? 'checked' : ''}>
    <span class="switch-on">${t('On')}</span><span class="switch-off">${t('Off')}</span></label>`;
}

export function permission(name, label, enabled) {
  return `<div class="automation-toggle"><strong>${label}</strong>${toggle(name, label, enabled === true)}</div>`;
}

function waits(first, previous = 0) {
  return [first, ...[15, 30, 60, 180].filter((minutes) => minutes > first)]
    .filter((minutes) => minutes > previous);
}

function pauseStatus(item, data) {
  const end = new Date(item.automationPausedUntil);
  if (!item.autoUpdate || !(end > Date.now())) return '';
  const time = new Intl.DateTimeFormat(locale, {
    timeZone: data.timeZone, dateStyle: 'medium', timeStyle: 'short',
  }).format(end);
  return t('Follow-ups paused until {time}', { time });
}

export function followUpStatus(item, data) {
  const paused = pauseStatus(item, data);
  if (paused) return paused;
  if (item.lastFollowUpWaitMinutes === 180) return t('Follow-ups stopped automatically');
  if (!item.autoUpdate) return '';
  const next = waits(data.automation?.waitMinutes ?? 15, item.lastFollowUpWaitMinutes)[0];
  return t('Follow-ups allowed') + ' · ' + t('Minimum wait {minutes} min', { minutes: next });
}

function timeoutFields(label, key, minutes = 300) {
  const values = Array.from({ length: 60 }, (_, i) =>
    `<option value="${i}" ${minutes % 60 === i ? 'selected' : ''}>${String(i).padStart(2, '0')}</option>`);
  return `<fieldset><legend>${label}</legend><div class="split">
    <label>${t('Hours')}<input type="number" name="${key}Hours" required min="0" max="8760" step="1"
      value="${Math.floor(minutes / 60)}"></label>
    <label>${t('Minutes')}<select name="${key}Minutes">${values.join('')}</select></label>
  </div></fieldset>`;
}

export function timeoutSettings(value = {}) {
  return `<section class="scenario-timeouts">
    <h3>${t('Automatic archiving')}</h3>
    <p>${t('Each scenario keeps its own time limits. Activity restarts both timers. Older chats get their limits on the next activity.')}</p>
    <div class="timeout-stages">
      ${timeoutFields(t('Inactive after'), 'inactiveAfter', value.inactiveAfterMinutes)}
      ${timeoutFields(t('Additional time before archiving'), 'archiveAfterInactive', value.archiveAfterInactiveMinutes)}
    </div>
    <output id="archive-total" aria-live="polite"></output>
    <p>${t('Archiving also runs when scenario automation is off. You can restore a scenario from the archive.')}</p>
  </section>`;
}

export function readTimeouts(form) {
  const minutes = (key) => form.elements[key + 'Hours'].valueAsNumber * 60 + Number(form.elements[key + 'Minutes'].value);
  return { inactiveAfterMinutes: minutes('inactiveAfter'), archiveAfterInactiveMinutes: minutes('archiveAfterInactive') };
}

export function setupTimeouts(form) {
  const area = form.querySelector('.scenario-timeouts');
  const total = area.querySelector('#archive-total');
  function update() {
    const limits = readTimeouts(form);
    const error = t('Choose between 1 minute and 365 days for each time limit.');
    let valid = true;
    for (const [key, duration] of Object.entries(limits)) {
      const field = form.elements[key.replace('Minutes', 'Hours')];
      const ok = Number.isInteger(duration) && duration >= 1 && duration <= 525600;
      field.setCustomValidity(ok ? '' : error);
      if (!ok) valid = false;
    }
    const sum = limits.inactiveAfterMinutes + limits.archiveAfterInactiveMinutes;
    total.textContent = valid ? t('Archived after {hours} h {minutes} min without activity', {
      hours: Math.floor(sum / 60), minutes: String(sum % 60).padStart(2, '0'),
    }) : error;
  }
  area.addEventListener('input', update);
  update();
}

export function automationSettings(value = {}) {
  const number = (label, name, current, min = 1, max = 1440) =>
    `<label>${label}<input type="number" name="${name}" required min="${min}" max="${max}" value="${esc(current)}"></label>`;
  return `<section class="automation">
    ${permission('automationEnabled', t('Scenario automation'), value.enabled)}
    <p>${t('Each round can continue one chat. If no chat is participating, a character with permission can start a new one.')}</p>
    <div class="automation-timing">
      ${number(t('Interval (min)'), 'intervalMinutes', value.intervalMinutes ?? 5)}
      ${number(t('Chance (%)'), 'roundChance', value.chance ?? 33, 0, 100)}
      ${number(t('First wait (min)'), 'waitMinutes', value.waitMinutes ?? 15, 1, 180)}
    </div>
    <div class="follow-up-schedule">
      <strong>${t('If you do not reply')}</strong>
      <output for="follow-up-wait" id="follow-up-steps"></output>
      <p>${t('Each wait starts after the previous message. A reply resets the wait until the final follow-up. After that, only you can turn follow-ups back on.')}</p>
    </div>
    <label>${t('Planning model (optional)')}
      <input name="plannerModel" list="planners" maxlength="256" placeholder="${t('Use the character’s model')}" value="${esc(value.plannerModel)}">
    </label><datalist id="planners"></datalist>
    <p>${t('This model receives the character, scene and last two messages. The character’s model always writes the reply.')}</p>
    <p role="status" id="automation-status"></p></section>`;
}

export function setupAutomation(form) {
  const wait = form.elements.waitMinutes;
  wait.id = 'follow-up-wait';
  const steps = form.querySelector('#follow-up-steps');
  function showWaits() {
    steps.textContent = wait.validity.valid
      ? [...waits(wait.valueAsNumber).map((minutes) => t('{minutes} min', { minutes })), t('Stop')].join(' → ')
      : t('Choose 1 to 180 minutes.');
  }
  wait.addEventListener('input', showWaits);
  showWaits();
  const status = form.querySelector('#automation-status');
  const stamp = new Intl.DateTimeFormat(locale, { dateStyle: 'short', timeStyle: 'short' });
  api('automation').then(({ data }) => {
    const results = {
      skipped: t('No action drawn'), waiting: t('Waiting for recent activity to settle'),
      none: t('No eligible chat or character'), connection: t('Connect Open WebUI first'),
      started: t('New chat started'), updated: t('Chat continued'), changed: t('Chat or settings changed'),
      busy: t('Chat unavailable or waiting for a reply'), empty: t('No usable development'),
      filter: t('Check the Scenebook filter'), model: t('Model unavailable'),
      approval: t('Tool approval required'), models: t('Could not check models'), unverified: t('Reply not confirmed'),
      folder: t('Folder unavailable'), placement: t('Folder not confirmed'),
      verify: t('Reply not confirmed'), complete: t('First reply failed'), create: t('Could not start chat'),
    };
    const details = [];
    if (data.lastAt) details.push(`${stamp.format(new Date(data.lastAt))} · ${results[data.result] || t('Round failed')}` +
      (data.httpStatus ? ` (HTTP ${data.httpStatus})` : ''));
    if (data.running) details.push(t('Round in progress'));
    if (data.nextAt) details.push(t('Next round at {time}', { time: stamp.format(new Date(data.nextAt)) }));
    status.textContent = details.join(' · ');
  }).catch((error) => { status.textContent = error.message; });

  form.elements.plannerModel.addEventListener('focus', async () => {
    try {
      const { data } = await api('open-webui/models');
      const list = form.querySelector('#planners');
      for (const { id, name } of data.models) list.append(new Option(name || id, id));
    } catch { /* Restricted keys can still use a manually entered ID. */ }
  }, { once: true });
}

export function characterAutomation(data, id, value) {
  const models = rows(data.models).filter(([, m]) => m.character === id).map(([key]) => [key, key]);
  return `<section class="automation">
    ${permission('autoStart', t('Allow this character to start chats'), value.autoStart)}
    <p>${t('Also enable automatic starts in the periods when this character may reach out. After follow-ups stop automatically, the character can start a new chat.')}</p>
    <label>${t('Model for new chats')}<select name="autoStartModel">
      ${options(Object.fromEntries(models), value.autoStartModel, t('Choose an eligible model automatically'))}</select></label>
    <label>${t('Follow-up instructions (optional)')}
      <textarea name="automationPrompt" rows="3" placeholder="${t('For example, let Agnes hint at a change in the wind.')}">${esc(value.automationPrompt)}</textarea>
    </label>
    <p>${t('These instructions guide the planning model in existing chats.')}</p>
  </section>`;
}

export function periodAutomation(value) {
  return `<section class="automation">
    ${permission('autoStart', t('Allow automatic starts during this period'), value.autoStart)}
    <p>${t('The character must also allow new chats in their profile.')}</p>
    ${permission('autoUpdate', t('Allow follow-ups for this routine'), value.autoUpdate)}
    <p>${t('Applies to new routine chats. A scenario template has its own setting.')}</p>
  </section>`;
}

export function activeAutomation(item, data) {
  const paused = pauseStatus(item, data);
  const template = data.scenarios[item.scenarioId];
  const blocked = item.scenarioId != null && (!template?.autoUpdate || template.enabled === false);
  return `<section class="automation">
    ${permission('autoUpdate', t('Allow follow-ups in this chat'), item.autoUpdate)}
    ${paused ? `<p>${esc(paused)}</p>` : ''}
    ${item.lastFollowUpWaitMinutes === 180 ? `<p>${t('Follow-ups stopped automatically. Turn them on here to resume, even if you have already replied.')}</p>` : ''}
    <p>${blocked ? t('Follow-ups are paused because this template is missing, disabled or does not allow automation.')
      : t('This choice applies only to this chat. Scenario automation must be on in Settings.')}</p>
  </section>`;
}
