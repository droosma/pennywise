const fs = require('fs');
const vm = require('vm');

const page = JSON.parse(fs.readFileSync(0, 'utf8'));
const element = (more = {}) => ({
  hidden: false, textContent: '', attributes: {}, listeners: {},
  setAttribute(name, value) { this.attributes[name] = value; },
  getAttribute(name) { return this.attributes[name] ?? null; },
  addEventListener(name, listener) { this.listeners[name] = listener; },
  ...more,
});
let focused = null, prevented = false;
const fields = page.fields.map(field => {
  const classes = new Set();
  const button = element({ hidden: true });
  const row = {
    classList: { toggle: (name, on) => on ? classes.add(name) : classes.delete(name) },
    querySelector: () => button,
  };
  return element({
    name: field.name, value: field.value, button, classes, offsetParent: field.hidden ? null : {}, closest: selector => selector === '.r' ? row : field.collapsed ? {} : null,
    focus() { focused = field.name; }, attributes: field.invalid ? { 'aria-invalid': field.invalid } : {},
    dataset: { old: field.old, times: field.times, over: field.over, owner: field.owner, twin: field.twin, reserve: field.reserve },
  });
});
const totals = page.budgets.map(({ owner, reserveBefore, reserveAfter }) => {
  const total = element();
  return element({ dataset: { budget: owner, reserveBefore, reserveAfter }, total, querySelector: () => total });
});
const count = element();
const check = element();
const date = element({ value: page.date });
const shown = element({ value: page.shown });
const form = element({
  querySelectorAll: selector => selector === 'input[data-old]' ? fields : [],
  querySelector: selector => selector === 'input[name=From]' ? date
    : selector === 'input[name=Shown]' ? shown : { value: page.tab },
});
const window = {};
vm.runInNewContext(fs.readFileSync(process.argv[2], 'utf8'), {
  document: {
    addEventListener() {},
    querySelector: selector => selector === 'form[data-update]' ? form
      : selector === '[data-count]' ? count : selector === '[data-check]' ? check : null,
    querySelectorAll: selector => selector === '[data-budget]' ? totals : [],
  },
  addEventListener: (name, listener) => { window[name] = listener; },
});

const warns = () => {
  let warned = false;
  window.beforeunload({ preventDefault: () => { warned = true; } });
  return warned;
};
const state = () => ({
  count: count.textContent,
  totals: Object.fromEntries(totals.filter(total => !total.hidden).map(total => [total.dataset.budget, total.total.textContent])),
  check: !check.hidden,
  same: fields.filter(field => !field.button.hidden).map(field => field.name),
  changed: fields.filter(field => field.classes.has('changed')).map(field => field.name),
  invalid: fields.filter(field => field.attributes['aria-invalid'] === 'true').map(field => field.name),
  focused,
  prevented,
  warns: warns(),
});
const states = [state()];
for (const step of page.steps) {
  const field = fields.find(other => other.name === step.name);
  focused = null;
  prevented = false;
  if (step.name === 'From') {
    date.value = step.value;
    form.listeners.change();
  } else if (step.enter) {
    form.listeners.keydown({ key: 'Enter', target: field, preventDefault: () => { prevented = true; } });
  } else if (step.press) {
    field.button.onclick();
  } else {
    field.value = step.value;
    form.listeners.input();
  }
  states.push(state());
}
form.listeners.submit();
states.push(state());
process.stdout.write(JSON.stringify(states));
