//! DEM terrain derivatives: slope, aspect and hillshade with Horn's (1981) 3x3 finite difference,
//! the method used by ArcGIS and GDAL `gdaldem`. Rows are processed in parallel with scoped threads.
//!
//! Grid layout: row-major, row 0 is the northern edge, column 0 the western edge. Edge cells reuse
//! the nearest interior value (clamped window). No-data neighbours are replaced by the centre value;
//! a no-data centre yields NaN in every output.

/// Inputs of a slope / hillshade run.
#[derive(Clone, Copy, Debug)]
pub struct TerrainParams {
    pub rows: usize,
    pub cols: usize,
    pub cell_x: f64,
    pub cell_y: f64,
    pub z_factor: f64,
    pub azimuth_deg: f64,
    pub altitude_deg: f64,
    pub nodata: Option<f64>,
}

#[inline]
fn is_nodata(v: f64, nodata: Option<f64>) -> bool {
    v.is_nan() || matches!(nodata, Some(nd) if v == nd)
}

/// Computes one cell. Returns (slope_deg, aspect_deg, hillshade 0..255).
#[inline]
pub fn cell(z: &[f64], p: &TerrainParams, r: usize, c: usize) -> (f64, f64, f64) {
    let cols = p.cols;
    let e = z[r * cols + c];
    if is_nodata(e, p.nodata) {
        return (f64::NAN, f64::NAN, f64::NAN);
    }
    let rn = if r > 0 { r - 1 } else { r };
    let rs = if r + 1 < p.rows { r + 1 } else { r };
    let cw = if c > 0 { c - 1 } else { c };
    let ce = if c + 1 < cols { c + 1 } else { c };
    let get = |rr: usize, cc: usize| -> f64 {
        let v = z[rr * cols + cc];
        if is_nodata(v, p.nodata) { e } else { v }
    };
    let (a, b, cc_) = (get(rn, cw), get(rn, c), get(rn, ce));
    let (d, f) = (get(r, cw), get(r, ce));
    let (g, h, i) = (get(rs, cw), get(rs, c), get(rs, ce));

    let dzdx = ((cc_ + 2.0 * f + i) - (a + 2.0 * d + g)) / (8.0 * p.cell_x);
    let dzdy = ((g + 2.0 * h + i) - (a + 2.0 * b + cc_)) / (8.0 * p.cell_y);
    let slope = (p.z_factor * (dzdx * dzdx + dzdy * dzdy).sqrt()).atan();

    // Compass aspect (degrees clockwise from north), -1 for flat cells (ArcGIS convention).
    let aspect_deg = if dzdx == 0.0 && dzdy == 0.0 {
        -1.0
    } else {
        let a = dzdy.atan2(-dzdx).to_degrees();
        if a < 0.0 {
            90.0 - a
        } else if a > 90.0 {
            360.0 - a + 90.0
        } else {
            90.0 - a
        }
    };

    // Mathematical aspect for the illumination model.
    let aspect_rad = if dzdx != 0.0 {
        let mut a = dzdy.atan2(-dzdx);
        if a < 0.0 {
            a += 2.0 * std::f64::consts::PI;
        }
        a
    } else if dzdy > 0.0 {
        std::f64::consts::FRAC_PI_2
    } else if dzdy < 0.0 {
        2.0 * std::f64::consts::PI - std::f64::consts::FRAC_PI_2
    } else {
        0.0
    };
    let zenith = (90.0 - p.altitude_deg).to_radians();
    let mut az_math = 360.0 - p.azimuth_deg + 90.0;
    if az_math >= 360.0 {
        az_math -= 360.0;
    }
    let az = az_math.to_radians();
    let mut hs = 255.0 * (zenith.cos() * slope.cos() + zenith.sin() * slope.sin() * (az - aspect_rad).cos());
    if hs < 0.0 {
        hs = 0.0;
    }
    (slope.to_degrees(), aspect_deg, hs)
}

fn split<'a>(buf: Option<&'a mut [f64]>, chunk: usize, count: usize) -> Vec<Option<&'a mut [f64]>> {
    match buf {
        Some(b) => b.chunks_mut(chunk).map(Some).collect(),
        None => (0..count).map(|_| None).collect(),
    }
}

/// Fills the requested outputs (each `rows * cols`, any may be `None`).
pub fn slope_aspect_hillshade(
    z: &[f64],
    p: &TerrainParams,
    slope: Option<&mut [f64]>,
    aspect: Option<&mut [f64]>,
    hillshade: Option<&mut [f64]>,
) {
    let (rows, cols) = (p.rows, p.cols);
    if rows == 0 || cols == 0 {
        return;
    }
    let threads = std::thread::available_parallelism().map(|t| t.get()).unwrap_or(1);
    let threads = if rows * cols < 65_536 { 1 } else { threads.min(rows) };
    let rows_per = (rows + threads - 1) / threads;
    let chunk = rows_per * cols;
    let count = (rows + rows_per - 1) / rows_per;
    let s = split(slope, chunk, count);
    let a = split(aspect, chunk, count);
    let h = split(hillshade, chunk, count);

    let work = |r0: usize, mut so: Option<&mut [f64]>, mut ao: Option<&mut [f64]>, mut ho: Option<&mut [f64]>| {
        let r1 = (r0 + rows_per).min(rows);
        for r in r0..r1 {
            for c in 0..cols {
                let (sv, av, hv) = cell(z, p, r, c);
                let k = (r - r0) * cols + c;
                if let Some(o) = so.as_deref_mut() {
                    o[k] = sv;
                }
                if let Some(o) = ao.as_deref_mut() {
                    o[k] = av;
                }
                if let Some(o) = ho.as_deref_mut() {
                    o[k] = hv;
                }
            }
        }
    };

    if count == 1 {
        let mut s = s;
        let mut a = a;
        let mut h = h;
        work(0, s.pop().flatten(), a.pop().flatten(), h.pop().flatten());
        return;
    }
    std::thread::scope(|scope| {
        for (idx, ((so, ao), ho)) in s.into_iter().zip(a).zip(h).enumerate() {
            let work = &work;
            scope.spawn(move || work(idx * rows_per, so, ao, ho));
        }
    });
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn plane_slope_and_aspect() {
        // z = 0.5 x rising to the east: slope atan(0.5), aspect 270 (faces west, downhill).
        let (rows, cols) = (5, 6);
        let mut z = vec![0.0; rows * cols];
        for r in 0..rows {
            for c in 0..cols {
                z[r * cols + c] = 0.5 * c as f64 * 10.0;
            }
        }
        let p = TerrainParams { rows, cols, cell_x: 10.0, cell_y: 10.0, z_factor: 1.0, azimuth_deg: 315.0, altitude_deg: 45.0, nodata: None };
        let (s, a, _) = cell(&z, &p, 2, 2);
        assert!((s - 0.5f64.atan().to_degrees()).abs() < 1e-9);
        assert!((a - 270.0).abs() < 1e-9);
    }
}
