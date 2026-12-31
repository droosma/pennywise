// A help on top of a form that works without it: find a budget line while typing, and see what is chosen. No data leaves the page.
{
  const form = document.querySelector('form.answer');
  const find = form?.querySelector('.find');
  const chosen = document.querySelector('.savebar .chosen');
  if (form && chosen) {
    const plain = t => t.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
    const rows = [...form.querySelectorAll('.option')], more = [...form.querySelectorAll('.lines .option')];
    const chips = [...form.querySelectorAll('.chip input')];
    const groups = [...form.querySelectorAll('.lines details')], none = form.querySelector('.none');
    const box = r => r.querySelector('input');
    const show = () => {
      const on = [...new Set(rows.filter(r => box(r).checked).map(r => r.dataset.name))]
        .concat(chips.filter(c => c.checked).map(c => c.parentElement.textContent.trim()));
      chosen.textContent = on.length ? on.join(', ') : 'Nothing chosen yet';
      chosen.parentElement.hidden = false;
    };
    form.addEventListener('change', e => {
      const target = e.target;
      const row = target.closest('.option');
      if (row) {
        for (const r of rows) if (box(r).name === target.name && box(r).value === target.value) box(r).checked = target.checked;
      }
      if (row && target.checked) {
        const deposit = r => r.classList.contains('deposit');
        for (const r of rows) if (deposit(r) !== deposit(row)) box(r).checked = false;
        for (const c of chips) c.checked = false;
        form.querySelector('select[name=Account]').value = '';
        form.querySelector('input[name=Reason]').value = '';
      }
      if (chips.includes(target) && target.checked) {
        for (const c of chips) c.checked = c === target;
        for (const r of rows) box(r).checked = false;
      }
      if (chips.includes(target)) {
        const ticked = value => chips.some(c => c.value === value && c.checked);
        if (!ticked('transfer')) form.querySelector('select[name=Account]').value = '';
        if (!ticked('else')) form.querySelector('input[name=Reason]').value = '';
      }
      show();
    });
    if (find) {
      find.closest('label').hidden = false;
      find.addEventListener('input', () => {
        const words = plain(find.value).split(/\s+/).filter(Boolean);
        let seen = 0;
        for (const r of more) { const hit = words.every(w => plain(r.dataset.find).includes(w)); r.hidden = !hit; if (hit) seen++; }
        for (const g of groups) { g.hidden = ![...g.querySelectorAll('.option')].some(r => !r.hidden); g.open = words.length > 0 && !g.hidden; }
        none.hidden = seen > 0;
      });
      find.addEventListener('keydown', e => {
        if (e.key !== 'Enter') return;
        e.preventDefault();
        const first = more.find(r => !r.hidden);
        if (!first || !find.value.trim()) return;
        box(first).checked = true;
        box(first).dispatchEvent(new Event('change', { bubbles: true }));
        find.value = '';
        find.dispatchEvent(new Event('input'));
      });
    }
    show();
  }
}
