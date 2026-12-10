// Adapted from CivilEngineering.Net (cenet_native/src/gpu/pcg.wgsl), Gravicode Studios.
// Jacobi-preconditioned conjugate gradient, single precision. All scalars stay on the GPU so many
// iterations can be recorded into one submission; the host only reads `s` to test convergence.
//
// v = [ minv | x | r | p | q ], each of length n.
// s = [ rz, pq, alpha, beta, rr, breakdown, ... ].

struct Params {
    n: u32,
    nwg: u32,
    cols_off: u32,
    pad: u32,
};

@group(0) @binding(0) var<storage, read> idx: array<u32>;      // row_ptr (n + 1) then column indices
@group(0) @binding(1) var<storage, read> vals: array<f32>;
@group(0) @binding(2) var<storage, read_write> v: array<f32>;
@group(0) @binding(3) var<storage, read_write> partials: array<f32>;
@group(0) @binding(4) var<storage, read_write> s: array<f32>;
@group(0) @binding(5) var<uniform> P: Params;

const WG: u32 = 256u;
var<workgroup> red_a: array<f32, 256>;
var<workgroup> red_b: array<f32, 256>;

// Tree reduction over the 256-wide workgroup, unrolled (uniform control flow around every barrier).
fn reduce2(lid: u32, a: f32, b: f32) {
    red_a[lid] = a;
    red_b[lid] = b;
    workgroupBarrier();
    if (lid < 128u) {
        red_a[lid] = red_a[lid] + red_a[lid + 128u];
        red_b[lid] = red_b[lid] + red_b[lid + 128u];
    }
    workgroupBarrier();
    if (lid < 64u) {
        red_a[lid] = red_a[lid] + red_a[lid + 64u];
        red_b[lid] = red_b[lid] + red_b[lid + 64u];
    }
    workgroupBarrier();
    if (lid < 32u) {
        red_a[lid] = red_a[lid] + red_a[lid + 32u];
        red_b[lid] = red_b[lid] + red_b[lid + 32u];
    }
    workgroupBarrier();
    if (lid < 16u) {
        red_a[lid] = red_a[lid] + red_a[lid + 16u];
        red_b[lid] = red_b[lid] + red_b[lid + 16u];
    }
    workgroupBarrier();
    if (lid < 8u) {
        red_a[lid] = red_a[lid] + red_a[lid + 8u];
        red_b[lid] = red_b[lid] + red_b[lid + 8u];
    }
    workgroupBarrier();
    if (lid < 4u) {
        red_a[lid] = red_a[lid] + red_a[lid + 4u];
        red_b[lid] = red_b[lid] + red_b[lid + 4u];
    }
    workgroupBarrier();
    if (lid < 2u) {
        red_a[lid] = red_a[lid] + red_a[lid + 2u];
        red_b[lid] = red_b[lid] + red_b[lid + 2u];
    }
    workgroupBarrier();
    if (lid < 1u) {
        red_a[lid] = red_a[lid] + red_a[lid + 1u];
        red_b[lid] = red_b[lid] + red_b[lid + 1u];
    }
    workgroupBarrier();
}

fn store_partials(lid: u32, wg: u32) {
    if (lid == 0u) {
        partials[2u * wg] = red_a[0];
        partials[2u * wg + 1u] = red_b[0];
    }
}

// Sums the per-workgroup partials with a single workgroup.
fn sum_partials(lid: u32) {
    var a = 0.0;
    var b = 0.0;
    for (var k = lid; k < P.nwg; k = k + WG) {
        a = a + partials[2u * k];
        b = b + partials[2u * k + 1u];
    }
    reduce2(lid, a, b);
}

// x = 0 and r = rhs are set by the host. p = M⁻¹ r; partials of r·M⁻¹r and r·r.
@compute @workgroup_size(256)
fn init(@builtin(global_invocation_id) gid: vec3<u32>, @builtin(local_invocation_id) lid3: vec3<u32>, @builtin(workgroup_id) wid: vec3<u32>) {
    let n = P.n;
    let i = gid.x;
    var a = 0.0;
    var b = 0.0;
    if (i < n) {
        let r = v[2u * n + i];
        let z = v[i] * r;
        v[3u * n + i] = z;
        a = r * z;
        b = r * r;
    }
    reduce2(lid3.x, a, b);
    store_partials(lid3.x, wid.x);
}

@compute @workgroup_size(256)
fn finalize_init(@builtin(local_invocation_id) lid3: vec3<u32>) {
    sum_partials(lid3.x);
    if (lid3.x == 0u) {
        s[0] = red_a[0];
        s[4] = red_b[0];
        s[5] = 0.0;
    }
}

// q = A p and partials of p·q.
@compute @workgroup_size(256)
fn spmv(@builtin(global_invocation_id) gid: vec3<u32>, @builtin(local_invocation_id) lid3: vec3<u32>, @builtin(workgroup_id) wid: vec3<u32>) {
    let n = P.n;
    let i = gid.x;
    var a = 0.0;
    if (i < n) {
        var acc = 0.0;
        let k0 = idx[i];
        let k1 = idx[i + 1u];
        for (var k = k0; k < k1; k = k + 1u) {
            acc = acc + vals[k] * v[3u * n + idx[P.cols_off + k]];
        }
        v[4u * n + i] = acc;
        a = v[3u * n + i] * acc;
    }
    reduce2(lid3.x, a, 0.0);
    store_partials(lid3.x, wid.x);
}

@compute @workgroup_size(256)
fn finalize_alpha(@builtin(local_invocation_id) lid3: vec3<u32>) {
    sum_partials(lid3.x);
    if (lid3.x == 0u) {
        let pq = red_a[0];
        s[1] = pq;
        if (pq > 0.0 && s[0] > 0.0) {
            s[2] = s[0] / pq;
        } else {
            s[2] = 0.0;
            if (s[0] > 0.0) {
                s[5] = 1.0; // breakdown: matrix not positive definite in single precision
            }
        }
    }
}

// x += alpha p, r -= alpha q; partials of r·M⁻¹r and r·r.
@compute @workgroup_size(256)
fn update_xr(@builtin(global_invocation_id) gid: vec3<u32>, @builtin(local_invocation_id) lid3: vec3<u32>, @builtin(workgroup_id) wid: vec3<u32>) {
    let n = P.n;
    let i = gid.x;
    let alpha = s[2];
    var a = 0.0;
    var b = 0.0;
    if (i < n) {
        v[n + i] = v[n + i] + alpha * v[3u * n + i];
        let r = v[2u * n + i] - alpha * v[4u * n + i];
        v[2u * n + i] = r;
        a = r * v[i] * r;
        b = r * r;
    }
    reduce2(lid3.x, a, b);
    store_partials(lid3.x, wid.x);
}

@compute @workgroup_size(256)
fn finalize_beta(@builtin(local_invocation_id) lid3: vec3<u32>) {
    sum_partials(lid3.x);
    if (lid3.x == 0u) {
        let rz_new = red_a[0];
        let rz = s[0];
        if (rz > 0.0) {
            s[3] = rz_new / rz;
        } else {
            s[3] = 0.0;
        }
        s[0] = rz_new;
        s[4] = red_b[0];
    }
}

// p = M⁻¹ r + beta p.
@compute @workgroup_size(256)
fn update_p(@builtin(global_invocation_id) gid: vec3<u32>) {
    let n = P.n;
    let i = gid.x;
    if (i < n) {
        v[3u * n + i] = v[i] * v[2u * n + i] + s[3] * v[3u * n + i];
    }
}
