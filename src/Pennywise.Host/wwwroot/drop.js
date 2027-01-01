{
  const limit = 10 * 1024 * 1024, most = 20;
  let input, form, box, list, over;
  const withFiles = event => event.dataTransfer?.types.includes('Files');
  const plural = count => count === 1 ? '1 file' : `${count} files`;
  const same = file => `${file.name}|${file.size}|${file.lastModified}`;
  let running = false, prompted = false, waiting = [];
  const asking = () => form.querySelector('.newaccount') !== null;
  const refusal = file => !/\.csv$/i.test(file.name) ? 'notCsv' : file.size > limit ? 'tooLarge' : null;
  const choose = files => {
    const chosen = new DataTransfer();
    for (const file of files) if (!refusal(file)) chosen.items.add(file);
    input.files = chosen.files;
  };

  const line = text => Object.assign(document.createElement('li'), { textContent: text });
  const stopped = line('Did you stop this import? Reload the page and choose the files again.');
  const leftOut = (name, file) => Object.assign(document.createElement('input'), { type: 'hidden', name, value: file });

  const take = added => {
    const again = new Set(added.map(same));
    const files = [...waiting.filter(file => !again.has(same(file))), ...added];
    if (files.length > most) {
      if (asking()) choose(waiting);
      else {
        input.value = '';
        waiting = [];
      }
      prompted = false;
      list.replaceChildren(line(`Choose at most ${most} files at once. Nothing is imported.`));
      return;
    }

    waiting = [];
    prompted = false;
    for (const field of form.querySelectorAll('input[data-left]')) field.remove();
    const chosen = new DataTransfer(), lines = [], left = [], refused = [];
    for (const file of files) {
      const reason = refusal(file);
      const item = line(`${file.name}: ${reason === 'notCsv' ? 'not a CSV file, left out' : reason ? 'larger than 10 MB, left out' : 'importing…'}`);
      lines.push(item);
      if (reason) {
        left.push([reason, file.name]);
        refused.push(item);
      }
      else chosen.items.add(file);
    }

    input.files = chosen.files;
    if (!chosen.files.length) {
      list.replaceChildren(...lines, line('Nothing is imported.'));
      return;
    }

    list.replaceChildren(...lines);
    for (const [name, file] of left) {
      const field = leftOut(name, file);
      field.dataset.left = '';
      form.append(field);
    }

    if (!asking() && form.checkValidity()) form.requestSubmit();
    else {
      waiting = files;
      prompted = true;
      list.replaceChildren(...refused, line(`${plural(chosen.files.length)} chosen. Fill in the account and press Add and import.`));
      form.reportValidity();
    }
  };

  const still = () => box?.classList.remove('dragging');
  const importing = file => line(`${file.name}: importing…`);
  const receive = files => {
    if (running) list.append(...files.map(file => line(`${file.name}: not imported, an import is already running`)), stopped);
    else take(files);
  };
  const submit = event => {
    if (running) {
      event.preventDefault();
      return;
    }

    running = true;
    if (prompted) list.lastChild.remove();
    if (prompted || !list.children.length) list.append(...[...input.files].map(importing));
    prompted = false;
  };

  const bind = () => {
    input = document.querySelector('input[type=file][multiple]');
    form = input?.form;
    box = input?.closest('.drop');
    list = form?.querySelector('.progress');
    if (!input) return;
    over = box.querySelector('.drop-text').appendChild(document.createElement('strong'));
    over.className = 'drop-over';
    const button = form.querySelector('[data-auto]');
    if (button) button.hidden = true;
    input.addEventListener('change', () => receive([...input.files]));
    form.addEventListener('submit', submit);
  };

  const show = (page, sent) => {
    const waits = Boolean(form.dataset.waiting);
    const saved = waits ? [...document.querySelectorAll('.files li[data-saved="true"]')] : [];
    const section = saved.length ? document.querySelector('.files') : null;
    document.title = page.title;
    document.body.replaceChildren(...page.body.childNodes);
    running = prompted = false;
    waiting = [];
    bind();

    if (saved.length) {
      const now = document.querySelector('.files');
      if (now) {
        now.querySelector('ul').prepend(...saved);
        now.querySelector('h2').textContent = 'Imported';
      } else {
        section.querySelector('ul').replaceChildren(...saved);
        document.querySelector('#import').closest('section').before(section);
      }
    }

    const held = (form?.dataset.waiting ?? '').split(',').filter(Boolean).map(index => sent[index]);
    if (held.length) {
      waiting = held;
      choose(held);
      for (const part of form.querySelectorAll('[data-again]')) part.hidden = true;
    }

    scrollTo(0, 0);
  };

  const send = async submitter => {
    const body = new FormData(form, submitter), sent = [...input.files];
    try {
      const response = await fetch(form.action, { method: 'POST', body });
      if (response.redirected) location.assign(response.url);
      else if (!response.ok) throw new Error(response.statusText);
      else show(new DOMParser().parseFromString(await response.text(), 'text/html'), sent);
    } catch {
      list.append(line('The import did not answer. Reload the page and choose the files again.'));
    }
  };

  bind();
  addEventListener('submit', event => {
    if (!form || event.target !== form || event.defaultPrevented) return;
    event.preventDefault();
    send(event.submitter);
  });
  addEventListener('pageshow', event => {
    if (!event.persisted || !form) return;
    running = prompted = false;
    if (asking()) choose(waiting);
    else {
      waiting = [];
      form.reset();
    }
    list.replaceChildren();
  });

  addEventListener('dragover', event => {
    if (!withFiles(event)) return;
    if (!input) {
      if (event.target.matches?.('input[type=file]')) return;
      event.preventDefault();
      event.dataTransfer.dropEffect = 'none';
      return;
    }

    event.preventDefault();
    event.dataTransfer.dropEffect = 'copy';
    if (running) return;
    const count = [...event.dataTransfer.items].filter(item => item.kind === 'file').length;
    over.textContent = `Drop to import ${count ? plural(count) : 'your files'}`;
    box.classList.add('dragging');
  });
  addEventListener('dragleave', event => { if (!event.relatedTarget) still(); });
  addEventListener('drop', event => {
    if (!input || !withFiles(event)) return;
    event.preventDefault();
    still();
    receive([...event.dataTransfer.files]);
  });
}
