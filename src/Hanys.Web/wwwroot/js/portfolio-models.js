/*  portfolio-models.js
    Interactive 3D models as a web component:  <portfolio-model model="...">
    Works on static SSR pages and interactive Blazor pages, and survives enhanced navigation.
    Models: earth, computer, keyboard, rack, repo, api, csharp, homelab, dactyl
    Optional attributes:
      label   text of the badge in the top-left corner ("" hides it)
      config  JSON with per-model options (see the Blazor Model3D component, or the comments below)
*/
import * as THREE from 'https://cdn.jsdelivr.net/npm/three@0.160.0/+esm';
import { OrbitControls } from 'https://cdn.jsdelivr.net/npm/three@0.160.0/examples/jsm/controls/OrbitControls.js/+esm';
import { RoundedBoxGeometry } from 'https://cdn.jsdelivr.net/npm/three@0.160.0/examples/jsm/geometries/RoundedBoxGeometry.js/+esm';
import { RoomEnvironment } from 'https://cdn.jsdelivr.net/npm/three@0.160.0/examples/jsm/environments/RoomEnvironment.js/+esm';

const D2R = Math.PI / 180;

/* ============================================================
   Shared viewer setup (one renderer and scene per card)
   ============================================================ */
const viewers = [];
let activeViewer = null;

function makeViewer(host, { camPos, target = [0, 0, 0], fov = 40, fit = null, maxPolar = Math.PI }) {
  const card = host;
  const el = host.view;
  const ac = new AbortController(), signal = ac.signal;
  const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true });
  renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
  el.prepend(renderer.domElement);

  const scene = new THREE.Scene();
  const camera = new THREE.PerspectiveCamera(fov, 1, 0.1, 200);
  camera.position.set(...camPos);
  const controls = new OrbitControls(camera, renderer.domElement);
  controls.target.set(...target);
  controls.enableDamping = true;
  controls.enablePan = false;
  controls.maxPolarAngle = maxPolar;
  controls.enableZoom = false; // turned on while the model is focused, so the mouse wheel still scrolls the page
  controls.update();
  const dir = camera.position.clone().sub(controls.target).normalize();

  const v = { card, el, ac, renderer, scene, camera, controls, visible: true,
    tip: el.querySelector('.tip'), raycaster: new THREE.Raycaster(), ndc: new THREE.Vector2(),
    update: null, onKey: null, onKeyUp: null, onClick: null, onHover: null };

  function resize() {
    const w = el.clientWidth, h = el.clientHeight;
    renderer.setSize(w, h, false);
    camera.aspect = w / h;
    camera.updateProjectionMatrix();
    if (fit) { // keep the whole model in frame at any card size
      const vf = camera.fov * D2R / 2, hf = Math.atan(Math.tan(vf) * camera.aspect);
      const d = Math.max(fit[0] / 2 / Math.tan(hf), fit[1] / 2 / Math.tan(vf));
      camera.position.copy(controls.target).addScaledVector(dir, d);
      controls.minDistance = d * 0.45; controls.maxDistance = d * 1.8;
    }
  }
  const ro = new ResizeObserver(resize); ro.observe(el); resize();
  const io = new IntersectionObserver(([e]) => { v.visible = e.isIntersecting; }); io.observe(el);
  card.addEventListener('pointerdown', () => setActive(v), { signal });
  v.cleanup = () => { ac.abort(); ro.disconnect(); io.disconnect(); };

  v.pick = (e, objects) => {
    const r = renderer.domElement.getBoundingClientRect();
    v.ndc.set(((e.clientX - r.left) / r.width) * 2 - 1, -((e.clientY - r.top) / r.height) * 2 + 1);
    v.raycaster.setFromCamera(v.ndc, camera);
    return v.raycaster.intersectObjects(objects, true)[0] || null;
  };
  v.showTip = (e, text) => {
    if (!text) { v.tip.style.display = 'none'; return; }
    const r = el.getBoundingClientRect();
    v.tip.textContent = text;
    v.tip.style.left = (e.clientX - r.left) + 'px';
    v.tip.style.top = (e.clientY - r.top) + 'px';
    v.tip.style.display = 'block';
  };

  // A click is a press-and-release that barely moved, so dragging to orbit does not count as one.
  let down = null;
  const cvs = renderer.domElement;
  cvs.addEventListener('pointerdown', e => { down = { x: e.clientX, y: e.clientY }; });
  cvs.addEventListener('pointerup', e => {
    if (down && Math.hypot(e.clientX - down.x, e.clientY - down.y) < 5) v.onClick?.(e);
    down = null;
  });
  cvs.addEventListener('pointermove', e => { if (!e.buttons) v.onHover?.(e); });
  cvs.addEventListener('pointerleave', () => { v.tip.style.display = 'none'; cvs.style.cursor = ''; });

  viewers.push(v);
  host.viewer = v;
  return v;
}

function setActive(v) {
  if (activeViewer === v) return;
  if (activeViewer) { activeViewer.card.removeAttribute('active'); activeViewer.controls.enableZoom = false; }
  activeViewer = v;
  if (v) { v.card.setAttribute('active', ''); v.controls.enableZoom = true; }
}
document.addEventListener('pointerdown', e => { if (!e.target.closest?.('portfolio-model')) setActive(null); });
window.addEventListener('keydown', e => activeViewer?.onKey?.(e));
window.addEventListener('keyup', e => activeViewer?.onKeyUp?.(e));

function addLights(scene, k = 1) {
  scene.add(new THREE.HemisphereLight(0xcfe0ff, 0x1a1a24, 1.6 * k));
  const key = new THREE.DirectionalLight(0xffffff, 2.4 * k); key.position.set(5, 9, 7); scene.add(key);
  const rim = new THREE.DirectionalLight(0x7fa8ff, 1.2 * k); rim.position.set(-7, 4, -6); scene.add(rim);
}

function shadowDisc(scene, radius, y = 0) {
  const c = document.createElement('canvas'); c.width = c.height = 128;
  const g = c.getContext('2d');
  const gr = g.createRadialGradient(64, 64, 0, 64, 64, 64);
  gr.addColorStop(0, 'rgba(0,0,0,.55)'); gr.addColorStop(1, 'rgba(0,0,0,0)');
  g.fillStyle = gr; g.fillRect(0, 0, 128, 128);
  const m = new THREE.Mesh(new THREE.PlaneGeometry(radius * 2, radius * 2),
    new THREE.MeshBasicMaterial({ map: new THREE.CanvasTexture(c), transparent: true, depthWrite: false }));
  m.rotation.x = -Math.PI / 2; m.position.y = y; scene.add(m);
}

// Flat plane showing text drawn on a canvas (labels, badges, LCDs)
function textPlane(text, w, h, { bg = '#000', fg = '#fff', weight = 600, size = 0.62, family = 'system-ui,Segoe UI,sans-serif', align = 'center', basic = false } = {}) {
  const c = document.createElement('canvas');
  c.height = 128; c.width = Math.round(128 * w / h);
  const g = c.getContext('2d');
  g.fillStyle = bg; g.fillRect(0, 0, c.width, c.height);
  g.fillStyle = fg; g.font = `${weight} ${Math.round(128 * size)}px ${family}`;
  g.textAlign = align; g.textBaseline = 'middle';
  g.fillText(text, align === 'left' ? 14 : c.width / 2, 68);
  const tex = new THREE.CanvasTexture(c); tex.colorSpace = THREE.SRGBColorSpace; tex.anisotropy = 8;
  const mat = basic ? new THREE.MeshBasicMaterial({ map: tex }) : new THREE.MeshStandardMaterial({ map: tex, roughness: 0.7 });
  return new THREE.Mesh(new THREE.PlaneGeometry(w, h), mat);
}

function box(w, h, d, mat, x, y, z, parent) {
  const m = new THREE.Mesh(new THREE.BoxGeometry(w, h, d), mat);
  m.position.set(x, y, z); parent?.add(m); return m;
}
const std = (color, o = {}) => new THREE.MeshStandardMaterial({ color, roughness: 0.6, ...o });

/* ============================================================
   Sound: synthesized with WebAudio, so no audio files are needed
   ============================================================ */
let actx, noiseBuf;
function audio() {
  if (!actx) {
    actx = new (window.AudioContext || window.webkitAudioContext)();
    const len = Math.floor(actx.sampleRate * 0.05);
    noiseBuf = actx.createBuffer(1, len, actx.sampleRate);
    const d = noiseBuf.getChannelData(0);
    for (let i = 0; i < len; i++) d[i] = (Math.random() * 2 - 1) * Math.pow(1 - i / len, 4);
  }
  if (actx.state === 'suspended') actx.resume();
  return actx;
}
// Mechanical switch: a high noise "click" plus a short low "thock"
function keySound(isDown = true, big = false, vol = 1) {
  const ctx = audio(), t = ctx.currentTime, r = 0.88 + Math.random() * 0.24;
  const out = ctx.createGain(); out.gain.value = (isDown ? 0.55 : 0.22) * vol; out.connect(ctx.destination);
  const n = ctx.createBufferSource(); n.buffer = noiseBuf; n.playbackRate.value = r;
  const bp = ctx.createBiquadFilter(); bp.type = 'bandpass'; bp.Q.value = 0.9;
  bp.frequency.value = (isDown ? 2600 : 4200) * r * (big ? 0.65 : 1);
  n.connect(bp).connect(out); n.start(t);
  if (isDown) {
    const o = ctx.createOscillator(), g = ctx.createGain(), f = (big ? 105 : 165) * r;
    o.type = 'triangle';
    o.frequency.setValueAtTime(f, t); o.frequency.exponentialRampToValueAtTime(f * 0.45, t + 0.07);
    g.gain.setValueAtTime(big ? 0.9 : 0.6, t); g.gain.exponentialRampToValueAtTime(0.001, t + 0.09);
    o.connect(g).connect(out); o.start(t); o.stop(t + 0.1);
  }
}
function beep(freq = 880, dur = 0.08, vol = 0.06, type = 'square') {
  const ctx = audio(), t = ctx.currentTime;
  const o = ctx.createOscillator(), g = ctx.createGain();
  o.type = type; o.frequency.value = freq;
  g.gain.setValueAtTime(vol, t); g.gain.exponentialRampToValueAtTime(0.0001, t + dur);
  o.connect(g).connect(ctx.destination); o.start(t); o.stop(t + dur + 0.02);
}

/* ============================================================
   1. EARTH covered in network lines
   ============================================================ */
function buildEarth(host, cfg) {
  const v = makeViewer(host, { camPos: [0, 1.6, 7], fit: [5.6, 5.6] });
  const { scene, controls } = v;
  addLights(scene, 0.5);
  controls.autoRotate = true; controls.autoRotateSpeed = 0.7;
  let resumeTimer;
  controls.addEventListener('start', () => { controls.autoRotate = false; clearTimeout(resumeTimer); });
  controls.addEventListener('end', () => { resumeTimer = setTimeout(() => controls.autoRotate = true, 2500); });

  const R = 2;
  const globe = new THREE.Group(); scene.add(globe);
  const sphere = new THREE.Mesh(new THREE.SphereGeometry(R, 64, 64), std(0x06122a, { roughness: 0.85, metalness: 0.1 }));
  sphere.userData.globe = true;
  globe.add(sphere);

  const ll = (lat, lon, r = R) => {
    const la = lat * D2R, lo = lon * D2R;
    return new THREE.Vector3(r * Math.cos(la) * Math.cos(lo), r * Math.sin(la), -r * Math.cos(la) * Math.sin(lo));
  };

  // Latitude and longitude grid lines
  const gratMat = new THREE.LineBasicMaterial({ color: 0x1f4a85, transparent: true, opacity: 0.35 });
  for (let lat = -60; lat <= 60; lat += 30) {
    const pts = []; for (let lon = 0; lon <= 360; lon += 4) pts.push(ll(lat, lon, R * 1.002));
    globe.add(new THREE.Line(new THREE.BufferGeometry().setFromPoints(pts), gratMat));
  }
  for (let lon = 0; lon < 360; lon += 30) {
    const pts = []; for (let lat = -90; lat <= 90; lat += 4) pts.push(ll(lat, lon, R * 1.002));
    globe.add(new THREE.Line(new THREE.BufferGeometry().setFromPoints(pts), gratMat));
  }

  // Atmosphere glow at the edge of the globe
  globe.add(new THREE.Mesh(new THREE.SphereGeometry(R * 1.18, 64, 64), new THREE.ShaderMaterial({
    vertexShader: `varying vec3 vN; void main(){ vN = normalize(normalMatrix * normal); gl_Position = projectionMatrix * modelViewMatrix * vec4(position,1.0); }`,
    fragmentShader: `varying vec3 vN; void main(){ float i = pow(0.62 - dot(vN, vec3(0,0,1.0)), 3.0); gl_FragColor = vec4(0.25,0.65,1.0,1.0) * i; }`,
    side: THREE.BackSide, blending: THREE.AdditiveBlending, transparent: true, depthWrite: false,
  })));

  // Continents drawn as dots. A land/ocean map is sampled to decide where dots go.
  (async () => {
    let mask = null;
    try {
      const img = new Image(); img.crossOrigin = 'anonymous';
      img.src = 'https://cdn.jsdelivr.net/gh/mrdoob/three.js@r160/examples/textures/planets/earth_specular_2048.jpg';
      await img.decode();
      const c = document.createElement('canvas'); c.width = 512; c.height = 256;
      const g = c.getContext('2d', { willReadFrequently: true });
      g.drawImage(img, 0, 0, 512, 256);
      mask = g.getImageData(0, 0, 512, 256).data;
    } catch (err) { console.warn('Land map not available, using a plain dot sphere', err); }
    const N = mask ? 22000 : 6000, pos = [];
    for (let i = 0; i < N; i++) { // evenly spread points (fibonacci sphere)
      const y = 1 - (i / (N - 1)) * 2, rad = Math.sqrt(1 - y * y), th = i * 2.399963;
      const x = Math.cos(th) * rad, z = Math.sin(th) * rad;
      if (mask) {
        const lat = Math.asin(y), lon = Math.atan2(-z, x);
        const px = Math.min(511, Math.floor((lon + Math.PI) / (2 * Math.PI) * 512));
        const py = Math.min(255, Math.floor((Math.PI / 2 - lat) / Math.PI * 256));
        if (mask[(py * 512 + px) * 4] > 90) continue; // bright pixel means ocean
      }
      pos.push(x * R * 1.004, y * R * 1.004, z * R * 1.004);
    }
    const geo = new THREE.BufferGeometry();
    geo.setAttribute('position', new THREE.Float32BufferAttribute(pos, 3));
    globe.add(new THREE.Points(geo, new THREE.PointsMaterial({ color: 0x3f9cf5, size: 0.028, transparent: true, opacity: 0.9 })));
  })();

  // Nodes and links
  const glowTex = (() => {
    const c = document.createElement('canvas'); c.width = c.height = 64;
    const g = c.getContext('2d'), gr = g.createRadialGradient(32, 32, 0, 32, 32, 32);
    gr.addColorStop(0, 'rgba(255,255,255,1)'); gr.addColorStop(0.25, 'rgba(120,230,255,.9)'); gr.addColorStop(1, 'rgba(0,120,255,0)');
    g.fillStyle = gr; g.fillRect(0, 0, 64, 64);
    return new THREE.CanvasTexture(c);
  })();
  const pulseMat = new THREE.SpriteMaterial({ map: glowTex, blending: THREE.AdditiveBlending, depthWrite: false, transparent: true });
  const nodeGeo = new THREE.SphereGeometry(0.035, 12, 12);
  const nodeMat = new THREE.MeshBasicMaterial({ color: 0x8ff6ff });
  const hitGeo = new THREE.SphereGeometry(0.13, 8, 8);
  const hitMat = new THREE.MeshBasicMaterial({ visible: false });
  const ringGeo = new THREE.RingGeometry(0.06, 0.075, 32);
  const arcMat = new THREE.LineBasicMaterial({ color: 0x4cc9f0, transparent: true, opacity: 0.45, blending: THREE.AdditiveBlending, depthWrite: false });

  const nodes = [], links = [], linkKeys = new Set(), pulses = [], pings = [];
  let nodeCount = 0;

  function addNode(name, dir) {
    const pos = dir.clone().normalize().multiplyScalar(R);
    const mesh = new THREE.Mesh(nodeGeo, nodeMat); mesh.position.copy(pos).multiplyScalar(1.006);
    const hit = new THREE.Mesh(hitGeo, hitMat); mesh.add(hit);
    const ring = new THREE.Mesh(ringGeo, new THREE.MeshBasicMaterial({ color: 0x8ff6ff, transparent: true, opacity: 0.7, side: THREE.DoubleSide, depthWrite: false }));
    ring.position.copy(pos).multiplyScalar(1.007); ring.lookAt(pos.clone().multiplyScalar(2));
    globe.add(mesh, ring);
    const node = { id: nodeCount++, name, pos, mesh, ring, links: [], phase: Math.random() * 6 };
    mesh.userData.node = hit.userData.node = node;
    nodes.push(node);
    return node;
  }
  function connect(a, b) {
    const key = Math.min(a.id, b.id) + '-' + Math.max(a.id, b.id);
    if (a === b || linkKeys.has(key)) return;
    const dist = a.pos.distanceTo(b.pos);
    const mid = a.pos.clone().add(b.pos).multiplyScalar(0.5);
    if (mid.length() < 0.3) return; // nearly opposite sides of the globe, skip
    mid.normalize().multiplyScalar(R + dist * 0.45);
    const curve = new THREE.QuadraticBezierCurve3(a.pos, mid, b.pos);
    const line = new THREE.Line(new THREE.BufferGeometry().setFromPoints(curve.getPoints(64)), arcMat);
    globe.add(line);
    const link = { a, b, curve, line };
    linkKeys.add(key); links.push(link); a.links.push(link); b.links.push(link);
  }
  const nearest = (n, k) => nodes.filter(o => o !== n).sort((p, q) => p.pos.distanceTo(n.pos) - q.pos.distanceTo(n.pos)).slice(0, k);
  function spawnPulse(link, reverse = Math.random() < 0.5) {
    const s = new THREE.Sprite(pulseMat); s.scale.setScalar(0.16); globe.add(s);
    pulses.push({ link, reverse, t: 0, speed: 0.35 + Math.random() * 0.35, s });
  }
  function ping(node) {
    node.links.forEach(l => spawnPulse(l, l.b === node));
    const r = new THREE.Mesh(ringGeo, new THREE.MeshBasicMaterial({ color: 0xffffff, transparent: true, side: THREE.DoubleSide, depthWrite: false }));
    r.position.copy(node.ring.position); r.quaternion.copy(node.ring.quaternion); globe.add(r);
    pings.push({ r, t: 0 });
    beep(660 + Math.random() * 300, 0.12, 0.04, 'sine');
  }

  // config: { cities: [{ name, lat, lon }, ...] }
  const cities = cfg.cities?.map(c => Array.isArray(c) ? c : [c.name, c.lat, c.lon]) ?? [
    ['San Francisco', 37.77, -122.42], ['New York', 40.71, -74.0], ['Toronto', 43.65, -79.38], ['Mexico City', 19.43, -99.13],
    ['São Paulo', -23.55, -46.63], ['London', 51.5, -0.12], ['Berlin', 52.52, 13.4], ['Warsaw', 52.23, 21.01], ['Moscow', 55.75, 37.62],
    ['Lagos', 6.52, 3.38], ['Cape Town', -33.92, 18.42], ['Dubai', 25.2, 55.27], ['Mumbai', 19.07, 72.88], ['Singapore', 1.35, 103.82],
    ['Tokyo', 35.68, 139.69], ['Seoul', 37.57, 126.98], ['Sydney', -33.87, 151.21],
  ];
  cities.forEach(([n, la, lo]) => addNode(n, ll(la, lo, 1)));
  nodes.forEach(n => nearest(n, 2).forEach(m => connect(n, m)));
  for (let i = 0; i < 10; i++) connect(nodes[Math.floor(Math.random() * nodes.length)], nodes[Math.floor(Math.random() * nodes.length)]);

  // Interaction
  v.onHover = e => {
    const hit = v.pick(e, [sphere, ...nodes.map(n => n.mesh)]);
    const node = hit?.object.userData.node;
    v.renderer.domElement.style.cursor = node ? 'pointer' : hit ? 'crosshair' : '';
    v.showTip(e, node ? `${node.name} · ${node.links.length} links` : hit ? 'Click to add a node' : '');
  };
  v.onClick = e => {
    const hit = v.pick(e, [sphere, ...nodes.map(n => n.mesh)]);
    if (!hit) return;
    if (hit.object.userData.node) return ping(hit.object.userData.node);
    const n = addNode(`Node #${nodeCount - cities.length + 1}`, hit.point);
    nearest(n, 3).forEach(m => connect(n, m));
    ping(n);
  };

  let acc = 0;
  v.update = (dt, t) => {
    acc += dt;
    while (acc > 0.14) { acc -= 0.14; spawnPulse(links[Math.floor(Math.random() * links.length)]); }
    for (let i = pulses.length - 1; i >= 0; i--) {
      const p = pulses[i]; p.t += dt * p.speed;
      if (p.t >= 1) { globe.remove(p.s); pulses.splice(i, 1); continue; }
      p.link.curve.getPoint(p.reverse ? 1 - p.t : p.t, p.s.position);
    }
    for (let i = pings.length - 1; i >= 0; i--) {
      const p = pings[i]; p.t += dt;
      p.r.scale.setScalar(1 + p.t * 7); p.r.material.opacity = Math.max(0, 1 - p.t);
      if (p.t >= 1) { globe.remove(p.r); p.r.material.dispose(); pings.splice(i, 1); }
    }
    nodes.forEach(n => { const s = 1 + 0.25 * Math.sin(t * 3 + n.phase); n.ring.scale.setScalar(s); n.ring.material.opacity = 0.9 - (s - 0.75); });
  };
}

