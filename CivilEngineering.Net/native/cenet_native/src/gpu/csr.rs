//! Double-precision CSR helpers used by the GPU solver's refinement loop (CPU side).

/// Full symmetric matrix in CSR (both triangles, sorted columns, duplicates summed).
pub struct SymmetricCsr {
    pub n: usize,
    pub row_ptr: Vec<usize>,
    pub cols: Vec<u32>,
    pub vals: Vec<f64>,
}

impl SymmetricCsr {
    /// Builds the full matrix from CSR input that holds either the full symmetric matrix or its
    /// lower triangle. Entries above the diagonal are ignored (the same convention as the
    /// direct solver), and the lower triangle is mirrored.
    pub fn from_lower(n: usize, row_ptr: &[i32], col_idx: &[i32], values: &[f64]) -> SymmetricCsr {
        let mut count = vec![0usize; n + 1];
        for r in 0..n {
            for k in row_ptr[r] as usize..row_ptr[r + 1] as usize {
                let c = col_idx[k] as usize;
                if c > r {
                    continue;
                }
                count[r + 1] += 1;
                if c != r {
                    count[c + 1] += 1;
                }
            }
        }
        for i in 0..n {
            count[i + 1] += count[i];
        }
        let mut fill = count.clone();
        let mut entries: Vec<(u32, f64)> = vec![(0, 0.0); count[n]];
        for r in 0..n {
            for k in row_ptr[r] as usize..row_ptr[r + 1] as usize {
                let c = col_idx[k] as usize;
                if c > r {
                    continue;
                }
                let v = values[k];
                entries[fill[r]] = (c as u32, v);
                fill[r] += 1;
                if c != r {
                    entries[fill[c]] = (r as u32, v);
                    fill[c] += 1;
                }
            }
        }
        let mut rp = vec![0usize; n + 1];
        let mut cols = Vec::with_capacity(entries.len());
        let mut vals = Vec::with_capacity(entries.len());
        for i in 0..n {
            let row = &mut entries[count[i]..count[i + 1]];
            row.sort_unstable_by_key(|e| e.0);
            let mut last = u32::MAX;
            for &(c, v) in row.iter() {
                if c == last {
                    *vals.last_mut().unwrap() += v;
                } else {
                    cols.push(c);
                    vals.push(v);
                    last = c;
                }
            }
            rp[i + 1] = cols.len();
        }
        SymmetricCsr { n, row_ptr: rp, cols, vals }
    }

    pub fn nnz(&self) -> usize {
        self.vals.len()
    }

    /// Diagonal entries (zero where absent).
    pub fn diagonal(&self) -> Vec<f64> {
        let mut d = vec![0.0; self.n];
        for i in 0..self.n {
            for k in self.row_ptr[i]..self.row_ptr[i + 1] {
                if self.cols[k] as usize == i {
                    d[i] = self.vals[k];
                }
            }
        }
        d
    }

    /// r = b - A x, in parallel over row blocks for large matrices.
    pub fn residual(&self, b: &[f64], x: &[f64], r: &mut [f64]) {
        let n = self.n;
        let threads = std::thread::available_parallelism().map(|t| t.get()).unwrap_or(1);
        let body = |rows: std::ops::Range<usize>, out: &mut [f64]| {
            for (o, i) in out.iter_mut().zip(rows) {
                let mut s = 0.0;
                for k in self.row_ptr[i]..self.row_ptr[i + 1] {
                    s += self.vals[k] * x[self.cols[k] as usize];
                }
                *o = b[i] - s;
            }
        };
        if threads < 2 || self.nnz() < 200_000 {
            body(0..n, &mut r[..n]);
            return;
        }
        let per = (n + threads - 1) / threads;
        std::thread::scope(|scope| {
            for (c, out) in r[..n].chunks_mut(per).enumerate() {
                let start = c * per;
                let len = out.len();
                let body = &body;
                scope.spawn(move || body(start..start + len, out));
            }
        });
    }
}

/// Euclidean norm.
pub fn norm2(v: &[f64]) -> f64 {
    v.iter().map(|a| a * a).sum::<f64>().sqrt()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn mirrors_lower_triangle() {
        // [[4,1],[1,3]] given as lower triangle only
        let a = SymmetricCsr::from_lower(2, &[0, 1, 3], &[0, 0, 1], &[4.0, 1.0, 3.0]);
        assert_eq!(a.row_ptr, vec![0, 2, 4]);
        assert_eq!(a.cols, vec![0, 1, 0, 1]);
        assert_eq!(a.vals, vec![4.0, 1.0, 1.0, 3.0]);
        let mut r = vec![0.0; 2];
        a.residual(&[5.0, 4.0], &[1.0, 1.0], &mut r);
        assert_eq!(r, vec![0.0, 0.0]);
    }
}
