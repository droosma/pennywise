{
  const ready = line => {
    const field = line.querySelector('[autofocus]') || line.querySelector('input[name=Amount]');
    field.focus(); field.select?.();
  };
  document.addEventListener('toggle', e => {
    if (e.target.open && e.target.matches?.('.edit')) ready(e.target);
  }, true);
  document.addEventListener('keydown', e => {
    const line = e.key === 'Escape' && e.target.closest?.('.edit[open]');
    if (line) { line.open = false; line.querySelector('summary').focus(); }
  });
  document.addEventListener('submit', e => {
    if (!e.target.closest('.ledger, .saved')) return;
    for (const group of document.querySelectorAll('details[data-group][open]')) {
      const field = document.createElement('input');
      field.type = 'hidden'; field.name = 'open'; field.value = group.dataset.group;
      e.target.append(field);
    }
  });
  const opened = document.querySelector('.edit[open]');
  if (opened) ready(opened);
}
