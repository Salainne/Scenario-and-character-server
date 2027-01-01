import { esc, options, rows, slots } from './common.js';
import { t } from './i18n.js';
import { icon } from './icons.js';

const defaults = { indoor: 'Indoor', outdoor: 'Outdoor', fitness: 'Fitness' };
const categories = (data) => data.clothingCategories ?? defaults;

export function categoryNames(data) {
  return Object.fromEntries(
    rows(categories(data)).map(([id, name]) => [
      id,
      Object.hasOwn(defaults, id) && defaults[id] === name ? t(name) : name,
    ]),
  );
}

export function categoryLabel(data, ids) {
  if (!ids?.length) return t('Unset');
  if (ids.includes('*')) return t('Any category');
  const names = categoryNames(data);
  return ids.map((id) => names[id] ?? id).join(', ');
}

export function manageCategories(data, save, showDialog, makeId) {
  const existing = categories(data);
  const names = categoryNames(data);
  const field = (id = '', name = '') => `<div class="category-row">
    <input data-id="${esc(id)}" aria-label="${t('Category name')}" placeholder="${t('Category name')}" value="${esc(name)}" required>
    <button type="button" class="mini" data-remove aria-label="${t('Remove category')}">${icon('close', 18)}</button>
  </div>`;
  const fields = `<p>${t('Categories are shared by all characters. Renaming a category keeps its links. Remove its uses before deleting it.')}</p>
    <div id="category-list">${rows(names)
      .map(([id, name]) => field(id, name))
      .join('')}</div>
    <button type="button" class="link" id="add-category">${icon('plus')}${t('Add category')}</button>`;
  const form = showDialog(t('Clothing categories'), fields, t('Save changes'), async (f) => {
    const next = [];
    const seen = new Set();
    for (const input of f.querySelectorAll('[data-id]')) {
      const name = input.value.trim();
      const key = name.toLowerCase();
      if (!name || seen.has(key) || ['unset', t('Unset').toLowerCase()].includes(key))
        throw new Error(t('Choose a unique name other than Unset.'));
      seen.add(key);
      let id = input.dataset.id;
      if (!id) {
        const base = makeId(name);
        id = base;
        for (let n = 2; Object.hasOwn(existing, id) || next.some(([k]) => k === id) || id === 'unset'; n++)
          id = base + '-' + n;
      }
      next.push([id, names[id] === name ? existing[id] : name]);
    }
    await save({ ...data, clothingCategories: Object.fromEntries(next) });
  });
  const list = form.querySelector('#category-list');
  form.querySelector('#add-category').onclick = () => {
    list.insertAdjacentHTML('beforeend', field());
    list.lastElementChild.querySelector('input').focus();
  };
  list.onclick = (event) => event.target.closest('[data-remove]')?.closest('.category-row').remove();
}

function categoryPicker(data, key, chosen, filter, slot) {
  const choices = rows(categoryNames(data));
  if (filter) choices.unshift(['*', t('Any category')]);
  return `<fieldset class="category-picker" ${filter ? 'hidden' : ''}>
    <legend>${t('Categories')}${slot ? ' · ' + esc(slot) : ''}</legend>
    ${filter && !slot ? `<p>${t('A match in any selected category counts once.')}</p>` : ''}
    <div class="category-options">${choices
      .map(
        ([id, name]) =>
          `<label><input type="checkbox" name="${key}" value="${esc(id)}" ${chosen.includes(id) ? 'checked' : ''}>${esc(name)}</label>`,
      )
      .join('')}</div>
  </fieldset>`;
}

export function categoryField(data, value) {
  if (!rows(categories(data)).length)
    return `<p>${t('Add categories in Wardrobe or Outfits to group your clothing.')}</p>`;
  return (
    categoryPicker(data, 'categories', value.categories ?? [], false) +
    `<p class="hint">${t('Select all that apply. Leave all unchecked for Unset.')}</p>`
  );
}

function categoryFilter(data, key, selected, includeUnset, slot) {
  const label = t('Include garments marked Unset');
  return (
    categoryPicker(data, key + '-categories', selected ?? ['*'], true, slot) +
    `<label class="include-unset" hidden>
    <input type="checkbox" name="${key}-unset" ${includeUnset ? 'checked' : ''} ${slot ? `aria-label="${label} · ${slot}"` : ''}>
    ${label}</label>`
  );
}

function selectedCategories(values, key) {
  const selected = values.getAll(key + '-categories');
  if (!selected.length) throw new Error(t('Choose at least one category or Any category.'));
  return selected;
}

function layerRow(label, select, filter = '') {
  function control(action, image, title) {
    return `<button type="button" class="mini" data-layer-action="${action}"
      title="${title}" aria-label="${title} · ${label}">${icon(image, 16)}</button>`;
  }
  return `<div class="layer ${filter ? 'outfit-slot' : ''}">
    <div class="layer-row">
      <span class="layer-number" aria-hidden="true"></span>
      ${filter ? `<span class="layer-photo tile day" data-photo><span>${icon('shirt', 18)}</span></span>` : ''}
      ${select}
      ${control('up', 'up', t('Move inward'))}
      ${control('down', 'down', t('Move outward'))}
      ${control('remove', 'close', t('Remove layer'))}
    </div>
    ${filter}
  </div>`;
}

