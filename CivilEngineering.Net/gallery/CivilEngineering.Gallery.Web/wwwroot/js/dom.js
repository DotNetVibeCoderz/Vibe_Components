// Shared helpers for the SVG views.
const NS = 'http://www.w3.org/2000/svg';

export function svg(tag, attributes = {}, ...children) {
  const el = document.createElementNS(NS, tag);
  for (const [k, v] of Object.entries(attributes)) if (v !== undefined && v !== null) el.setAttribute(k, v);
  el.append(...children);
  return el;
}

export function html(tag, className, ...children) {
  const el = document.createElement(tag);
  if (className) el.className = className;
  el.append(...children);
  return el;
}

/** Calls draw(width) now and whenever the element changes width. */
export function onResize(el, draw) {
  let width = 0;
  const observer = new ResizeObserver(() => { if (Math.abs(el.clientWidth - width) > 1 && el.clientWidth > 0) draw(width = el.clientWidth); });
  observer.observe(el);
  return { redraw: () => { if (el.clientWidth > 0) draw(width = el.clientWidth); }, stop: () => observer.disconnect() };
}

export const niceStep = (span, ticks) => {
  const raw = span / Math.max(1, ticks), p = 10 ** Math.floor(Math.log10(raw)), f = raw / p;
  return (f < 1.5 ? 1 : f < 3 ? 2 : f < 7 ? 5 : 10) * p;
};

export function format(v, step) {
  if (v === 0 || Math.abs(v) < 1e-12) return '0';
  const a = Math.abs(v);
  if (a >= 1e7 || a < 1e-4) { const [m, e] = v.toExponential(1).split('e'); return `${m.replace('.0', '').replace('-', '−')}×10${sup(+e)}`; }
  const decimals = step ? Math.max(0, Math.min(6, Math.ceil(-Math.log10(step) - 1e-9))) : a >= 100 ? 1 : a >= 1 ? 2 : 4;
  return v.toLocaleString('en-US', { minimumFractionDigits: step ? decimals : 0, maximumFractionDigits: decimals }).replace('-', '−');
}
const sup = n => String(n).replace('-', '⁻').replace(/\d/g, d => '⁰¹²³⁴⁵⁶⁷⁸⁹'[d]);

/** Tooltip that follows the pointer inside a positioned host. */
export function tooltip(host) {
  const box = html('div', 'tooltip');
  box.hidden = true;
  host.append(box);
  return {
    show(x, y, title, rows) {
      box.replaceChildren(html('strong', '', title), ...rows.map(r => {
        const line = html('div', '');
        if (r.slot !== undefined || r.color) { const i = html('i', ''); i.style.background = r.color ?? `var(--s${r.slot})`; line.append(i); }
        line.append(html('span', '', r.name), html('b', '', r.value));
        return line;
      }));
      box.hidden = false;
      const w = box.offsetWidth, h = box.offsetHeight;
      box.style.left = `${Math.max(4, x + 14 + w > host.clientWidth ? x - w - 14 : x + 14)}px`;
      box.style.top = `${Math.max(0, Math.min(y - h / 2, host.clientHeight - h))}px`;
    },
    hide() { box.hidden = true; }
  };
}
