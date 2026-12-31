const fs = require('fs');
const vm = require('vm');

const { typed, lines, persons } = JSON.parse(fs.readFileSync(0, 'utf8'));
const elements = Object.fromEntries(Object.entries(typed).map(([name, value]) => [name, { value }]));
const preview = { hidden: true, textContent: '' };
const offered = {};
const month = { hidden: false };
elements.Month ??= { value: '' };
const form = {
  dataset: { lines, persons },
  elements,
  querySelector: selector => selector === '[data-month]' ? month : preview,
  addEventListener() {},
};
vm.runInNewContext(fs.readFileSync(process.argv[2], 'utf8'), {
  Option: function (text) { this.value = text; },
  document: {
    addEventListener() {},
    querySelector: selector => selector === 'form[data-add]' ? form : null,
    querySelectorAll: () => [],
    getElementById: list => ({ replaceChildren(...options) { offered[list] = options.map(option => option.value); } }),
  },
});
process.stdout.write(JSON.stringify({ preview: preview.hidden ? '' : preview.textContent, ...offered }));
