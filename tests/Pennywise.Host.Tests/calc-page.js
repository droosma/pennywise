const fs = require('fs');
const vm = require('vm');

const page = JSON.parse(fs.readFileSync(0, 'utf8'));
const element = (more = {}) => ({
  hidden: false, textContent: '', innerHTML: '', listeners: {},
  addEventListener(name, listener) { this.listeners[name] = listener; },
  removeAttribute() {},
  replaceChildren(child) { this.innerHTML = child.textContent; },
  ...more,
});
const rows = page.rows.map(row => {
  const fields = { price: element({ value: row.price }), quantity: element({ value: row.quantity }), per: element({ value: row.per }) };
  const result = element();
  return element({
    dataset: { kind: row.kind, block: row.block, unit: row.unit, shared: row.shared },
    result,
    querySelector: selector => selector === '[data-result]' ? result : fields[/data-f=(\w+)/.exec(selector)[1]],
  });
});
const shares = Object.entries(page.shared).map(([name, value]) => element({ value, dataset: { sharedName: name } }));
const subs = [...new Set(page.rows.map(row => row.block))].map(block => element({ dataset: { sub: block } }));
const date = element({ value: page.from });
const form = element({ dataset: { year: page.from.slice(0, 4) } });
const year = element(), month = element(), incomplete = element({ hidden: true }), calculate = element(), state = element({ hidden: true });
const single = {
  'form[data-calc]': form, 'input[name=From]': date, '[data-year-total]': year, '[data-month-total]': month,
  '[data-incomplete]': incomplete,
  '[data-calculate]': calculate, '[data-state]': state,
};
const many = { '[data-row]': rows, '[data-shared-name]': shares, '[data-sub]': subs };
vm.runInNewContext(fs.readFileSync(process.argv[2], 'utf8'), {
  document: {
    createElement: () => element(),
    querySelector: selector => single[selector] ?? null,
    querySelectorAll: selector => many[selector],
  },
});
const text = element => element.innerHTML.replace(/<[^>]*>/g, '');
const shown = () => ({
  results: rows.map(row => text(row.result)),
  subtotals: subs.map(text),
  year: text(year),
  month: text(month),
});
const opened = shown();
for (const [index, price] of page.typed ?? []) {
  rows[index].querySelector('[data-f=price]').value = price;
  form.listeners.input({ target: element({ name: 'Rows[0].Price' }) });
}
process.stdout.write(JSON.stringify({ opened, typed: shown(), calculateHidden: calculate.hidden, unsaved: !state.hidden, incomplete: incomplete.hidden ? '' : incomplete.textContent }));
