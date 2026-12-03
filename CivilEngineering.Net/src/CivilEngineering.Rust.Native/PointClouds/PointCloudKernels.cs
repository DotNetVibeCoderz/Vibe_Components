using CivilEngineering.Core.Mathematics;
using CivilEngineering.Rust.Native.Interop;

namespace CivilEngineering.Rust.Native.PointClouds;

/// <summary>
/// Point-cloud kernels. <see cref="VoxelDownsample(ReadOnlySpan{double}, double, SolverBackend)"/> replaces all points that fall in the same
/// cubic voxel by their centroid (the PCL / Open3D <c>VoxelGrid</c> filter). Voxels are indexed from the
/// bounding-box minimum and emitted in order of first occurrence, so results are deterministic and
/// identical between the Rust and managed paths.
/// </summary>
public static class PointCloudKernels
{
    /// <summary>Downsamples interleaved xyz coordinates (m). Returns interleaved xyz centroids.</summary>
    /// <param name="xyz">Interleaved coordinates, length 3 × point count. Points with NaN/∞ are skipped.</param>
    /// <param name="voxelSize">Voxel edge length (m), &gt; 0.</param>
    /// <param name="backend">Implementation to use.</param>
    public static unsafe double[] VoxelDownsample(ReadOnlySpan<double> xyz, double voxelSize, SolverBackend backend = SolverBackend.Auto)
    {
        if (!(voxelSize > 0) || !double.IsFinite(voxelSize)) throw new ArgumentOutOfRangeException(nameof(voxelSize), "Voxel size must be positive and finite.");
        if (xyz.Length % 3 != 0) throw new ArgumentException("Coordinate array length must be a multiple of 3.", nameof(xyz));
        long count = xyz.Length / 3;
        if (count == 0) return [];
        if (!NativeKernels.UseNative(backend)) return Managed(xyz, voxelSize);

        fixed (double* p = xyz)
        {
            long needed = 0;
            int st = NativeMethods.VoxelDownsample(p, count, voxelSize, null, 0, &needed);
            if (st != NativeMethods.StatusBufferTooSmall) NativeKernels.ThrowOnStatus(st, "Voxel downsampling");
            if (needed == 0) return [];
            var output = new double[needed * 3];
            long written = 0;
            fixed (double* o = output)
                NativeKernels.ThrowOnStatus(NativeMethods.VoxelDownsample(p, count, voxelSize, o, needed, &written), "Voxel downsampling");
            return output;
        }
    }

    /// <summary>Downsamples a list of points (m) and returns the voxel centroids.</summary>
    public static Vec3[] VoxelDownsample(IReadOnlyList<Vec3> points, double voxelSize, SolverBackend backend = SolverBackend.Auto)
    {
        ArgumentNullException.ThrowIfNull(points);
        var xyz = new double[points.Count * 3];
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            xyz[3 * i] = p.X; xyz[3 * i + 1] = p.Y; xyz[3 * i + 2] = p.Z;
        }
        var r = VoxelDownsample(xyz, voxelSize, backend);
        var result = new Vec3[r.Length / 3];
        for (int i = 0; i < result.Length; i++) result[i] = new Vec3(r[3 * i], r[3 * i + 1], r[3 * i + 2]);
        return result;
    }

    private static double[] Managed(ReadOnlySpan<double> xyz, double voxel)
    {
        int count = xyz.Length / 3;
        double minx = double.PositiveInfinity, miny = double.PositiveInfinity, minz = double.PositiveInfinity;
        for (int p = 0; p < count; p++)
        {
            double x = xyz[3 * p], y = xyz[3 * p + 1], z = xyz[3 * p + 2];
            if (!(double.IsFinite(x) && double.IsFinite(y) && double.IsFinite(z))) continue;
            minx = Math.Min(minx, x); miny = Math.Min(miny, y); minz = Math.Min(minz, z);
        }
        if (!double.IsFinite(minx)) return [];
        double inv = 1.0 / voxel;
        var index = new Dictionary<(long, long, long), int>(count / 4 + 16);
        var sums = new List<(double X, double Y, double Z, double N)>();
        for (int p = 0; p < count; p++)
        {
            double x = xyz[3 * p], y = xyz[3 * p + 1], z = xyz[3 * p + 2];
            if (!(double.IsFinite(x) && double.IsFinite(y) && double.IsFinite(z))) continue;
            var key = ((long)Math.Floor((x - minx) * inv), (long)Math.Floor((y - miny) * inv), (long)Math.Floor((z - minz) * inv));
            if (!index.TryGetValue(key, out int slot))
            {
                slot = sums.Count;
                index.Add(key, slot);
                sums.Add((0, 0, 0, 0));
            }
            var s = sums[slot];
            sums[slot] = (s.X + x, s.Y + y, s.Z + z, s.N + 1);
        }
        var output = new double[sums.Count * 3];
        for (int i = 0; i < sums.Count; i++)
        {
            var s = sums[i];
            output[3 * i] = s.X / s.N; output[3 * i + 1] = s.Y / s.N; output[3 * i + 2] = s.Z / s.N;
        }
        return output;
    }
}