function layerStack(key, label, entries, render, disabled, help = '') {
  return `<div class="layer-stack" data-stack="${key}">
    <div class="stack-title"><strong>${label}</strong>
      <button class="link" type="button" data-layer-action="add" ${disabled ? 'disabled' : ''}>
        ${icon('plus', 15)}${t('Add layer')}</button>
    </div>
    ${help ? `<p class="extra-hint">${help}</p>` : ''}
    <div class="layer-list">${entries.map(render).join('')}</div>
    <template>${render()}</template>
  </div>`;
}

export function slotFields(data, character, outfit, active = false) {
  const hint = active
    ? t('Layers run from inner to outer. Removing a layer keeps the others in this chat.')
    : t('Add layers from inner to outer. Mix fixed and random garments or repeat the same garment.');
  return `<p>${hint}</p><div class="layer-editor">${rows(slots)
    .map(([slot, label]) => {
      const choices = rows(character?.wardrobe).filter(([, garment]) => garment.slot === slot);
      function layer(entry) {
        const fixed = active ? entry?.id : typeof entry === 'string' ? entry : undefined;
        const random = !active && entry?.categories;
        const items = Object.fromEntries(choices.map(([id, g]) => ['item:' + id, g.name]));
        // Deleted and renamed garments keep their names in the saved chat.
        if (active && entry) items['item:' + entry.id] = entry.name;
        return layerRow(
          label,
          `<select required aria-label="${label}">
            <option value="" disabled ${entry == null ? 'selected' : ''}>${t('Choose garment')}</option>
            ${active ? '' : `<option value="random" ${random ? 'selected' : ''}>${t('Random')}</option>`}
            ${options(items, fixed && 'item:' + fixed)}
          </select>`,
          active ? '' : categoryFilter(data, slot, random, entry?.includeUnset, label),
        );
      }
      return layerStack(slot, label, outfit?.slots?.[slot] ?? [], layer, active && !choices.length);
    })
    .join('')}</div>`;
}

function setupStack(stack, data) {
  const list = stack.querySelector('.layer-list');
  function refresh() {
    [...list.children].forEach((layer, index) => {
      layer.querySelector('.layer-number').textContent = index + 1;
      layer.querySelector('[data-layer-action=up]').disabled = !layer.previousElementSibling;
      layer.querySelector('[data-layer-action=down]').disabled = !layer.nextElementSibling;
    });
  }
  stack.onclick = (event) => {
    const btn = event.target.closest('[data-layer-action]');
    if (!btn) return;
    const layer = btn.closest('.layer');
    let focus = layer;
    switch (btn.dataset.layerAction) {
      case 'add': {
        const fragment = stack.querySelector('template').content.cloneNode(true);
        setupClothingFields(fragment, data);
        list.append(fragment);
        focus = list.lastElementChild;
        break;
      }
      case 'up':
        layer.previousElementSibling.before(layer);
        break;
      case 'down':
        layer.nextElementSibling.after(layer);
        break;
      case 'remove':
        focus = layer.nextElementSibling ?? layer.previousElementSibling;
        layer.remove();
        break;
    }
    refresh();
    (focus?.querySelector('select') ?? stack.querySelector('[data-layer-action=add]')).focus();
  };
  refresh();
}

export function readSlots(form, current) {
  const result = {};
  for (const stack of form.querySelectorAll('[data-stack]')) {
    const slot = stack.dataset.stack;
    const layers = [...stack.querySelectorAll('.layer')].map((layer) => {
      const value = layer.querySelector('select').value;
      if (value.startsWith('item:')) return value.slice(5);
      const categories = [...layer.querySelectorAll('.category-picker input:checked')].map(
        (box) => box.value,
      );
      if (!categories.length) throw new Error(t('Choose at least one category or Any category.'));
      return {
        categories,
        includeUnset: layer.querySelector('.include-unset input:enabled:checked') ? true : undefined,
      };
    });
    if (current) {
      const previous = (current[slot] ?? []).map((item) => item.id);
      if (layers.length === previous.length && layers.every((id, i) => id === previous[i])) continue;
    } else if (!layers.length) continue;
    result[slot] = layers;
  }
  return result;
}

