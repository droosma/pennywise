const fs = require('fs');
const vm = require('vm');

const typed = JSON.parse(fs.readFileSync(0, 'utf8'));
const elements = Object.fromEntries(Object.entries(typed).map(([name, value]) => [name, { value }]));
const preview = { hidden: true, textContent: '' };
const form = {
  dataset: { lines: '[]', persons: '[]' },
  elements,
  querySelector: () => preview,
  addEventListener() {},
};
vm.runInNewContext(fs.readFileSync(process.argv[2], 'utf8'), {
  Option: function () {},
  document: {
    addEventListener() {},
    querySelector: selector => selector === 'form[data-add]' ? form : null,
    querySelectorAll: () => [],
    getElementById: () => ({ replaceChildren() {} }),
  },
});
process.stdout.write(preview.hidden ? '' : preview.textContent);
