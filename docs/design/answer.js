// A help on top of a form that works without it: find a budget line while typing, and see what is chosen. No data leaves the page.
{
  const form = document.querySelector('form.answer');
  if (form) {
    const plain = t => t.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
    const find = form.querySelector('.find'), rows = [...form.querySelectorAll('.option')], more = [...form.querySelectorAll('.lines .option')], chosen = document.querySelector('.savebar .chosen'), none = form.querySelector('.none');
    const groups = [...form.querySelectorAll('.lines details')];
    find.closest('label').hidden = false;
    find.addEventListener('input', () => {
      const words = plain(find.value).split(/\s+/).filter(Boolean); let seen = 0;
      for (const r of more) { const hit = words.every(w => plain(r.dataset.find).includes(w)); r.hidden = !hit; if (hit) seen++; }
      for (const g of groups) { g.hidden = ![...g.querySelectorAll('.option')].some(r => !r.hidden); g.open = words.length > 0 && !g.hidden; }
      none.hidden = seen > 0;
    });
    find.addEventListener('keydown', e => {                 // Enter takes the first one that is left
      if (e.key !== 'Enter') return; e.preventDefault();
      const first = more.find(r => !r.hidden && r.offsetParent); if (first && find.value.trim()) { first.querySelector('input').checked = true; find.value = ''; find.dispatchEvent(new Event('input')); show(); }
    });
    const show = () => {
      const on = [...new Set(rows.filter(r => r.querySelector('input').checked).map(r => r.dataset.name))];
      chosen.textContent = on.length ? on.join(', ') : 'Nothing chosen yet';
    };
    form.addEventListener('change', show); show();
  }
}
