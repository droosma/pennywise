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
{
  const form = document.querySelector('form.parts-form');
  if (form) {
    const plain = t => t.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
    const typed = /^(-)?\s*(?:([1-9]\d{0,2}(?:\.\d{3}){1,2}|\d{1,9})(?:,(\d{1,2}))?|(\d{1,9})\.(\d{1,2}))$/;
    const cents = text => {
      const m = typed.exec(text.replace('€', '').trim());
      if (!m) return 0;
      const whole = Number((m[2] ?? m[4]).replaceAll('.', '')), part = Number((m[3] ?? m[5] ?? '').padEnd(2, '0'));
      return (m[1] ? -1 : 1) * (whole * 100 + part);
    };
    const whole = n => String(Math.floor(Math.abs(n) / 100)).replace(/\B(?=(\d{3})+$)/g, '.');
    const rest = n => ',' + String(Math.abs(n) % 100).padStart(2, '0');
    const euro = n => `${n < 0 ? '-' : ''}€ ${whole(n)}${rest(n)}`;
    const amounts = [...form.querySelectorAll('input.n')];
    const together = form.querySelector('.together'), diff = form.querySelector('.r.diff'), left = form.querySelector('.left');
    const why = form.querySelector('.why');
    const summary = document.querySelector('.savebar .summary');
    const show = () => {
      const sum = amounts.reduce((total, input) => total + cents(input.value), 0);
      let open = Math.round(Number(form.dataset.paid) * 100) - sum;
      if (Math.abs(open) <= 2) open = 0;
      together.innerHTML = `${sum < 0 ? '-' : ''}€ ${whole(sum)}<small>${rest(sum)}</small>`;
      diff.hidden = open === 0;
      left.textContent = `${euro(Math.abs(open))} ${open < 0 ? 'too much' : 'is not divided yet'}`;
      const rose = why.dataset.rise && Math.abs(open - Math.round(Number(why.dataset.rise) * 100)) <= 2;
      why.textContent = rose
        ? `The bill went up on ${why.dataset.since}. Which part is it? Change its amount, or leave it: then it is shown as unknown.`
        : 'Change an amount, or leave it: then it is shown as unknown.';
      const parts = amounts.length === 1 ? '1 part' : `${amounts.length} parts`;
      for (const input of amounts) {
        const differs = input.closest('.r').querySelector('.differs');
        if (!differs) continue;
        const typedCents = cents(input.value), more = typedCents - Math.round(Number(differs.dataset.budget) * 100);
        differs.hidden = typedCents === 0 || more === 0;
        differs.firstElementChild.textContent = differs.hidden ? '' : `${euro(Math.abs(more))} ${more > 0 ? 'more' : 'less'} than in the budget`;
      }
      summary.textContent = open === 0 ? parts : `${parts}, ${euro(Math.abs(open))} ${open < 0 ? 'too much' : 'unknown'}`;
    };
    form.addEventListener('input', show);
    form.querySelector('.calculate').hidden = true;

    const select = form.querySelector('select[name=Add]');
    const find = document.createElement('input'), found = document.createElement('div');
    find.type = 'text';
    find.id = 'find-part';
    find.setAttribute('aria-label', 'Add a part');
    select.closest('label').htmlFor = find.id;
    find.className = 'find';
    find.placeholder = 'Type to find it, for example insurance';
    find.autocomplete = 'off';
    found.className = 'found';
    select.hidden = true;
    select.after(find, found);
    const add = option => {
      select.value = option.value;
      form.requestSubmit(form.querySelector('.calculate button'));
    };
    const matches = () => {
      const words = plain(find.value).split(/\s+/).filter(Boolean);
      return words.length ? [...select.options].filter(o => o.value && words.every(w => plain(o.text).includes(w))) : [];
    };
    find.addEventListener('input', () => {
      found.replaceChildren(...matches().map(option => {
        const button = document.createElement('button');
        button.type = 'button';
        button.textContent = option.text;
        button.addEventListener('click', () => add(option));
        return button;
      }));
    });
    find.addEventListener('keydown', e => {
      if (e.key !== 'Enter') return;
      e.preventDefault();
      const first = matches()[0];
      if (first) add(first);
    });
    if (select.autofocus) find.focus();
  }
}