/* ============================================================
   2. RETRO COMPUTER with a working terminal
   ============================================================ */
function buildComputer(host, cfg) {
  const v = makeViewer(host, { camPos: [4.2, 4, 9.5], target: [0, 1.9, 1.2], fit: [7.6, 7], maxPolar: Math.PI * 0.55 });
  const { scene } = v;
  addLights(scene);
  shadowDisc(scene, 5, 0);

  const beige = std(0xdcd2b6, { roughness: 0.8 });
  const beige2 = std(0xc9bd9c, { roughness: 0.8 });
  const dark = std(0x1b1b1b, { roughness: 0.5 });

  // Desktop case
  box(5, 1, 4, beige, 0, 0.5, 0, scene);
  box(1.5, 0.1, 0.05, dark, 1.1, 0.62, 2.01, scene);          // floppy slot
  box(0.32, 0.1, 0.03, beige2, 1.1, 0.4, 2.01, scene);         // floppy eject button
  for (let i = 0; i < 6; i++) box(0.9, 0.04, 0.03, beige2, -1.1, 0.3 + i * 0.08, 2.01, scene); // vents
  const powerBtn = box(0.36, 0.36, 0.1, std(0xb3322a), -2.0, 0.5, 2.03, scene);
  powerBtn.userData.power = true;
  const powerLed = box(0.08, 0.08, 0.03, new THREE.MeshBasicMaterial({ color: 0x33ff66 }), -1.55, 0.5, 2.01, scene);
  const diskLed = box(0.08, 0.08, 0.03, new THREE.MeshBasicMaterial({ color: 0x332200 }), 2.1, 0.62, 2.01, scene);

  // Monitor with a stand and the CRT bulge at the back
  box(1.7, 0.15, 1.5, beige2, 0, 1.075, 0.2, scene);
  box(4.4, 3.6, 2.4, beige, 0, 2.95, 0.3, scene);
  box(3.4, 2.7, 1.8, beige2, 0, 2.95, -1.7, scene);
  box(3.6, 2.8, 0.04, dark, 0, 3.15, 1.51, scene);             // dark bezel around the screen
  const badge = textPlane('DEV/86', 0.7, 0.16, { bg: '#c9bd9c', fg: '#5a5243', weight: 800, size: 0.7 });
  badge.position.set(-1.6, 1.42, 1.51); scene.add(badge);
  const knob = new THREE.Mesh(new THREE.CylinderGeometry(0.09, 0.09, 0.08, 20), beige2);
  knob.rotation.x = Math.PI / 2; knob.position.set(1.8, 1.42, 1.52); scene.add(knob);

  // Screen: a canvas used as a glowing texture
  const SC = document.createElement('canvas'); SC.width = 640; SC.height = 480;
  const g = SC.getContext('2d');
  const screenTex = new THREE.CanvasTexture(SC); screenTex.colorSpace = THREE.SRGBColorSpace;
  const screen = new THREE.Mesh(new THREE.PlaneGeometry(3.4, 2.55), new THREE.MeshBasicMaterial({ map: screenTex }));
  screen.position.set(0, 3.15, 1.535); scene.add(screen);
  screen.userData.screen = true;

  // Keyboard on the desk
  const kbBase = box(4.6, 0.2, 1.7, beige, 0, 0.1, 3.45, scene);
  kbBase.userData.kb = true;
  const kbKeys = new THREE.InstancedMesh(new THREE.BoxGeometry(0.24, 0.12, 0.24), std(0xcfc5a8), 57);
  const m4 = new THREE.Matrix4(), keyPos = [];
  for (let r = 0; r < 4; r++) for (let c = 0; c < 14; c++) keyPos.push([-1.98 + c * 0.3 + (r % 2) * 0.08, 0.26, 2.85 + r * 0.3]);
  keyPos.forEach((p, i) => { m4.makeTranslation(...p); kbKeys.setMatrixAt(i, m4); });
  kbKeys.count = keyPos.length; scene.add(kbKeys);
  const space = box(1.9, 0.12, 0.24, std(0xcfc5a8), 0, 0.26, 4.05, scene);
  function tapKey(isSpace) {
    if (isSpace) { space.position.y = 0.2; setTimeout(() => space.position.y = 0.26, 90); return; }
    const i = Math.floor(Math.random() * keyPos.length), p = keyPos[i];
    m4.makeTranslation(p[0], 0.2, p[2]); kbKeys.setMatrixAt(i, m4); kbKeys.instanceMatrix.needsUpdate = true;
    setTimeout(() => { m4.makeTranslation(...p); kbKeys.setMatrixAt(i, m4); kbKeys.instanceMatrix.needsUpdate = true; }, 90);
  }

  // Terminal
  const COLS = 46, ROWS = 18, PROMPT = cfg.prompt ?? 'guest@portfolio:~$ ';
  const phosphors = [['#41ff7a', '#04140a'], ['#ffb000', '#140c02'], ['#e8f0ff', '#0a0c12']];
  const term = { lines: [], input: '', on: true, cursor: true, dirty: true, phos: 0, history: [], hIdx: 0, offT: 0, bootId: 0 };

  function wrap(s) {
    const out = [];
    for (let l of String(s).split('\n')) { do { out.push(l.slice(0, COLS)); l = l.slice(COLS); } while (l.length); }
    return out;
  }
  function print(s = '') { term.lines.push(...wrap(s)); if (term.lines.length > 300) term.lines.splice(0, term.lines.length - 300); term.dirty = true; }

  // Edit these to put your own info in the terminal
  const CMDS = {
    help: () => {
      const names = Object.keys(CMDS).filter(c => c !== 'help').sort(), rows = [];
      for (let i = 0; i < names.length; i += 4) rows.push('  ' + names.slice(i, i + 4).map(n => n.padEnd(11)).join(''));
      return 'Commands:\n' + rows.join('\n');
    },
    about: () => "Hi, I'm <Your Name>, a developer who loves\nbuilding things for the web and beyond.",
    projects: () => '[1] Project One   - short description\n[2] Project Two   - short description\n[3] Project Three - short description',
    skills: () => 'JavaScript  TypeScript  Python\nThree.js    React       Node.js\nSQL         Git         Linux',
    contact: () => 'email : you@example.com\ngithub: github.com/yourname',
    date: () => new Date().toString().slice(0, 33),
    echo: a => a,
    whoami: () => 'guest',
    ls: () => 'about.txt  projects/  skills.md  contact.vcf',
    sudo: () => 'guest is not in the sudoers file.\nThis incident will be reported. ;)',
    color: () => { term.phos = (term.phos + 1) % phosphors.length; return 'Phosphor changed.'; },
    clear: () => { term.lines = []; return null; },
    reboot: () => { boot(); return null; },
  };
  // config: { prompt: "...", commands: { "about": "text", "blog": "text", ... } }  adds or replaces commands
  for (const [name, text] of Object.entries(cfg.commands ?? {})) CMDS[name.toLowerCase()] = () => text;
  function run(cmdline) {
    print(PROMPT + cmdline);
    const [cmd, ...rest] = cmdline.trim().split(/\s+/);
    if (cmd) { term.history.push(cmdline); term.hIdx = term.history.length; }
    if (!cmd) return;
    const fn = CMDS[cmd.toLowerCase()];
    const out = fn ? fn(rest.join(' ')) : `${cmd}: command not found. Type "help".`;
    if (out != null) print(out);
    diskLed.material.color.set(0xffaa00); setTimeout(() => diskLed.material.color.set(0x332200), 120);
  }
  function boot() {
    const id = ++term.bootId;
    term.lines = []; term.input = ''; term.dirty = true;
    beep(990, 0.15, 0.05);
    const seq = ['PORTFOLIO BIOS v1.0  (c) 1986', '', 'Memory test ........ 640K OK', 'Detecting drives .... A: C:', 'Loading DEV-OS ......',
      '', '  ___  ___ __   __', ' |   \\| __|\\ \\ / /', ' | |) | _|  \\ V /', ' |___/|___|  \\_/  OS', '', 'Type "help" and press Enter.', ''];
    seq.forEach((l, i) => setTimeout(() => { if (term.bootId === id && term.on) print(l); }, 120 + i * 110));
  }
  function draw() {
    const [fg, bg] = phosphors[term.phos];
    g.fillStyle = term.on ? bg : '#050505'; g.fillRect(0, 0, 640, 480);
    if (term.on) {
      const lines = [...term.lines, ...wrap(PROMPT + term.input + (term.cursor ? '█' : ' '))].slice(-ROWS);
      g.font = 'bold 21px "Courier New", Consolas, monospace';
      g.fillStyle = fg; g.shadowColor = fg; g.shadowBlur = 9; g.textBaseline = 'top';
      lines.forEach((l, i) => g.fillText(l, 26, 26 + i * 24.5));
      g.shadowBlur = 0;
    } else if (term.offT > 0) { // CRT switch-off: picture collapses to a line
      const k = term.offT;
      g.fillStyle = '#fff'; g.fillRect(320 - 300 * k, 238, 600 * k, 4);
    }
    g.fillStyle = 'rgba(0,0,0,.22)';
    for (let y = 0; y < 480; y += 3) g.fillRect(0, y, 640, 1);
    const vg = g.createRadialGradient(320, 240, 160, 320, 240, 420);
    vg.addColorStop(0, 'rgba(0,0,0,0)'); vg.addColorStop(1, 'rgba(0,0,0,.65)');
    g.fillStyle = vg; g.fillRect(0, 0, 640, 480);
    screenTex.needsUpdate = true;
  }
  function setPower(on) {
    term.on = on;
    powerLed.material.color.set(on ? 0x33ff66 : 0x0a1a0e);
    beep(on ? 520 : 260, 0.1, 0.05, 'sine');
    if (on) boot(); else { term.offT = 1; term.bootId++; }
    term.dirty = true;
  }

  v.onKey = e => {
    if (!term.on || e.ctrlKey || e.metaKey || e.altKey) return;
    if (e.key === 'Enter') { run(term.input); term.input = ''; }
    else if (e.key === 'Backspace') term.input = term.input.slice(0, -1);
    else if (e.key === 'ArrowUp') { term.hIdx = Math.max(0, term.hIdx - 1); term.input = term.history[term.hIdx] ?? ''; }
    else if (e.key === 'ArrowDown') { term.hIdx = Math.min(term.history.length, term.hIdx + 1); term.input = term.history[term.hIdx] ?? ''; }
    else if (e.key.length === 1) { if (term.input.length < 80) term.input += e.key; }
    else return;
    e.preventDefault();
    if (!e.repeat) { keySound(true, e.key === ' ' || e.key === 'Enter', 0.6); tapKey(e.key === ' '); }
    term.cursor = true; term.dirty = true;
  };
  v.onHover = e => {
    const hit = v.pick(e, [powerBtn, screen, kbBase, kbKeys, space]);
    const o = hit?.object;
    v.renderer.domElement.style.cursor = o ? 'pointer' : '';
    v.showTip(e, !o ? '' : o.userData.power ? (term.on ? 'Power off' : 'Power on') : 'Click, then type on your keyboard');
  };
  v.onClick = e => {
    const hit = v.pick(e, [powerBtn]);
    if (hit) { powerBtn.position.z = 1.99; setTimeout(() => powerBtn.position.z = 2.03, 120); setPower(!term.on); }
  };

  let blink = 0;
  v.update = dt => {
    blink += dt;
    if (blink > 0.5) { blink = 0; term.cursor = !term.cursor; term.dirty = true; }
    if (term.offT > 0) { term.offT = Math.max(0, term.offT - dt * 3); term.dirty = true; }
    if (term.dirty) { term.dirty = false; draw(); }
  };
  boot();
}

/* ============================================================
   3. MECHANICAL KEYBOARD with clickable, sounding keys
   ============================================================ */
