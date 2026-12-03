//! Voxel-grid point-cloud downsampling: every occupied voxel is replaced by the centroid of its
//! points. Voxels are indexed from the bounding-box minimum, and output order is the order in which
//! voxels are first encountered, so the result is deterministic (and identical to the managed path).

use std::collections::HashMap;

/// Returns interleaved xyz centroids (one per occupied voxel). Points with a non-finite coordinate
/// are skipped. `voxel` must be positive.
pub fn voxel_downsample(xyz: &[f64], voxel: f64) -> Vec<f64> {
    let count = xyz.len() / 3;
    let (mut minx, mut miny, mut minz) = (f64::INFINITY, f64::INFINITY, f64::INFINITY);
    for p in 0..count {
        let (x, y, z) = (xyz[3 * p], xyz[3 * p + 1], xyz[3 * p + 2]);
        if !(x.is_finite() && y.is_finite() && z.is_finite()) {
            continue;
        }
        minx = minx.min(x);
        miny = miny.min(y);
        minz = minz.min(z);
    }
    if !minx.is_finite() {
        return Vec::new();
    }
    let inv = 1.0 / voxel;
    let mut index: HashMap<(i64, i64, i64), usize> = HashMap::with_capacity(count / 4 + 16);
    let mut sums: Vec<[f64; 4]> = Vec::new();
    for p in 0..count {
        let (x, y, z) = (xyz[3 * p], xyz[3 * p + 1], xyz[3 * p + 2]);
        if !(x.is_finite() && y.is_finite() && z.is_finite()) {
            continue;
        }
        let key = (
            ((x - minx) * inv).floor() as i64,
            ((y - miny) * inv).floor() as i64,
            ((z - minz) * inv).floor() as i64,
        );
        let next = sums.len();
        let slot = *index.entry(key).or_insert(next);
        if slot == next {
            sums.push([0.0; 4]);
        }
        let s = &mut sums[slot];
        s[0] += x;
        s[1] += y;
        s[2] += z;
        s[3] += 1.0;
    }
    let mut out = Vec::with_capacity(sums.len() * 3);
    for s in &sums {
        out.push(s[0] / s[3]);
        out.push(s[1] / s[3]);
        out.push(s[2] / s[3]);
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn merges_points_in_same_voxel() {
        let pts = [0.1, 0.1, 0.1, 0.3, 0.3, 0.3, 1.5, 0.1, 0.1];
        let out = voxel_downsample(&pts, 1.0);
        assert_eq!(out.len(), 6);
        assert!((out[0] - 0.2).abs() < 1e-12);
        assert!((out[3] - 1.5).abs() < 1e-12);
    }
}
