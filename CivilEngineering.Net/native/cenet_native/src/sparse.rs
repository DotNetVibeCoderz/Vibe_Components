//! Sparse symmetric positive-definite direct solver.
//!
//! Pipeline: symmetric adjacency graph from the CSR pattern, reverse Cuthill-McKee
//! (George-Liu pseudo-peripheral start nodes) to shrink the envelope, then a row-oriented
//! envelope (skyline / profile) Cholesky factorisation `P A P^T = L L^T`. Fill-in is confined to
//! the envelope, which is what makes the method attractive for banded FEM stiffness matrices.
//!
//! The managed fallback in `CivilEngineering.Rust.Native` implements exactly the same algorithm
//! (same tie-breaking), so both back ends produce the same permutation and agree to round-off.

use std::fmt;

/// Factorisation failure.
#[derive(Debug, Clone, PartialEq)]
pub enum SolveError {
    /// Inconsistent CSR input (index out of range, non-monotone row pointers, ...).
    InvalidInput(&'static str),
    /// Matrix not positive definite; the index is the failing equation in the ORIGINAL numbering.
    NotPositiveDefinite(usize),
}

impl fmt::Display for SolveError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            SolveError::InvalidInput(m) => write!(f, "invalid input: {m}"),
            SolveError::NotPositiveDefinite(i) => write!(f, "matrix not positive definite at equation {i}"),
        }
    }
}

/// Validates a CSR structure of an n x n matrix.
pub fn validate_csr(n: usize, row_ptr: &[i32], col_idx: &[i32], values: &[f64]) -> Result<(), SolveError> {
    if row_ptr.len() != n + 1 {
        return Err(SolveError::InvalidInput("row_ptr length must be n + 1"));
    }
    if row_ptr[0] != 0 {
        return Err(SolveError::InvalidInput("row_ptr[0] must be 0"));
    }
    for i in 0..n {
        if row_ptr[i + 1] < row_ptr[i] {
            return Err(SolveError::InvalidInput("row_ptr must be non-decreasing"));
        }
    }
    let nnz = row_ptr[n] as usize;
    if col_idx.len() < nnz || values.len() < nnz {
        return Err(SolveError::InvalidInput("col_idx/values shorter than row_ptr[n]"));
    }
    for &c in &col_idx[..nnz] {
        if c < 0 || c as usize >= n {
            return Err(SolveError::InvalidInput("column index out of range"));
        }
    }
    Ok(())
}

/// Symmetric adjacency structure (diagonal excluded, duplicates removed, neighbours sorted).
struct Graph {
    ptr: Vec<usize>,
    adj: Vec<usize>,
}

impl Graph {
    fn build(n: usize, row_ptr: &[i32], col_idx: &[i32]) -> Graph {
        let mut count = vec![0usize; n + 1];
        for i in 0..n {
            for k in row_ptr[i] as usize..row_ptr[i + 1] as usize {
                let j = col_idx[k] as usize;
                if j != i {
                    count[i + 1] += 1;
                    count[j + 1] += 1;
                }
            }
        }
        for i in 0..n {
            count[i + 1] += count[i];
        }
        let mut fill = count.clone();
        let mut adj = vec![0usize; count[n]];
        for i in 0..n {
            for k in row_ptr[i] as usize..row_ptr[i + 1] as usize {
                let j = col_idx[k] as usize;
                if j != i {
                    adj[fill[i]] = j;
                    fill[i] += 1;
                    adj[fill[j]] = i;
                    fill[j] += 1;
                }
            }
        }
        // Sort and deduplicate each list, compacting in place.
        let mut ptr = vec![0usize; n + 1];
        let mut write = 0usize;
        for i in 0..n {
            let (s, e) = (count[i], count[i + 1]);
            adj[s..e].sort_unstable();
            ptr[i] = write;
            let mut last = usize::MAX;
            for k in s..e {
                let v = adj[k];
                if v != last {
                    adj[write] = v;
                    write += 1;
                    last = v;
                }
            }
        }
        ptr[n] = write;
        adj.truncate(write);
        Graph { ptr, adj }
    }