function buildKeyboard(host, cfg) {
  const v = makeViewer(host, { camPos: [0, 10, 10], target: [0, 0, 0.3], fov: 35, fit: [18.5, 9], maxPolar: Math.PI * 0.48 });
  const { scene, controls } = v;
  addLights(scene);
  shadowDisc(scene, 11, -0.42);

  const typedEl = v.el.querySelector('.typed');
  let typed = '';
  const showTyped = () => { typedEl.textContent = typed.split('\n').pop().slice(-70); };

  // Case
  const caseMesh = new THREE.Mesh(new RoundedBoxGeometry(15.7, 0.8, 5.7, 4, 0.22), std(0x23262e, { metalness: 0.4, roughness: 0.45 }));
  scene.add(caseMesh);
  box(15.2, 0.05, 5.2, std(0x0d0f13), 0, 0.41, 0, scene);
  const glow = new THREE.Mesh(new THREE.PlaneGeometry(15.1, 5.1), new THREE.MeshBasicMaterial({ color: 0x4cc9f0, transparent: true, opacity: 0.12 }));
  glow.rotation.x = -Math.PI / 2; glow.position.y = 0.44; scene.add(glow);

  // Layout: [label, event.code, width in key units]
  const K = (label, code, w = 1) => ({ label, code, w });
  const rows = [
    [K('`', 'Backquote'), ...'1234567890'.split('').map(d => K(d, 'Digit' + d)), K('-', 'Minus'), K('=', 'Equal'), K('Backspace', 'Backspace', 2)],
    [K('Tab', 'Tab', 1.5), ...'QWERTYUIOP'.split('').map(c => K(c, 'Key' + c)), K('[', 'BracketLeft'), K(']', 'BracketRight'), K('\\', 'Backslash', 1.5)],
    [K('Caps', 'CapsLock', 1.75), ...'ASDFGHJKL'.split('').map(c => K(c, 'Key' + c)), K(';', 'Semicolon'), K("'", 'Quote'), K('Enter', 'Enter', 2.25)],
    [K('Shift', 'ShiftLeft', 2.25), ...'ZXCVBNM'.split('').map(c => K(c, 'Key' + c)), K(',', 'Comma'), K('.', 'Period'), K('/', 'Slash'), K('Shift', 'ShiftRight', 2.75)],
    [K('Ctrl', 'ControlLeft', 1.25), K('Win', 'MetaLeft', 1.25), K('Alt', 'AltLeft', 1.25), K('', 'Space', 6.25), K('Alt', 'AltRight', 1.25), K('Fn', 'MetaRight', 1.25), K('Menu', 'ContextMenu', 1.25), K('Ctrl', 'ControlRight', 1.25)],
  ];
  const ACCENT = new Set(['Backquote', 'Enter']);
  const isAlpha = k => k.label.length === 1 || k.code === 'Space';
  const palette = k => ACCENT.has(k.code) ? ['#e76f51', '#fff4ef'] : isAlpha(k) ? ['#e4ded0', '#2e3138'] : ['#5b6273', '#eef1f6'];

  function capLabel(label, pw, ph, bg, fg) {
    const ch = 160, cw = Math.round(ch * pw / ph);
    const c = document.createElement('canvas'); c.width = cw; c.height = ch;
    const g = c.getContext('2d');
    g.fillStyle = bg; g.fillRect(0, 0, cw, ch);
    const gr = g.createLinearGradient(0, 0, 0, ch);
    gr.addColorStop(0, 'rgba(255,255,255,.10)'); gr.addColorStop(1, 'rgba(0,0,0,.10)');
    g.fillStyle = gr; g.fillRect(0, 0, cw, ch);
    g.fillStyle = fg;
    if (label.length === 1) { g.font = '600 72px system-ui,Segoe UI,sans-serif'; g.textAlign = 'center'; g.textBaseline = 'middle'; g.fillText(label, cw / 2, ch / 2 + 3); }
    else if (label) { g.font = '600 38px system-ui,Segoe UI,sans-serif'; g.textAlign = 'left'; g.textBaseline = 'top'; g.fillText(label, 20, 20); }
    const t = new THREE.CanvasTexture(c); t.colorSpace = THREE.SRGBColorSpace; t.anisotropy = 8;
    return t;
  }

  const keyMap = {}, bodies = [], geoCache = {};
  const REST_Y = 0.66, DOWN_Y = 0.5;
  rows.forEach((row, r) => {
    let x = -7.5;
    row.forEach(k => {
      const [bg, fg] = palette(k);
      const w = k.w - 0.1;
      const geo = geoCache[w] ??= new RoundedBoxGeometry(w, 0.45, 0.9, 3, 0.08);
      const group = new THREE.Group();
      group.position.set(x + k.w / 2, REST_Y, (r - 2) * 1.0);
      const body = new THREE.Mesh(geo, std(bg, { roughness: 0.55 }));
      const pw = w - 0.2, ph = 0.72;
      const top = new THREE.Mesh(new THREE.PlaneGeometry(pw, ph), new THREE.MeshStandardMaterial({ map: capLabel(k.label, pw, ph, bg, fg), roughness: 0.55 }));
      top.rotation.x = -Math.PI / 2; top.position.y = 0.227;
      group.add(body, top); scene.add(group);
      Object.assign(k, { group, body, down: false, y: REST_Y });
      body.userData.key = top.userData.key = k;
      bodies.push(body, top);
      keyMap[k.code] = k;
      x += k.w;
    });
  });

  // Typing text shown under the keyboard
  const shiftDown = () => keyMap.ShiftLeft.down || keyMap.ShiftRight.down;
  const SHIFTED = { '1': '!', '2': '@', '3': '#', '4': '$', '5': '%', '6': '^', '7': '&', '8': '*', '9': '(', '0': ')', '-': '_', '=': '+', '[': '{', ']': '}', '\\': '|', ';': ':', "'": '"', ',': '<', '.': '>', '/': '?', '`': '~' };
  function typeFromKey(k, char) {
    if (k.code === 'Backspace') typed = typed.slice(0, -1);
    else if (k.code === 'Enter') typed = '';
    else if (k.code === 'Space') typed += ' ';
    else if (k.code === 'Tab') typed += '    ';
    else if (char) typed += char;
    else if (k.label.length === 1) {
      const s = shiftDown();
      typed += /[A-Z]/.test(k.label) ? (s ? k.label : k.label.toLowerCase()) : (s ? SHIFTED[k.label] ?? k.label : k.label);
    }
    showTyped();
  }
  function press(k, char) {
    if (k.down) return;
    k.down = true;
    keySound(true, k.w >= 2);
    typeFromKey(k, char);
  }
  function release(k) {
    if (!k.down) return;
    k.down = false;
    keySound(false, k.w >= 2);
  }

  // Mouse: press on pointer down, release on pointer up
  let mouseKey = null;
  v.renderer.domElement.addEventListener('pointerdown', e => {
    const hit = v.pick(e, bodies);
    if (!hit) return;
    mouseKey = hit.object.userData.key;
    controls.enabled = false;
    press(mouseKey);
  });
  window.addEventListener('pointerup', () => {
    if (mouseKey) { release(mouseKey); mouseKey = null; controls.enabled = true; }
  }, { signal: v.ac.signal });
  v.onHover = e => {
    const hit = v.pick(e, bodies);
    v.renderer.domElement.style.cursor = hit ? 'pointer' : '';
  };

  // Your real keyboard, while this card is focused
  v.onKey = e => {
    const k = keyMap[e.code];
    if (!k || e.ctrlKey || e.metaKey) return;
    e.preventDefault();
    if (e.repeat) { if (k.code === 'Backspace') typeFromKey(k); return; }
    press(k, e.key.length === 1 ? e.key : null);
  };
  v.onKeyUp = e => { const k = keyMap[e.code]; if (k) release(k); };

  v.update = dt => {
    const a = Math.min(1, dt * 35);
    for (const code in keyMap) {
      const k = keyMap[code];
      k.y += ((k.down ? DOWN_Y : REST_Y) - k.y) * a;
      k.group.position.y = k.y;
    }
  };
}

/* ============================================================
   4. SERVER RACK with units that slide out
   ============================================================ */
function buildRack(host, cfg) {
  const v = makeViewer(host, { camPos: [5.5, 4.5, 10], target: [0, 3.3, 0.6], fit: [5.6, 8.4], maxPolar: Math.PI * 0.55 });
  const { scene } = v;
  // Soft studio reflections so the metal does not look black
  scene.environment = new THREE.PMREMGenerator(v.renderer).fromScene(new RoomEnvironment(), 0.04).texture;
  scene.environmentIntensity = 0.6;
  addLights(scene, 1.2);
  shadowDisc(scene, 4.5, 0);
  const blueFill = new THREE.PointLight(0x3a7bff, 18, 12); blueFill.position.set(0, 3, 4); scene.add(blueFill);

  const W = 3.2, H = 6.6, D = 3;
  const metal = std(0x1b1f26, { metalness: 0.7, roughness: 0.45 });
  const railMat = std(0x2c323c, { metalness: 0.7, roughness: 0.4 });
  box(0.1, H, D, metal, -W / 2, H / 2, 0, scene);
  box(0.1, H, D, metal, W / 2, H / 2, 0, scene);
  box(W + 0.1, 0.14, D, metal, 0, H, 0, scene);
  box(W + 0.1, 0.3, D, metal, 0, 0.15, 0, scene);
  box(W, H, 0.06, metal, 0, H / 2, -D / 2, scene);
  box(0.14, H - 0.3, 0.1, railMat, -W / 2 + 0.17, H / 2 + 0.1, D / 2 - 0.12, scene);
  box(0.14, H - 0.3, 0.1, railMat, W / 2 - 0.17, H / 2 + 0.1, D / 2 - 0.12, scene);
  for (const x of [-1.4, 1.4]) for (const z of [-1.2, 1.2]) box(0.2, 0.06, 0.2, metal, x, 0.03, z, scene);
  const topLabel = textPlane('RACK A-01', 1.2, 0.12, { bg: '#1b1f26', fg: '#6f7a8e', weight: 700, size: 0.7 });
  topLabel.position.set(0, H - 0.01, D / 2 + 0.001); topLabel.rotation.x = 0; scene.add(topLabel);

  const U = 0.36, FZ = 1.355; // FZ is the z position of the front panels
  const LED = {
    power: [new THREE.Color(0x3aa0ff), new THREE.Color(0x3aa0ff)],
    act:   [new THREE.Color(0x3dff7a), new THREE.Color(0x0a2a14)],
    net:   [new THREE.Color(0xffb020), new THREE.Color(0x2a1a04)],
  };
  const ledGeo = new THREE.BoxGeometry(0.045, 0.045, 0.02);
  const faceCols = { server: 0x3a404b, storage: 0x434852, switch: 0x2a3244, ups: 0x30353e, blank: 0x22262d, patch: 0x272b33 };

  // Edit names and descriptions to show your own stack or projects
  // config: { units: [{ type: 'server'|'storage'|'switch'|'ups'|'patch'|'blank', u: 1, name, desc }, ...] }  listed bottom to top
  const spec = cfg.units ?? [
    { type: 'ups', u: 2, name: 'ups-01', desc: 'Backup power · battery 98%' },
    { type: 'storage', u: 3, name: 'nas-01', desc: 'Storage array · 12 × 4 TB' },
    { type: 'server', u: 2, name: 'db-01', desc: 'PostgreSQL · primary' },
    { type: 'server', u: 1, name: 'app-02', desc: 'Node.js API · replica' },
    { type: 'server', u: 1, name: 'app-01', desc: 'Node.js API' },
    { type: 'blank', u: 1 },
    { type: 'server', u: 2, name: 'web-01', desc: 'nginx · reverse proxy' },
    { type: 'server', u: 1, name: 'ci-01', desc: 'CI runner · builds & tests' },
    { type: 'blank', u: 1 },
    { type: 'switch', u: 1, name: 'sw-core', desc: '24-port switch · 10 GbE uplink' },
    { type: 'patch', u: 1, name: 'patch-panel', desc: 'Patch panel · 24 ports' },
  ];

  const units = [];
  let y = 0.32;
  for (const s of spec) {
    const h = s.u * U - 0.02, faceHex = faceCols[s.type];
    const group = new THREE.Group(); group.position.set(0, y + s.u * U / 2, 0); scene.add(group);
    const unit = { ...s, group, open: false, z: 0, leds: [] };
    group.userData.unit = unit;
    const faceMat = std(faceHex, { metalness: 0.5, roughness: 0.5 });
    unit.faceMat = faceMat;
    box(2.7, h, D - 0.3, std(0x3a3f47, { metalness: 0.6, roughness: 0.4 }), 0, 0, -0.05, group); // chassis
    box(2.98, h, 0.05, faceMat, 0, 0, FZ - 0.025, group);                                    // front panel
    const ledList = [];
    const detail = std(0x0e1014, { roughness: 0.8 });
    const handle = std(0x9aa3b0, { metalness: 0.8, roughness: 0.3 });

    if (s.type !== 'blank' && s.type !== 'patch') {
      box(0.05, h * 0.6, 0.08, handle, -1.38, 0, FZ + 0.04, group);
      box(0.05, h * 0.6, 0.08, handle, 1.38, 0, FZ + 0.04, group);
    }
    if (s.name && s.type !== 'storage' && s.type !== 'patch') {
      const lbl = textPlane(s.name, 0.62, 0.13, { bg: '#' + faceHex.toString(16).padStart(6, '0'), fg: '#9aa5b8', size: 0.72, align: 'left' });
      lbl.position.set(-0.78, s.u > 1 ? h / 2 - 0.12 : 0, FZ + 0.002); group.add(lbl);
    }

    if (s.type === 'server') {
      ledList.push({ x: -1.22, y: 0.07, k: 'power' }, { x: -1.22, y: -0.07, k: 'act', rate: 1 }, { x: -1.12, y: -0.07, k: 'net', rate: 0.5 });
      if (s.u >= 2) {
        for (let i = 0; i < 4; i++) {
          const bx = 0.05 + i * 0.33;
          box(0.29, h * 0.55, 0.03, detail, bx, -0.06, FZ + 0.015, group);
          ledList.push({ x: bx + 0.1, y: -0.06 + h * 0.2, k: 'act', rate: 0.8 });
        }
      } else {
        for (let i = 0; i < 12; i++) box(0.05, h * 0.5, 0.02, detail, 0.0 + i * 0.1, 0, FZ + 0.01, group);
      }
    } else if (s.type === 'storage') {
      for (let r = 0; r < 3; r++) for (let c = 0; c < 4; c++) {
        const bx = -0.92 + c * 0.62, by = (1 - r) * 0.34;
        box(0.56, 0.28, 0.04, detail, bx, by, FZ + 0.02, group);
        box(0.4, 0.04, 0.02, handle, bx - 0.04, by - 0.08, FZ + 0.045, group);
        ledList.push({ x: bx + 0.22, y: by + 0.08, k: 'act', rate: 0.9 });
      }
      ledList.push({ x: -1.3, y: 0.4, k: 'power' });
    } else if (s.type === 'switch') {
      const ports = new THREE.InstancedMesh(new THREE.BoxGeometry(0.075, 0.065, 0.03), detail, 24);
      for (let i = 0; i < 24; i++) {
        const px = -0.2 + i * 0.065;
        ports.setMatrixAt(i, new THREE.Matrix4().makeTranslation(px, -0.05, FZ + 0.01));
        if (i % 2 === 0) ledList.push({ x: px + 0.03, y: 0.08, k: i % 4 ? 'act' : 'net', rate: 1.2 });
      }
      group.add(ports);
      ledList.push({ x: -1.22, y: 0, k: 'power' });
    } else if (s.type === 'ups') {
      const lcd = textPlane('ONLINE  98%', 0.8, 0.26, { bg: '#0f2a1a', fg: '#5dff9a', family: 'Consolas,monospace', size: 0.55, basic: true });
      lcd.position.set(0.1, 0.02, FZ + 0.002); group.add(lcd);
      for (let i = 0; i < 9; i++) box(0.04, h * 0.55, 0.02, detail, 0.75 + i * 0.07, 0, FZ + 0.01, group);
      ledList.push({ x: -0.5, y: 0.08, k: 'power' }, { x: -0.5, y: -0.06, k: 'act', rate: 0.15 });
    } else if (s.type === 'patch') {
      const cableCols = [0x3a86ff, 0xffbe0b, 0xfb5607, 0x8338ec, 0x06d6a0, 0xff006e];
      const n = 24, cables = new THREE.InstancedMesh(new THREE.CylinderGeometry(0.025, 0.025, 0.3, 8), std(0xffffff), n);
      const holes = new THREE.InstancedMesh(new THREE.BoxGeometry(0.075, 0.07, 0.02), detail, n);
      const q = new THREE.Quaternion().setFromAxisAngle(new THREE.Vector3(1, 0, 0), Math.PI / 2);
      for (let i = 0; i < n; i++) {
        const px = -1.1 + i * 0.095;
        holes.setMatrixAt(i, new THREE.Matrix4().makeTranslation(px, 0, FZ + 0.01));
        const plugged = i % 5 !== 3;
        cables.setMatrixAt(i, new THREE.Matrix4().compose(new THREE.Vector3(px, 0, FZ + 0.15), q, new THREE.Vector3(1, plugged ? 1 : 0, 1)));
        cables.setColorAt(i, new THREE.Color(cableCols[i % cableCols.length]));
      }
      group.add(holes, cables);
    } else if (s.type === 'blank') {
      box(2.7, 0.02, 0.01, detail, 0, 0.06, FZ + 0.005, group);
      box(2.7, 0.02, 0.01, detail, 0, -0.06, FZ + 0.005, group);
    }

    if (ledList.length) {
      const mesh = new THREE.InstancedMesh(ledGeo, new THREE.MeshBasicMaterial({ color: 0xffffff }), ledList.length);
      ledList.forEach((l, i) => {
        mesh.setMatrixAt(i, new THREE.Matrix4().makeTranslation(l.x, l.y, FZ + 0.012));
        l.on = true; mesh.setColorAt(i, LED[l.k][0]);
      });
      group.add(mesh);
      unit.leds = { mesh, list: ledList };
    }
    units.push(unit);
    y += s.u * U;
  }

  const unitOf = o => { while (o && !o.userData.unit) o = o.parent; return o?.userData.unit; };
  let hovered = null;
  function setHover(u) {
    if (hovered === u) return;
    if (hovered) hovered.faceMat.emissive.set(0x000000);
    hovered = u;
    if (u) u.faceMat.emissive.set(0x0b2b3c);
  }
  v.onHover = e => {
    const hit = v.pick(e, units.map(u => u.group));
    const u = hit && unitOf(hit.object);
    const usable = u && u.type !== 'blank';
    setHover(usable ? u : null);
    v.renderer.domElement.style.cursor = usable ? 'pointer' : '';
    v.showTip(e, usable ? `${u.name} · ${u.desc}  (click to ${u.open ? 'push in' : 'pull out'})` : '');
  };
  v.onClick = e => {
    const hit = v.pick(e, units.map(u => u.group));
    const u = hit && unitOf(hit.object);
    if (!u || u.type === 'blank') return;
    u.open = !u.open;
    beep(u.open ? 180 : 140, 0.18, 0.05, 'sawtooth');
    v.showTip(e, `${u.name} · ${u.desc}  (click to ${u.open ? 'push in' : 'pull out'})`);
  };

  v.update = dt => {
    for (const u of units) {
      u.z += ((u.open ? 1.9 : 0) - u.z) * Math.min(1, dt * 6);
      u.group.position.z = u.z;
      if (!u.leds.list) continue;
      const { mesh, list } = u.leds;
      let changed = false;
      list.forEach((l, i) => {
        if (l.k === 'power') return;
        const p = (u.open ? 0.5 : 0.14) * (l.rate ?? 1);
        if (Math.random() < p) { l.on = !l.on; mesh.setColorAt(i, LED[l.k][l.on ? 0 : 1]); changed = true; }
      });
      if (changed) mesh.instanceColor.needsUpdate = true;
    }
  };
}

/* ============================================================
   Helpers for the repo, API, C# and homelab models
   ============================================================ */
