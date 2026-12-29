import { icon } from './icons.js';
import { esc } from './common.js';
import { t } from './i18n.js';

export function showDialog(title, fields, action, onSave, onDelete, closable = true, deletePrompt) {
  // Keep the preview or settings form intact underneath a second dialog.
  let dialog = document.querySelector('#dialog');
  if (dialog.open) {
    dialog = document.createElement('dialog');
    dialog.setAttribute('aria-labelledby', 'dialog-title-' + document.querySelectorAll('dialog[open]').length);
    dialog.onclose = () => dialog.remove();
    document.body.append(dialog);
  }
  dialog.innerHTML = `<form>
    <div class="modal-head"><h2 id="${dialog.getAttribute('aria-labelledby')}">${esc(title)}</h2>
      ${closable ? `<button class="mini" type="button" data-close aria-label="${t('Close')}">${icon('close', 21)}</button>` : ''}</div>
    <div class="fields">${fields}</div>
    <p role="alert" hidden></p>
    <footer>${onDelete ? `<button class="danger" type="button" data-delete>${icon('trash', 16)}${t('Delete')}</button>` : ''}
      <div class="tools">${closable ? `<button type="button" data-close>${t('Cancel')}</button>` : ''}
      <button class="primary" type="submit">${action}</button></div></footer>
    </form>`;
  const form = dialog.querySelector('form');
  const message = form.querySelector('[role=alert]');
  let busy = false;
  const run = async (fn) => {
    if (busy) return;
    busy = true;
    message.hidden = true;
    form.inert = true;
    try {
      if ((await fn(form)) !== false) dialog.close();
    } catch (error) {
      message.textContent = error.message;
      message.hidden = false;
    } finally {
      form.inert = false;
      busy = false;
    }
  };
  form.onsubmit = (event) => {
    event.preventDefault();
    run(onSave);
  };
  dialog.oncancel = (event) => {
    if (!closable || busy) event.preventDefault();
  };
  form.querySelectorAll('[data-close]').forEach((b) => (b.onclick = () => dialog.close()));
  const remove = form.querySelector('[data-delete]');
  if (remove)
    remove.onclick = () => {
      if (confirm(deletePrompt ?? t('Delete this entry from the catalog?'))) run(onDelete);
    };
  dialog.showModal();
  return form;
}
