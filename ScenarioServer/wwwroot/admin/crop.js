import { t } from './i18n.js';
import { icon } from './icons.js';

// Keep the centre in source pixels. The canvas is also the exported PNG,
// so the crop stays the same across display sizes and screen rotations.
function positionImage(dialog, source, initial) {
  const canvas = dialog.querySelector('canvas');
  const context = canvas.getContext('2d');
  const slider = dialog.querySelector('input');
  const value = dialog.querySelector('output');
  const { width, height } = source;
  const fit = Math.max(canvas.width / width, canvas.height / height);
  const centre = { x: width / 2, y: height / 2, zoom: 100 };
  const view = { ...(initial || centre) };
  const clamp = (n, size, span) => Math.max(span / 2, Math.min(n, size - span / 2));

  function draw() {
    const scale = fit * view.zoom / 100;
    const w = Math.min(width, canvas.width / scale);
    const h = Math.min(height, canvas.height / scale);
    view.x = clamp(view.x, width, w);
    view.y = clamp(view.y, height, h);
    context.clearRect(0, 0, canvas.width, canvas.height);
    context.drawImage(source, view.x - w / 2, view.y - h / 2, w, h, 0, 0, canvas.width, canvas.height);
    slider.value = view.zoom;
    value.value = view.zoom + '%';
  }

  function move(dx, dy) {
    const scale = canvas.getBoundingClientRect().width / canvas.width * fit * view.zoom / 100;
    view.x -= dx / scale;
    view.y -= dy / scale;
    draw();
  }

  let drag;
  canvas.onpointerdown = (event) => {
    if (!event.isPrimary || event.button !== 0) return;
    canvas.setPointerCapture(event.pointerId);
    drag = event;
  };
  canvas.onpointermove = (event) => {
    if (drag?.pointerId !== event.pointerId) return;
    move(event.clientX - drag.clientX, event.clientY - drag.clientY);
    drag = event;
  };
  canvas.onlostpointercapture = () => { drag = null; };
  canvas.onkeydown = (event) => {
    const delta = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] }[event.key];
    if (!delta) return;
    event.preventDefault();
    const step = event.shiftKey ? 20 : 2;
    move(delta[0] * step, delta[1] * step);
  };
  slider.oninput = () => {
    view.zoom = slider.valueAsNumber;
    draw();
  };
  canvas.onwheel = (event) => {
    if (event.ctrlKey || !event.deltaY) return;
    event.preventDefault();
    slider.valueAsNumber = view.zoom - Math.sign(event.deltaY) * 10;
    slider.oninput();
  };
  dialog.querySelector('[data-center]').onclick = () => {
    Object.assign(view, centre);
    draw();
  };
  draw();
  return view;
}

export async function cropImage(file, portrait, initial) {
  const dialog = document.createElement('dialog');
  dialog.className = 'crop-dialog';
  dialog.setAttribute('aria-labelledby', 'crop-title');
  dialog.innerHTML = `<form>
    <div class="modal-head"><h2 id="crop-title">${portrait ? t('Crop portrait') : t('Crop banner')}</h2>
      <button type="button" class="mini" data-cancel aria-label="${t('Close')}">${icon('close', 21)}</button></div>
    <div class="fields">
      <p role="status">${t('Loading image…')}</p>
      <div class="crop-controls" hidden>
        <div class="crop-frame ${portrait ? 'crop-round' : ''}">
          <canvas width="${portrait ? 512 : 1600}" height="${portrait ? 512 : 320}" tabindex="0"
            aria-label="${t('Image position')}" aria-describedby="crop-help"></canvas>
        </div>
        <p id="crop-help">${t('Drag the image or use the arrow keys to position it.')}</p>
        <div class="crop-zoom">
          <label for="crop-scale">${t('Zoom')}</label>
          <input type="range" id="crop-scale" min="100" max="500" step="1">
          <output for="crop-scale"></output>
          <button class="link" type="button" data-center>${t('Reset')}</button>
        </div>
      </div>
      <p role="alert" hidden></p>
    </div>
    <footer><div class="tools">
      <button type="button" data-cancel>${t('Cancel')}</button>
      <button type="submit" class="primary" disabled>${t('Use crop')}</button>
    </div></footer>
  </form>`;
  const form = dialog.querySelector('form');
  const status = form.querySelector('[role=status]');
  const error = form.querySelector('[role=alert]');
  const apply = form.querySelector('[type=submit]');
  const closed = new Promise((resolve) => { dialog.onclose = resolve; });
  form.querySelectorAll('[data-cancel]').forEach((button) => (button.onclick = () => dialog.close()));
  document.body.append(dialog);
  dialog.showModal();
  let source, result;
  try {
    const blob = await file;
    if (!dialog.open) return;
    if (!['image/jpeg', 'image/webp', 'image/png'].includes(blob.type) || blob.size > (blob instanceof File ? 12 : 24) * 1024 * 1024)
      throw new Error(t('Choose a PNG, JPG or WebP file up to 12 MB.'));
    source = await createImageBitmap(blob).catch(() => { throw new Error(t('Could not read the image.')); });
    if (!dialog.open) return;
    const view = positionImage(dialog, source, initial);
    status.hidden = true;
    form.querySelector('.crop-controls').hidden = false;
    apply.disabled = false;
    const canvas = form.querySelector('canvas');
    canvas.focus({ preventScroll: true });
    form.onsubmit = (event) => {
      event.preventDefault();
      form.inert = true;
      canvas.toBlob((png) => {
        if (!dialog.open) return;
        if (png) {
          result = { blob: png, view, original: blob };
          dialog.close();
        } else {
          form.inert = false;
          error.textContent = t('Could not save the image.');
          error.hidden = false;
        }
      }, 'image/png');
    };
    await closed;
    return result;
  } catch (reason) {
    status.hidden = true;
    error.textContent = reason.message;
    error.hidden = false;
    await closed;
  } finally {
    source?.close();
    dialog.remove();
  }
}