    #[inline]
    fn neighbours(&self, i: usize) -> &[usize] {
        &self.adj[self.ptr[i]..self.ptr[i + 1]]
    }

    #[inline]
    fn degree(&self, i: usize) -> usize {
        self.ptr[i + 1] - self.ptr[i]
    }
}

/// Breadth-first level structure from `root` over nodes not yet numbered.
/// Returns (number of levels, nodes of the last level).
fn level_structure(
    g: &Graph,
    root: usize,
    numbered: &[bool],
    stamp: &mut [usize],
    mark: usize,
    queue: &mut Vec<usize>,
) -> (usize, Vec<usize>) {
    queue.clear();
    queue.push(root);
    stamp[root] = mark;
    let mut level_start = 0usize;
    let mut levels = 0usize;
    let mut last_level: Vec<usize> = Vec::new();
    while level_start < queue.len() {
        let level_end = queue.len();
        levels += 1;
        last_level.clear();
        last_level.extend_from_slice(&queue[level_start..level_end]);
        for qi in level_start..level_end {
            let v = queue[qi];
            for &w in g.neighbours(v) {
                if !numbered[w] && stamp[w] != mark {
                    stamp[w] = mark;
                    queue.push(w);
                }
            }
        }
        level_start = level_end;
    }
    (levels, last_level)
}

/// Reverse Cuthill-McKee ordering. Returns `perm` with `perm[new] = old`.
pub fn reverse_cuthill_mckee(n: usize, row_ptr: &[i32], col_idx: &[i32]) -> Vec<usize> {
    let g = Graph::build(n, row_ptr, col_idx);
    let mut numbered = vec![false; n];
    let mut stamp = vec![usize::MAX; n];
    let mut mark = 0usize;
    let mut queue: Vec<usize> = Vec::with_capacity(n);
    let mut order: Vec<usize> = Vec::with_capacity(n);
    let mut candidates: Vec<usize> = Vec::new();

    for seed in 0..n {
        if numbered[seed] {
            continue;
        }
        // George-Liu pseudo-peripheral node search.
        let mut root = seed;
        let (mut nlev, mut last) = level_structure(&g, root, &numbered, &mut stamp, mark, &mut queue);
        mark += 1;
        loop {
            let mut best = last[0];
            for &v in &last {
                let (dv, db) = (g.degree(v), g.degree(best));
                if dv < db || (dv == db && v < best) {
                    best = v;
                }
            }
            let (nl, ll) = level_structure(&g, best, &numbered, &mut stamp, mark, &mut queue);
            mark += 1;
            if nl > nlev {
                root = best;
                nlev = nl;
                last = ll;
            } else {
                break;
            }
        }
        // Cuthill-McKee breadth-first numbering, neighbours by increasing degree then index.
        let head = order.len();
        order.push(root);
        numbered[root] = true;
        let mut qi = head;
        while qi < order.len() {
            let v = order[qi];
            qi += 1;
            candidates.clear();
            for &w in g.neighbours(v) {
                if !numbered[w] {
                    numbered[w] = true;
                    candidates.push(w);
                }
            }
            candidates.sort_unstable_by(|&a, &b| g.degree(a).cmp(&g.degree(b)).then(a.cmp(&b)));
            order.extend_from_slice(&candidates);
        }
    }
    order.reverse();
    order
}

/// First stored column of each row of the lower triangle under permutation `inv` (old -> new).
fn envelope_first(n: usize, row_ptr: &[i32], col_idx: &[i32], inv: &[usize]) -> Vec<usize> {
    let mut first: Vec<usize> = (0..n).collect();
    for r in 0..n {
        for k in row_ptr[r] as usize..row_ptr[r + 1] as usize {
            let c = col_idx[k] as usize;
            let (a, b) = (inv[r], inv[c]);
            let (i, j) = if a >= b { (a, b) } else { (b, a) };
            if j < first[i] {
                first[i] = j;
            }
        }
    }
    first
}

