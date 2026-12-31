const fs = require('fs');
const vm = require('vm');

const page = JSON.parse(fs.readFileSync(0, 'utf8'));
const element = (more = {}) => ({
  hidden: false, textContent: '', attributes: {}, listeners: {},
  setAttribute(name, value) { this.attributes[name] = value; },
  addEventListener(name, listener) { this.listeners[name] = listener; },
  ...more,
});
const fields = page.fields.map(field => {
  const classes = new Set();
  const button = element({ hidden: true });
  const row = {
    classList: { toggle: (name, on) => on ? classes.add(name) : classes.delete(name) },
    querySelector: () => button,
  };
  return element({
    name: field.name, value: field.value, button, classes, offsetParent: {}, focus() {}, closest: () => row,
    dataset: { old: field.old, times: field.times, over: field.over, owner: field.owner, twin: field.twin },
  });
});
const totals = page.budgets.map(owner => {
  const total = element();
  return element({ dataset: { budget: owner }, total, querySelector: () => total });
});
const count = element();
const check = element();
const date = element({ value: page.date });
const shown = element({ value: page.shown });
const form = element({
  querySelectorAll: () => fields,
  querySelector: selector => selector === 'input[name=From]' ? date
    : selector === 'input[name=Shown]' ? shown : { value: page.tab },
});
const window = {};
vm.runInNewContext(fs.readFileSync(process.argv[2], 'utf8'), {
  document: {
    addEventListener() {},
    querySelector: selector => selector === 'form[data-update]' ? form
      : selector === '[data-count]' ? count : selector === '[data-check]' ? check : null,
    querySelectorAll: () => totals,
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
  warns: warns(),
});
const states = [state()];
for (const step of page.steps) {
  const field = fields.find(other => other.name === step.name);
  if (step.press) {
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
