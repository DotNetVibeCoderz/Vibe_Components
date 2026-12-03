// glTF viewer: orbit, fit, edges, and element properties from node extras.
import * as T from '../vendor/three/three.bundle.min.js';

const HIGHLIGHT = new T.Color('#ff4f9a');

export function create(host, options) {
  const canvas = host.querySelector('canvas'), state = host.querySelector('.viewer-state'), info = host.querySelector('.viewer-info');
  const fitButton = host.querySelector('[data-act=fit]'), edgeButton = host.querySelector('[data-act=edges]');
  let renderer;
  try { renderer = new T.WebGLRenderer({ canvas, antialias: true, alpha: true }); }
  catch { state.textContent = state.dataset.failed; state.classList.add('failed'); return { update() {}, dispose() {} }; }

  renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
  renderer.toneMapping = T.NeutralToneMapping;
  renderer.shadowMap.enabled = true;
  renderer.shadowMap.type = T.PCFSoftShadowMap;
  const scene = new T.Scene(), camera = new T.PerspectiveCamera(32, 1, 0.1, 1000);
  scene.add(new T.HemisphereLight('#ffffff', '#a9adc8', 2.7));
  const sun = new T.DirectionalLight('#fff6e8', 2.4);
  sun.castShadow = true;
  sun.shadow.mapSize.set(2048, 2048);
  scene.add(sun, sun.target);
  const floor = new T.Mesh(new T.PlaneGeometry(1, 1), new T.ShadowMaterial({ opacity: 0.16 }));
  floor.rotation.x = -Math.PI / 2;
  floor.receiveShadow = true;
  scene.add(floor);

  const controls = new T.OrbitControls(camera, canvas);
  controls.enableDamping = true;
  controls.dampingFactor = 0.12;
  controls.maxPolarAngle = Math.PI * 0.94;
  controls.enableZoom = false;                       // until the view is used, so that the page keeps scrolling
  const use = on => { controls.enableZoom = on; host.classList.toggle('in-use', on); };
  canvas.addEventListener('pointerdown', () => use(true));
  canvas.addEventListener('focus', () => use(true));
  host.addEventListener('pointerleave', () => use(false));

  // Draw only when something changed.
  let pending = 0, disposed = false;
  const request = () => { if (!pending && !disposed) pending = requestAnimationFrame(render); };
  function render() { pending = 0; const moving = controls.update(); renderer.render(scene, camera); if (moving) request(); }
  controls.addEventListener('change', request);

  const resize = new ResizeObserver(() => {
    const w = host.clientWidth, h = host.clientHeight;
    if (!w || !h) return;
    renderer.setSize(w, h, false);
    camera.aspect = w / h;
    camera.updateProjectionMatrix();
    request();
  });
  resize.observe(host);

  let model = null, edges = null, sphere = new T.Sphere(), version = 0, selected = null;

  function fit() {
    const az = options.azimuth * Math.PI / 180, el = options.elevation * Math.PI / 180;
    const fov = camera.fov * Math.PI / 180, narrow = Math.min(1, camera.aspect);
    const distance = sphere.radius / Math.sin(fov / 2) / narrow / options.zoom;
    const direction = new T.Vector3(Math.sin(az) * Math.cos(el), Math.sin(el), -Math.cos(az) * Math.cos(el));
    camera.near = sphere.radius / 200;
    camera.far = sphere.radius * 30;
    camera.position.copy(sphere.center).addScaledVector(direction, distance);
    camera.updateProjectionMatrix();
    controls.target.copy(sphere.center);
    controls.minDistance = sphere.radius * 0.05;
    controls.maxDistance = sphere.radius * 12;
    controls.update();
    request();
  }

  async function load(keepView) {
    const mine = ++version;
    state.textContent = state.dataset.loading;
    state.hidden = false;
    try {
      const gltf = await new T.GLTFLoader().loadAsync(options.url);
      if (mine !== version || disposed) { release(gltf.scene); return; }
      select(null);
      if (model) { scene.remove(model); release(model); }
      if (edges) { scene.remove(edges); release(edges); edges = null; }
      model = gltf.scene;
      const box = new T.Box3().setFromObject(model);
      box.getBoundingSphere(sphere);
      model.traverse(o => {
        if (!o.isMesh) return;
        o.castShadow = !o.material.transparent;
        o.receiveShadow = true;
        if (o.material.transparent) { o.material.depthWrite = false; o.renderOrder = 1; }
      });
      scene.add(model);
      const r = sphere.radius;
      floor.scale.setScalar(r * 8);
      floor.position.set(sphere.center.x, box.min.y - r * 0.002, sphere.center.z);
      // Light from the viewer's left, so that the faces in view are lit and shadows fall away from the camera.
      const a = (options.azimuth + 38) * Math.PI / 180;
      sun.position.copy(sphere.center).add(new T.Vector3(Math.sin(a) * r * 1.5, r * 1.9, -Math.cos(a) * r * 1.5));
      sun.target.position.copy(sphere.center);
      Object.assign(sun.shadow.camera, { left: -r * 1.3, right: r * 1.3, top: r * 1.3, bottom: -r * 1.3, near: r * 0.1, far: r * 5 });
      sun.shadow.camera.updateProjectionMatrix();
      sun.shadow.normalBias = r * 0.002;
      sun.shadow.bias = -0.0004;
      if (!keepView) fit();
      if (edgeButton.getAttribute('aria-pressed') === 'true') showEdges(true);
      state.hidden = true;
      host.dataset.ready = 'true';
      request();
    } catch (e) {
      if (mine !== version || disposed) return;
      console.error(e);
      state.textContent = state.dataset.failed;
      state.classList.add('failed');
    }
  }

  function showEdges(on) {
    edgeButton.setAttribute('aria-pressed', on);
    if (edges) { scene.remove(edges); release(edges); edges = null; }
    if (on && model) {
      const material = new T.LineBasicMaterial({ color: '#17183b', transparent: true, opacity: 0.55 });
      edges = new T.Scene();
      model.updateMatrixWorld(true);
      model.traverse(o => {
        if (!o.isMesh || o.geometry.index?.count > 60000) return;
        const line = new T.LineSegments(new T.EdgesGeometry(o.geometry, 28), material);
        line.applyMatrix4(o.matrixWorld);
        edges.add(line);
      });
      scene.add(edges);
    }
    request();
  }

  // Click, not drag: select the element under the pointer.
  let down = null;
  canvas.addEventListener('pointerdown', e => { down = [e.clientX, e.clientY]; });
  canvas.addEventListener('pointerup', e => {
    if (!down || Math.hypot(e.clientX - down[0], e.clientY - down[1]) > 5 || !model) return;
    const b = canvas.getBoundingClientRect(), ray = new T.Raycaster();
    ray.setFromCamera(new T.Vector2(((e.clientX - b.left) / b.width) * 2 - 1, 1 - ((e.clientY - b.top) / b.height) * 2), camera);
    // Prefer a solid element to a ghosted one in front of it.
    const hits = ray.intersectObject(model, true).filter(h => h.object.isMesh);
    select((hits.find(h => !h.object.material.transparent || h.object.material.opacity > 0.3) ?? hits[0])?.object ?? null);
  });

  function select(mesh) {
    if (selected) { selected.mesh.material.dispose(); selected.mesh.material = selected.material; selected = null; }
    info.hidden = !mesh;
    if (mesh) {
      selected = { mesh, material: mesh.material };
      mesh.material = mesh.material.clone();
      mesh.material.color.lerp(HIGHLIGHT, 0.75);
      mesh.material.emissive?.copy(HIGHLIGHT).multiplyScalar(0.25);
      const node = Object.keys(mesh.userData).length > 1 || !mesh.parent ? mesh : mesh.parent;
      const { name = mesh.name, Name, ...facts } = node.userData;
      info.querySelector('b').textContent = Name ?? name;
      let group = '';
      info.querySelector('dl').replaceChildren(...Object.entries(facts).filter(([, v]) => v !== null && v !== '').flatMap(([k, v]) => {
        const dt = document.createElement('dt'), dd = document.createElement('dd');
        const dot = k.indexOf('.'), set = dot > 0 ? k.slice(0, dot) : '';      // "Pset_WallCommon.IsExternal" is listed under its set
        dt.textContent = dot > 0 ? k.slice(dot + 1) : k;
        dd.textContent = Array.isArray(v) ? v.join(', ') : typeof v === 'number' ? String(Math.round(v * 1000) / 1000) : String(v);
        if (set === group) return [dt, dd];
        group = set;
        const head = document.createElement('dt');
        head.className = 'set';
        head.textContent = set;
        return set ? [head, dt, dd] : [dt, dd];
      }));
    }
    request();
  }

  fitButton.addEventListener('click', fit);
  edgeButton.addEventListener('click', () => showEdges(edgeButton.getAttribute('aria-pressed') !== 'true'));
  info.querySelector('[data-act=close]').addEventListener('click', () => select(null));
  load(false);

  return {
    update(next) {
      const same = next.azimuth === options.azimuth && next.elevation === options.elevation && next.zoom === options.zoom;
      const reload = next.url !== options.url;
      options = next;
      if (reload) load(false); else if (!same) fit();
    },
    dispose() {
      disposed = true;
      cancelAnimationFrame(pending);
      resize.disconnect();
      controls.dispose();
      if (model) release(model);
      if (edges) release(edges);
      renderer.dispose();
      renderer.forceContextLoss();
    }
  };
}

function release(object) {
  object.traverse(o => { o.geometry?.dispose(); if (o.material) [].concat(o.material).forEach(m => m.dispose()); });
}