function canvasTexture(cw, ch, draw) {
  const c = document.createElement('canvas'); c.width = cw; c.height = ch;
  const g = c.getContext('2d');
  const tex = new THREE.CanvasTexture(c); tex.colorSpace = THREE.SRGBColorSpace; tex.anisotropy = 8;
  tex.redraw = (fn = draw) => { g.clearRect(0, 0, cw, ch); fn(g, cw, ch); tex.needsUpdate = true; };
  tex.redraw(draw);
  return tex;
}
function glowTexture() {
  return canvasTexture(64, 64, g => {
    const gr = g.createRadialGradient(32, 32, 0, 32, 32, 32);
    gr.addColorStop(0, 'rgba(255,255,255,1)'); gr.addColorStop(0.25, 'rgba(140,220,255,.85)'); gr.addColorStop(1, 'rgba(0,120,255,0)');
    g.fillStyle = gr; g.fillRect(0, 0, 64, 64);
  });
}
function studioLight(v) {
  v.scene.environment = new THREE.PMREMGenerator(v.renderer).fromScene(new RoomEnvironment(), 0.04).texture;
}
function ellipsize(g, text, maxW) {
  text = String(text ?? '');
  if (g.measureText(text).width <= maxW) return text;
  while (text.length && g.measureText(text + '…').width > maxW) text = text.slice(0, -1);
  return text + '…';
}
function wrapLines(g, text, maxW, maxLines) {
  const words = String(text ?? '').split(/\s+/).filter(Boolean), lines = [];
  let line = '';
  for (const w of words) {
    const t = line ? line + ' ' + w : w;
    if (g.measureText(t).width > maxW && line) { lines.push(line); line = w; } else line = t;
  }
  if (line) lines.push(line);
  if (lines.length > maxLines) { lines.length = maxLines; lines[maxLines - 1] = ellipsize(g, lines[maxLines - 1] + ' …', maxW); }
  return lines;
}
function meshAt(geo, mat, x, y, z, parent) {
  const m = new THREE.Mesh(geo, mat); m.position.set(x, y, z); parent?.add(m); return m;
}
const SANS = 'system-ui,"Segoe UI",Roboto,sans-serif', MONO = 'ui-monospace,Consolas,"Cascadia Mono",monospace';
const fmtPct = p => `${(+p).toFixed(p < 10 && p % 1 ? 1 : 0)}%`;

/* ============================================================
   5. GITHUB REPOSITORY card on a 3D language ring
   config: { name, description, url, languages: [{ name, percent, color? }],
             latestCommit, latestCommitWhen, lastPush, activity, stars, forks }
   ============================================================ */
const LANG_COLORS = {
  'C#': '#178600', 'PHP': '#4F5D95', 'Blade': '#f7523f', 'JavaScript': '#f1e05a', 'TypeScript': '#3178c6',
  'HTML': '#e34c26', 'CSS': '#663399', 'SCSS': '#c6538c', 'Python': '#3572A5', 'Java': '#b07219',
  'C++': '#f34b7d', 'C': '#555555', 'Go': '#00ADD8', 'Rust': '#dea584', 'Shell': '#89e051',
  'PowerShell': '#012456', 'Dockerfile': '#384d54', 'Vue': '#41b883', 'Kotlin': '#A97BFF', 'Swift': '#F05138',
  'Dart': '#00B4AB', 'Ruby': '#701516', 'Lua': '#000080', 'ShaderLab': '#222c37', 'HLSL': '#aace60',
  'GLSL': '#5686a5', 'Svelte': '#ff3e00', 'Batchfile': '#C1F12E', 'Makefile': '#427819', 'Other': '#6e7681',
};
function langColor(name) {
  if (LANG_COLORS[name]) return LANG_COLORS[name];
  let h = 0; for (const ch of name) h = (h * 31 + ch.charCodeAt(0)) % 360;
  return `hsl(${h},55%,55%)`;
}

function buildRepo(host, cfg) {
  const v = makeViewer(host, { camPos: [0, 3.2, 9], target: [0, 2.05, 0], fit: [7.4, 6.6], maxPolar: Math.PI * 0.6 });
  const { scene } = v;
  studioLight(v);
  addLights(scene, 0.7);
  shadowDisc(scene, 3.8, 0);

  const repo = {
    name: cfg.name ?? 'my-repository', description: cfg.description ?? '', url: cfg.url ?? null,
    latestCommit: cfg.latestCommit, latestCommitWhen: cfg.latestCommitWhen, lastPush: cfg.lastPush,
    activity: cfg.activity, stars: cfg.stars, forks: cfg.forks,
  };
  const langs = (cfg.languages ?? [{ name: 'C#', percent: 72 }, { name: 'JavaScript', percent: 18 }, { name: 'CSS', percent: 10 }])
    .map(l => Array.isArray(l) ? { name: l[0], percent: +l[1] } : { ...l, percent: +l.percent })
    .filter(l => l.percent > 0)
    .sort((a, b) => b.percent - a.percent);
  const sum = langs.reduce((s, l) => s + l.percent, 0);
  if (sum < 99.5 && sum > 0) langs.push({ name: 'Other', percent: +(100 - sum).toFixed(1) });
  const total = langs.reduce((s, l) => s + l.percent, 0) || 1;
  langs.forEach(l => { l.color = l.color ?? langColor(l.name); l.lift = 0; });

  // Language ring: one extruded slice per language, taller and wider for bigger shares
  const base = new THREE.Mesh(new THREE.CylinderGeometry(2.8, 2.95, 0.18, 72), std(0x161b22, { metalness: 0.6, roughness: 0.4 }));
  base.position.y = 0.09; scene.add(base);
  const segs = [];
  const GAP = 0.035;
  let a = -Math.PI / 2 - (langs[0] ? Math.max(0.07, langs[0].percent / total * Math.PI * 2) / 2 : 0); // biggest share faces the front
  for (const l of langs) {
    const span = Math.max(0.07, l.percent / total * Math.PI * 2);
    const h = 0.1 + (l.percent / 100) * 0.9;
    const s = new THREE.Shape();
    s.absarc(0, 0, 2.6, a + GAP / 2, a + span - GAP / 2, false);
    s.absarc(0, 0, 1.8, a + span - GAP / 2, a + GAP / 2, true);
    const geo = new THREE.ExtrudeGeometry(s, { depth: h, curveSegments: 72, bevelEnabled: true, bevelThickness: 0.025, bevelSize: 0.025, bevelSegments: 2 });
    const color = new THREE.Color(l.color);
    const mesh = new THREE.Mesh(geo, std(color, { roughness: 0.35, metalness: 0.15, emissive: color, emissiveIntensity: 0.1 }));
    mesh.rotation.x = -Math.PI / 2; mesh.position.y = 0.18;
    mesh.userData.lang = l; l.mesh = mesh;
    scene.add(mesh); segs.push(mesh);
    a += span;
  }

  // Floating card with the repository details
  const card = new THREE.Group(); card.position.set(0, 3.25, 0.3); card.rotation.x = -0.08; card.scale.setScalar(1.3); scene.add(card);
  const CW = 3.9, CH = 2.5;
  const slab = new THREE.Mesh(new RoundedBoxGeometry(CW, CH, 0.12, 4, 0.08), std(0x0d1117, { metalness: 0.5, roughness: 0.35 }));
  card.add(slab);
  const PW = CW - 0.12, PH = CH - 0.12, TW = 1280, TH = Math.round(1280 * PH / PW);

  function drawFront(g, w, h) {
    g.fillStyle = '#0d1117'; g.fillRect(0, 0, w, h);
    g.strokeStyle = '#30363d'; g.lineWidth = 4; g.strokeRect(2, 2, w - 4, h - 4);
    const P = 64;
    // book icon
    g.strokeStyle = '#8b949e'; g.lineWidth = 5;
    g.beginPath(); g.roundRect(P, P + 6, 34, 44, 5); g.stroke();
    g.beginPath(); g.moveTo(P + 10, P + 6); g.lineTo(P + 10, P + 50); g.stroke();
    // name and visibility
    g.textBaseline = 'top';
    g.font = `600 30px ${SANS}`;
    const pillW = g.measureText('Public').width + 34;
    g.font = `650 60px ${SANS}`; g.fillStyle = '#58a6ff';
    const name = ellipsize(g, repo.name, w - P * 2 - 70 - pillW - 24);
    g.fillText(name, P + 60, P);
    const nx = P + 60 + g.measureText(name).width + 22;
    g.strokeStyle = '#30363d'; g.lineWidth = 3; g.beginPath(); g.roundRect(nx, P + 12, pillW, 44, 22); g.stroke();
    g.font = `600 30px ${SANS}`; g.fillStyle = '#8b949e'; g.fillText('Public', nx + 17, P + 20);
    // description
    g.font = `38px ${SANS}`; g.fillStyle = '#c9d1d9';
    wrapLines(g, repo.description || 'No description', w - P * 2, 2).forEach((l, i) => g.fillText(l, P, P + 100 + i * 50));
    // language bar
    const by = 300, bw = w - P * 2;
    g.save(); g.beginPath(); g.roundRect(P, by, bw, 20, 10); g.clip();
    let x = P;
    for (const l of langs) { const lw = bw * l.percent / total; g.fillStyle = l.color; g.fillRect(x, by, lw + 1, 20); x += lw; }
    g.restore();
    // legend
    let lx = P, ly = by + 52;
    for (const l of langs) {
      g.font = `600 34px ${SANS}`; const nw = g.measureText(l.name).width;
      g.font = `34px ${SANS}`; const pw = g.measureText(fmtPct(l.percent)).width;
      const itemW = 30 + nw + 12 + pw + 40;
      if (lx + itemW > w - P && lx > P) { lx = P; ly += 52; }
      g.fillStyle = l.color; g.beginPath(); g.arc(lx + 11, ly + 18, 11, 0, Math.PI * 2); g.fill();
      g.font = `600 34px ${SANS}`; g.fillStyle = '#e6edf3'; g.fillText(l.name, lx + 30, ly);
      g.font = `34px ${SANS}`; g.fillStyle = '#8b949e'; g.fillText(fmtPct(l.percent), lx + 30 + nw + 12, ly);
      lx += itemW;
    }
    // footer
    const fy = Math.max(ly + 78, 500);
    g.fillStyle = '#21262d'; g.fillRect(P, fy - 22, w - P * 2, 3);
    const row = (y, label, text, right, color = '#e6edf3') => {
      g.font = `32px ${SANS}`; g.fillStyle = '#8b949e'; g.fillText(label, P, y);
      const lw = label ? g.measureText(label).width + 16 : 0;
      let rw = 0;
      if (right) { g.textAlign = 'right'; g.fillText(right, w - P, y); rw = g.measureText(right).width + 24; g.textAlign = 'left'; }
      g.font = `500 32px ${SANS}`; g.fillStyle = color;
      g.fillText(ellipsize(g, text, w - P * 2 - lw - rw), P + lw, y);
    };
    let ry = fy;
    if (repo.latestCommit) { row(ry, 'Latest commit', repo.latestCommit, repo.latestCommitWhen); ry += 54; }
    if (repo.activity) { row(ry, '', repo.activity, null, '#8b949e'); ry += 54; }
    const meta = [repo.lastPush && `Last push ${repo.lastPush}`, repo.stars != null && `★ ${repo.stars}`, repo.forks != null && `⑂ ${repo.forks}`].filter(Boolean).join('   ·   ');
    if (meta) { row(ry, '', meta, repo.url ? 'Repository ↗' : null, '#8b949e'); }
  }
  const front = new THREE.Mesh(new THREE.PlaneGeometry(PW, PH), new THREE.MeshBasicMaterial({ map: canvasTexture(TW, TH, drawFront) }));
  front.position.z = 0.062; card.add(front);
  const backTex = canvasTexture(1024, Math.round(1024 * PH / PW), (g, w, h) => {
    g.fillStyle = '#0d1117'; g.fillRect(0, 0, w, h);
    g.textAlign = 'center'; g.textBaseline = 'middle';
    g.font = `650 64px ${SANS}`; g.fillStyle = '#58a6ff'; g.fillText(ellipsize(g, repo.name, w - 120), w / 2, h / 2 - 30);
    g.font = `34px ${SANS}`; g.fillStyle = '#8b949e'; g.fillText('github repository', w / 2, h / 2 + 40);
  });
  const back = new THREE.Mesh(new THREE.PlaneGeometry(PW, PH), new THREE.MeshBasicMaterial({ map: backTex }));
  back.rotation.y = Math.PI; back.position.z = -0.062; card.add(back);
  const accent = box(CW - 0.6, 0.03, 0.02, new THREE.MeshBasicMaterial({ color: langs[0]?.color ?? '#58a6ff' }), 0, -CH / 2 - 0.0, 0.05, card);

  // Little "commits" rising from the ring
  const N = 70, pts = new Float32Array(N * 3), speeds = [];
  for (let i = 0; i < N; i++) {
    const r = 1.9 + Math.random() * 0.6, an = Math.random() * Math.PI * 2;
    pts.set([Math.cos(an) * r, Math.random() * 3, Math.sin(an) * r], i * 3); speeds.push(0.2 + Math.random() * 0.4);
  }
  const dotsGeo = new THREE.BufferGeometry(); dotsGeo.setAttribute('position', new THREE.BufferAttribute(pts, 3));
  scene.add(new THREE.Points(dotsGeo, new THREE.PointsMaterial({ color: 0x58a6ff, size: 0.035, transparent: true, opacity: 0.6 })));

  let hovered = null;
  const pickables = [slab, front, back, ...segs];
  v.onHover = e => {
    const hit = v.pick(e, pickables);
    const lang = hit?.object.userData.lang ?? null;
    hovered = lang;
    const onCard = hit && !lang;
    v.renderer.domElement.style.cursor = lang || (onCard && repo.url) ? 'pointer' : '';
    v.showTip(e, lang ? `${lang.name} · ${fmtPct(lang.percent)}` : onCard && repo.url ? 'Open on GitHub ↗' : '');
  };
  v.onClick = e => {
    const hit = v.pick(e, pickables);
    if (!hit) return;
    const lang = hit.object.userData.lang;
    if (lang) { lang.lift = 2; beep(500 + lang.percent * 6, 0.1, 0.04, 'sine'); }
    else if (repo.url) window.open(repo.url, '_blank', 'noopener');
  };

  v.update = (dt, t) => {
    card.position.y = 3.25 + Math.sin(t * 1.1) * 0.06;
    card.rotation.y = Math.sin(t * 0.35) * 0.1;
    for (const l of langs) {
      const target = l === hovered ? 1 : 0;
      l.lift += (target - l.lift) * Math.min(1, dt * 8);
      l.mesh.position.y = 0.18 + l.lift * 0.22;
      l.mesh.material.emissiveIntensity = 0.1 + l.lift * 0.35;
    }
    const p = dotsGeo.attributes.position;
    for (let i = 0; i < N; i++) { let y = p.getY(i) + speeds[i] * dt; if (y > 3.2) y = 0.3; p.setY(i, y); }
    p.needsUpdate = true;
  };
}

/* ============================================================
   6. API: a core with endpoints around it. Clicking an endpoint
      makes a real GET request and shows the status that came back.
   config: { basePath, origin, live, rateLimit, endpoints: [{ path, method?, tryPath?, description? }] }
   ============================================================ */
