(() => {
  let card;
  const target = e => e.target.closest('[data-stage]');
  const clear = () => {
    document.querySelectorAll('.sales .over,.sales .moving').forEach(n => n.classList.remove('over','moving'));
    card = null;
  };
  document.addEventListener('dragstart', e => {
    card = e.target.closest('[data-deal]');
    if (!card) return;
    e.dataTransfer.setData('text/plain',card.dataset.deal);
    e.dataTransfer.effectAllowed = 'move';
    card.classList.add('moving');
  });
  document.addEventListener('dragover', e => {
    if (!card || !target(e)) return;
    e.preventDefault();
    document.querySelectorAll('.sales .over').forEach(n => n.classList.remove('over'));
    target(e).classList.add('over');
  });
  document.addEventListener('dragend', clear);
  document.addEventListener('drop', e => {
    const lane = target(e);
    if (!card || !lane) return;
    e.preventDefault();
    if (!lane.contains(card)) {
      const form = document.querySelector('#sales-move form');
      for (const [key,value] of Object.entries({Id:card.dataset.deal,Revision:card.dataset.rev,Stage:lane.dataset.stage}))
        form.elements.namedItem('Move.' + key).value = value;
      form.requestSubmit();
    }
    clear();
  });
  document.addEventListener('change', e => {
    if (e.target.id !== 'deal-company') return;
    const contacts = document.querySelector('#deal-contact');
    contacts.value = '';
    for (const opt of contacts.options)
      if (opt.value) opt.hidden = opt.dataset.company !== e.target.value;
  });
})();
