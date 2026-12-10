// Post-stack 2D Kirchhoff time migration, one invocation per output sample (f32).
// Same formula as crate::kirchhoff (CPU, f64):
//   t = sqrt(t0^2 + (2 h / v)^2),  w = dx * (t0 / t) / sqrt(v * max(t, dt/2)),  linear interpolation.
// Traces are stored trace-major: sec[trace * ns + sample]. Made by Gravicode Studios.

struct Params {
    ntraces: u32,
    ns: u32,
    aperture: u32,
    trace0: u32,   // first output trace of this submission
    dx: f32,       // trace spacing (m)
    dt: f32,       // sample interval (s)
    row: u32,      // invocations per dispatch row (gx * 64)
    count: u32,    // output samples in this submission
};

@group(0) @binding(0) var<storage, read> sec: array<f32>;
@group(0) @binding(1) var<storage, read> vel: array<f32>;
@group(0) @binding(2) var<storage, read_write> img: array<f32>;
@group(0) @binding(3) var<uniform> P: Params;

@compute @workgroup_size(64)
fn migrate(@builtin(global_invocation_id) gid: vec3<u32>) {
    let local = gid.y * P.row + gid.x;
    if (local >= P.count) {
        return;
    }
    let g = P.trace0 * P.ns + local;
    let ix = g / P.ns;
    let it0 = g % P.ns;
    let t0 = f32(it0) * P.dt;
    let v = vel[it0];
    if (!(v > 0.0)) {
        img[g] = 0.0;
        return;
    }
    let k = 2.0 / v;
    var a0 = 0u;
    if (ix > P.aperture) {
        a0 = ix - P.aperture;
    }
    let a1 = min(ix + P.aperture, P.ntraces - 1u);
    let inv_dt = 1.0 / P.dt;
    let tmax = f32(P.ns - 1u);
    let tw_min = 0.5 * P.dt;
    var acc = 0.0;
    for (var ia = a0; ia <= a1; ia = ia + 1u) {
        let h = (f32(ia) - f32(ix)) * P.dx;
        let th = k * h;
        let t = sqrt(t0 * t0 + th * th);
        let s = t * inv_dt;
        if (s > tmax) {
            continue;
        }
        let i0 = u32(s);
        let frac = s - f32(i0);
        let base = ia * P.ns;
        var d = sec[base + i0];
        if (i0 + 1u < P.ns) {
            d = d * (1.0 - frac) + sec[base + i0 + 1u] * frac;
        }
        let tw = max(t, tw_min);
        var c = 1.0;
        if (t > 0.0) {
            c = t0 / t;
        }
        acc = acc + P.dx * c / sqrt(v * tw) * d;
    }
    img[g] = acc;
}