function buildApi(host, cfg) {
  const v = makeViewer(host, { camPos: [0, 7.2, 7.6], target: [0, 0, 0.2], fit: [10.4, 8.4] });
  const { scene } = v;
  addLights(scene, 0.6);

  const basePath = cfg.basePath ?? '/api/v1';
  const origin = cfg.origin || location.origin;
  const live = cfg.live ?? true;
  const limit = cfg.rateLimit ?? 60;
  const endpoints = (cfg.endpoints ?? [
    { path: '/api/v1/status' }, { path: '/api/v1/metrics' }, { path: '/api/v1/services' },
    { path: '/api/v1/services/{slug}' }, { path: '/api/v1/projects' }, { path: '/api/v1/repositories' }, { path: '/api/v1/resume' },
  ]).map(e => ({ method: 'GET', ...e, state: 'idle', result: null }));

  // Core
  const core = new THREE.Group(); scene.add(core);
  const coreMat = new THREE.MeshStandardMaterial({ color: 0x0b3b5a, emissive: 0x2aa8ff, emissiveIntensity: 1.1, flatShading: true, roughness: 0.3 });
  const inner = new THREE.Mesh(new THREE.IcosahedronGeometry(0.55, 1), coreMat);
  const shell = new THREE.LineSegments(new THREE.EdgesGeometry(new THREE.IcosahedronGeometry(0.95, 1)), new THREE.LineBasicMaterial({ color: 0x7fd8ff, transparent: true, opacity: 0.5 }));
  const halo = new THREE.Sprite(new THREE.SpriteMaterial({ map: glowTexture(), blending: THREE.AdditiveBlending, depthWrite: false, transparent: true, opacity: 0.5 }));
  halo.scale.setScalar(3.4);
  const ringMat = new THREE.MeshBasicMaterial({ color: 0x4cc9f0, transparent: true, opacity: 0.45 });
  const ringA = new THREE.Mesh(new THREE.TorusGeometry(1.2, 0.014, 8, 128), ringMat); ringA.rotation.x = Math.PI / 2;
  const ringB = new THREE.Mesh(new THREE.TorusGeometry(1.32, 0.01, 8, 128), ringMat); ringB.rotation.set(1.1, 0.4, 0);
  core.add(inner, shell, halo, ringA, ringB);
  inner.userData.core = shell.userData.core = true;

  const labelSprite = (cw, ch, sx, draw) => {
    const tex = canvasTexture(cw, ch, draw);
    const s = new THREE.Sprite(new THREE.SpriteMaterial({ map: tex, transparent: true, depthWrite: false }));
    s.scale.set(sx, sx * ch / cw, 1); s.tex = tex; return s;
  };
  const drawCore = left => (g, w) => {
    g.textAlign = 'center'; g.textBaseline = 'top';
    g.font = `700 56px ${MONO}`; g.fillStyle = '#e6edf3'; g.fillText(basePath, w / 2, 8);
    g.font = `30px ${SANS}`; g.fillStyle = '#8b949e'; g.fillText('GET only · JSON · no key', w / 2, 80);
    g.font = `600 30px ${SANS}`; g.fillStyle = left > limit * 0.3 ? '#3fb950' : left > 0 ? '#d29922' : '#f85149';
    g.fillText(`${left} / ${limit} requests left this minute`, w / 2, 124);
  };
  const coreLabel = labelSprite(640, 170, 2.6, drawCore(limit));
  coreLabel.material.depthTest = false; coreLabel.renderOrder = 2;
  coreLabel.position.set(0, 1.75, 0); scene.add(coreLabel);

  // Floor grid and the rate-limit gauge
  const grid = new THREE.PolarGridHelper(4.8, 8, 6, 64, 0x1d3b6a, 0x12233f); grid.position.y = -1.15; scene.add(grid);
  const track = new THREE.Mesh(new THREE.TorusGeometry(1.6, 0.03, 8, 160), new THREE.MeshBasicMaterial({ color: 0x1b2a40 }));
  track.rotation.x = Math.PI / 2; track.position.y = -1.12; scene.add(track);
  const gaugeMat = new THREE.MeshBasicMaterial({ color: 0x3fb950 });
  const gauge = new THREE.Mesh(new THREE.TorusGeometry(1.6, 0.05, 8, 160, Math.PI * 2), gaugeMat);
  gauge.rotation.x = Math.PI / 2; gauge.position.y = -1.11; scene.add(gauge);
  const reqTimes = [];
  let lastLeft = -1, server429 = 0;
  function updateGauge() {
    const now = performance.now();
    while (reqTimes.length && now - reqTimes[0] > 60000) reqTimes.shift();
    const left = Math.max(0, limit - reqTimes.length);
    if (left === lastLeft) return;
    lastLeft = left;
    gauge.geometry.dispose();
    gauge.geometry = new THREE.TorusGeometry(1.6, 0.05, 8, 160, Math.max(0.001, Math.PI * 2 * left / limit));
    gaugeMat.color.set(left > limit * 0.3 ? 0x3fb950 : left > 0 ? 0xd29922 : 0xf85149);
    coreLabel.tex.redraw(drawCore(left));
  }
  updateGauge();

  // Endpoints around the core
  const R = 3.7, N = endpoints.length;
  const nodeMat = new THREE.MeshBasicMaterial({ color: 0x4cc9f0 });
  const lineMat = new THREE.LineBasicMaterial({ color: 0x2f6fa8, transparent: true, opacity: 0.5 });
  const STATE_COLOR = { idle: '#30363d', loading: '#4cc9f0', ok: '#3fb950', error: '#f85149' };
  const METHOD_COLOR = { GET: '#3fb950', POST: '#d29922', PUT: '#58a6ff', PATCH: '#a371f7', DELETE: '#f85149' };

  function drawEndpoint(ep) {
    return (g, w, h) => {
      g.fillStyle = 'rgba(13,17,23,.92)'; g.strokeStyle = STATE_COLOR[ep.state]; g.lineWidth = 5;
      g.beginPath(); g.roundRect(4, 4, w - 8, h - 8, 24); g.fill(); g.stroke();
      const mc = METHOD_COLOR[ep.method] ?? '#8b949e';
      g.font = `700 28px ${MONO}`; const mw = g.measureText(ep.method).width + 28;
      g.fillStyle = mc + '30'; g.beginPath(); g.roundRect(26, 24, mw, 46, 10); g.fill();
      g.fillStyle = mc; g.textBaseline = 'middle'; g.fillText(ep.method, 40, 48);
      g.font = `600 34px ${MONO}`; g.fillStyle = '#e6edf3';
      g.fillText(ellipsize(g, ep.short, w - mw - 70), 26 + mw + 16, 48);
      const r = ep.result;
      g.font = `28px ${SANS}`;
      let text, color = '#8b949e';
      if (ep.state === 'loading') { text = 'Sending…'; color = '#4cc9f0'; }
      else if (r && r.ok) { text = `${r.status} OK · ${r.ms} ms${r.count != null ? ` · ${r.count} items` : ''}`; color = '#3fb950'; }
      else if (r) { text = r.status ? `${r.status}${r.code ? ' ' + r.code : ''} · ${r.ms} ms` : `Failed · ${r.code}`; color = '#f85149'; }
      else text = ep.needsParam ? 'Needs a value for {slug}' : live ? 'Click to send a request' : 'Click to simulate';
      g.fillStyle = color; g.fillText(ellipsize(g, text, w - 52), 26, 112);
    };
  }

  const pickables = [inner, shell];
  endpoints.forEach((ep, i) => {
    ep.short = ep.path.startsWith(basePath) ? ep.path.slice(basePath.length) || '/' : ep.path;
    ep.needsParam = /\{.+?\}/.test(ep.tryPath ?? ep.path);
    const an = -Math.PI / 2 + ((i + 0.5) / N) * Math.PI * 2; // nothing straight behind the core
    const pos = new THREE.Vector3(Math.cos(an) * R, 0, Math.sin(an) * R);
    ep.pos = pos;
    ep.node = meshAt(new THREE.SphereGeometry(0.09, 16, 16), nodeMat, pos.x, pos.y, pos.z, scene);
    const mid = pos.clone().multiplyScalar(0.5); mid.y += 0.7;
    ep.curve = new THREE.QuadraticBezierCurve3(pos, mid, new THREE.Vector3(0, 0, 0));
    scene.add(new THREE.Line(new THREE.BufferGeometry().setFromPoints(ep.curve.getPoints(40)), lineMat));
    ep.sprite = labelSprite(640, 150, 2.35, drawEndpoint(ep));
    ep.sprite.material.depthTest = false; ep.sprite.renderOrder = 1; // labels stay readable in front of the core
    ep.sprite.position.copy(pos).add(new THREE.Vector3(0, 0.5, 0));
    scene.add(ep.sprite);
    ep.node.userData.ep = ep.sprite.userData.ep = ep;
    pickables.push(ep.node, ep.sprite);
  });

  // Packets that travel along the links
  const glow = glowTexture();
  const ambientMat = new THREE.SpriteMaterial({ map: glow, color: 0x2f8fd8, blending: THREE.AdditiveBlending, depthWrite: false, transparent: true, opacity: 0.7 });
  const packets = [];
  function spawnPacket(ep, toCore, color = null, scale = 0.22) {
    const mat = color == null ? ambientMat : new THREE.SpriteMaterial({ map: glow, color, blending: THREE.AdditiveBlending, depthWrite: false, transparent: true });
    const s = new THREE.Sprite(mat); s.scale.setScalar(scale); scene.add(s);
    let resolve; const arrived = new Promise(r => resolve = r);
    const speed = color == null ? 0.6 + Math.random() * 0.4 : 2.2;
    packets.push({ ep, toCore, t: 0, speed, s, own: color != null, resolve });
    if (color != null) setTimeout(resolve, 1000 / speed + 150); // still finishes if animation frames are paused (background tab)
    return arrived;
  }
  let flash = 0;

  async function send(ep) {
    if (ep.state === 'loading') return;
    if (ep.needsParam) { v.tip.textContent = 'Set tryPath for this endpoint to try it'; return; }
    ep.state = 'loading'; ep.sprite.tex.redraw(drawEndpoint(ep));
    reqTimes.push(performance.now()); updateGauge();
    const out = spawnPacket(ep, true, 0x9fe6ff, 0.32);
    const t0 = performance.now();
    let r;
    if (live) {
      try {
        const res = await fetch(new URL(ep.tryPath ?? ep.path, origin), { headers: { Accept: 'application/json' } });
        let body = null; try { body = await res.json(); } catch { /* not JSON */ }
        r = { status: res.status, ok: res.ok, ms: Math.round(performance.now() - t0), count: body?.meta?.count, code: body?.code };
        if (res.status === 429) { r.code = `retry in ${res.headers.get('Retry-After') ?? '?'}s`; server429 = 1; }
      } catch (err) {
        r = { status: 0, ok: false, ms: Math.round(performance.now() - t0), code: 'network error' };
      }
    } else {
      await new Promise(res => setTimeout(res, 60 + Math.random() * 140));
      r = { status: 200, ok: true, ms: Math.round(performance.now() - t0) };
    }
    await out;
    flash = 1;
    await spawnPacket(ep, false, r.ok ? 0x3fb950 : 0xf85149, 0.32);
    ep.result = r; ep.state = r.ok ? 'ok' : 'error';
    ep.sprite.tex.redraw(drawEndpoint(ep));
    r.ok ? beep(880, 0.07, 0.035, 'sine') : beep(200, 0.16, 0.04, 'square');
  }

  v.onHover = e => {
    const hit = v.pick(e, pickables);
    const ep = hit?.object.userData.ep;
    const isCore = hit?.object.userData.core;
    v.renderer.domElement.style.cursor = ep || isCore ? 'pointer' : '';
    v.showTip(e, ep ? `${ep.method} ${ep.path}${ep.description ? ' · ' + ep.description : ''}` : isCore ? `${basePath} · click to check /status` : '');
  };
  v.onClick = e => {
    const hit = v.pick(e, pickables);
    if (!hit) return;
    if (hit.object.userData.ep) send(hit.object.userData.ep);
    else if (hit.object.userData.core) send(endpoints.find(x => !x.needsParam) ?? endpoints[0]);
  };

  let acc = 0, gaugeAcc = 0;
  v.update = (dt, t) => {
    inner.rotation.y += dt * 0.6; inner.rotation.x += dt * 0.25;
    shell.rotation.y -= dt * 0.25;
    ringA.rotation.z += dt * 0.5; ringB.rotation.z -= dt * 0.35;
    flash = Math.max(0, flash - dt * 2.5);
    coreMat.emissiveIntensity = 1.1 + flash * 2 + Math.sin(t * 2) * 0.15;
    halo.material.opacity = 0.45 + flash * 0.5;
    core.scale.setScalar(1 + flash * 0.12);
    acc += dt;
    while (acc > 0.32) { acc -= 0.32; spawnPacket(endpoints[Math.floor(Math.random() * N)], Math.random() < 0.5); }
    for (let i = packets.length - 1; i >= 0; i--) {
      const p = packets[i]; p.t += dt * p.speed;
      if (p.t >= 1) { scene.remove(p.s); if (p.own) p.s.material.dispose(); packets.splice(i, 1); p.resolve(); continue; }
      p.ep.curve.getPoint(p.toCore ? p.t : 1 - p.t, p.s.position);
    }
    gaugeAcc += dt;
    if (gaugeAcc > 1) { gaugeAcc = 0; updateGauge(); }
  };
}

/* ============================================================
   7. C#: an extruded hexagon logo with what you build with it orbiting around
   config: { tagline, uses: [{ label, description, icon: 'game'|'desktop'|'web'|'database'|'api'|'cloud' }] }
   ============================================================ */
function buildCsharp(host, cfg) {
  const v = makeViewer(host, { camPos: [0, 1.7, 9.6], target: [0, -0.15, 0], fit: [8.8, 7.4] });
  const { scene, camera } = v;
  studioLight(v);
  addLights(scene, 0.9);

  const uses = cfg.uses ?? [
    { label: 'Game development', description: 'Games and tools written in C#', icon: 'game' },
    { label: 'Desktop apps', description: 'Standalone Windows apps with WPF', icon: 'desktop' },
    { label: 'Web', description: 'Blazor and ASP.NET Core', icon: 'web' },
    { label: 'Data', description: 'EF Core and PostgreSQL', icon: 'database' },
  ];

  // The logo
  const logo = new THREE.Group(); scene.add(logo);
  const hex = new THREE.Shape();
  for (let i = 0; i < 6; i++) {
    const an = Math.PI / 2 + i * Math.PI / 3, x = Math.cos(an) * 1.7, y = Math.sin(an) * 1.7;
    i ? hex.lineTo(x, y) : hex.moveTo(x, y);
  }
  hex.closePath();
  const hexGeo = new THREE.ExtrudeGeometry(hex, { depth: 0.45, bevelEnabled: true, bevelThickness: 0.08, bevelSize: 0.08, bevelSegments: 4 });
  hexGeo.center();
  const hexMat = std(0x7a3fc0, { metalness: 0.35, roughness: 0.28, emissive: 0x2a0d4a, emissiveIntensity: 0.6 });
  const hexMesh = new THREE.Mesh(hexGeo, hexMat); logo.add(hexMesh);
  const rim = new THREE.LineSegments(new THREE.EdgesGeometry(hexGeo, 30), new THREE.LineBasicMaterial({ color: 0xc9a2ff, transparent: true, opacity: 0.35 }));
  logo.add(rim);

  const white = std(0xffffff, { roughness: 0.25, metalness: 0.1 });
  const mark = new THREE.Group();
  const C = new THREE.Shape(), open = 0.72;
  C.absarc(0, 0, 0.95, open, Math.PI * 2 - open, false);
  C.absarc(0, 0, 0.62, Math.PI * 2 - open, open, true);
  const cMesh = new THREE.Mesh(new THREE.ExtrudeGeometry(C, { depth: 0.12, curveSegments: 48, bevelEnabled: true, bevelThickness: 0.02, bevelSize: 0.02, bevelSegments: 2 }), white);
  cMesh.position.set(-0.3, 0, 0.3); mark.add(cMesh);
  const hash = new THREE.Group(); hash.position.set(0.66, 0, 0.37);
  for (const x of [-0.11, 0.11]) box(0.085, 0.56, 0.14, white, x, 0, 0, hash);
  for (const y of [-0.11, 0.11]) box(0.5, 0.085, 0.14, white, 0, y, 0, hash);
  mark.add(hash);
  logo.add(mark);
  const markBack = mark.clone(); markBack.rotation.y = Math.PI; logo.add(markBack);
  const logoGlow = new THREE.Sprite(new THREE.SpriteMaterial({ map: glowTexture(), color: 0x9b5cff, blending: THREE.AdditiveBlending, depthWrite: false, transparent: true, opacity: 0.35 }));
  logoGlow.scale.setScalar(6); logoGlow.position.z = -0.6; scene.add(logoGlow);
  logo.traverse(o => { o.userData.logo = true; });

  // Icons for what you build with C#
  const ICONS = {
    game() {
      const g = new THREE.Group(), body = std(0x2b2f3a, { roughness: 0.4 });
      g.add(new THREE.Mesh(new RoundedBoxGeometry(0.95, 0.42, 0.22, 3, 0.1), body));
      for (const s of [-1, 1]) { const grip = meshAt(new RoundedBoxGeometry(0.3, 0.45, 0.22, 3, 0.12), body, s * 0.36, -0.16, 0, g); grip.rotation.z = s * 0.45; }
      const dark = std(0x111111);
      box(0.2, 0.06, 0.05, dark, -0.25, 0.03, 0.12, g); box(0.06, 0.2, 0.05, dark, -0.25, 0.03, 0.12, g);
      [[0.25, 0.1, 0x3fb950], [0.25, -0.04, 0xf85149], [0.18, 0.03, 0x58a6ff], [0.32, 0.03, 0xf1e05a]]
        .forEach(([x, y, c]) => meshAt(new THREE.SphereGeometry(0.04, 12, 12), new THREE.MeshBasicMaterial({ color: c }), x, y, 0.12, g));
      return g;
    },
    desktop() {
      const g = new THREE.Group();
      g.add(new THREE.Mesh(new RoundedBoxGeometry(1.05, 0.75, 0.05, 2, 0.03), std(0xe6e9ef, { roughness: 0.5 })));
      box(1.02, 0.13, 0.03, std(0x512bd4, { emissive: 0x512bd4, emissiveIntensity: 0.3 }), 0, 0.3, 0.02, g);
      [0xff5f57, 0xfebc2e, 0x28c840].forEach((c, i) => meshAt(new THREE.CircleGeometry(0.025, 12), new THREE.MeshBasicMaterial({ color: c }), 0.3 + i * 0.07, 0.3, 0.04, g));
      const gray = std(0xa0a7b4);
      [[-0.2, 0.12, 0.5], [-0.25, 0.02, 0.4], [-0.15, -0.08, 0.6]].forEach(([x, y, w]) => box(w, 0.04, 0.02, gray, x, y, 0.03, g));
      box(0.28, 0.1, 0.02, std(0x512bd4), 0.3, -0.22, 0.03, g);
      return g;
    },
    web() {
      const g = new THREE.Group();
      g.add(new THREE.Mesh(new THREE.SphereGeometry(0.4, 14, 10), new THREE.MeshBasicMaterial({ color: 0x4cc9f0, wireframe: true, transparent: true, opacity: 0.8 })));
      const ring = new THREE.Mesh(new THREE.TorusGeometry(0.55, 0.015, 8, 64), new THREE.MeshBasicMaterial({ color: 0x9fe6ff })); ring.rotation.x = 1.2; g.add(ring);
      return g;
    },
    database() {
      const g = new THREE.Group(), m = std(0x336791, { roughness: 0.35, metalness: 0.3 }), band = new THREE.MeshBasicMaterial({ color: 0x9fd0ff });
      for (const y of [-0.22, 0, 0.22]) {
        meshAt(new THREE.CylinderGeometry(0.34, 0.34, 0.18, 32), m, 0, y, 0, g);
        meshAt(new THREE.TorusGeometry(0.34, 0.008, 6, 48), band, 0, y + 0.09, 0, g).rotation.x = Math.PI / 2;
      }
      return g;
    },
    api() { return textPlane('{ }', 0.9, 0.5, { bg: '#161b22', fg: '#4cc9f0', family: MONO, size: 0.7, basic: true }); },
    cloud() {
      const g = new THREE.Group(), m = std(0xdfe7f5, { roughness: 0.6 });
      [[-0.25, 0, 0.22], [0, 0.1, 0.3], [0.26, 0, 0.22], [0, -0.05, 0.25]].forEach(([x, y, r]) => meshAt(new THREE.SphereGeometry(r, 20, 16), m, x, y, 0, g));
      return g;
    },
  };
  const orbitR = 3.25, tilt = 0.32;
  const orbitPts = [];
  for (let i = 0; i <= 128; i++) { const an = i / 128 * Math.PI * 2; orbitPts.push(new THREE.Vector3(Math.cos(an) * orbitR, 0, Math.sin(an) * orbitR).applyAxisAngle(new THREE.Vector3(1, 0, 0), tilt)); }
  scene.add(new THREE.Line(new THREE.BufferGeometry().setFromPoints(orbitPts), new THREE.LineBasicMaterial({ color: 0x8b5cf6, transparent: true, opacity: 0.35 })));

  const items = uses.map((u, i) => {
    const icon = (ICONS[u.icon] ?? ICONS.api)();
    const holder = new THREE.Group(); holder.add(icon); scene.add(holder);
    const label = new THREE.Sprite(new THREE.SpriteMaterial({
      map: canvasTexture(512, 88, (g, w, h) => {
        g.font = `600 40px ${SANS}`; g.textAlign = 'center'; g.textBaseline = 'middle';
        const tw = Math.min(w - 8, g.measureText(u.label).width + 44);
        g.fillStyle = 'rgba(13,17,23,.8)'; g.beginPath(); g.roundRect((w - tw) / 2, 6, tw, h - 12, 38); g.fill();
        g.fillStyle = '#e6edf3'; g.fillText(ellipsize(g, u.label, w - 40), w / 2, h / 2 + 2);
      }), transparent: true, depthWrite: false,
    }));
    label.scale.set(1.9, 1.9 * 88 / 512, 1); scene.add(label);
    const item = { u, holder, icon, label, base: i / uses.length * Math.PI * 2, spin: 0, hover: 0 };
    holder.traverse(o => { o.userData.item = item; });
    return item;
  });

  // Floating C# keywords
  const words = cfg.keywords ?? ['async', 'await', '=>', 'var', 'LINQ', 'record', 'Span<T>', '?.', 'Task', 'using', 'yield', 'nameof', 'init', 'switch'];
  const tokens = words.map(w => {
    const s = new THREE.Sprite(new THREE.SpriteMaterial({
      map: canvasTexture(256, 64, (g, cw, ch) => { g.font = `600 34px ${MONO}`; g.textAlign = 'center'; g.textBaseline = 'middle'; g.fillStyle = '#b48cff'; g.fillText(w, cw / 2, ch / 2); }),
      transparent: true, depthWrite: false, opacity: 0,
    }));
    s.scale.set(1.0, 0.25, 1); scene.add(s);
    const an = Math.random() * Math.PI * 2, r = 3.9 + Math.random() * 1.4;
    return { s, an, r, y: -2.6 + Math.random() * 5.4, speed: 0.15 + Math.random() * 0.2 };
  });

  let spinVel = 0, pulse = 0, hovered = null, logoHover = false;
  const pickables = [hexMesh, ...items.map(i => i.holder)];
  v.onHover = e => {
    const hit = v.pick(e, pickables);
    hovered = hit?.object.userData.item ?? null;
    logoHover = !!hit?.object.userData.logo;
    v.renderer.domElement.style.cursor = hit ? 'pointer' : '';
    v.showTip(e, hovered ? `${hovered.u.label} · ${hovered.u.description ?? ''}` : logoHover ? (cfg.tagline ?? 'C# · my main language') : '');
  };
  v.onClick = e => {
    const hit = v.pick(e, pickables);
    if (!hit) return;
    const item = hit.object.userData.item;
    if (item) { item.spin = 1; pulse = 1; beep(660, 0.1, 0.04, 'triangle'); }
    else { spinVel += 9; pulse = 1; beep(440, 0.12, 0.04, 'triangle'); setTimeout(() => beep(660, 0.12, 0.04, 'triangle'), 90); }
  };

  const X = new THREE.Vector3(1, 0, 0), tmp = new THREE.Vector3();
  v.update = (dt, t) => {
    spinVel *= Math.pow(0.12, dt);
    logo.rotation.y += dt * (0.45 + spinVel);
    logo.position.y = Math.sin(t * 1.2) * 0.08;
    pulse = Math.max(0, pulse - dt * 1.8);
    hexMat.emissiveIntensity = 0.6 + pulse * 1.4;
    logoGlow.material.opacity = 0.3 + pulse * 0.4 + (logoHover ? 0.12 : 0);
    for (const it of items) {
      const an = it.base + t * 0.22;
      tmp.set(Math.cos(an) * orbitR, 0, Math.sin(an) * orbitR).applyAxisAngle(X, tilt);
      it.holder.position.copy(tmp);
      it.holder.quaternion.copy(camera.quaternion); // icons always face you
      it.spin = Math.max(0, it.spin - dt * 1.2);
      it.icon.rotation.y = Math.sin(t * 0.9 + it.base) * 0.35 + (1 - it.spin * it.spin) * Math.PI * 2; // one turn after a click
      it.hover += ((it === hovered ? 1 : 0) - it.hover) * Math.min(1, dt * 10);
      it.holder.scale.setScalar(1 + it.hover * 0.18);
      it.label.position.copy(tmp).add(new THREE.Vector3(0, -0.68, 0));
    }
    for (const k of tokens) {
      k.y += k.speed * dt;
      if (k.y > 3) { k.y = -2.6; k.an = Math.random() * Math.PI * 2; }
      k.s.position.set(Math.cos(k.an + t * 0.05) * k.r, k.y, Math.sin(k.an + t * 0.05) * k.r);
      k.s.material.opacity = 0.75 * Math.min(1, (k.y + 2.6) / 1.2, (3 - k.y) / 1.2);
    }
  };
}