function extraFields(character, key, extras) {
  const garments = rows(character.wardrobe).map(([id, g]) => [
    'garment:' + id,
    slots[g.slot] + ' · ' + g.name,
  ]);
  const outfits = rows(character.outfits).map(([id, o]) => ['outfit:' + id, o.name]);
  const group = (label, entries, selected) =>
    entries.length
      ? `<optgroup label="${label}">${options(Object.fromEntries(entries), selected)}</optgroup>`
      : '';
  const name = key + '-extra';
  function layer(entry) {
    const selected = entry?.outfit ? 'outfit:' + entry.outfit : 'garment:' + entry?.garment;
    return layerRow(
      t('Extra layers'),
      `<select required name="${name}" aria-label="${t('Garment or outfit')}">
      <option value="" disabled ${entry ? '' : 'selected'}>${t('Garment or outfit')}</option>
      ${group(t('Outfits'), outfits, selected)}
      ${group(t('Wardrobe'), garments, selected)}
    </select>`,
    );
  }
  const empty = !garments.length && !outfits.length;
  const hint = empty
    ? t('Add garments to this character’s wardrobe first.')
    : t('Add a garment or an entire outfit on top. Period layers go on first, then scenario layers.');
  return `<div class="layer-editor">${layerStack(name, t('Extra layers'), extras, layer, empty, hint)}</div>`;
}

export function clothingFields(data, actor, key, selected = [], rule, extras) {
  const outfits = data.characters[actor].outfits;
  const modes = { outfits: t('Random outfit'), garments: t('Random garments') };
  return `<div class="clothing-rule" data-actor="${esc(actor)}">
    <label>${t('Base clothing')}<select name="${key}-source">
      ${options(modes, rule?.source, t('Specific outfits or default'))}
    </select></label>
    ${categoryFilter(data, key, rule?.categories, rule?.includeUnset)}
    <div data-specific>${
      rows(outfits).length
        ? `<div class="choices">${rows(outfits)
            .map(
              ([id, outfit]) =>
                `<label><input type="checkbox" name="${key}" value="${esc(id)}" ${selected?.includes(id) ? 'checked' : ''}>${esc(outfit.name)}</label>`,
            )
            .join('')}</div>`
        : `<p>${t('No outfits yet. Add one in this character’s Outfits tab.')}</p>`
    }</div>
    <p data-summary aria-live="polite"></p>
  </div>${extraFields(data.characters[actor], key, extras ?? [])}`;
}

function showMatches(summary, actor, items, selected, includeUnset) {
  const matches = rows(items ? actor.wardrobe : actor.outfits).filter(
    ([, v]) =>
      selected.includes('*') ||
      (v.categories?.length ? v.categories.some((id) => selected.includes(id)) : includeUnset),
  );
  summary.classList.toggle('warning', !matches.length);
  if (!selected.length) summary.textContent = t('Choose at least one category or Any category.');
  else if (!matches.length)
    summary.textContent = t('No matches yet. New matching entries will be used automatically.');
  else if (items) {
    const labels = rows(slots)
      .filter(([slot]) => matches.some(([, v]) => v.slot === slot))
      .map(([, label]) => label);
    summary.textContent = [t('Matching slots'), ...labels].join(' · ');
  } else summary.textContent = matches.map(([, v]) => v.name).join(' · ');
}

export function setupClothingFields(form, data) {
  for (const stack of form.querySelectorAll('[data-stack]')) setupStack(stack, data);
  for (const root of form.querySelectorAll('.clothing-rule, .outfit-slot')) {
    const source = root.querySelector('select');
    const picker = root.querySelector('.category-picker');
    const boxes = [...picker.querySelectorAll('input')];
    const unset = root.querySelector('.include-unset input');
    const summary = root.querySelector('[data-summary]');
    const update = () => {
      const dynamic = summary ? !!source.value : source.value === 'random';
      const items = source.value !== 'outfits';
      const selected = boxes.filter((box) => box.checked).map((box) => box.value);
      picker.hidden = picker.disabled = !dynamic;
      unset.parentElement.hidden = unset.disabled =
        !dynamic || !items || !selected.length || selected.includes('*');
      if (!summary) return;
      summary.hidden = !dynamic;
      root.querySelector('[data-specific]').hidden = dynamic;
      if (dynamic)
        showMatches(summary, data.characters[root.dataset.actor], items, selected, items && unset.checked);
    };
    picker.onchange = ({ target }) => {
      if (target.checked) {
        for (const box of boxes)
          if (box !== target && (target.value === '*' || box.value === '*')) box.checked = false;
      }
      unset.checked = false;
      update();
    };
    source.onchange = () => {
      unset.checked = false;
      update();
    };
    unset.onchange = update;
    update();
  }
}

export function readClothing(values, key) {
  const extras = values
    .getAll(key + '-extra')
    .map((value) => (value.startsWith('outfit:') ? { outfit: value.slice(7) } : { garment: value.slice(8) }));
  const extraLayers = extras.length ? extras : undefined;
  const source = values.get(key + '-source');
  if (source)
    return {
      extraLayers,
      clothing: {
        source,
        categories: selectedCategories(values, key),
        includeUnset: values.has(key + '-unset') || undefined,
      },
    };
  return { outfits: values.getAll(key), extraLayers };
}
