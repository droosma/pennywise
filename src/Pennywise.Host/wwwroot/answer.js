for (const form of document.querySelectorAll('form[data-answer]')) {
  const was = form.querySelector('input[name=Was]')?.value;
  const preset = form.querySelector('input[name=Kind]:checked')?.value;
  let chosen = preset !== undefined && preset !== was;
  form.addEventListener('input', event => {
    if (event.target.name === 'Kind') chosen = true;
    if (chosen || !['Lines', 'Account', 'Reason'].includes(event.target.name)) return;
    const filled = [];
    if (form.querySelector('input[name=Lines]:checked')) filled.push('lines');
    if (form.querySelector('select[name=Account]').value) filled.push('transfer');
    if (form.querySelector('input[name=Reason]').value.trim()) filled.push('outside');
    if (filled.length === 0) return;
    for (const radio of form.querySelectorAll('input[name=Kind]'))
      radio.checked = filled.length === 1 && radio.value === filled[0];
  });
}