/* ============================================================
   8. HOMELAB: a black tower PC with a glass side, fans and RGB,
      plus callout labels that point at the parts and follow the model.
   config: { name, cpuPercent, rgb, accent, specs: [{ part, title, value, detail, side? }] }
     part: cpu | memory | disk | gpu | psu | network | fans | power | case
   Changing only the values (for example from live metrics) updates the labels without rebuilding.
   ============================================================ */
function buildHomelab(host, cfg) {
  const hasSpecs = (cfg.specs?.length ?? 0) > 0;
  const v = makeViewer(host, { camPos: [6.4, 3.7, 7.6], target: [0, 2.2, 0], fit: hasSpecs ? [10.5, 6.6] : [5.4, 6.4], maxPolar: Math.PI * 0.56 });
  const { scene, camera } = v;
  studioLight(v);
  addLights(scene, 0.6);
  shadowDisc(scene, 3.6, 0);

  const W = 1.9, H = 4.2, D = 4.2, FZ = D / 2 + 0.08;
  const pc = new THREE.Group(); pc.position.y = 0.12; scene.add(pc);
  const black = std(0x0b0c0f, { metalness: 0.55, roughness: 0.35 });
  const black2 = std(0x15171c, { metalness: 0.45, roughness: 0.45 });
  const metal = std(0x7a808c, { metalness: 0.9, roughness: 0.3 });
  const part = (name, ...meshes) => meshes.forEach(m => m.traverse(o => { o.userData.part = name; }));

  // Case
  box(0.05, H, D, black, -W / 2, H / 2, 0, pc);
  box(W, 0.05, D, black, 0, H - 0.025, 0, pc);
  box(W, 0.05, D, black, 0, 0.025, 0, pc);
  box(W, H, 0.05, black, 0, H / 2, -D / 2, pc);
  const frontPanel = box(W + 0.04, H + 0.02, 0.12, black2, 0, H / 2, D / 2 + 0.02, pc);
  const glass = new THREE.Mesh(new THREE.BoxGeometry(0.02, H - 0.1, D - 0.1),
    new THREE.MeshPhysicalMaterial({ color: 0x1a2533, roughness: 0.05, metalness: 0, transparent: true, opacity: 0.16, depthWrite: false }));
  glass.position.set(W / 2, H / 2, 0); pc.add(glass);
  for (const y of [0.03, H - 0.03]) box(0.06, 0.06, D, black, W / 2, y, 0, pc);
  for (const z of [-D / 2 + 0.03, D / 2 - 0.03]) box(0.06, H, 0.06, black, W / 2, H / 2, z, pc);
  for (const x of [-0.7, 0.7]) for (const z of [-1.7, 1.7]) meshAt(new THREE.CylinderGeometry(0.12, 0.14, 0.12, 20), std(0x050505), x, -0.06, z, pc);
  part('case', frontPanel, glass);

  // Front panel details
  for (let i = 0; i < 14; i++) box(1.2, 0.025, 0.02, std(0x050608), -0.1, 0.35 + i * 0.09, FZ, pc);
  box(1.3, 0.03, 0.02, std(0x050608), -0.1, 3.45, FZ, pc);
  const lightBar = box(0.05, 3.3, 0.02, new THREE.MeshBasicMaterial({ color: 0x4cc9f0 }), 0.78, 2.05, FZ, pc);
  const powerBtn = meshAt(new THREE.CylinderGeometry(0.13, 0.13, 0.05, 32), std(0x1d1f25, { metalness: 0.8, roughness: 0.3 }), -0.1, 3.85, FZ + 0.01, pc);
  powerBtn.rotation.x = Math.PI / 2;
  const powerRing = meshAt(new THREE.TorusGeometry(0.15, 0.018, 8, 40), new THREE.MeshBasicMaterial({ color: 0x3aa0ff }), -0.1, 3.85, FZ + 0.03, pc);
  const hddLed = box(0.06, 0.03, 0.02, new THREE.MeshBasicMaterial({ color: 0xff9a1f }), 0.3, 3.85, FZ + 0.01, pc);
  for (const x of [-0.55, -0.42]) box(0.08, 0.035, 0.02, std(0x0a2a6a), x, 3.85, FZ + 0.01, pc);
  part('power', powerBtn, powerRing);
  const namePlate = textPlane(cfg.name ?? 'homelab', 1.2, 0.2, { bg: '#15171c', fg: '#5d6577', weight: 700, size: 0.6 });
  namePlate.position.set(-0.1, 0.18, FZ + 0.012); pc.add(namePlate);

  // Inside: motherboard, CPU cooler, RAM, expansion card
  box(0.03, 2.6, 2.9, std(0x0d1712, { roughness: 0.7 }), -0.88, 2.65, -0.55, pc);
  const cooler = new THREE.Group(); cooler.position.set(-0.52, 3.15, -0.8); pc.add(cooler);
  const fin = std(0xb8bec8, { metalness: 0.85, roughness: 0.3 });
  const fins = new THREE.InstancedMesh(new THREE.BoxGeometry(0.012, 0.9, 0.7), fin, 20);
  for (let i = 0; i < 20; i++) fins.setMatrixAt(i, new THREE.Matrix4().makeTranslation(-0.3 + i * 0.03, 0, 0));
  cooler.add(fins);
  for (const y of [-0.25, 0, 0.25]) meshAt(new THREE.CylinderGeometry(0.025, 0.025, 0.75, 10), std(0xb87333, { metalness: 0.9, roughness: 0.25 }), 0, y, 0, cooler).rotation.z = Math.PI / 2;

  const fans = [], rgbParts = [];
  function makeFan(size, x, y, z, parent) {
    const g = new THREE.Group(); g.position.set(x, y, z); parent.add(g);
    const frame = std(0x111216, { roughness: 0.5 });
    const t = 0.06;
    box(size, t, 0.12, frame, 0, size / 2 - t / 2, 0, g); box(size, t, 0.12, frame, 0, -size / 2 + t / 2, 0, g);
    box(t, size, 0.12, frame, size / 2 - t / 2, 0, 0, g); box(t, size, 0.12, frame, -size / 2 + t / 2, 0, 0, g);
    const ring = new THREE.Mesh(new THREE.TorusGeometry(size * 0.44, 0.02, 8, 48), new THREE.MeshBasicMaterial({ color: 0x8a5cff }));
    ring.position.z = 0.05; g.add(ring); rgbParts.push(ring);
    const blades = new THREE.Group(); g.add(blades);
    meshAt(new THREE.CylinderGeometry(size * 0.13, size * 0.13, 0.08, 24), std(0x1a1b20), 0, 0, 0, blades).rotation.x = Math.PI / 2;
    const bladeMat = new THREE.MeshStandardMaterial({ color: 0x1c1e24, roughness: 0.4, transparent: true, opacity: 0.92 });
    for (let i = 0; i < 7; i++) {
      const pivot = new THREE.Group(); pivot.rotation.z = i / 7 * Math.PI * 2; blades.add(pivot);
      const b = box(size * 0.3, size * 0.12, 0.015, bladeMat, size * 0.24, 0, 0, pivot); b.rotation.x = 0.5;
    }
    fans.push(blades);
    return g;
  }
  part('cpu', cooler, makeFan(0.8, 0, 0, 0.42, cooler));

  const ramGroup = new THREE.Group(); pc.add(ramGroup);
  for (let i = 0; i < 4; i++) {
    const z = 0.0 + i * 0.09;
    box(0.32, 1.05, 0.03, std(0x15161a, { metalness: 0.6, roughness: 0.35 }), -0.72, 3.15, z, ramGroup);
    const top = box(0.04, 1.05, 0.035, new THREE.MeshBasicMaterial({ color: 0x4cc9f0 }), -0.55, 3.15, z, ramGroup);
    rgbParts.push(top);
  }
  part('memory', ramGroup);

  const gpu = new THREE.Group(); gpu.position.set(-0.52, 2.0, -0.75); pc.add(gpu);
  box(0.55, 0.22, 2.0, std(0x22252c, { metalness: 0.6, roughness: 0.35 }), 0, 0, 0, gpu);
  box(0.02, 0.06, 1.7, new THREE.MeshBasicMaterial({ color: 0x4cc9f0 }), 0.28, 0.06, 0, gpu);
  rgbParts.push(gpu.children[1]);
  part('gpu', gpu);

  // PSU shroud and drive cage
  const shroud = box(W - 0.1, 1.0, 2.5, black2, 0, 0.55, -0.85, pc);
  const lab = textPlane(cfg.name ?? 'homelab', 1.7, 0.26, { bg: '#15171c', fg: '#4cc9f0', weight: 700, size: 0.62, basic: true });
  lab.rotation.y = Math.PI / 2; lab.position.set(W / 2 - 0.04, 0.6, -0.85); pc.add(lab);
  rgbParts.push(null); // keeps hue offsets stable
  part('psu', shroud, lab);
  const cage = new THREE.Group(); pc.add(cage);
  for (const y of [0.32, 0.62]) {
    box(1.0, 0.22, 1.3, metal, -0.2, y, 1.25, cage);
    box(1.0, 0.02, 1.3, std(0x2a2d33), -0.2, y + 0.12, 1.25, cage);
  }
  part('disk', cage);

  // Intake and exhaust fans
  const intake = [makeFan(1.0, 0.05, 2.25, D / 2 - 0.12, pc), makeFan(1.0, 0.05, 3.3, D / 2 - 0.12, pc)];
  const exhaust = makeFan(0.9, -0.1, 3.2, -D / 2 + 0.12, pc);
  part('fans', ...intake, exhaust);

  // Rear I/O with network LEDs
  const io = new THREE.Group(); io.position.set(-0.55, 3.35, -D / 2 - 0.03); pc.add(io);
  box(0.42, 0.95, 0.02, std(0x2a2d33, { metalness: 0.7 }), 0, 0, 0, io);
  for (let i = 0; i < 4; i++) box(0.12, 0.06, 0.03, std(0x1f4fbf), -0.09 + (i % 2) * 0.18, 0.3 - Math.floor(i / 2) * 0.1, -0.01, io);
  box(0.16, 0.14, 0.04, std(0x0b0b0b), 0, -0.05, -0.01, io);
  const netA = box(0.03, 0.025, 0.02, new THREE.MeshBasicMaterial({ color: 0x3dff7a }), -0.05, 0.035, -0.035, io);
  const netB = box(0.03, 0.025, 0.02, new THREE.MeshBasicMaterial({ color: 0xffb020 }), 0.05, 0.035, -0.035, io);
  part('network', io);

  // Light inside the case
  const glowA = new THREE.PointLight(0x7c4dff, 4, 4); glowA.position.set(0.2, 2.6, 0.2); pc.add(glowA);
  const glowB = new THREE.PointLight(0x2ec5ff, 3, 4); glowB.position.set(0.3, 3.6, 1.2); pc.add(glowB);
  const strip = box(0.02, 0.02, D - 0.4, new THREE.MeshBasicMaterial({ color: 0x4cc9f0 }), W / 2 - 0.08, H - 0.08, 0, pc);
  rgbParts.push(strip, lightBar);

  // Callout labels
  const ANCHORS = {
    cpu: [-0.3, 3.15, -0.8], memory: [-0.6, 3.15, 0.15], gpu: [-0.3, 2.0, -0.4], disk: [0.25, 0.5, 1.4],
    psu: [0.3, 0.7, -1.4], network: [-0.55, 3.35, -2.15], fans: [0.05, 2.25, 1.95], power: [-0.1, 3.85, 2.2], case: [0.4, 4.2, 0.2],
  };
  const NAMES = { cpu: 'CPU', memory: 'Memory', gpu: 'Graphics card', disk: 'Storage', psu: 'Power supply', network: 'Network', fans: 'Fans', power: 'Power button', case: 'Case' };
  const layer = document.createElement('div'); layer.className = 'co-layer';
  layer.innerHTML = '<svg class="co-svg"></svg>';
  v.el.appendChild(layer);
  const svg = layer.firstChild;
  let callouts = [];
  function setSpecs(specs) {
    const same = specs.length === callouts.length && specs.every((s, i) => (s.part ?? 'case') === callouts[i].part);
    if (!same) {
      callouts.forEach(c => { c.el.remove(); c.path.remove(); c.dot.remove(); });
      callouts = specs.map(s => {
        const el = document.createElement('div'); el.className = 'co';
        el.innerHTML = '<div class="co-t"></div><div class="co-v"></div><div class="co-d"></div>';
        layer.appendChild(el);
        const path = document.createElementNS('http://www.w3.org/2000/svg', 'path'); path.setAttribute('class', 'co-line');
        const dot = document.createElementNS('http://www.w3.org/2000/svg', 'circle'); dot.setAttribute('r', '4'); dot.setAttribute('class', 'co-dot');
        svg.append(path, dot);
        return { part: ANCHORS[s.part] ? s.part : 'case', el, path, dot, w: 0, h: 0, side: null, fixedSide: s.side ?? null };
      });
    }
    specs.forEach((s, i) => {
      const c = callouts[i], [t, val, d] = c.el.children;
      t.textContent = s.title ?? NAMES[c.part]; val.textContent = s.value ?? ''; d.textContent = s.detail ?? '';
      d.style.display = s.detail ? '' : 'none';
      c.w = 0; // measure again
    });
  }
  setSpecs(cfg.specs ?? []);

  const tmp = new THREE.Vector3();
  function layoutCallouts() {
    if (!callouts.length) return;
    const w = v.el.clientWidth, h = v.el.clientHeight;
    tmp.set(0, H / 2, 0); pc.localToWorld(tmp); tmp.project(camera);
    const cx = (tmp.x + 1) / 2 * w;
    for (const c of callouts) {
      if (!c.w) { c.w = c.el.offsetWidth; c.h = c.el.offsetHeight; }
      tmp.set(...ANCHORS[c.part]); pc.localToWorld(tmp); tmp.project(camera);
      c.ax = (tmp.x + 1) / 2 * w; c.ay = (1 - tmp.y) / 2 * h;
      if (c.fixedSide) c.side = c.fixedSide;
      else if (!c.side) c.side = c.ax < cx ? 'left' : 'right';
      else if (c.side === 'left' && c.ax > cx + 50) c.side = 'right';
      else if (c.side === 'right' && c.ax < cx - 50) c.side = 'left';
    }
    for (const side of ['left', 'right']) {
      const list = callouts.filter(c => c.side === side).sort((a, b) => a.ay - b.ay);
      let y = 10;
      for (const c of list) { c.top = Math.max(y, c.ay - c.h / 2); y = c.top + c.h + 10; }
      let bottom = h - 10;
      for (let i = list.length - 1; i >= 0; i--) { const c = list[i]; if (c.top + c.h > bottom) c.top = bottom - c.h; bottom = c.top - 10; }
      for (const c of list) {
        c.top = Math.max(6, c.top);
        const left = side === 'left' ? 14 : w - 14 - c.w;
        c.el.style.transform = `translate(${left}px, ${c.top}px)`;
        const lx = side === 'left' ? left + c.w : left, ly = c.top + c.h / 2;
        const ex = side === 'left' ? lx + 22 : lx - 22;
        c.path.setAttribute('d', `M${lx},${ly} L${ex},${ly} L${c.ax},${c.ay}`);
        c.dot.setAttribute('cx', c.ax); c.dot.setAttribute('cy', c.ay);
      }
    }
  }

  // Hover names and the power button
  let on = true, cpu = cfg.cpuPercent ?? 15;
  const accent = new THREE.Color(cfg.accent ?? '#4cc9f0');
  const rgb = cfg.rgb ?? true;
  v.onConfig = next => { cpu = next.cpuPercent ?? cpu; setSpecs(next.specs ?? []); };
  v.onHover = e => {
    const hit = v.pick(e, [pc]);
    const p = hit?.object.userData.part;
    v.renderer.domElement.style.cursor = p === 'power' ? 'pointer' : '';
    v.showTip(e, p === 'power' ? (on ? 'Power: turn the lights off' : 'Power: turn it back on') : p ? NAMES[p] : '');
  };
  v.onClick = e => {
    const hit = v.pick(e, [pc]);
    if (hit?.object.userData.part !== 'power') return;
    on = !on;
    beep(on ? 520 : 260, 0.12, 0.05, 'sine');
    powerBtn.position.z = FZ - 0.01; setTimeout(() => powerBtn.position.z = FZ + 0.01, 120);
  };

  let fanSpeed = 0;
  const off = new THREE.Color(0x050505);
  v.update = (dt, t) => {
    const target = on ? 6 + cpu * 0.35 : 0;
    fanSpeed += (target - fanSpeed) * Math.min(1, dt * (on ? 1.5 : 0.6));
    fans.forEach((f, i) => { f.rotation.z += dt * fanSpeed * (i % 2 ? 1 : 1.07); });
    rgbParts.forEach((m, i) => {
      if (!m) return;
      if (!on) m.material.color.copy(off);
      else if (rgb) m.material.color.setHSL((t * 0.08 + i * 0.06) % 1, 0.85, 0.58);
      else m.material.color.copy(accent);
    });
    glowA.intensity = on ? 4 : 0; glowB.intensity = on ? 3 : 0;
    powerRing.material.color.set(on ? 0x3aa0ff : 0x0a1420);
    const busy = 0.08 + cpu / 100;
    if (Math.random() < busy) hddLed.material.color.set(on && Math.random() < 0.5 ? 0xff9a1f : 0x2a1600);
    netA.material.color.set(on && Math.random() < 0.7 ? 0x3dff7a : 0x0a2a14);
    if (Math.random() < 0.1) netB.material.color.set(on && Math.random() < 0.5 ? 0xffb020 : 0x2a1a04);
    layoutCallouts();
  };
}

