// Page-level behaviour: theme, language cookie, clipboard.
const cookie = (name, value) => { document.cookie = `${name}=${value}; path=/; max-age=31536000; samesite=lax`; };
const root = document.documentElement;

function toggleTheme() {
  const dark = root.dataset.theme ? root.dataset.theme === 'dark' : matchMedia('(prefers-color-scheme: dark)').matches;
  root.dataset.theme = dark ? 'light' : 'dark';
  cookie('theme', root.dataset.theme);
  document.dispatchEvent(new Event('themechange'));
}

document.addEventListener('click', e => { if (e.target.closest('[data-theme-toggle]')) toggleTheme(); });

// Enter submits a question; Shift+Enter starts a new line.
document.addEventListener('keydown', e => {
  if (e.key === 'Enter' && !e.shiftKey && e.target.matches?.('[data-submit-on-enter]')) { e.preventDefault(); e.target.blur(); }
});

window.gallery = {
  setLanguage(code) { root.lang = code; cookie('lang', code); },
  async copy(text) {
    try { await navigator.clipboard.writeText(text); return true; }
    catch {
      const box = Object.assign(document.createElement('textarea'), { value: text });
      document.body.append(box);
      box.select();
      const ok = document.execCommand('copy');
      box.remove();
      return ok;
    }
  }
};
