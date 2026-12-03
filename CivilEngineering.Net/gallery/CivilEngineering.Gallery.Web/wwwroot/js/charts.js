// Line and bar charts drawn as SVG at the host's real width. Colours are CSS variables, so a theme change needs no redraw.
import { svg, html, onResize, niceStep, format, tooltip } from './dom.js';

export function create(host, data) {
  const draw = width => {
    host.replaceChildren();
    (data.type === 'bar' ? bars : lines)(host, data, width);
  };
  const size = onResize(host, draw);
  return {
    update(next) { data = next; size.redraw(); },
    dispose() { size.stop(); }
  };
}

let clipId = 0;
const text = (x, y, content, cls, anchor = 'start') => svg('text', { x, y, class: cls, 'text-anchor': anchor }, content);
// Approximate width of 12 px Overpass, enough for margins and collisions.
const measure = s => String(s).length * 6.7;

/** Axis scale: value → 0…1 with its ticks. */
function scale(lo, hi, log, ticks) {
  if (log) {
    const a = Math.log10(lo), b = Math.log10(hi), list = [];
    const few = b - a > 1.6;
    for (let e = Math.floor(a); e <= Math.ceil(b); e++)
      for (const m of few ? [1] : [1, 2, 5]) { const v = m * 10 ** e; if (v >= lo * 0.999 && v <= hi * 1.001) list.push(v); }
    const every = Math.ceil(list.length / Math.max(2, ticks + 2));
    return { at: v => (Math.log10(v) - a) / (b - a || 1), value: t => 10 ** (a + t * (b - a)), ticks: list.filter((_, i) => i % every === 0), step: 0, lo, hi };
  }
  if (!(hi > lo)) { const pad = Math.abs(lo) * 0.1 || 1; lo -= pad; hi += pad; }
  const step = niceStep(hi - lo, ticks), list = [];
  for (let v = Math.ceil(lo / step - 1e-9) * step; v <= hi + step * 1e-6; v += step) list.push(Math.abs(v) < step * 1e-6 ? 0 : v);
  return { at: v => (v - lo) / (hi - lo), value: t => lo + t * (hi - lo), ticks: list, step, lo, hi };
}

function legend(host, series) {
  const seen = new Map(series.map(s => [s.name, s]));
  if (seen.size < 2) return;
  host.append(html('ul', 'chart-legend', ...[...seen.values()].map(s => {
    const i = html('i', s.style ?? 'bar');
    i.style.setProperty('--c', `var(--s${s.slot})`);
    return html('li', '', i, s.name);
  })));
}