/* ============================================================
   9. DACTYL MANUFORM: my hand-built split keyboard
   The case is the real printed model (wwwroot/models/dactyl, CC BY-SA 4.0).
   The keys are placed with the same maths as the generator (dactyl.clj in
   github.com/OrlowskiDaniel/CMD-dactyl-manuform), so each cap sits in its switch hole.
   Units are millimetres with Z up, like the generator; the whole thing is scaled and turned Y-up at the end.
   ============================================================ */
const DACTYL = (() => {
  const a = Math.PI / 12, b = Math.PI / 36;              // column and row curvature
  const centerRow = 2, centerCol = 4, tent = Math.PI / 12, zOffset = 11;
  const mountW = 14.15 + 3.2, mountH = 14.15 + 2.7, capTop = 4 + 12.7;
  const rowR = (mountH + 1) / 2 / Math.sin(a / 2) + capTop;
  const colR = (mountW + 2.5) / 2 / Math.sin(b / 2) + capTop;
  const colOffset = c => c <= 1 ? [0, -2, 0] : c === 3 ? [0, 2.82, -4.5] : c >= 5 ? [0, -12, 5.64] : [0, 0, 0];
  const T = (x, y, z) => new THREE.Matrix4().makeTranslation(x, y, z);
  const Rx = t => new THREE.Matrix4().makeRotationX(t), Ry = t => new THREE.Matrix4().makeRotationY(t), Rz = t => new THREE.Matrix4().makeRotationZ(t);
  const chain = steps => steps.reduce((m, s) => m.premultiply(s), new THREE.Matrix4());

  function keyMatrix(col, row) {
    const wide = col === 6 && row <= 3 ? 4.7625 : 0; // the outer column uses 1.5u caps on rows 0-3
    return chain([T(wide, 0, -rowR), Rx(a * (centerRow - row)), T(0, 0, rowR), T(0, 0, -colR),
      Ry(b * (centerCol - col)), T(0, 0, colR), T(...colOffset(col)), Ry(tent), T(0, 0, zOffset)]);
  }
  const origin = new THREE.Vector3(mountW / 2, -mountH / 2, 0).applyMatrix4(keyMatrix(2, 3)).add(new THREE.Vector3(6, -3, 7));
  const D = Math.PI / 180;
  const thumb = (rx, ry, rz, x, y, z) => chain([Rx(rx * D), Ry(ry * D), Rz(rz * D), T(origin.x + x, origin.y + y, origin.z + z)]);
  const THUMBS = {
    tr: thumb(10, -23, 10, -12, -16, 3), tl: thumb(10, -23, 10, -32, -15, -2),
    mr: thumb(-6, -34, 48, -29, -40, -13), ml: thumb(6, -34, 40, -51, -25, -12),
    br: thumb(-16, -33, 54, -37.8, -55.3, -25.3), bl: thumb(-4, -35, 52, -56.3, -43.3, -23.5),
  };

  // Legends as on my keycaps. Column 0 is the inner column (next to the thumbs), column 6 the outer one.
  // [legend, event.code, character, shifted character]. Legends: "a" one symbol, "!\n1" shifted over plain, or a word / icon name.
  const K = (legend, code = null, ch = null, sh = null) => ({ legend, code, ch, sh });
  const L = c => K(c, 'Key' + c, c.toLowerCase(), c);
  const N = (d, s) => K(`${s}\n${d}`, 'Digit' + d, d, s);
  const left = {
    rows: [
      [K('◯'), N('5', '%'), N('4', '$'), N('3', '#'), N('2', '@'), N('1', '!'), K('+\n=', 'Equal', '=', '+')],
      [K('*', null, '*', '*'), L('T'), L('R'), L('E'), L('W'), L('Q'), K('TAB', 'Tab', '    ')],
      [K('-', null, '-', '_'), L('G'), L('F'), L('D'), L('S'), L('A'), K('FUNC')],
      [null, L('B'), L('V'), L('C'), L('X'), L('Z'), K('SHIFT', 'ShiftLeft')],
      [null, null, null, K('▶', 'ArrowRight'), K('◀', 'ArrowLeft'), K('ESC', 'Escape'), K('~', 'Backquote', '`', '~')],
    ],
    thumbs: { tr: K('⌫', 'Backspace'), tl: K('DEL', 'Delete'), mr: K('CTRL', 'ControlLeft'), ml: K('ALT', 'AltLeft'), br: K('HOME', 'Home'), bl: K('END', 'End') },
  };
  const right = {
    rows: [
      [K('icon:hat'), N('6', '^'), N('7', '&'), N('8', '*'), N('9', '('), N('0', ')'), K('_\n-', 'Minus', '-', '_')],
      [K('icon:mustache'), L('Y'), L('U'), L('I'), L('O'), L('P'), K('|\n\\', 'Backslash', '\\', '|')],
      [K('icon:bowtie'), L('H'), L('J'), L('K'), L('L'), K(':\n;', 'Semicolon', ';', ':'), K('"\n\'', 'Quote', "'", '"')],
      [null, L('N'), L('M'), K('<\n,', 'Comma', ',', '<'), K('>\n.', 'Period', '.', '>'), K('?\n/', 'Slash', '/', '?'), K('SHIFT', 'ShiftRight')],
      [null, null, null, K('▲', 'ArrowUp'), K('▼', 'ArrowDown'), K('{\n[', 'BracketLeft', '[', '{'), K('}\n]', 'BracketRight', ']', '}')],
    ],
    thumbs: { tr: K('icon:space', 'Space', ' '), tl: K('icon:cane', 'Enter'), mr: K('FUNC'), ml: K('WIN', 'MetaLeft'), br: K('PGDN', 'PageDown'), bl: K('PGUP', 'PageUp') },
  };
  return { keyMatrix, THUMBS, left, right };
})();

// Both case files load once per page and are shared by every Dactyl on it
let dactylFiles = null;
function loadDactylFiles(cfg) {
  const url = (p, fallback) => p ?? new URL(fallback, import.meta.url).href;
  dactylFiles ??= (async () => {
    const { STLLoader } = await import('https://cdn.jsdelivr.net/npm/three@0.160.0/examples/jsm/loaders/STLLoader.js/+esm');
    const loader = new STLLoader();
    const [shell, plate] = await Promise.all([
      loader.loadAsync(url(cfg.caseUrl, '../models/dactyl/right.stl')),
      loader.loadAsync(url(cfg.plateUrl, '../models/dactyl/bottom_plate.stl')),
    ]);
    // Move both into the generator's coordinates (the slicer had moved them onto its bed and cut 1 mm off the bottom)
    shell.translate(-164.23, -170.92, 1);
    plate.scale(-1, 1, 1); plate.translate(-16.67, -10.91, 1); // the plate file is the left one
    return { shell, plate };
  })();
  dactylFiles.catch(() => { dactylFiles = null; }); // allow a retry on the next model
  return dactylFiles;
}

// Deep, muted "thock" of a lubed linear switch (Gateron Oil King) bottoming out in a printed case.
// Built from filtered noise and a falling sine, then sent through a tiny case "room" for body.
let thockBus;
function thockOut(ctx) {
  if (thockBus?.ctx === ctx) return thockBus;
  const input = ctx.createGain(); input.gain.value = 0.7;
  const noise = ctx.createBuffer(1, Math.floor(ctx.sampleRate * 0.2), ctx.sampleRate);
  noise.getChannelData(0).forEach((_, i, d) => { d[i] = Math.random() * 2 - 1; });
  const tone = ctx.createBiquadFilter(); tone.type = 'lowpass'; tone.frequency.value = 3800; tone.Q.value = 0.4;
  const room = ctx.createConvolver();
  const len = Math.floor(ctx.sampleRate * 0.09), ir = ctx.createBuffer(2, len, ctx.sampleRate);
  for (let ch = 0; ch < 2; ch++) {
    const d = ir.getChannelData(ch); let lp = 0;
    for (let i = 0; i < len; i++) { lp += ((Math.random() * 2 - 1) - lp) * 0.18; d[i] = lp * Math.exp(-i / (ctx.sampleRate * 0.016)); }
  }
  room.buffer = ir;
  const wet = ctx.createGain(); wet.gain.value = 0.9;
  const comp = ctx.createDynamicsCompressor(); comp.threshold.value = -14; comp.ratio.value = 3;
  input.connect(tone); tone.connect(comp); tone.connect(room).connect(wet).connect(comp); comp.connect(ctx.destination);
  thockBus = { ctx, input, noise };
  return thockBus;
}
function noiseBurst(ctx, t, { type = 'bandpass', freq, q = 1, gain, decay, out }) {
  const n = ctx.createBufferSource(); n.buffer = thockBus.noise;
  const f = ctx.createBiquadFilter(); f.type = type; f.frequency.value = freq; f.Q.value = q;
  const g = ctx.createGain();
  g.gain.setValueAtTime(0.0001, t); g.gain.exponentialRampToValueAtTime(gain, t + 0.002); g.gain.exponentialRampToValueAtTime(0.0001, t + decay);
  n.connect(f).connect(g).connect(out); n.start(t); n.stop(t + decay + 0.01);
}
function thock(isDown, { pitch = 1, big = false, vol = 1 } = {}) {
  const ctx = audio(), t = ctx.currentTime, out = thockOut(ctx).input;
  const r = pitch * (0.95 + Math.random() * 0.1) * (big ? 0.82 : 1);
  if (isDown) {
    noiseBurst(ctx, t, { freq: 240 * r, q: 1.8, gain: 1.1 * vol, decay: big ? 0.11 : 0.075, out });            // hollow body of the case
    noiseBurst(ctx, t, { type: 'lowpass', freq: 1500 * r, q: 0.7, gain: 0.45 * vol, decay: 0.022, out });     // muted plastic contact
    const o = ctx.createOscillator(), g = ctx.createGain(), f = (big ? 110 : 140) * r;                          // low thump
    o.type = 'sine';
    o.frequency.setValueAtTime(f, t); o.frequency.exponentialRampToValueAtTime(f * 0.55, t + 0.06);
    g.gain.setValueAtTime(0.0001, t); g.gain.exponentialRampToValueAtTime(0.85 * vol, t + 0.003); g.gain.exponentialRampToValueAtTime(0.0001, t + (big ? 0.12 : 0.085));
    o.connect(g).connect(out); o.start(t); o.stop(t + 0.14);
  } else { // the softer "tock" of the stem returning to the top
    noiseBurst(ctx, t, { freq: 520 * r, q: 1.4, gain: 0.32 * vol, decay: 0.035, out });
    noiseBurst(ctx, t, { type: 'lowpass', freq: 2200 * r, q: 0.7, gain: 0.12 * vol, decay: 0.012, out });
  }
}

// A recorded Mechvibes sound pack: one audio file plus config.json mapping each event.code to a
// [start, end] slice in milliseconds. Decoded once per page with an OfflineAudioContext, so it is
// ready before the first click (a normal AudioContext may only start after a user gesture).
const soundPacks = {};
function loadSoundPack(base) {
  soundPacks[base] ??= (async () => {
    const config = await (await fetch(new URL('config.json', base))).json();
    if (config.definition_method !== 'single') throw new Error(`unsupported sound pack "${config.definition_method}"`);
    const bytes = await (await fetch(new URL(config.audio_file, base))).arrayBuffer();
    const buffer = await new OfflineAudioContext(1, 1, 48000).decodeAudioData(bytes);
    const slice = t => ({ start: t[0] / 1000, length: (t[1] - t[0]) / 1000 });
    const byCode = {}, all = new Map();
    for (const [code, def] of Object.entries(config.definitions ?? {})) {
      const t = def.timing?.[0];
      if (t) { byCode[code] = slice(t); all.set(t.join(), byCode[code]); }
    }
    return { buffer, byCode, all: [...all.values()], volume: config.options?.recommended_volume ?? 1 };
  })();
  soundPacks[base].catch(() => delete soundPacks[base]);
  return soundPacks[base];
}
function playSlice(pack, s, vol = 1) {
  const ctx = audio(), src = ctx.createBufferSource(), g = ctx.createGain();
  src.buffer = pack.buffer; g.gain.value = 0.9 * pack.volume * vol;
  src.connect(g).connect(ctx.destination);
  src.start(ctx.currentTime, s.start, s.length);
}

