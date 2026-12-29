// Run before the stylesheet and app module so the first paint uses the saved theme.
(() => {
  const key = 'scenebook.theme';
  const root = document.documentElement;
  const system = window.matchMedia('(prefers-color-scheme: dark)');

  function apply(value) {
    const choice = value === 'light' || value === 'dark' ? value : 'system';
    root.dataset.themePreference = choice;
    root.dataset.theme = choice === 'system' ? (system.matches ? 'dark' : 'light') : choice;
    for (const button of document.querySelectorAll('[data-set-theme]'))
      button.setAttribute('aria-pressed', String(button.dataset.setTheme === choice));
  }

  try {
    apply(localStorage.getItem(key));
  } catch {
    apply('system');
  }
  system.addEventListener('change', () => apply(root.dataset.themePreference));
  window.addEventListener('storage', (event) => {
    if (event.key === key || event.key === null) apply(event.newValue);
  });
  document.addEventListener('click', (event) => {
    const button = event.target.closest('[data-set-theme]');
    if (!button) return;
    apply(button.dataset.setTheme);
    try {
      localStorage.setItem(key, root.dataset.themePreference);
    } catch {
      // The selection still works in this tab when storage is disabled.
    }
  });
})();
