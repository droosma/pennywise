// Comfort only: the server reads the same from the fields when this script does not run.
for (const form of document.querySelectorAll('form[data-answer]')) {
  form.addEventListener('input', event => {
    if (!['Lines', 'Account', 'Reason'].includes(event.target.name)) return;
    const filled = [];
    if (form.querySelector('input[name=Lines]:checked')) filled.push('lines');
    if (form.querySelector('select[name=Account]').value) filled.push('transfer');
    if (form.querySelector('input[name=Reason]').value.trim()) filled.push('outside');
    if (filled.length === 0) return;
    for (const radio of form.querySelectorAll('input[name=Kind]'))
      radio.checked = filled.length === 1 && radio.value === filled[0];
  });
}