function lines(host, d, width) {
  legend(host, d.series);
  const height = Math.round(Math.max(250, Math.min(390, width * 0.46)));
  const all = d.series.flatMap(s => s.x.map((x, i) => [x, s.y[i]])).filter(p => p[1] !== null && (!d.logY || p[1] > 0) && (!d.logX || p[0] > 0));
  let [x0, x1] = extent(all.map(p => p[0])), [y0, y1] = extent([...all.map(p => p[1]), ...d.marks.filter(m => !m.vertical).map(m => m.value)]);
  for (const m of d.marks) if (m.vertical) { x0 = Math.min(x0, m.value); x1 = Math.max(x1, m.value); }
  if (d.logY) { y0 *= 0.85; y1 *= 1.18; }
  else {
    const filled = d.series.some(s => s.style === 'area');
    const near = y0 > 0 && y0 < 0.45 * y1;         // include zero when the data come close to it, or when an area rests on it
    if ((filled && y0 > 0 && y0 < 0.75 * y1) || near) y0 = 0;
    const step = niceStep((y1 - y0) || 1, 5);
    y0 = Math.floor(y0 / step + 1e-9) * step;
    y1 = Math.ceil(y1 / step - 1e-9) * step;
  }
  const top = 26 + (d.marks.some(m => m.vertical) ? 14 : 0), bottom = 46;
  const y = scale(y0, y1, d.logY, height / 62);
  const left = Math.max(38, ...y.ticks.map(t => measure(format(t, y.step)) + 14)), right = 16;
  const w = width - left - right, h = height - top - bottom;
  const x = scale(x0, x1, d.logX, w / 90);
  const px = v => left + x.at(v) * w, py = v => top + (d.invertY ? y.at(v) : 1 - y.at(v)) * h;

  const id = `clip${++clipId}`;
  const root = svg('svg', { width, height, viewBox: `0 0 ${width} ${height}`, 'aria-hidden': 'true' },
    svg('clipPath', { id }, svg('rect', { x: left - 5, y: top - 5, width: w + 10, height: h + 10 })));
  for (const t of y.ticks) root.append(svg('line', { x1: left, x2: left + w, y1: py(t), y2: py(t), class: t === 0 ? 'axis' : 'grid' }), text(left - 8, py(t) + 4, format(t, y.step), 'tick', 'end'));
  for (const t of x.ticks) root.append(svg('line', { x1: px(t), x2: px(t), y1: top + h, y2: top + h + 5, class: 'axis' }), text(px(t), top + h + 20, format(t, x.step), 'tick', 'middle'));
  root.append(svg('line', { x1: left, x2: left + w, y1: top + h, y2: top + h, class: 'axis' }));
  root.append(text(0, 13, d.yLabel, 'label'), text(left + w, height - 6, d.xLabel, 'label', 'end'));

  const plot = svg('g', { 'clip-path': `url(#${id})` });
  const dense = d.series.length > 12;
  for (const s of d.series) {
    const points = s.x.map((v, i) => (s.y[i] === null || (d.logY && s.y[i] <= 0) || (d.logX && v <= 0) ? null : [px(v), py(s.y[i])]));
    const c = `var(--s${s.slot})`;
    if (s.style !== 'points') {
      let path = '', pen = false;
      points.forEach((p, i) => {
        if (!p) { pen = false; return; }
        path += pen ? (s.style === 'step' ? `H${p[0].toFixed(1)}V${p[1].toFixed(1)}` : `L${p[0].toFixed(1)} ${p[1].toFixed(1)}`) : `M${p[0].toFixed(1)} ${p[1].toFixed(1)}`;
        pen = true;
      });
      if (s.style === 'area') {
        const base = py(d.logY ? y.lo : Math.min(Math.max(0, y.lo), y.hi)), ok = points.filter(Boolean);
        if (ok.length) plot.append(svg('path', { d: `${path}L${ok.at(-1)[0].toFixed(1)} ${base}L${ok[0][0].toFixed(1)} ${base}Z`, fill: c, 'fill-opacity': 0.14 }));
      }
      plot.append(svg('path', { d: path, class: `series ${s.style} ${dense ? 'dense' : ''}`, stroke: c }));
    }
    if (s.style === 'points' || s.style === 'linepoints') for (const p of points) if (p) plot.append(svg('circle', { cx: p[0], cy: p[1], r: s.style === 'points' ? 5 : 4, fill: c, class: 'point' }));
  }
  root.append(plot);

  const placed = [];
  for (const m of d.marks) {
    if (m.vertical) {
      const at = px(m.value), end = at + measure(m.label) / 2 > left + w, half = measure(m.label) / 2;
      let row = 0;
      while (placed.some(p => p.row === row && Math.abs(p.at - at) < p.half + half + 6)) row++;
      placed.push({ row, at, half });
      root.append(svg('line', { x1: at, x2: at, y1: top - 4, y2: top + h, class: 'mark' }));
      if (row < 2) root.append(text(end ? left + w : at, top - 9 - row * 12, m.label, 'mark-label', end ? 'end' : 'middle'));
    } else root.append(svg('line', { x1: left, x2: left + w, y1: py(m.value), y2: py(m.value), class: 'mark' }), text(left + w, py(m.value) - 6, m.label, 'mark-label', 'end'));
  }

  const cross = svg('line', { y1: top, y2: top + h, class: 'cross', visibility: 'hidden' }), dots = svg('g');
  root.append(cross, dots);
  const stage = html('div', 'chart-stage', root);
  host.append(stage);
  if (dense) return;
  const tip = tooltip(stage);
  stage.addEventListener('pointermove', e => {
    const box = stage.getBoundingClientRect(), mx = e.clientX - box.left, my = e.clientY - box.top;
    if (mx < left - 8 || mx > left + w + 8) { leave(); return; }
    const rows = [];
    dots.replaceChildren();
    let anchor = null;
    for (const s of d.series) {
      let best = -1, gap = Infinity;
      s.x.forEach((v, i) => { if (s.y[i] === null) return; const g = Math.abs(px(v) - mx); if (g < gap) { gap = g; best = i; } });
      if (best < 0 || gap > Math.max(24, (w / s.x.length) * 1.5)) continue;
      anchor = anchor === null || gap < anchor.gap ? { gap, v: s.x[best] } : anchor;
      rows.push({ name: s.name, value: format(s.y[best]), slot: s.slot });
      dots.append(svg('circle', { cx: px(s.x[best]), cy: py(s.y[best]), r: 4.5, fill: `var(--s${s.slot})`, class: 'point' }));
    }
    if (!anchor) { leave(); return; }
    cross.setAttribute('x1', px(anchor.v));
    cross.setAttribute('x2', px(anchor.v));
    cross.setAttribute('visibility', 'visible');
    tip.show(px(anchor.v), my, `${d.xLabel}: ${format(anchor.v)}`, rows);
  });
  const leave = () => { cross.setAttribute('visibility', 'hidden'); dots.replaceChildren(); tip.hide(); };
  stage.addEventListener('pointerleave', leave);
}