function drawLegend(g, legend, w, h, fg) {
  g.fillStyle = fg; g.strokeStyle = fg; g.textAlign = 'center'; g.textBaseline = 'middle';
  const cx = w / 2, cy = h / 2, u = Math.min(w, h);
  if (legend.startsWith('icon:')) {
    const icon = legend.slice(5);
    g.lineCap = g.lineJoin = 'round';
    g.save(); g.translate(cx, cy); g.scale(u / 100, u / 100);
    if (icon === 'hat') {
      g.fillRect(-16, -26, 32, 34);
      g.beginPath(); g.ellipse(0, 10, 30, 7, 0, 0, Math.PI * 2); g.fill();
      g.fillStyle = 'rgba(255,255,255,.18)'; g.fillRect(-16, 0, 32, 5);
    } else if (icon === 'mustache') {
      for (const s of [-1, 1]) {
        g.beginPath(); g.moveTo(0, -4);
        g.bezierCurveTo(s * 10, -16, s * 26, -8, s * 30, 4);
        g.bezierCurveTo(s * 34, 12, s * 40, 6, s * 38, -2);
        g.bezierCurveTo(s * 42, 14, s * 26, 18, s * 16, 8);
        g.bezierCurveTo(s * 10, 3, s * 4, 4, 0, 6); g.fill();
      }
    } else if (icon === 'bowtie') {
      g.beginPath(); g.moveTo(-6, 0); g.lineTo(-32, -18); g.lineTo(-30, 18); g.closePath(); g.fill();
      g.beginPath(); g.moveTo(6, 0); g.lineTo(32, -18); g.lineTo(30, 18); g.closePath(); g.fill();
      g.beginPath(); g.ellipse(0, 0, 8, 10, 0, 0, Math.PI * 2); g.fill();
    } else if (icon === 'cane') {
      g.lineWidth = 6;
      g.beginPath(); g.moveTo(8, 30); g.lineTo(8, -14); g.arc(-6, -14, 14, 0, Math.PI, true); g.stroke();
    } else if (icon === 'space') {
      g.lineWidth = 5;
      g.beginPath(); g.moveTo(-24, -6); g.lineTo(-24, 6); g.lineTo(24, 6); g.lineTo(24, -6); g.stroke();
    }
    g.restore();
  } else if (legend.includes('\n')) {
    const [top, bottom] = legend.split('\n');
    g.font = `500 ${Math.round(u * 0.33)}px ${SANS}`;
    g.fillText(top, cx, cy - u * 0.21); g.fillText(bottom, cx, cy + u * 0.23);
  } else if ([...legend].length === 1) {
    g.font = `500 ${Math.round(u * (/[A-Z]/.test(legend) ? 0.62 : 0.5))}px ${SANS}`;
    g.fillText(legend, cx, cy + u * 0.03);
  } else {
    g.font = `500 ${Math.round(u * (legend.length > 4 ? 0.23 : 0.27))}px ${SANS}`;
    g.fillText(legend, cx, cy);
  }
}

// A cap with a straight skirt that tapers towards a smaller top, like the uniform-profile caps on mine
function capGeometry(w, d, h, topW, topD) {
  const geo = new RoundedBoxGeometry(w, h, d, 3, 1.3);
  const p = geo.attributes.position;
  for (let i = 0; i < p.count; i++) {
    const t = (p.getY(i) + h / 2) / h, k = t * t;
    p.setX(i, p.getX(i) * (1 + (topW / w - 1) * k));
    p.setZ(i, p.getZ(i) * (1 + (topD / d - 1) * k));
  }
  geo.computeVertexNormals();
  return geo;
}

function buildDactyl(host, cfg) {
  const v = makeViewer(host, { camPos: [0, 9.5, 10.5], target: [0, 0.9, 0.2], fov: 35, fit: [17, 10], maxPolar: Math.PI * 0.92 });
  const { scene, controls, renderer } = v;
  addLights(scene, 0.9);
  studioLight(v);
  shadowDisc(scene, 10, -0.07);

  const typedEl = v.el.querySelector('.typed');
  let typed = '';
  const showTyped = () => { typedEl.textContent = typed.slice(-70); };

  // Slow turntable until someone drags it; it starts again a few seconds after they let go
  controls.autoRotate = cfg.autoRotate ?? true; controls.autoRotateSpeed = 0.55;
  let resume;
  controls.addEventListener('start', () => { controls.autoRotate = false; clearTimeout(resume); });
  controls.addEventListener('end', () => { clearTimeout(resume); if (cfg.autoRotate ?? true) resume = setTimeout(() => controls.autoRotate = true, 6000); });
  v.ac.signal.addEventListener('abort', () => clearTimeout(resume));

  const S = 0.04, GAP = 48;               // millimetres to scene units; space between the halves
  const root = new THREE.Group();
  root.scale.setScalar(S);
  root.rotation.x = -Math.PI / 2;         // generator Z-up to three.js Y-up
  root.position.z = -21 * S;              // centre front to back
  scene.add(root);

  const caseMat = std(cfg.caseColor ?? 0x111215, { roughness: 0.58, metalness: 0.05, envMapIntensity: 0.45 });
  const plateMat = std(0x0f1012, { roughness: 0.35, metalness: 0.1, side: THREE.DoubleSide });
  const capColor = cfg.capColor ?? '#464a51', legendColor = cfg.legendColor ?? '#1c1e22';
  const capMat = std(capColor, { roughness: 0.72, envMapIntensity: 0.22 });
  const housingMat = std(0x0c0d10, { roughness: 0.5 });
  const housingGeo = new THREE.BoxGeometry(14, 14, 6);
  const CAP_H = 8.5, CAP_BASE = 10.8, TRAVEL = 4; // caps sit on the switches; Oil Kings travel 4 mm

  const geoCache = {};
  const capGeo = (w, d) => geoCache[`${w}x${d}`] ??= capGeometry(w, d, CAP_H, w - 5.2, d - 5.2);
  const keys = [], keyByCode = {}, pickables = [];

  function legendMesh(legend, w, d, mirrored) {
    const pw = w - 8, pd = d - 8, ppm = 14; // fits inside the flat top; pixels per millimetre
    const tex = canvasTexture(Math.round(pw * ppm), Math.round(pd * ppm), (g, cw, ch) => drawLegend(g, legend, cw, ch, legendColor));
    const m = new THREE.Mesh(new THREE.PlaneGeometry(pw, pd), new THREE.MeshStandardMaterial({ map: tex, transparent: true, depthWrite: false, roughness: 0.72, envMapIntensity: 0.22 }));
    m.position.z = CAP_H + 0.03;
    if (mirrored) m.scale.x = -1;          // the left half is a mirror image, the text must not be
    return m;
  }

  function addKey(half, mirrored, spec, matrix, w, d, label) {
    if (!spec) return;
    const holder = new THREE.Group();
    holder.matrixAutoUpdate = false; holder.matrix.copy(matrix);
    const housing = new THREE.Mesh(housingGeo, housingMat); housing.position.z = 7;
    const cap = new THREE.Group(); cap.position.z = CAP_BASE;
    const body = new THREE.Mesh(capGeo(w, d), capMat);
    body.rotation.x = Math.PI / 2; body.position.z = CAP_H / 2;   // geometry is Y-up, the key's local space is Z-up
    const top = legendMesh(spec.legend, w, d, mirrored);
    cap.add(body, top); holder.add(housing, cap); half.add(holder);
    // Tone varies a little across the board, like a real case: outer keys a touch brighter, thumbs deeper
    const pos = new THREE.Vector3().applyMatrix4(matrix);
    const k = { ...spec, cap, label, y: 0, down: false, big: w > 20 || d > 20, pitch: 0.94 + Math.min(0.14, Math.abs(pos.x + 20) / 700) };
    body.userData.key = top.userData.key = k;
    pickables.push(body, top); keys.push(k);
    if (k.code) keyByCode[k.code] = k;
  }

  function buildHalf(layout, mirrored, name) {
    const half = new THREE.Group();
    half.position.x = mirrored ? -(99 + GAP / 2) : 99 + GAP / 2;
    half.scale.x = mirrored ? -1 : 1;
    root.add(half);
    layout.rows.forEach((row, r) => row.forEach((spec, c) => {
      const w = c === 6 && r <= 3 ? 27.8 : 18.2;
      addKey(half, mirrored, spec, DACTYL.keyMatrix(c, r), w, 18.2, name);
    }));
    for (const [id, spec] of Object.entries(layout.thumbs)) {
      const tall = id === 'tr' || id === 'tl'; // the two 1.5u thumb keys stand upright
      addKey(half, mirrored, spec, DACTYL.THUMBS[id], 18.2, tall ? 27.8 : 18.2, name);
    }
    return half;
  }
  const halves = [buildHalf(DACTYL.left, true, 'left'), buildHalf(DACTYL.right, false, 'right')];

  const caseParts = [];
  loadDactylFiles(cfg).then(({ shell, plate }) => {
    if (v.ac.signal.aborted) return;
    halves.forEach((half, i) => {
      const s = new THREE.Mesh(shell, caseMat), p = new THREE.Mesh(plate, plateMat);
      s.userData.tip = `3D-printed case · ${i ? 'right' : 'left'} half`;
      p.userData.tip = 'Bottom plate';
      half.add(s, p); caseParts.push(s, p);
    });
  }).catch(e => console.warn('<portfolio-model model="dactyl">: could not load the case', e));

  // Sound: the recorded pack once it has loaded (each key gets its own recording, keys the pack does not
  // know get a fixed one of the others), the synthesized thock until then or if it cannot load
  let pack = null;
  if (cfg.soundPack !== false) {
    loadSoundPack(cfg.soundPack ?? new URL('../sounds/mchose-k99/', import.meta.url).href).then(p => {
      if (v.ac.signal.aborted || !p.all.length) return;
      keys.forEach((k, i) => { k.sample = p.byCode[k.code] ?? p.all[(i * 7) % p.all.length]; });
      pack = p;
    }).catch(e => console.warn('<portfolio-model model="dactyl">: sound pack not loaded, using the built-in sound', e));
  }

  // Typing
  const shiftDown = () => keyByCode.ShiftLeft?.down || keyByCode.ShiftRight?.down;
  function type(k, char) {
    if (k.code === 'Backspace') typed = typed.slice(0, -1);
    else if (k.code === 'Enter') typed = '';
    else if (char) typed += char;
    else if (k.ch) typed += shiftDown() ? k.sh ?? k.ch.toUpperCase() : k.ch;
    else return;
    showTyped();
  }
  function press(k, char) {
    if (k.down) return;
    k.down = true;
    controls.autoRotate = false; clearTimeout(resume);
    if (cfg.autoRotate ?? true) resume = setTimeout(() => controls.autoRotate = true, 6000);
    if (pack) playSlice(pack, k.sample); else thock(true, k);
    type(k, char);
  }
  function release(k) {
    if (!k.down) return;
    k.down = false;
    if (!pack) thock(false, k); // the recorded pack has one sound per keystroke, played on the way down

  }

  let mouseKey = null;
  renderer.domElement.addEventListener('pointerdown', e => {
    const hit = v.pick(e, pickables);
    if (!hit) return;
    mouseKey = hit.object.userData.key;
    controls.enabled = false;
    press(mouseKey);
  }, { signal: v.ac.signal });
  window.addEventListener('pointerup', () => {
    if (mouseKey) { release(mouseKey); mouseKey = null; controls.enabled = true; }
  }, { signal: v.ac.signal });

  const nice = k => {
    const l = k.legend.startsWith('icon:') ? { hat: 'Hat (macro)', mustache: 'Moustache (macro)', bowtie: 'Bow tie (macro)', cane: 'Enter', space: 'Space' }[k.legend.slice(5)]
      : k.legend.replace('\n', ' ');
    return `${l} · Gateron Oil King`;
  };
  v.onHover = e => {
    const hit = v.pick(e, [...pickables, ...caseParts]);
    const k = hit?.object.userData.key;
    renderer.domElement.style.cursor = k ? 'pointer' : '';
    v.showTip(e, k ? nice(k) : hit?.object.userData.tip ?? '');
  };

  // Your own keyboard, while the card is focused (click it first)
  v.onKey = e => {
    const k = keyByCode[e.code];
    const modifier = /Control|Meta|Alt|Shift/.test(e.code);
    if (!k || !modifier && (e.ctrlKey || e.metaKey || e.altKey)) return;
    e.preventDefault();
    if (e.repeat) { if (k.code === 'Backspace') type(k); return; }
    press(k, e.key.length === 1 ? e.key : null);
  };
  v.onKeyUp = e => { const k = keyByCode[e.code]; if (k) release(k); };

  v.update = dt => {
    const t = Math.min(1, dt * 38);
    for (const k of keys) {
      k.y += ((k.down ? -TRAVEL : 0) - k.y) * t;
      k.cap.position.z = CAP_BASE + k.y;
    }
  };
}

/* ============================================================
   The <portfolio-model> element
   ============================================================ */
const BUILDERS = { earth: buildEarth, computer: buildComputer, keyboard: buildKeyboard, rack: buildRack,
  repo: buildRepo, api: buildApi, csharp: buildCsharp, homelab: buildHomelab, dactyl: buildDactyl };
const LABELS = { earth: 'Network globe', computer: 'Retro PC', keyboard: 'Mechanical keyboard', rack: 'Server rack',
  repo: 'Repository', api: 'Public API', csharp: 'C#', homelab: 'Homelab', dactyl: 'Dactyl Manuform' };
const CSS = `
  :host { display:block; position:relative; height:460px; }
  .view { position:absolute; inset:0; overflow:hidden; border-radius:inherit; cursor:grab; touch-action:none; }
  .view:active { cursor:grabbing; }
  canvas { display:block; width:100%; height:100%; }
  .tip { position:absolute; pointer-events:none; background:rgba(10,12,18,.92); color:#e6e9ef; border:1px solid #232836; padding:4px 9px; border-radius:6px; font:12px system-ui,"Segoe UI",sans-serif; white-space:nowrap; transform:translate(14px,14px); display:none; z-index:2; }
  .badge { position:absolute; left:12px; top:12px; font:12px system-ui,"Segoe UI",sans-serif; color:#8a93a6; background:rgba(0,0,0,.45); padding:3px 10px; border-radius:999px; pointer-events:none; }
  .badge:empty { display:none; }
  :host([active]) .badge { color:#4cc9f0; }
  .typed { position:absolute; left:14px; right:14px; bottom:12px; font:15px ui-monospace,Consolas,monospace; color:#d8f3ff; pointer-events:none; white-space:pre; overflow:hidden; text-overflow:ellipsis; }
  .typed::after { content:"\u258C"; animation:blink 1s steps(1) infinite; color:#4cc9f0; }
  @keyframes blink { 50% { opacity:0; } }
  .co-layer { position:absolute; inset:0; pointer-events:none; }
  .co-svg { position:absolute; inset:0; width:100%; height:100%; overflow:visible; }
  .co-line { fill:none; stroke:#4cc9f0; stroke-width:1.5; opacity:.8; }
  .co-dot { fill:#4cc9f0; stroke:#0b0d12; stroke-width:2; }
  .co { position:absolute; left:0; top:0; max-width:210px; padding:8px 12px; background:rgba(13,17,23,.86); border:1px solid #30363d; border-radius:10px; color:#e6e9ef; font:12px system-ui,"Segoe UI",sans-serif; backdrop-filter:blur(4px); will-change:transform; }
  .co-t { font-size:10.5px; font-weight:600; letter-spacing:.08em; text-transform:uppercase; color:#8a93a6; }
  .co-v { font-size:20px; font-weight:650; line-height:1.25; font-variant-numeric:tabular-nums; }
  .co-d { color:#8a93a6; font-size:11.5px; }
`;

function disposeViewer(v) {
  v.cleanup();
  v.controls.dispose();
  v.scene.traverse(o => {
    o.geometry?.dispose();
    for (const m of [].concat(o.material ?? [])) {
      for (const k in m) if (m[k]?.isTexture) m[k].dispose();
      m.dispose();
    }
  });
  v.scene.environment?.dispose();
  v.renderer.dispose();
  v.renderer.forceContextLoss();
  v.renderer.domElement.remove();
  viewers.splice(viewers.indexOf(v), 1);
  if (activeViewer === v) setActive(null);
}

class PortfolioModel extends HTMLElement {
  static observedAttributes = ['model', 'config', 'label'];

  connectedCallback() {
    if (this.viewer) return; // only moved in the page, already running
    const kind = this.getAttribute('model');
    const build = BUILDERS[kind];
    if (!build) { console.warn(`<portfolio-model>: unknown model "${kind}". Use one of: ${Object.keys(BUILDERS).join(', ')}`); return; }
    let cfg = {};
    try { cfg = JSON.parse(this.getAttribute('config') || '{}'); }
    catch (e) { console.warn('<portfolio-model>: "config" is not valid JSON', e); }
    // Shadow DOM keeps the canvas away from Blazor's DOM updates and keeps the styles separate from your site's CSS
    const root = this.shadowRoot ?? this.attachShadow({ mode: 'open' });
    root.innerHTML = `<style>${CSS}</style><div class="view"><span class="badge"></span><div class="tip"></div>${kind === 'keyboard' || kind === 'dactyl' ? '<div class="typed"></div>' : ''}</div>`;
    root.querySelector('.badge').textContent = this.getAttribute('label') ?? LABELS[kind];
    this.view = root.querySelector('.view');
    build(this, cfg);
  }

  disconnectedCallback() {
    // Wait a moment: if the element was only moved, it is connected again by then
    queueMicrotask(() => { if (!this.isConnected) this.#teardown(); });
  }

  attributeChangedCallback(name, oldValue, newValue) {
    if (oldValue === newValue || !this.isConnected || !this.viewer) return;
    if (name === 'config' && this.viewer.onConfig) { // models that can take new values without rebuilding
      try { this.viewer.onConfig(JSON.parse(newValue || '{}')); return; } catch { /* rebuild below */ }
    }
    this.#teardown(); // rebuild with the new attributes
    this.connectedCallback();
  }

  #teardown() {
    if (this.viewer) { disposeViewer(this.viewer); this.viewer = null; }
  }
}
if (!customElements.get('portfolio-model')) customElements.define('portfolio-model', PortfolioModel);

/* One animation loop drives every model on the page; models scrolled out of view are skipped */
const clock = new THREE.Clock();
(function loop() {
  const dt = Math.min(clock.getDelta(), 0.05), t = clock.elapsedTime;
  for (const v of viewers) {
    if (!v.visible) continue;
    v.update?.(dt, t);
    v.controls.update();
    v.renderer.render(v.scene, v.camera);
  }
  requestAnimationFrame(loop);
})();
