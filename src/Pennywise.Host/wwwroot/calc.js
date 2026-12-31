{
  const typed = /^(-)?\s*(?:([1-9]\d{0,2}(?:\.\d{3}){1,2}|\d{1,9})(?:,(\d{1,5}))?|(\d{1,9})\.(\d{1,5}))$/;
  const read = (text, below) => {
    const clean = (text ?? '').replace(/€/g, '').trim();
    if (!clean) return null;
    const m = typed.exec(clean);
    if (!m) return NaN;
    const decimals = m[3] ?? m[5] ?? '';
    const top = BigInt((m[2] ?? m[4]).replace(/\./g, '') + decimals) * (m[1] ? -1n : 1n);
    return !below && top < 0n ? NaN : [top, 10n ** BigInt(decimals.length)];
  };
  const gcd = (a, b) => b ? gcd(b, a % b) : a < 0n ? -a : a;
  const make = (n, d) => {
    if (d < 0n) [n, d] = [-n, -d];
    const by = gcd(n, d) || 1n;
    return [n / by, d / by];
  };
  const plus = (a, b) => make(a[0] * b[1] + b[0] * a[1], a[1] * b[1]);
  const times = (a, b) => make(a[0] * b[0], a[1] * b[1]);
  const over = (a, b) => make(a[0] * b[1], a[1] * b[0]);
  const whole = n => [BigInt(n), 1n];
  const euro = ([n, d]) => {
    const cents = ((n < 0n ? -n : n) * 200n + d) / (d * 2n);
    const units = String(cents / 100n).replace(/\B(?=(\d{3})+$)/g, '.');
    return (n < 0n && cents ? '-' : '') + '€ ' + units + '<small>,' + String(cents % 100n).padStart(2, '0') + '</small>';
  };

  const form = document.querySelector('form[data-calc]');
  if (form) {
    const date = document.querySelector('input[name=From]');
    const rows = [...document.querySelectorAll('[data-row]')];
    const shares = [...document.querySelectorAll('[data-shared-name]')];
    const show = (element, html) => { element.innerHTML = html; };
    const update = () => {
      const year = Number(/^(\d{4})-/.exec(date.value)?.[1] ?? form.dataset.year);
      const days = whole(year % 4 === 0 && (year % 100 !== 0 || year % 400 === 0) ? 366 : 365);
      const shared = Object.fromEntries(shares.map(input => [input.dataset.sharedName, read(input.value, false)]));
      const sums = {};
      let total = whole(0), counted = 0, incomplete = 0;
      for (const row of rows) {
        const { kind, block, unit } = row.dataset;
        const name = row.dataset.shared;
        const field = key => row.querySelector('[data-f=' + key + ']');
        const usesQuantity = kind === 'Usage' || kind === 'Distance' || kind === 'Wear';
        const usesPer = kind === 'Distance' || kind === 'Wear';
        const price = read(field('price').value, true);
        const own = usesQuantity && !name ? read(field('quantity')?.value, true) : null;
        const quantity = usesQuantity && name ? shared[name] : own;
        const per = usesPer ? read(field('per').value, false) : null;
        const sum = sums[block] ??= { value: whole(0), counted: 0 };
        let words = null, result = null;
        if (price !== null || own !== null || per !== null) {
          if ([price, quantity, per].some(Number.isNaN)) words = 'not a number';
          else if (price === null) words = 'no price';
          else if (usesQuantity && quantity === null) words = name ? 'no ' + name.toLowerCase() : 'no amount';
          else if (usesPer && (per === null || per[0] === 0n)) words = kind === 'Wear' ? 'no lifetime' : 'no ' + unit + ' per litre';
          else if (kind !== 'Percent' || sum.counted) {
            result = kind === 'PerDay' ? times(price, days)
              : kind === 'PerMonth' ? times(price, whole(12))
              : kind === 'PerYear' ? price
              : kind === 'Usage' ? times(quantity, price)
              : kind === 'Percent' ? over(times(sum.value, price), whole(100))
              : over(times(quantity, price), per);
          }
        }
        const cell = row.querySelector('[data-result]');
        if (result) {
          sum.value = plus(sum.value, result);
          sum.counted++;
          total = plus(total, result);
          counted++;
          show(cell, euro(result));
        } else if (words) {
          incomplete++;
          const marked = document.createElement('span');
          marked.className = form.dataset.refused ? 'short' : 'muted';
          marked.textContent = words;
          cell.replaceChildren(marked);
        } else {
          show(cell, '<span class="muted">–</span>');
        }
      }
      for (const element of document.querySelectorAll('[data-sub]')) {
        const sum = sums[element.dataset.sub];
        show(element, sum?.counted ? euro(sum.value) : '–');
      }
      show(document.querySelector('[data-year-total]'), counted ? euro(total) : '–');
      show(document.querySelector('[data-month-total]'), counted ? euro(over(total, whole(12))) : '–');
      const note = document.querySelector('[data-incomplete]');
      note.hidden = incomplete === 0;
      note.textContent = incomplete === 1 ? '1 row is not complete' : incomplete + ' rows are not complete';
    };
    const changed = e => {
      if (e.target.name?.startsWith('New.')) return;
      if (e.target.matches?.('[data-name]')) {
        e.target.closest('[data-row]').querySelector('[data-title]').textContent = e.target.value;
      }
      e.target.removeAttribute?.('aria-invalid');
      e.target.closest?.('[data-row]')?.querySelector('[data-proposal]')?.setAttribute('hidden', '');
      document.querySelector('[data-state]').hidden = false;
      update();
    };
    document.querySelector('a[href="#add"]')?.addEventListener('click', () => {
      document.querySelector('details.addrow').open = true;
    });
    form.addEventListener('input', changed);
    date.addEventListener('input', changed);
    document.querySelector('[data-calculate]').hidden = true;
    update();
  }
}
