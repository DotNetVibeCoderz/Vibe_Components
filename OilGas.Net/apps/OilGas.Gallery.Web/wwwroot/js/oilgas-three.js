// OilGas.Net Three.js scene viewer — renders the Scene3D JSON produced by OilGas.Visualization.
// Made by Gravicode Studios, led by Kang Fadhil.
import * as THREE from '../lib/three/three.module.min.js';
import { OrbitControls } from '../lib/three/OrbitControls.js';

const maps = {
  viridis: ['#440154', '#482878', '#3E4A89', '#31688E', '#26828E', '#1F9E89', '#35B779', '#6DCD59', '#B4DE2C', '#FDE725'],
  inferno: ['#000004', '#1B0C41', '#4A0C6B', '#781C6D', '#A52C60', '#CF4446', '#ED6925', '#FB9B06', '#F7D13D', '#FCFFA4'],
  turbo: ['#30123B', '#4662D7', '#36AAF9', '#1AE4B6', '#72FE5E', '#C7EF34', '#FABA39', '#F66B19', '#CA2A04', '#7A0403'],
  seismic: ['#7F0000', '#E31A1C', '#FFFFFF', '#2166AC', '#08306B'],
  saturation: ['#7E5109', '#D4AC0D', '#A9CCE3', '#2E86C1', '#1B4F72'],
  terrain: ['#08306B', '#2171B5', '#6BAED6', '#C7E9C0', '#74C476', '#D9B365', '#8C6D31', '#FFFFFF'],
  gray: ['#000000', '#FFFFFF']
};

function cmap(name, t) {
  const stops = (maps[name] || maps.viridis).map(h => new THREE.Color(h));
  if (!Number.isFinite(t)) return new THREE.Color('#888');
  t = Math.min(1, Math.max(0, t)) * (stops.length - 1);
  const i = Math.min(Math.floor(t), stops.length - 2);
  return stops[i].clone().lerp(stops[i + 1], t - i);
}

function range(arr) {
  let lo = Infinity, hi = -Infinity;
  for (const v of arr) if (v != null && Number.isFinite(v)) { if (v < lo) lo = v; if (v > hi) hi = v; }
  if (!(hi > lo)) hi = lo + 1;
  return [lo, hi];
}

const viewers = new Map();

export function render(elementId, json) {
  dispose(elementId);
  const host = document.getElementById(elementId);
  if (!host) return;
  const scene3d = typeof json === 'string' ? JSON.parse(json) : json;
  const ve = scene3d.verticalExaggeration || 1;

  const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: false });
  renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2));
  renderer.setSize(host.clientWidth, host.clientHeight);
  renderer.setClearColor(scene3d.background || '#0B1418');
  host.innerHTML = '';
  host.appendChild(renderer.domElement);

  const scene = new THREE.Scene();
  const root = new THREE.Group();
  root.scale.set(1, ve, 1);
  scene.add(root);
  scene.add(new THREE.HemisphereLight('#dfe8ea', '#2a2116', 1.1));
  const sun = new THREE.DirectionalLight('#ffffff', 1.4);
  sun.position.set(1, 2, 1.5);
  scene.add(sun);

  for (const o of scene3d.objects) {
    const obj = build(o);
    if (obj) { obj.name = o.name; obj.userData.tooltip = o.tooltip || o.name; root.add(obj); }
  }

  const [x0, y0, z0, x1, y1, z1] = scene3d.bounds || [0, 0, 0, 1, 1, 1];
  const center = new THREE.Vector3((x0 + x1) / 2, (y0 + y1) / 2 * ve, (z0 + z1) / 2);
  const size = Math.max(x1 - x0, (y1 - y0) * ve, z1 - z0, 1);
  const camera = new THREE.PerspectiveCamera(45, host.clientWidth / host.clientHeight, size / 1000, size * 20);
  camera.position.copy(center).add(new THREE.Vector3(size * 0.9, size * 0.6, size * 1.1));
  const controls = new OrbitControls(camera, renderer.domElement);
  controls.target.copy(center);
  controls.enableDamping = true;
  controls.update();

  // hover tooltip
  const tip = document.createElement('div');
  tip.className = 'og3d-tip';
  host.appendChild(tip);
  const ray = new THREE.Raycaster();
  const mouse = new THREE.Vector2();
  renderer.domElement.addEventListener('pointermove', e => {
    const r = renderer.domElement.getBoundingClientRect();
    mouse.set(((e.clientX - r.left) / r.width) * 2 - 1, -((e.clientY - r.top) / r.height) * 2 + 1);
    ray.setFromCamera(mouse, camera);
    const hit = ray.intersectObjects(root.children, true)[0];
    let target = hit?.object;
    while (target && !target.userData.tooltip && target.parent) target = target.parent;
    if (target?.userData.tooltip) {
      tip.textContent = target.userData.tooltip;
      tip.style.left = (e.clientX - r.left + 12) + 'px';
      tip.style.top = (e.clientY - r.top + 12) + 'px';
      tip.style.opacity = 1;
    } else tip.style.opacity = 0;
  });

  const ro = new ResizeObserver(() => {
    renderer.setSize(host.clientWidth, host.clientHeight);
    camera.aspect = host.clientWidth / host.clientHeight;
    camera.updateProjectionMatrix();
  });
  ro.observe(host);

  const reduce = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
  controls.autoRotate = !reduce;
  controls.autoRotateSpeed = 0.6;
  renderer.domElement.addEventListener('pointerdown', () => controls.autoRotate = false);

  let raf = 0;
  const loop = () => { raf = requestAnimationFrame(loop); controls.update(); renderer.render(scene, camera); };
  loop();
  viewers.set(elementId, { renderer, ro, stop: () => cancelAnimationFrame(raf), controls });
}

