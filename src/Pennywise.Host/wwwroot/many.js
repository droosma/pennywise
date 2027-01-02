// A help on top of a form that works without it: tick rows, see the sum and find a budget line while typing. No data leaves the page.
{
  const form = document.querySelector('#many');
  const bar = document.querySelector('.savebar.many');
  if (form && bar) {
    const plain = text => text.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
    const words = text => plain(text).split(/[^\p{L}\p{N}]+/u).filter(Boolean);
    const items = [...document.querySelectorAll('input[data-tick]')];
    const alls = [...document.querySelectorAll('input[data-all]')];
    const scope = box => box.dataset.all === 'all' ? document : box.closest(box.dataset.all);
    const members = box => [...scope(box).querySelectorAll('input[data-tick]')];
    const shops = items.some(box => box.dataset.count);
    const select = bar.querySelector('select');
    const lines = [...select.querySelectorAll('option[data-name]')].map(option => ({ key: option.value, ...option.dataset }));
    const used = lines.filter(line => line.used).sort((a, b) => a.used - b.used);
    const find = bar.querySelector('.find'), search = find.querySelector('input'), hits = find.querySelector('.hits');
    const best = bar.querySelector('.best'), sum = bar.querySelector('.sum'), had = bar.querySelector('.had');
    const always = bar.querySelector('input[name=always]'), every = bar.querySelector('input[name=every]');
    const rules = bar.querySelector('.rules');
    const cancel = bar.querySelector('.cancel');
    const field = form.dataset.field || 'Line';

    select.remove();
    bar.querySelector('.save').remove();
    for (const part of [find, best, cancel, bar.querySelector('.outside'), ...document.querySelectorAll('.allbelow')]) part.hidden = false;
    const money = cents => {
      const whole = String(Math.floor(cents / 100)).replace(/\B(?=(\d{3})+$)/g, '.');
      return `€ ${whole},${String(cents % 100).padStart(2, '0')}`;
    };
    const element = (tag, text, name) => {
      const made = document.createElement(tag);
      made.textContent = text;
      if (name) made.className = name;
      return made;
    };
    const button = (line, name, small) => {
      const made = element('button', '', name);
      made.name = field;
      made.value = line.key;
      made.setAttribute('form', 'many');
      if (line.person) made.append(element('b', line.person, 'person'));
      made.append(line.name);
      if (small) made.append(element('small', line.group));
      return made;
    };

    let touched = !!always && (!always.defaultChecked || !every.disabled);
    const update = () => {
      const chosen = items.filter(box => box.checked);
      bar.hidden = chosen.length === 0;
      for (const box of alls) {
        const inside = members(box), ticked = inside.filter(member => member.checked).length;
        box.checked = inside.length > 0 && ticked === inside.length;
        box.indeterminate = ticked > 0 && ticked < inside.length;
      }
      const total = name => chosen.reduce((done, box) => done + Number(box.dataset[name] || 0), 0);
      const out = total('out'), came = total('in'), count = shops ? total('count') : chosen.length;
      const payments = count === 1 ? '1 payment' : `${count} payments`;
      const amounts = out && came ? `out ${money(out)}, in ${money(came)}` : money(out || came);
      sum.hidden = false;
      sum.querySelector('strong').textContent = shops ? `${chosen.length} chosen` : `${payments}, ${amounts}`;
      sum.querySelector('span').textContent = shops ? `${payments}, ${amounts}` : '';

      const distinct = (boxes, name) => new Set(boxes.map(box => box.dataset[name])).size;
      if (had) {
        const on = chosen.filter(box => box.dataset.on).length, kept = chosen.filter(box => box.dataset.kept).length;
        const said = [];
        if (on) said.push(`${on} of them ${on === 1 ? 'is' : 'are'} on another line now`);
        if (kept) said.push(`${kept} ${kept === 1 ? 'is left out: it keeps what it has' : 'are left out: they keep what they have'}`);
        had.textContent = said.join('. ');
        had.hidden = said.length === 0;
      }

      if (always) {
        const whole = chosen.filter(box => box.dataset.repeats
          && chosen.filter(other => other.dataset.group === box.dataset.group).length === Number(box.dataset.size));
        const repeating = distinct(whole, 'group');
        if (!touched) always.checked = repeating > 0;
        const made = !always.checked ? 0
          : touched ? distinct(chosen.filter(box => box.dataset.rule && !box.dataset.kept), 'group') : repeating;
        rules.textContent = made === 1 ? '1 rule' : `${made} rules`;
      }

      const score = new Map();
      for (const box of new Map(chosen.map(box => [box.dataset.group || box.value, box])).values()) {
        (box.dataset.fits || '').split('|').filter(Boolean)
          .forEach((key, rank) => score.set(key, (score.get(key) || 0) + 4 - rank));
      }
      const fitting = [...score].sort((a, b) => b[1] - a[1]).map(([key]) => lines.find(line => line.key === key));
      best.replaceChildren(...[...new Set([...fitting, ...used])].filter(Boolean).slice(0, 2)
        .map(line => button(line, 'plain', lines.some(other => other !== line && other.name === line.name && other.person === line.person))));
    };

    let at = 0;
    const found = () => [...hits.querySelectorAll('.hit')];
    const mark = index => {
      const all = found();
      if (!all.length) return;
      at = (index + all.length) % all.length;
      all.forEach((hit, i) => {
        hit.classList.toggle('on', i === at);
        hit.setAttribute('aria-selected', i === at);
      });
      all[at].scrollIntoView({ block: 'nearest' });
    };
    const close = () => { hits.hidden = true; };
    const show = () => {
      const typed = words(search.value);
      const rank = line => words(line.name)[0]?.startsWith(typed[0]) ? 0
        : words(line.name).some(word => word.startsWith(typed[0])) ? 1 : 2;
      const matching = typed.length === 0 ? used
        : lines.filter(line => typed.every(word => words(line.words).some(other => other.startsWith(word))))
          .sort((a, b) => rank(a) - rank(b));
      hits.replaceChildren(...matching.slice(0, 8).map(line => {
        const hit = button(line, 'hit', true);
        hit.setAttribute('role', 'option');
        hit.tabIndex = -1;
        return hit;
      }));
      if (typed.length && !matching.length) {
        const none = element('p', 'No budget line with this name. ', 'hint');
        const add = element('a', 'Add a budget line');
        add.href = '/budget/regel';
        none.append(add);
        hits.append(none);
      }
      hits.hidden = !hits.childElementCount;
      mark(0);
    };

    search.addEventListener('input', show);
    search.addEventListener('focus', show);
    search.addEventListener('keydown', e => {
      if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
        e.preventDefault();
        if (hits.hidden) show();
        else mark(at + (e.key === 'ArrowDown' ? 1 : -1));
      } else if (e.key === 'Enter') {
        e.preventDefault();
        if (!hits.hidden) found()[at]?.click();
      } else if (e.key === 'Escape') {
        e.preventDefault();
        close();
      }
    });
    hits.addEventListener('mousedown', e => e.preventDefault());
    find.addEventListener('focusout', e => { if (!find.contains(e.relatedTarget)) close(); });

    let last = null;
    const groups = alls.filter(box => box.dataset.all === '.duerow');
    const tick = (box, on) => {
      box.checked = on;
      if (box.dataset.all) for (const member of members(box)) member.checked = on;
    };
    document.addEventListener('click', e => {
      const box = e.target.closest('input[data-tick], input[data-all]');
      if (!box) return;
      const on = box.checked;
      const list = box.dataset.all ? groups : items;
      tick(box, on);
      if (e.shiftKey && last && list.includes(box) && list.includes(last)) {
        const [from, to] = [list.indexOf(last), list.indexOf(box)].sort((a, b) => a - b);
        for (const other of list.slice(from, to + 1)) tick(other, on);
      }
      last = box;
      update();
    });
    const row = e => e.target.matches('.tickrow > .tx > summary, .duerow > .duegroup > summary') ? e.target.closest('.tickrow, .duerow')?.querySelector(':scope > .tickbox input') : null;
    document.addEventListener('keydown', e => {
      if (e.key === ' ' && row(e)) {
        e.preventDefault();
        row(e).click();
      } else if (e.key === 'Enter' && e.target.matches('input[data-tick], input[data-all], input[name=always]')) {
        e.preventDefault();
      }
    });
    document.addEventListener('keyup', e => { if (e.key === ' ' && row(e)) e.preventDefault(); });
    cancel?.addEventListener('click', () => {
      for (const box of items) box.checked = false;
      update();
    });
    always?.addEventListener('change', () => {
      touched = true;
      every.disabled = !always.checked;
      update();
    });
    let sent = false;
    form.addEventListener('submit', e => {
      if (sent) e.preventDefault();
      sent = true;
    });
    addEventListener('pageshow', () => { sent = false; update(); });
    update();
  }
}