/// Profile (envelope) Cholesky factor of a permuted SPD matrix.
pub struct SkylineFactor {
    n: usize,
    /// perm[new] = old
    perm: Vec<usize>,
    /// first[i]: first stored column of row i (new numbering)
    first: Vec<usize>,
    /// start[i]: offset of L[i, first[i]] in `data`; L[i, i] is at start[i] + i - first[i]
    start: Vec<usize>,
    data: Vec<f64>,
}

impl SkylineFactor {
    /// Factorises the symmetric matrix given in CSR. Entries with `col > row` are ignored, so pass
    /// either the full symmetric matrix or its lower triangle.
    pub fn factor(n: usize, row_ptr: &[i32], col_idx: &[i32], values: &[f64], reorder: bool) -> Result<SkylineFactor, SolveError> {
        validate_csr(n, row_ptr, col_idx, values)?;
        let identity: Vec<usize> = (0..n).collect();
        let mut perm = identity.clone();
        let mut first = envelope_first(n, row_ptr, col_idx, &identity);
        if reorder && n > 2 {
            let p = reverse_cuthill_mckee(n, row_ptr, col_idx);
            let mut inv = vec![0usize; n];
            for (new, &old) in p.iter().enumerate() {
                inv[old] = new;
            }
            let f2 = envelope_first(n, row_ptr, col_idx, &inv);
            let env_id: usize = first.iter().enumerate().map(|(i, &f)| i - f).sum();
            let env_rcm: usize = f2.iter().enumerate().map(|(i, &f)| i - f).sum();
            if env_rcm < env_id {
                perm = p;
                first = f2;
            }
        }
        let mut inv = vec![0usize; n];
        for (new, &old) in perm.iter().enumerate() {
            inv[old] = new;
        }
        let mut start = vec![0usize; n + 1];
        for i in 0..n {
            start[i + 1] = start[i] + (i - first[i]) + 1;
        }
        let mut data = vec![0.0f64; start[n]];
        for r in 0..n {
            for k in row_ptr[r] as usize..row_ptr[r + 1] as usize {
                let c = col_idx[k] as usize;
                if c > r {
                    continue;
                }
                let (a, b) = (inv[r], inv[c]);
                let (i, j) = if a >= b { (a, b) } else { (b, a) };
                data[start[i] + j - first[i]] += values[k];
            }
        }
        let mut f = SkylineFactor { n, perm, first, start, data };
        f.factorise()?;
        Ok(f)
    }

    fn factorise(&mut self) -> Result<(), SolveError> {
        let n = self.n;
        for i in 0..n {
            let fi = self.first[i];
            let bi = self.start[i] - fi; // L[i, j] lives at data[bi + j]
            for j in fi..i {
                let fj = self.first[j];
                let bj = self.start[j] - fj;
                let k0 = fi.max(fj);
                let s = self.data[bi + j] - dot(&self.data[bi + k0..bi + j], &self.data[bj + k0..bj + j]);
                self.data[bi + j] = s / self.data[bj + j];
            }
            let aii = self.data[bi + i];
            let row = &self.data[bi + fi..bi + i];
            let d = aii - dot(row, row);
            if !(aii > 0.0) || !(d > 1e-12 * aii) || !d.is_finite() {
                return Err(SolveError::NotPositiveDefinite(self.perm[i]));
            }
            self.data[bi + i] = d.sqrt();
        }
        Ok(())
    }

    pub fn n(&self) -> usize {
        self.n
    }

    /// Number of stored factor entries (envelope + diagonal).
    pub fn profile(&self) -> usize {
        self.data.len()
    }

    pub fn permutation(&self) -> &[usize] {
        &self.perm
    }

