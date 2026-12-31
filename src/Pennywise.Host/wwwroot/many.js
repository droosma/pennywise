// A help on top of a form that works without it: tick rows, see the sum and find a budget line while typing. No data leaves the page.
{
  const form = document.querySelector('#many');
  const bar = document.querySelector('.savebar.many');
  if (form && bar) {
    const plain = text => text.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
    const words = text => plain(text).split(/[^\p{L}\p{N}]+/u).filter(Boolean);
    const rows = [...form.querySelectorAll('.mq')];
    const box = row => row.querySelector('input');
    const select = bar.querySelector('select');
    const lines = [...select.querySelectorAll('option[data-name]')].map(option => ({ key: option.value, ...option.dataset }));
    const used = lines.filter(line => line.used).sort((a, b) => a.used - b.used);
    const find = bar.querySelector('.find'), search = find.querySelector('input'), hits = find.querySelector('.hits');
    const best = bar.querySelector('.best'), sum = bar.querySelector('.sum');
    const always = bar.querySelector('input[name=always]'), every = bar.querySelector('input[name=every]');
    const rules = bar.querySelector('.rules');
    const field = form.dataset.field || 'Line';
    const all = document.querySelector('.allbelow');

    select.remove();
    bar.querySelector('.save').remove();
    for (const part of [find, best, bar.querySelector('.outside'), all]) part.hidden = false;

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
      const chosen = rows.filter(row => box(row).checked);
      bar.hidden = chosen.length === 0;
      all.querySelector('input').checked = chosen.length === rows.length;
      const total = name => chosen.reduce((done, row) => done + Number(row.dataset[name]), 0);
      const out = total('out'), came = total('in'), count = total('count');
      sum.hidden = false;
      sum.querySelector('strong').textContent = `${chosen.length} chosen`;
      const amounts = out && came ? `out ${money(out)}, in ${money(came)}` : money(out || came);
      sum.querySelector('span').textContent = `${count === 1 ? '1 payment' : `${count} payments`}, ${amounts}`;

      if (always) {
        const repeating = chosen.filter(row => row.dataset.repeats).length;
        if (!touched) always.checked = repeating > 0;
        const made = !always.checked ? 0 : touched ? chosen.filter(row => row.dataset.rule).length : repeating;
        rules.textContent = made === 1 ? '1 rule' : `${made} rules`;
      }

      const score = new Map();
      for (const row of chosen) {
        (row.dataset.fits || '').split('|').filter(Boolean)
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
    form.addEventListener('click', e => {
      const row = e.target.closest('.mq');
      if (!row || e.target.closest('a')) return;
      if (e.target !== box(row)) {
        e.preventDefault();
        box(row).checked = !box(row).checked;
        box(row).focus({ preventScroll: true });
      }
      if (e.shiftKey && last) {
        const [from, to] = [rows.indexOf(last), rows.indexOf(row)].sort((a, b) => a - b);
        for (const other of rows.slice(from, to + 1)) box(other).checked = box(row).checked;
      }
      last = row;
      update();
    });
    form.addEventListener('change', update);
    for (const part of [form, bar]) {
      part.addEventListener('keydown', e => { if (e.key === 'Enter' && e.target.type === 'checkbox') e.preventDefault(); });
    }
    all.querySelector('input').addEventListener('change', e => {
      for (const row of rows) box(row).checked = e.target.checked;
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
