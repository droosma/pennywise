// A help on top of a form that works without it: tabs, find a budget line while typing, more lines at once, and see what is chosen. No data leaves the page.
{
  const plain = t => t.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
  window.bindChooser = chooser => {
    const tabs = [...chooser.querySelectorAll('.seg3 a')], panels = [...chooser.querySelectorAll('.panel')];
    const find = chooser.querySelector('.find'), none = chooser.querySelector('.none');
    const picks = [...chooser.querySelectorAll('.pick1')];
    for (const tab of tabs) {
      tab.addEventListener('click', e => {
        e.preventDefault();
        if (find) { find.value = ''; find.dispatchEvent(new Event('input')); }
        for (const t of tabs) t.classList.toggle('on', t === tab);
        for (const p of panels) p.classList.toggle('on', p.id === tab.hash.slice(1));
      });
    }
    if (!find) return;
    find.closest('label').hidden = false;
    const name = pick => plain(pick.querySelector(':scope > span').textContent).trim();
    // What Enter takes: a line with exactly this name, then a name that starts with it, then a name that has it, and only then a line whose person or group has it.
    // A whole line has its parts behind its name (`Water, all 2 parts`). With the same score a whole line goes before a part.
    const score = (pick, words) => {
      const line = name(pick), text = words.join(' '), part = pick.closest('.partlist') ? 1 : 0, whole = pick.parentElement.matches('.withparts');
      return part + 2 * (line === text || whole && line.startsWith(`${text},`) ? 0 : line.startsWith(text) ? 1 : words.every(w => line.includes(w)) ? 2 : 3);
    };
    const said = find.closest('label').appendChild(Object.assign(document.createElement('span'), { className: 'unseen' }));
    said.setAttribute('role', 'status');
    let marked = null;
    find.addEventListener('input', () => {
      const words = plain(find.value).split(/\s+/).filter(Boolean);
      chooser.classList.toggle('searching', words.length > 0);
      let seen = 0;
      for (const pick of picks) {
        const hit = !words.length || (!pick.dataset.again && words.every(w => plain(pick.dataset.find).includes(w)));
        pick.hidden = !hit;
        if (hit) seen++;
      }
      marked = null;
      if (words.length) for (const pick of picks) if (!pick.hidden && (!marked || score(pick, words) < score(marked, words))) marked = pick;
      for (const pick of picks) pick.classList.toggle('at', pick === marked);
      said.textContent = marked ? `Enter takes ${marked.dataset.name}` : '';
      for (const whole of chooser.querySelectorAll('.withparts')) {
        const [first, ...parts] = whole.querySelectorAll('.pick1');
        const part = parts.some(p => !p.hidden);
        whole.hidden = first.hidden && !part;
        const details = whole.querySelector('details');
        if (words.length) {
          details.dataset.was ??= details.open;
          details.open = part && (first.hidden || details.contains(marked));
        } else if (details.dataset.was) {
          details.open = details.dataset.was === 'true' || !!details.querySelector('.pick1.on, input:checked');
          delete details.dataset.was;
        }
      }
      for (const group of chooser.querySelectorAll('.pg')) group.hidden = ![...group.querySelectorAll('.pick1')].some(p => !p.hidden);
      none.hidden = !words.length || seen > 0;
    });
    find.addEventListener('keydown', e => {
      if (e.key !== 'Enter') return;
      e.preventDefault();
      if (!marked) return;
      const input = marked.querySelector('input');
      const chosen = input ? input.checked : chooser.classList.contains('multi') && marked.classList.contains('on');
      if (!chosen) (input ?? marked).click();
      find.value = '';
      find.dispatchEvent(new Event('input'));
    });
    if (find.dataset.focus) find.focus();
  };
  document.querySelectorAll('.chooser').forEach(window.bindChooser);
}
{
  const form = document.querySelector('form.answer');
  const chosen = document.querySelector('.savebar .chosen');
  if (form && chosen) {
    const rows = [...form.querySelectorAll('.chooser label.pick1')];
    const chips = [...form.querySelectorAll('.chip input')];
    const toggles = [...form.querySelectorAll('button.pick1[name=Pick]')].filter(b => !b.value.startsWith('other:'));
    const more = form.querySelector('.morelines button'), chooser = form.querySelector('.chooser');
    const box = r => r.querySelector('input');
    const bar = chosen.closest('.savebar'), stays = !bar.hidden;
    const several = () => more?.getAttribute('aria-pressed') === 'true';
    const show = () => {
      const on = [...new Map([...rows.filter(r => box(r).checked), ...toggles.filter(t => t.classList.contains('on'))]
        .map(r => [box(r)?.value ?? r.value, r.dataset.name])).values()]
        .concat(chips.filter(c => c.checked).map(c => c.parentElement.textContent.trim()));
      chosen.textContent = on.length ? on.join(', ') : 'Nothing chosen yet';
      chosen.parentElement.hidden = false;
    };
    const keep = () => {
      for (const input of form.querySelectorAll('input.picked, input.current')) input.remove();
      const ids = toggles.filter(t => t.classList.contains('on')).flatMap(t => t.value.split(','));
      for (const id of new Set(ids)) {
        const input = Object.assign(document.createElement('input'), { type: 'hidden', name: 'Lines', value: id, className: 'picked' });
        form.append(input);
      }
    };
    const press = (value, on) => {
      for (const t of toggles.filter(t => t.value === value)) {
        t.classList.toggle('on', on);
        t.setAttribute('aria-pressed', on);
      }
    };
    const onlyLines = () => {
      for (const c of chips) c.checked = false;
      const account = form.querySelector('select[name=Account]'), reason = form.querySelector('input[name=Reason]');
      if (account) account.value = '';
      if (reason) reason.value = '';
    };
    more?.addEventListener('click', e => {
      e.preventDefault();
      const on = !several();
      more.setAttribute('aria-pressed', on);
      more.textContent = on ? 'One line' : 'More lines';
      chooser.classList.toggle('multi', on);
      bar.hidden = !on && !stays;
      if (!on) for (const t of toggles) press(t.value, false);
      if (on) keep(); else for (const input of form.querySelectorAll('input.picked')) input.remove();
      show();
    });
    for (const t of toggles) {
      t.addEventListener('click', e => {
        const row = rows.find(r => box(r).value === t.value);
        if (row) {
          e.preventDefault();
          box(row).click();
        } else if (several()) {
          e.preventDefault();
          onlyLines();
          press(t.value, !t.classList.contains('on'));
          keep();
          show();
        }
      });
    }
    form.addEventListener('change', e => {
      const target = e.target;
      const row = target.closest('label.pick1');
      if (row) {
        for (const r of rows) if (box(r).name === target.name && box(r).value === target.value) box(r).checked = target.checked;
        if (target.checked) onlyLines();
      }
      if (chips.includes(target) && target.checked) {
        if (!target.closest('.panel')) form.querySelector('.seg3 a[href="#tab-out"]').click();
        for (const c of chips) c.checked = c === target;
        for (const r of rows) box(r).checked = false;
        for (const t of toggles) press(t.value, false);
        for (const input of form.querySelectorAll('input.picked, input.current')) input.remove();
      }
      if (chips.includes(target)) {
        const ticked = value => chips.some(c => c.value === value && c.checked);
        if (!ticked('transfer')) form.querySelector('select[name=Account]').value = '';
        if (!ticked('else')) form.querySelector('input[name=Reason]').value = '';
      }
      show();
    });
    show();
  }
}
{
  const form = document.querySelector('form.parts-form');
  if (form) {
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
  }
}