    /// Solves A x = b for one right-hand side (original numbering).
    pub fn solve(&self, b: &[f64], x: &mut [f64]) {
        let n = self.n;
        let mut y = vec![0.0f64; n];
        for i in 0..n {
            y[i] = b[self.perm[i]];
        }
        // Forward: L y = P b
        for i in 0..n {
            let fi = self.first[i];
            let bi = self.start[i] - fi;
            let s = y[i] - dot(&self.data[bi + fi..bi + i], &y[fi..i]);
            y[i] = s / self.data[bi + i];
        }
        // Backward: L^T z = y (column sweep over stored rows)
        for i in (0..n).rev() {
            let fi = self.first[i];
            let bi = self.start[i] - fi;
            let xi = y[i] / self.data[bi + i];
            y[i] = xi;
            let row = &self.data[bi + fi..bi + i];
            for (k, &l) in row.iter().enumerate() {
                y[fi + k] -= l * xi;
            }
        }
        for i in 0..n {
            x[self.perm[i]] = y[i];
        }
    }

    /// Solves for `nrhs` column-major right-hand sides, in parallel when worthwhile.
    pub fn solve_many(&self, b: &[f64], x: &mut [f64], nrhs: usize) {
        let n = self.n;
        if n == 0 || nrhs == 0 {
            return;
        }
        let threads = std::thread::available_parallelism().map(|t| t.get()).unwrap_or(1);
        if nrhs < 4 || threads < 2 || self.data.len() * nrhs < 200_000 {
            for c in 0..nrhs {
                self.solve(&b[c * n..(c + 1) * n], &mut x[c * n..(c + 1) * n]);
            }
            return;
        }
        let per = (nrhs + threads - 1) / threads;
        std::thread::scope(|scope| {
            for (chunk_index, xs) in x[..n * nrhs].chunks_mut(per * n).enumerate() {
                let c0 = chunk_index * per;
                scope.spawn(move || {
                    let cols = xs.len() / n;
                    for c in 0..cols {
                        let col = c0 + c;
                        self.solve(&b[col * n..(col + 1) * n], &mut xs[c * n..(c + 1) * n]);
                    }
                });
            }
        });
    }
}

/// Plain left-to-right dot product. Kept sequential so that the managed fallback, which uses the
/// same summation order, reproduces the native result bit for bit.
#[inline]
fn dot(a: &[f64], b: &[f64]) -> f64 {
    let mut s = 0.0;
    for (x, y) in a.iter().zip(b.iter()) {
        s += x * y;
    }
    s
}

#[cfg(test)]
mod tests {
    use super::*;

    fn laplacian_1d(n: usize) -> (Vec<i32>, Vec<i32>, Vec<f64>) {
        let mut rp = vec![0i32];
        let mut ci = Vec::new();
        let mut v = Vec::new();
        for i in 0..n {
            if i > 0 {
                ci.push((i - 1) as i32);
                v.push(-1.0);
            }
            ci.push(i as i32);
            v.push(2.0);
            if i + 1 < n {
                ci.push((i + 1) as i32);
                v.push(-1.0);
            }
            rp.push(ci.len() as i32);
        }
        (rp, ci, v)
    }

    #[test]
    fn solves_tridiagonal() {
        let n = 50;
        let (rp, ci, v) = laplacian_1d(n);
        let f = SkylineFactor::factor(n, &rp, &ci, &v, true).unwrap();
        let b = vec![1.0; n];
        let mut x = vec![0.0; n];
        f.solve(&b, &mut x);
        // Discrete -u'' = 1 with zero boundary values: x_i = (i+1)(n-i)/2
        for i in 0..n {
            let exact = ((i + 1) * (n - i)) as f64 / 2.0;
            assert!((x[i] - exact).abs() < 1e-8 * exact.max(1.0));
        }
    }

    #[test]
    fn detects_singular() {
        let rp = vec![0, 2, 4];
        let ci = vec![0, 1, 0, 1];
        let v = vec![1.0, 1.0, 1.0, 1.0];
        let r = SkylineFactor::factor(2, &rp, &ci, &v, false);
        assert_eq!(r.err(), Some(SolveError::NotPositiveDefinite(1)));
    }
}
