// GeoJSON as an SVG map: projected metres or longitude/latitude, with grid, scale bar, labels and tooltips.
import { svg, html, onResize, niceStep, format, tooltip } from './dom.js';

export function create(host, data) {
  const size = onResize(host, width => draw(host, data, width));
  return {
    update(next) { data = next; size.redraw(); },
    dispose() { size.stop(); }
  };
}

function rings(g) {
  switch (g?.type) {
    case 'Point': return [[g.coordinates]];
    case 'MultiPoint': return g.coordinates.map(c => [c]);
    case 'LineString': return [g.coordinates];
    case 'MultiLineString': case 'Polygon': return g.coordinates;
    case 'MultiPolygon': return g.coordinates.flat();
    case 'GeometryCollection': return g.geometries.flatMap(rings);
    default: return [];
  }
}

function draw(host, d, width) {
  host.replaceChildren();
  const features = JSON.parse(d.geoJson).features;
  let [x0, y0, x1, y1] = d.bounds ?? [Infinity, Infinity, -Infinity, -Infinity];
  if (!d.bounds) {
    for (const f of features) for (const r of rings(f.geometry)) for (const [x, y] of r) { x0 = Math.min(x0, x); y0 = Math.min(y0, y); x1 = Math.max(x1, x); y1 = Math.max(y1, y); }
    const pad = Math.max(x1 - x0, y1 - y0) * 0.06 || 1;
    x0 -= pad; x1 += pad; y0 -= pad; y1 += pad;
  }
  const stretch = d.geographic ? 1 / Math.cos(((y0 + y1) / 2) * Math.PI / 180) : 1;
  const gutter = d.bounds ? 0 : 26, w = width - gutter;
  const height = Math.min(640, (w * (y1 - y0) * stretch) / (x1 - x0)), k = Math.min(w / (x1 - x0), height / ((y1 - y0) * stretch));
  const mapW = (x1 - x0) * k, ox = gutter + (w - mapW) / 2;
  const px = x => ox + (x - x0) * k, py = y => (y1 - y) * k * stretch;
  const root = svg('svg', { width, height: height + gutter, viewBox: `0 0 ${width} ${height + gutter}`, 'aria-hidden': 'true' });

  if (d.background) root.append(svg('image', { href: d.background, x: ox, y: 0, width: mapW, height: height, preserveAspectRatio: 'none' }));
  else {
    const step = niceStep(x1 - x0, 7);
    for (let v = Math.ceil(x0 / step) * step; v <= x1; v += step) root.append(svg('line', { x1: px(v), x2: px(v), y1: 0, y2: height, class: 'grid' }), svg('text', { x: px(v), y: height + 16, class: 'tick', 'text-anchor': 'middle' }, label(v, step, d.geographic, 'E', 'W')));
    for (let v = Math.ceil(y0 / step) * step; v <= y1; v += step) {
      const t = svg('text', { x: ox - 8, y: py(v), class: 'tick', 'text-anchor': 'middle', transform: `rotate(-90 ${ox - 8} ${py(v)})` }, label(v, step, d.geographic, 'N', 'S'));
      root.append(svg('line', { x1: ox, x2: ox + mapW, y1: py(v), y2: py(v), class: 'grid' }), t);
    }
  }

  const stage = html('div', 'chart-stage', root);
  const tip = tooltip(stage);
  const order = f => ({ Polygon: 0, MultiPolygon: 0, LineString: 1, MultiLineString: 1 }[f.geometry?.type] ?? 2);
  const names = [];
  for (const f of [...features].sort((a, b) => order(a) - order(b))) {
    const color = f.properties?.[d.color] ?? 'var(--s0)', kind = order(f);
    let el;
    if (kind === 2) {
      const [x, y] = rings(f.geometry)[0]?.[0] ?? [];
      if (x === undefined) continue;
      el = svg('circle', { cx: px(x), cy: py(y), r: 6, fill: color, class: 'point' });
      const name = f.properties?.[d.label];
      if (name) names.push([px(x), py(y), name, color === '#D9327C']);
    } else {
      const path = rings(f.geometry).map(r => 'M' + r.map(([x, y]) => `${px(x).toFixed(1)} ${py(y).toFixed(1)}`).join('L')).join('') + (kind === 0 ? 'Z' : '');
      el = svg('path', { d: path, stroke: color, class: kind === 0 ? 'area' : 'route', fill: kind === 0 ? color : 'none', 'stroke-width': f.properties?.width ?? (kind === 0 ? 2.5 : f.properties?.order ? 0.8 + 0.8 * f.properties.order : 1.4) });
    }
    const facts = Object.entries(f.properties ?? {}).filter(([key, v]) => ![d.color, d.label, 'width'].includes(key) && v !== null && typeof v !== 'object');
    if (facts.length) {
      el.classList.add('hit');
      el.addEventListener('pointermove', e => {
        const b = stage.getBoundingClientRect();
        tip.show(e.clientX - b.left, e.clientY - b.top, f.properties?.[d.label] ?? '', facts.map(([name, v]) => ({ name, value: typeof v === 'number' ? format(v) : String(v) })));
      });
      el.addEventListener('pointerleave', () => tip.hide());
    }
    root.append(el);
  }
  for (const [x, y, name, strong] of names) root.append(svg('text', { x: x > width - 90 ? x - 10 : x + 10, y: y + 4, class: `place ${strong ? 'strong' : ''}`, 'text-anchor': x > width - 90 ? 'end' : 'start' }, name));

  if (!d.geographic) {
    const length = niceStep((x1 - x0) / 5, 1), sx = ox + 14, sy = height - 14;
    root.append(svg('path', { d: `M${sx} ${sy - 6}V${sy}H${sx + length * k}V${sy - 6}`, class: 'scale-bar' }),
      svg('text', { x: sx + (length * k) / 2, y: sy - 8, class: 'place strong', 'text-anchor': 'middle' }, length >= 1000 ? `${format(length / 1000)} km` : `${format(length)} m`));
  }
  host.append(stage);
}

const label = (v, step, geographic, plus, minus) => (geographic ? `${format(Math.abs(v), step)}°${v === 0 ? '' : v > 0 ? plus : minus}` : format(v, step));
