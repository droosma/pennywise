{
  const plain = t => t.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
  for (const form of document.querySelectorAll('form.for')) {
    const find = form.querySelector('.find');
    if (!find) continue;
    const lines = [...form.querySelectorAll('.all .line')], none = form.querySelector('.none');
    find.closest('label').hidden = false;
    find.addEventListener('input', () => {
      const words = plain(find.value).split(/\s+/).filter(Boolean);
      let seen = 0;
      for (const line of lines) {
        const hit = words.every(w => plain(line.dataset.find).includes(w));
        line.hidden = !hit;
        if (hit) seen++;
      }
      none.hidden = seen > 0;
    });
    find.addEventListener('keydown', e => {
      if (e.key !== 'Enter') return;
      e.preventDefault();
      const first = lines.find(line => !line.hidden);
      if (first && find.value.trim()) form.requestSubmit(first);
    });
  }
}