export function dispose(elementId) {
  const v = viewers.get(elementId);
  if (!v) return;
  v.stop(); v.ro.disconnect(); v.controls.dispose(); v.renderer.dispose();
  v.renderer.domElement.remove();
  viewers.delete(elementId);
}

function material(o, vertexColors = false) {
  return new THREE.MeshStandardMaterial({
    color: vertexColors ? '#ffffff' : o.color, vertexColors, roughness: 0.55, metalness: 0.15,
    transparent: o.opacity < 1, opacity: o.opacity, side: THREE.DoubleSide
  });
}

function build(o) {
  switch (o.type) {
    case 'tube': {
      const pts = [];
      for (let i = 0; i < o.path.length; i += 3) pts.push(new THREE.Vector3(o.path[i], o.path[i + 1], o.path[i + 2]));
      if (pts.length < 2) return null;
      const curve = new THREE.CatmullRomCurve3(pts, false, 'centripetal');
      const segs = Math.min(600, pts.length * 4);
      const geo = new THREE.TubeGeometry(curve, segs, o.radius, 10, false);
      if (o.values) {
        const [lo, hi] = range(o.values);
        const cols = [];
        const ring = 11;
        for (let s = 0; s <= segs; s++) {
          const idx = Math.min(o.values.length - 1, Math.round(s / segs * (o.values.length - 1)));
          const c = cmap(o.colorMap, (o.values[idx] - lo) / (hi - lo));
          for (let k = 0; k < ring; k++) cols.push(c.r, c.g, c.b);
        }
        geo.setAttribute('color', new THREE.Float32BufferAttribute(cols, 3));
        return new THREE.Mesh(geo, material(o, true));
      }
      return new THREE.Mesh(geo, material(o));
    }
    case 'surface': {
      const geo = new THREE.BufferGeometry();
      const pos = [], cols = [], idx = [];
      const vals = o.values || o.heights;
      const [lo, hi] = range(vals);
      for (let j = 0; j < o.ny; j++)
        for (let i = 0; i < o.nx; i++) {
          const k = j * o.nx + i;
          pos.push(o.x0 + i * o.dx, o.heights[k] ?? 0, o.z0 + j * o.dz);
          const c = cmap(o.colorMap, ((vals[k] ?? lo) - lo) / (hi - lo));
          cols.push(c.r, c.g, c.b);
        }
      for (let j = 0; j < o.ny - 1; j++)
        for (let i = 0; i < o.nx - 1; i++) {
          const a = j * o.nx + i, b = a + 1, c = a + o.nx, d = c + 1;
          idx.push(a, c, b, b, c, d);
        }
      geo.setAttribute('position', new THREE.Float32BufferAttribute(pos, 3));
      geo.setAttribute('color', new THREE.Float32BufferAttribute(cols, 3));
      geo.setIndex(idx);
      geo.computeVertexNormals();
      const m = material(o, true);
      m.wireframe = !!o.wireframe;
      return new THREE.Mesh(geo, m);
    }
    case 'grid': {
      const [ox, oy, oz] = o.origin, [cx, cy, cz] = o.cell;
      const [lo, hi] = o.min != null && o.max != null ? [o.min, o.max] : range(o.property);
      const count = o.nx * o.ny * o.nz;
      const box = new THREE.BoxGeometry(cx * 0.96, cy * 0.96, cz * 0.96);
      const mesh = new THREE.InstancedMesh(box, material(o, false), count);
      mesh.material.color.set('#ffffff');
      const m4 = new THREE.Matrix4();
      let n = 0;
      for (let k = 0; k < o.nz; k++)
        for (let j = 0; j < o.ny; j++)
          for (let i = 0; i < o.nx; i++) {
            const c = (k * o.ny + j) * o.nx + i;
            if (o.active && !o.active[c]) continue;
            const v = o.property[c];
            if (v == null) continue;
            m4.makeTranslation(ox + (i + 0.5) * cx, oy - (k + 0.5) * cy, oz + (j + 0.5) * cz);
            mesh.setMatrixAt(n, m4);
            mesh.setColorAt(n, cmap(o.colorMap, (v - lo) / (hi - lo)));
            n++;
          }
      mesh.count = n;
      return mesh;
    }
    case 'marker': {
      const [px, py, pz] = o.position, [sx, sy, sz] = o.size;
      const geo = o.shape === 'cylinder' ? new THREE.CylinderGeometry(sx / 2, sx / 2, sy, 24) : new THREE.BoxGeometry(sx, sy, sz);
      const mesh = new THREE.Mesh(geo, material(o));
      mesh.position.set(px, py, pz);
      return mesh;
    }
    case 'points': {
      const geo = new THREE.BufferGeometry();
      geo.setAttribute('position', new THREE.Float32BufferAttribute(o.points, 3));
      const mat = new THREE.PointsMaterial({ size: o.size, sizeAttenuation: false, color: o.color });
      if (o.values) {
        const [lo, hi] = range(o.values);
        const cols = [];
        for (const v of o.values) { const c = cmap(o.colorMap, (v - lo) / (hi - lo)); cols.push(c.r, c.g, c.b); }
        geo.setAttribute('color', new THREE.Float32BufferAttribute(cols, 3));
        mat.vertexColors = true; mat.color.set('#ffffff');
      }
      return new THREE.Points(geo, mat);
    }
  }
  return null;
}
