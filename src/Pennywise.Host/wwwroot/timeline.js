// A help on top of the timeline, which works without it: answer a payment below it, and stay at the same place. No data leaves the page.
{
  const place = 'pennywise.timeline.y';
  const body = document.querySelector('.tlbody');
  const before = sessionStorage.getItem(place);
  sessionStorage.removeItem(place);
  if (before !== null && /[?&]melding=/.test(location.search)) {
    // The browser moves to the answered payment by itself first; after that the place of before wins.
    addEventListener('load', () => requestAnimationFrame(() => requestAnimationFrame(() => scrollTo(0, Number(before)))));
  }

  let panel = null, opener = null, asked = 0;
  const close = (back = true) => {
    asked++;
    if (!panel) return;
    panel.remove();
    panel = null;
    opener.setAttribute('aria-expanded', 'false');
    if (back) opener.focus({ preventScroll: true });
  };

  const open = async link => {
    close();
    const mine = asked;
    let form = null;
    try {
      const answer = await fetch(link.href);
      if (answer.ok) form = new DOMParser().parseFromString(await answer.text(), 'text/html').querySelector('form.answer');
    } catch { /* the page of the question says what is wrong */ }
    if (mine !== asked) return;
    if (!form) { location.assign(link.href); return; }

    opener = link;
    panel = Object.assign(document.createElement('div'), { className: 'ans' });
    panel.setAttribute('role', 'dialog');
    panel.setAttribute('aria-label', 'What was this for?');
    const more = Object.assign(document.createElement('button'), { type: 'button', className: 'plain more-lines', textContent: 'More' });
    const save = Object.assign(document.createElement('button'), { className: 'save', textContent: 'Save' });
    const shut = Object.assign(document.createElement('button'), { type: 'button', className: 'plain shut', textContent: 'Close' });
    shut.addEventListener('click', () => close());
    form.append(more, save);
    panel.append(shut, document.adoptNode(form));
    body.append(panel);
    link.setAttribute('aria-expanded', 'true');

    const at = link.getBoundingClientRect(), frame = body.getBoundingClientRect();
    panel.style.top = `${at.bottom - frame.top + 4}px`;
    panel.style.left = `${Math.max(0, Math.min(at.left - frame.left, frame.width - panel.offsetWidth))}px`;

    const chooser = form.querySelector('.chooser');
    if (chooser) window.bindChooser(chooser);
    if (!form.querySelector('.best')) panel.classList.add('full');
    more.addEventListener('click', () => { panel.classList.add('full'); more.hidden = true; });
    (form.querySelector('.best button') ?? form.querySelector('.find'))?.focus({ preventScroll: true });
    panel.scrollIntoView({ block: 'nearest' });
  };

  document.addEventListener('click', e => {
    const link = e.target.closest('a[data-ask]');
    if (!panel || !e.composedPath().includes(panel)) close(false);
    if (!link || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey) return;
    e.preventDefault();
    open(link);
  });

  document.addEventListener('submit', e => {
    if (e.target.closest('.ans, .tlsaved')) sessionStorage.setItem(place, String(scrollY));
  });

  document.addEventListener('keydown', e => {
    if (e.key === 'Escape') {
      if (panel) e.preventDefault();
      close();
      return;
    }
    const step = { ArrowDown: 1, ArrowRight: 1, ArrowUp: -1, ArrowLeft: -1 }[e.key];
    const unknown = step && e.target.closest?.('a.ask');
    if (!unknown) return;
    const all = [...document.querySelectorAll('a.ask')];
    const next = all[all.indexOf(unknown) + step];
    if (next) { e.preventDefault(); next.focus(); }
  });
}