function bars(host, d, width) {
  legend(host, d.series);
  const n = d.categories.length, groups = d.stacked ? 1 : d.series.length;
  const totals = d.stacked ? d.categories.map((_, i) => d.series.reduce((s, x) => s + Math.max(0, x.values[i]), 0)) : d.series.flatMap(s => s.values);
  let lo = Math.min(0, ...totals), hi = Math.max(0, ...totals, ...d.marks.map(m => m.value));
  if (hi === lo) hi = 1;
  const flat = d.horizontal;
  const longest = Math.max(...d.categories.map(measure));
  const row = Math.max(26, groups * 18 + 10), height = flat ? n * row + 62 : Math.round(Math.max(250, Math.min(360, width * 0.44)));
  const step = niceStep(hi - lo, flat ? width / 130 : 5);
  lo = Math.floor(lo / step + 1e-9) * step;
  hi = Math.ceil(hi / step - 1e-9) * step;
  const v = scale(lo, hi, false, flat ? width / 130 : height / 62);
  const left = flat ? Math.min(width * 0.42, longest + 14) : Math.max(38, ...v.ticks.map(t => measure(format(t, v.step)) + 14));
  const right = flat ? 44 : 12, top = flat ? 8 : 28;
  const slotW = (width - left - right) / n, slant = !flat && longest > slotW - 4;
  const bottom = flat ? 44 : slant ? Math.min(96, longest * 0.62 + 22) : 30;
  const w = width - left - right, h = height - top - bottom;
  const along = flat ? h / n : w / n, thick = Math.min(flat ? 20 : 46, (along * 0.72) / groups);
  const root = svg('svg', { width, height, viewBox: `0 0 ${width} ${height}`, 'aria-hidden': 'true' });
  const pos = value => (flat ? left + v.at(value) * w : top + (1 - v.at(value)) * h);

  for (const t of v.ticks) {
    const p = pos(t), cls = t === 0 ? 'axis' : 'grid';
    root.append(flat ? svg('line', { x1: p, x2: p, y1: top, y2: top + h, class: cls }) : svg('line', { x1: left, x2: left + w, y1: p, y2: p, class: cls }));
    root.append(flat ? text(p, top + h + 18, format(t, v.step), 'tick', 'middle') : text(left - 8, p + 4, format(t, v.step), 'tick', 'end'));
  }
  root.append(flat ? text(left + w, height - 6, d.valueLabel, 'label', 'end') : text(0, 13, d.valueLabel, 'label'));

  const single = groups === 1 && !d.stacked && n <= 14;
  d.categories.forEach((name, i) => {
    const center = (flat ? top : left) + along * (i + 0.5);
    let base = 0;
    d.series.forEach((s, k) => {
      const value = s.values[i], from = d.stacked ? base : 0, to = from + value;
      base = d.stacked ? to : 0;
      const a = pos(from), b = pos(to), across = center - (groups * thick) / 2 + (d.stacked ? 0 : k * thick) + 1;
      const last = !d.stacked || !d.series.slice(k + 1).some(x => x.values[i] > 0);
      const length = Math.max(0, Math.abs(b - a) - (d.stacked && !last ? 2 : 0));
      if (length > 0.2) root.append(svg('path', { d: roundedBar(flat, a, b > a ? a + length : a - length, across, thick - 2, last ? 3 : 0), fill: `var(--s${s.slot})` }));
      if (single) root.append(flat ? text(Math.max(a, b) + 6, center + 4, format(value), 'value') : text(center, Math.min(a, b) - 6, format(value), 'value', 'middle'));
    });
    if (flat) root.append(text(left - 8, center + 4, clip(name, left - 10), 'tick strong', 'end'));
    else if (slant) { const t = text(center + 4, top + h + 14, clip(name, 130), 'tick strong', 'end'); t.setAttribute('transform', `rotate(-38 ${center + 4} ${top + h + 14})`); root.append(t); }
    else root.append(text(center, top + h + 19, name, 'tick strong', 'middle'));
  });
  for (const m of d.marks) {
    const p = pos(m.value);
    root.append(flat ? svg('line', { x1: p, x2: p, y1: top, y2: top + h, class: 'mark' }) : svg('line', { x1: left, x2: left + w, y1: p, y2: p, class: 'mark' }));
    root.append(flat ? text(p + 5, top + 10, m.label, 'mark-label') : text(left + w, p - 6, m.label, 'mark-label', 'end'));
  }

  const stage = html('div', 'chart-stage', root);
  host.append(stage);
  const tip = tooltip(stage);
  stage.addEventListener('pointermove', e => {
    const box = stage.getBoundingClientRect(), x = e.clientX - box.left, y = e.clientY - box.top;
    const i = Math.floor(((flat ? y : x) - (flat ? top : left)) / along);
    if (i < 0 || i >= n) { tip.hide(); return; }
    tip.show(x, y, d.categories[i], d.series.map(s => ({ name: s.name, value: format(s.values[i]), slot: s.slot })));
  });
  stage.addEventListener('pointerleave', () => tip.hide());
}

const extent = v => [Math.min(...v), Math.max(...v)];
const clip = (s, w) => (measure(s) <= w ? s : `${s.slice(0, Math.max(3, Math.floor(w / 6.7) - 1))}…`);

/** Bar from a to b along the value axis, with its far end rounded. */
function roundedBar(flat, a, b, across, thick, r) {
  r = Math.min(r, Math.abs(b - a), thick / 2);
  const s = Math.sign(b - a) || 1, c = across, e = across + thick;
  return flat
    ? `M${a} ${c}H${b - s * r}Q${b} ${c} ${b} ${c + r}V${e - r}Q${b} ${e} ${b - s * r} ${e}H${a}Z`
    : `M${c} ${a}V${b - s * r}Q${c} ${b} ${c + r} ${b}H${e - r}Q${e} ${b} ${e} ${b - s * r}V${a}Z`;
}
