// D2Q9 lattice Boltzmann, BGK collision with Smagorinsky eddy viscosity, push streaming.
// Same scheme, boundary conditions and memory layout (f[q * n + y * nx + x]) as
// CivilEngineering.Environment.Wind.LatticeBoltzmann2D: equilibrium velocity inlet at x = 0,
// zero-gradient outlet at x = nx - 1, free-slip walls at y = 0 and y = ny - 1, half-way
// bounce-back at solid cells. Every write target is unique, so the scatter needs no atomics.

struct LbmParams {
    nx: u32,
    ny: u32,
    n: u32,
    pad0: u32,
    tau0: f32,
    cs2: f32,
    u0: f32,
    pad1: f32,
};

@group(0) @binding(0) var<storage, read> solid: array<u32>;
@group(0) @binding(1) var<storage, read> f: array<f32>;
@group(0) @binding(2) var<storage, read_write> g: array<f32>;
@group(0) @binding(3) var<storage, read_write> m: array<f32>;
@group(0) @binding(4) var<uniform> L: LbmParams;

var<private> CX: array<i32, 9> = array<i32, 9>(0, 1, 0, -1, 0, 1, -1, -1, 1);
var<private> CY: array<i32, 9> = array<i32, 9>(0, 0, 1, 0, -1, 1, 1, -1, -1);
var<private> WQ: array<f32, 9> = array<f32, 9>(0.44444445, 0.11111111, 0.11111111, 0.11111111, 0.11111111,
                                               0.027777778, 0.027777778, 0.027777778, 0.027777778);
var<private> OPP: array<u32, 9> = array<u32, 9>(0u, 3u, 4u, 1u, 2u, 7u, 8u, 5u, 6u);
var<private> MIRY: array<u32, 9> = array<u32, 9>(0u, 1u, 4u, 3u, 2u, 8u, 7u, 6u, 5u);

fn equilibrium(q: u32, rho: f32, ux: f32, uy: f32) -> f32 {
    let cu = 3.0 * (f32(CX[q]) * ux + f32(CY[q]) * uy);
    let usq = 1.5 * (ux * ux + uy * uy);
    return WQ[q] * rho * (1.0 + cu + 0.5 * cu * cu - usq);
}

@compute @workgroup_size(16, 16)
fn collide_stream(@builtin(global_invocation_id) gid: vec3<u32>) {
    let nx = L.nx;
    let ny = L.ny;
    let n = L.n;
    let x = gid.x;
    let y = gid.y;
    if (x >= nx || y >= ny) {
        return;
    }
    let idx = y * nx + x;
    if (solid[idx] != 0u) {
        return;
    }
    var fl: array<f32, 9>;
    var rho = 0.0;
    var mx = 0.0;
    var my = 0.0;
    for (var q = 0u; q < 9u; q = q + 1u) {
        let v = f[q * n + idx];
        fl[q] = v;
        rho = rho + v;
        mx = mx + f32(CX[q]) * v;
        my = my + f32(CY[q]) * v;
    }
    let ux = mx / rho;
    let uy = my / rho;

    var tau = L.tau0;
    if (L.cs2 > 0.0) {
        var pxx = 0.0;
        var pyy = 0.0;
        var pxy = 0.0;
        for (var q = 1u; q < 9u; q = q + 1u) {
            let neq = fl[q] - equilibrium(q, rho, ux, uy);
            let cx = f32(CX[q]);
            let cy = f32(CY[q]);
            pxx = pxx + cx * cx * neq;
            pyy = pyy + cy * cy * neq;
            pxy = pxy + cx * cy * neq;
        }
        let qn = sqrt(pxx * pxx + pyy * pyy + 2.0 * pxy * pxy);
        tau = 0.5 * (L.tau0 + sqrt(L.tau0 * L.tau0 + 18.0 * sqrt(2.0) * L.cs2 * qn / rho));
    }
    let omega = 1.0 / tau;

    for (var q = 0u; q < 9u; q = q + 1u) {
        let post = fl[q] - omega * (fl[q] - equilibrium(q, rho, ux, uy));
        let xd = i32(x) + CX[q];
        var yd = i32(y) + CY[q];
        var qd = q;
        if (yd < 0 || yd >= i32(ny)) {
            yd = i32(y);
            qd = MIRY[q];
        }
        if (xd < 0 || xd >= i32(nx)) {
            continue;
        }
        let didx = u32(yd) * nx + u32(xd);
        if (solid[didx] != 0u) {
            g[OPP[q] * n + idx] = post;
        } else {
            g[qd * n + didx] = post;
        }
    }
}

@compute @workgroup_size(64)
fn inlet_outlet(@builtin(global_invocation_id) gid: vec3<u32>) {
    let y = gid.x;
    if (y >= L.ny) {
        return;
    }
    let n = L.n;
    let inlet = y * L.nx;
    let outlet = inlet + L.nx - 1u;
    let inner = outlet - 1u;
    for (var q = 0u; q < 9u; q = q + 1u) {
        g[q * n + inlet] = equilibrium(q, 1.0, L.u0, 0.0);
        g[q * n + outlet] = g[q * n + inner];
    }
}

// Density and velocity of the state bound as `f` into m = [rho | ux | uy] (zero in solids).
@compute @workgroup_size(256)
fn macroscopic(@builtin(global_invocation_id) gid: vec3<u32>, @builtin(num_workgroups) nwg: vec3<u32>) {
    let n = L.n;
    let i = gid.x + gid.y * nwg.x * 256u;
    if (i >= n) {
        return;
    }
    var rho = 0.0;
    var mx = 0.0;
    var my = 0.0;
    if (solid[i] == 0u) {
        for (var q = 0u; q < 9u; q = q + 1u) {
            let v = f[q * n + i];
            rho = rho + v;
            mx = mx + f32(CX[q]) * v;
            my = my + f32(CY[q]) * v;
        }
        m[i] = rho;
        m[n + i] = mx / rho;
        m[2u * n + i] = my / rho;
    } else {
        m[i] = 0.0;
        m[n + i] = 0.0;
        m[2u * n + i] = 0.0;
    }
}
