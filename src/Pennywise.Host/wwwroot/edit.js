{
  const typed = /^(?:([1-9]\d{0,2}(?:\.\d{3}){1,2}|\d{1,9})(?:,(\d{1,2}))?|(\d{1,9})\.(\d{1,2}))$/;
  const cents = text => {
    const m = typed.exec(text.replace(/€/g, '').trim());
    return m ? BigInt((m[1] ?? m[3]).replace(/\./g, '') + (m[2] ?? m[4] ?? '').padEnd(2, '0')) : null;
  };
  const abs = n => n < 0n ? -n : n;
  const euro = c => (c < 0n ? '-' : '') + '€ ' + String(abs(c) / 100n).replace(/\B(?=(\d{3})+$)/g, '.') + ',' + String(abs(c) % 100n).padStart(2, '0');
  const ready = line => {
    const wanted = line.dataset.focus;
    delete line.dataset.focus;
    const field = (wanted && line.querySelector(`input[name=${wanted}]`))
      || line.querySelector('[autofocus]') || line.querySelector('input[name=Amount]');
    field?.focus(); field?.select?.();
  };
  document.addEventListener('toggle', e => {
    if (e.target.open && e.target.matches?.('.edit')) ready(e.target);
  }, true);
  document.addEventListener('keydown', e => {
    const line = e.key === 'Escape' && e.target.closest?.('.edit[open]');
    if (line) { line.open = false; line.querySelector('summary').focus(); }
  });
  document.addEventListener('submit', e => {
    if (!e.target.closest('.ledger, .saved')) return;
    for (const group of document.querySelectorAll('details[data-group][open]')) {
      const field = document.createElement('input');
      field.type = 'hidden'; field.name = 'open'; field.value = group.dataset.group;
      e.target.append(field);
    }
  });
  const opened = document.querySelector('.edit[open]');
  if (opened) ready(opened);
  dragLines();

  for (const month of document.querySelectorAll('select[data-month]')) {
    const set = month.closest('.ask1').querySelector('[data-set]');
    set.hidden = true;
    let typed = false;
    month.addEventListener('keydown', e => {
      if (e.key === 'Enter' && month.value) { e.preventDefault(); month.form.requestSubmit(set); }
      else typed = e.key !== 'Tab';
    });
    month.addEventListener('pointerdown', () => { typed = false; });
    month.addEventListener('change', () => {
      if (typed) set.hidden = false;
      else if (month.value) month.form.requestSubmit(set);
    });
  }

  const form = document.querySelector('form[data-update]');
  if (form) {
    const gcd = (a, b) => b ? gcd(b, a % b) : a;
    const plus = ([n, d], times, over) => {
      const top = n * over + times * d, under = d * over, by = gcd(abs(top), under);
      return [top / by, under / by];
    };
    const month = ([n, d]) => {
      const under = d * 12n, whole = (abs(n) * 2n + under) / (under * 2n);
      return n < 0n ? -whole : whole;
    };
    const fields = [...form.querySelectorAll('input[data-old]')];
    const byId = new Map(fields.map(field => [field.name.slice(1), field]));
    const date = form.querySelector('input[name=From]'), shown = form.querySelector('input[name=Shown]');
    const count = document.querySelector('[data-count]'), check = document.querySelector('[data-check]');
    const budgets = [...document.querySelectorAll('[data-budget]')];
    const differs = field => cents(field.value) !== BigInt(field.dataset.old);
    const rejected = new Map(fields.filter(field => field.getAttribute('aria-invalid') === 'true')
      .map(field => [field, field.value]));
    let unsaved = 0, leaving = false;
    const loaded = new Map(fields.filter(field => field.dataset.reserve).map(field => [field, field.value]));
    const reserved = 1000000000000n;
    const show = () => {
      const sums = new Map();
      let wrong = 0;
      unsaved = 0;
      for (const field of fields) {
        const owner = field.dataset.owner, now = cents(field.value), old = BigInt(field.dataset.old);
        const sum = sums.get(owner) ?? { before: [0n, 1n], after: [0n, 1n], changed: false };
        const times = BigInt(field.dataset.times), over = BigInt(field.dataset.over), changed = now !== old;
        field.closest('.r').classList.toggle('changed', changed);
        field.setAttribute('aria-invalid', String(now === null || rejected.get(field) === field.value));
        if (rejected.has(field) && rejected.get(field) !== field.value) rejected.delete(field);
        sum.before = plus(sum.before, old * times, over);
        sum.after = plus(sum.after, (now ?? old) * times, over);
        sum.changed ||= changed;
        sums.set(owner, sum);
        if (changed) unsaved++;
        if (now === null) wrong++;
      }
      const amounts = unsaved;
      let months = 0;
      for (const month of form.querySelectorAll('select[data-month-old]')) {
        if (month.value === month.dataset.monthOld) continue;
        month.closest('.r').classList.add('changed');
        months++;
      }
      unsaved += months;
      count.textContent = wrong ? `${wrong} amount${wrong > 1 ? 's' : ''} cannot be read`
        : amounts ? `${amounts} amount${amounts > 1 ? 's' : ''} changed`
        : months ? `${months} month${months > 1 ? 's' : ''} changed` : 'Nothing changed yet';
      let stale = date.value !== shown.value;
      const moved = stale, tab = form.querySelector('input[name=Tab]:checked')?.value;
      for (const budget of budgets) {
        const sum = sums.get(budget.dataset.budget) ?? { before: [0n, 1n], after: [0n, 1n], changed: false };
        const before = plus(sum.before, BigInt(budget.dataset.reserveBefore), reserved);
        const after = plus(sum.after, BigInt(budget.dataset.reserveAfter), reserved);
        const [n, d] = before, difference = month(plus(after, -n, d));
        let text = `${euro(month(after))} per month`;
        if (sum.changed) text += difference ? `, ${euro(abs(difference))} ${difference < 0n ? 'less' : 'more'}` : ', No difference';
        budget.hidden = budget.dataset.budget !== tab && !sum.changed;
        const unknown = [...loaded].some(([field, value]) =>
          field.dataset.owner === budget.dataset.budget && cents(field.value) !== cents(value));
        budget.querySelector('[data-total]').textContent = moved ? 'Check shows the total from this date'
          : unknown ? 'Check shows the total with this reserve' : text;
        stale ||= moved || unknown;
      }
      check.hidden = !stale;
      for (const field of fields.filter(field => field.dataset.twin)) {
        const source = field.dataset.twin.split(',').map(id => byId.get(id))
          .find(twin => twin && differs(twin) && cents(twin.value) !== null && cents(twin.value) !== cents(field.value));
        const button = field.closest('.r').querySelector('button.same');
        button.hidden = !source || differs(field);
        button.onclick = () => { field.value = source.value; show(); field.focus(); };
      }
    };
    form.addEventListener('input', show);
    form.addEventListener('change', show);
    form.addEventListener('keydown', e => {
      if (e.key !== 'Enter' || !e.target.dataset?.old) return;
      e.preventDefault();
      const seen = fields.filter(field => field.offsetParent !== null && !field.closest('details:not([open])'));
      seen[seen.indexOf(e.target) + 1]?.focus();
    });
    form.addEventListener('submit', () => { leaving = true; });
    addEventListener('pageshow', () => { leaving = false; });
    addEventListener('beforeunload', e => { if (unsaved && !leaving) { e.preventDefault(); e.returnValue = ''; } });
    show();
  }

  const add = document.querySelector('form[data-add]');
  if (add) {
    const lines = JSON.parse(add.dataset.lines), persons = JSON.parse(add.dataset.persons);
    const preview = add.querySelector('[data-preview]');
    const value = name => add.elements[name].value.trim();
    const same = (one, other) => one.toLowerCase() === other.toLowerCase();
    const offer = (list, values) => document.getElementById(list).replaceChildren(...[...new Set(values)].map(text => new Option(text, text)));
    const perYear = () => {
      const amount = cents(value('Amount')), unit = value('Unit');
      if (amount === null || !/^\d+$/.test(value('Every'))) return null;
      const every = BigInt(value('Every'));
      if (every < 1n || every > (unit === 'years' ? 50n : 600n)) return null;
      const [top, under] = unit === 'weeks' ? [amount * 36525n, every * 700n] : unit === 'years' ? [amount, every] : [amount * 12n, every];
      const year = (top * 2n + under) / (under * 2n);
      return add.elements.Kind.value === 'Refund' ? -year : year;
    };
    const show = () => {
      const group = value('Group'), name = value('Name');
      const inGroup = lines.filter(([other]) => !group || same(other, group));
      offer('names', inGroup.map(line => line[1]));
      offer('parts', persons.concat(inGroup.filter(line => same(line[1], name) && line[2]).map(line => line[2])));
      const year = perYear();
      const every = Number(value('Every')) * (value('Unit') === 'years' ? 12 : 1);
      const monthly = value('Unit') === 'weeks' || every <= 1 || add.elements.Kind.value !== 'Bill';
      add.querySelector('[data-month]').hidden = monthly;
      preview.hidden = !group || !name || year === null;
      preview.textContent = preview.hidden ? '' : `${[group, name, value('Part')].filter(Boolean).join(' > ')}, ${euro(year).replace('€ ', '€\u00a0')} per year`;
    };
    add.addEventListener('input', show);
    add.addEventListener('change', show);
    add.addEventListener('submit', () => {
      if (add.querySelector('[data-month]').hidden) add.elements.Month.value = '';
    });
    show();
  }

  function dragLines() {
    const ledger = document.querySelector('.ledger.when');
    if (!ledger) return;
    const kept = 'pennywise-budget-scroll', wide = matchMedia('(min-width: 701px)');
    const place = sessionStorage.getItem(kept);
    if (place !== null) {
      sessionStorage.removeItem(kept);
      addEventListener('load', () => requestAnimationFrame(() => {
        scrollTo(0, Number(place));
        const line = location.hash && document.getElementById(location.hash.slice(1));
        if (!line) return;
        line.style.scrollMarginBlock = '14rem 2rem';
        line.scrollIntoView({ block: 'nearest' });
      }));
    }
    const make = (tag, name, text) => {
      const element = document.createElement(tag);
      element.className = name;
      element.textContent = text;
      return element;
    };
    const draggable = [...ledger.querySelectorAll('.edit > summary.leaf, details[data-group] > div.r.line')];
    const lineOf = row => row.matches('summary') ? row.parentElement : row.nextElementSibling;
    for (const row of draggable) row.dataset.drag = '';
    let press = null, drag = null;
    const over = target => {
      if (drag.target === target) return;
      drag.target?.classList.remove('over');
      drag.target?.querySelector('em')?.remove();
      drag.target = target;
      target?.classList.add('over');
      if (target?.matches('summary')) target.querySelector('.name').append(make('em', '', 'Move here'));
    };
    const end = () => {
      if (drag) {
        over(null);
        drag.ghost.remove();
        drag.zone.remove();
        for (const row of drag.rows) row.classList.remove('gone');
        ledger.classList.remove('dragging');
        const swallow = e => { e.preventDefault(); e.stopPropagation(); };
        addEventListener('click', swallow, true);
        const release = () => setTimeout(() => removeEventListener('click', swallow, true));
        if (drag.held) addEventListener('pointerup', release, { once: true });
        else release();
      }
      press = drag = null;
    };
    const start = () => {
      const row = press.row;
      const ghost = make('div', 'drag', `⠿ ${row.querySelector('.name').textContent}`);
      ghost.append(make('span', 'muted', `${row.querySelector('.n:last-child').textContent} a year`));
      const zone = make('div', 'r newg', '+ Drop here for a new group');
      [...ledger.querySelectorAll(':scope > details[data-group]')].at(-1).after(zone);
      const rows = [row];
      if (row.matches('.line')) {
        for (let next = row.nextElementSibling; next?.matches('.edit') && next.querySelector('summary.part'); next = next.nextElementSibling)
          rows.push(next);
      }
      for (const moved of rows) moved.classList.add('gone');
      ledger.classList.add('dragging');
      document.body.append(ghost);
      drag = { row, rows, ghost, zone, target: null, held: true };
    };
    const drop = target => {
      const line = lineOf(drag.row);
      const form = line.querySelector('form'), group = form.elements.Group;
      form.reset();
      if (target === drag.zone) {
        group.value = ':new';
        line.dataset.focus = 'NewGroup';
        if (line.open) ready(line);
        else line.open = true;
        line.scrollIntoView({ block: 'nearest' });
        return;
      }
      group.value = target.parentElement.dataset.group;
      sessionStorage.setItem(kept, String(scrollY));
      const dragged = make('input', '', '');
      Object.assign(dragged, { type: 'hidden', name: 'Dragged', value: 'true' });
      form.append(dragged);
      form.requestSubmit();
      dragged.remove();
    };
    ledger.addEventListener('pointerdown', e => {
      const row = e.target.closest('[data-drag]');
      if (e.button !== 0 || e.pointerType !== 'mouse' || !wide.matches || !row
        || e.target.closest('a, button, input, select, label')) return;
      press = { row, x: e.clientX, y: e.clientY };
    });
    addEventListener('pointermove', e => {
      if (!press) return;
      if (!(e.buttons & 1)) { if (drag) drag.held = false; end(); return; }
      if (!drag) {
        if (Math.hypot(e.clientX - press.x, e.clientY - press.y) < 6) return;
        start();
      }
      drag.ghost.style.left = `${e.pageX + 12}px`;
      drag.ghost.style.top = `${e.pageY + 8}px`;
      if (e.clientY < 70) scrollBy(0, -16);
      else if (e.clientY > innerHeight - 50) scrollBy(0, 16);
      const under = document.elementFromPoint(e.clientX, e.clientY);
      const target = under?.closest('.newg, details[data-group] > summary');
      const own = drag.row.closest('details[data-group]');
      over(target && ledger.contains(target) && target.parentElement !== own ? target : null);
    });
    addEventListener('pointerup', () => {
      if (!drag) { press = null; return; }
      drag.held = false;
      if (drag.target) drop(drag.target);
      end();
    });
    addEventListener('pointercancel', end);
    addEventListener('keydown', e => {
      if (e.key !== 'Escape' || !drag) return;
      e.preventDefault();
      e.stopImmediatePropagation();
      end();
    }, true);
  }
}
