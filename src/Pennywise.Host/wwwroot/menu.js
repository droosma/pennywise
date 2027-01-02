(() => {
  const root = document.documentElement;
  const key = 'menu';
  const kept = () => { try { return localStorage.getItem(key) === 'small'; } catch { return false; } };
  const keep = small => { try { small ? localStorage.setItem(key, 'small') : localStorage.removeItem(key); } catch {} };
  const set = small => {
    root.classList.toggle('small-menu', small);
    document.querySelector('.menu .fold')?.setAttribute('aria-pressed', String(small));
  };
  const turn = () => {
    const small = !root.classList.contains('small-menu');
    set(small);
    keep(small);
  };
  root.classList.add('scripted');
  set(kept());
  document.addEventListener('DOMContentLoaded', () => set(kept()));
  addEventListener('pageshow', e => { if (e.persisted) set(kept()); });
  matchMedia('(min-width: 820px)').addEventListener('change', e => { if (e.matches) document.querySelector('.menu:popover-open')?.hidePopover(); });
  document.addEventListener('click', e => { if (e.target.closest('.menu .fold')) turn(); });
  document.addEventListener('keydown', e => {
    if (e.key !== '[' || e.repeat || e.metaKey || ((e.ctrlKey || e.altKey) && !e.getModifierState('AltGraph'))) return;
    if (e.target.closest?.('input, textarea, select, [contenteditable]')) return;
    if (matchMedia('(max-width: 819.98px)').matches) return;
    turn();
  });
})();
