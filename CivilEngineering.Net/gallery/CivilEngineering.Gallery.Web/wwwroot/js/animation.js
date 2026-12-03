// Frame player: images and flat shapes on a canvas.
export function create(host, options) {
  const canvas = host.querySelector('canvas'), slider = host.querySelector('input'), output = host.querySelector('output');
  const button = host.querySelector('[data-act=play]'), speedButton = host.querySelector('[data-act=speed]');
  const icon = button.querySelector('path'), PLAY = 'M6 4l10 6-10 6z', PAUSE = 'M5 4h4v12H5zM11 4h4v12h-4z';
  const ctx = canvas.getContext('2d');
  let data = null, images = [], background = null, index = 0, playing = false, speed = 1, last = 0, carry = 0, raf = 0, version = 0;

  const picture = src => new Promise(resolve => { if (!src) return resolve(null); const i = new Image(); i.onload = () => resolve(i); i.onerror = () => resolve(null); i.src = src; });

  async function load() {
    const mine = ++version, next = await (await fetch(options.url)).json();
    const [back, ...frames] = await Promise.all([picture(next.backgroundImage), ...next.frames.map(f => picture(f.image))]);
    if (mine !== version) return;
    data = next; background = back; images = frames;
    slider.max = data.frames.length - 1;
    index = 0;
    resize();
    show(0);
    host.dataset.ready = 'true';
    if (!matchMedia('(prefers-reduced-motion: reduce)').matches) play(true);
  }

  function resize() {
    if (!data) return;
    const ratio = Math.min(devicePixelRatio, 2), w = canvas.clientWidth;
    canvas.width = Math.round(w * ratio);
    canvas.height = Math.round((w * data.height / data.width) * ratio);
    paint();
  }

  function shapes(list) {
    for (const [kind, color, stroke, ...p] of list) {
      ctx.fillStyle = ctx.strokeStyle = data.colors[color];
      if (kind === 0) ctx.fillRect(p[0], p[1], p[2], p[3]);
      else {
        ctx.beginPath();
        if (kind === 2) { ctx.arc(p[0], p[1], p[2], 0, 7); ctx.fill(); continue; }
        for (let i = 0; i < p.length; i += 2) ctx.lineTo(p[i], p[i + 1]);
        ctx.lineWidth = stroke;
        ctx.lineJoin = ctx.lineCap = 'round';
        ctx.stroke();
      }
    }
  }

  function paint() {
    if (!data) return;
    const k = canvas.width / data.width, frame = data.frames[index];
    ctx.setTransform(k, 0, 0, k, 0, 0);
    ctx.clearRect(0, 0, data.width, data.height);
    shapes(data.background);
    ctx.imageSmoothingQuality = 'high';
    if (background) ctx.drawImage(background, 0, 0, data.width, data.height);
    if (images[index]) ctx.drawImage(images[index], 0, 0, data.width, data.height);
    shapes(frame.shapes);
  }

  function show(i) {
    index = i;
    slider.value = i;
    slider.style.setProperty('--at', i / Math.max(1, data.frames.length - 1));
    output.textContent = data.frames[i].t;
    slider.setAttribute('aria-valuetext', data.frames[i].t);
    paint();
  }

  function play(on) {
    playing = on && !!data;
    icon.setAttribute('d', playing ? PAUSE : PLAY);
    button.setAttribute('aria-label', playing ? button.dataset.pause : button.dataset.play);
    cancelAnimationFrame(raf);
    if (playing) { last = performance.now(); carry = 0; raf = requestAnimationFrame(tick); }
  }

  function tick(now) {
    carry += ((now - last) / 1000) * data.fps * speed;
    last = now;
    const whole = Math.min(Math.floor(carry), 30);
    if (whole > 0) { carry -= Math.floor(carry); show((index + whole) % data.frames.length); }
    raf = requestAnimationFrame(tick);
  }

  button.addEventListener('click', () => play(!playing));
  slider.addEventListener('input', () => { play(false); show(+slider.value); });
  speedButton.addEventListener('click', () => { speed = { 1: 2, 2: 4, 4: 0.5, 0.5: 1 }[speed]; speedButton.textContent = `${speed === 0.5 ? '½' : speed}×`; });
  const observer = new ResizeObserver(resize);
  observer.observe(canvas);
  load();

  return {
    update(next) { options = next; play(false); load(); },
    dispose() { version++; play(false); observer.disconnect(); }
  };
}
