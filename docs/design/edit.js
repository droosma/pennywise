// A help on top of pages that work without it: focus, a live count and a live total. No data leaves the page.
{
  const cents = text => {                                  // the same reading as the server: 1.234,50  1234,50  1234.50  1.234
    let t = text.trim().replace(/[€\s]/g, '');
    if (!/^\d[\d.,]*$/.test(t)) return null;
    const last = Math.max(t.lastIndexOf(','), t.lastIndexOf('.')), tail = last < 0 ? 0 : t.length - last - 1;
    if (last >= 0 && tail <= 2) return tail === 0 ? null : Math.round(Number(t.slice(0, last).replace(/[.,]/g, '') + '.' + t.slice(last + 1)) * 100);
    t = t.replace(/[.,]/g, ''); return Number(t) * 100;
  };
  const euro = c => (c < 0 ? '-' : '') + '€ ' + (Math.abs(c) / 100).toLocaleString('nl-NL', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  document.addEventListener('toggle', e => {               // a line that opens: ready to type
    const field = e.target.open && e.target.matches?.('.edit') && e.target.querySelector('input[name=Amount]');
    if (field) { field.focus(); field.select(); }
  }, true);
  document.addEventListener('keydown', e => {              // Escape closes the line again
    const line = e.key === 'Escape' && e.target.closest?.('.edit[open]');
    if (line) { line.open = false; line.querySelector('summary').focus(); }
  });
  const form = document.querySelector('form[data-total]');
  if (form) {
    const fields = [...form.querySelectorAll('input[data-old]')], count = form.querySelector('.count'), total = form.querySelector('.total');
    const show = () => {
      let changed = 0, wrong = 0, sum = Number(form.dataset.total);
      for (const f of fields) {
        const now = cents(f.value), old = Number(f.dataset.old), differs = now !== old;
        f.closest('.r').classList.toggle('changed', differs); f.setAttribute('aria-invalid', now === null);
        if (now === null) wrong++; else if (differs) { changed++; sum += (now - old) * Number(f.dataset.month); }
      }
      const diff = Math.round(sum - Number(form.dataset.total));
      count.textContent = wrong ? `${wrong} amount${wrong > 1 ? 's' : ''} cannot be read` : changed ? `${changed} amount${changed > 1 ? 's' : ''} changed` : 'Nothing changed yet';
      total.textContent = changed ? `${euro(sum)} per month, ${euro(Math.abs(diff))} ${diff < 0 ? 'less' : 'more'}` : `${euro(sum)} per month`;
    };
    form.addEventListener('input', show); show();
  }
}
