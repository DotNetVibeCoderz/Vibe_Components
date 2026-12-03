using CivilEngineering.Core.Mathematics;

namespace CivilEngineering.Core.Tests;

public class MathematicsTests
{
    [Fact]
    public void Cross_product_follows_right_hand_rule()
    {
        Assert.Equal(Vec3.UnitZ, Vec3.Cross(Vec3.UnitX, Vec3.UnitY));
    }

    [Fact]
    public void Affine_inverse_round_trips()
    {
        var m = Mat4.Translation(new Vec3(5, -2, 3)) * Mat4.RotationZ(0.7) * Mat4.Scale(2);
        var p = new Vec3(1.5, 2.5, -4);
        var back = m.InverseAffine().TransformPoint(m.TransformPoint(p));
        Assert.True(back.ApproximatelyEquals(p, 1e-9));
    }

    [Fact]
    public void Angle_dms_round_trip()
    {
        var a = Angle.FromDms(-6, 12, 30);
        var (d, m, s) = a.ToDms();
        Assert.Equal((-6, 12), (d, m));
        Assert.Equal(30, s, 6);
    }

    private static DenseMatrix Spd() => DenseMatrix.FromRows(new double[,]
    {
        { 4, 1, 0 },
        { 1, 3, 1 },
        { 0, 1, 2 },
    });

    [Fact]
    public void Cholesky_and_lu_agree()
    {
        double[] b = [1, 2, 3];
        var x1 = LinearSolvers.SolveCholesky(Spd(), b);
        var x2 = LinearSolvers.SolveLu(Spd(), b);
        for (int i = 0; i < 3; i++) Assert.Equal(x1[i], x2[i], 10);
        var r = Spd().Multiply(x1);
        for (int i = 0; i < 3; i++) Assert.Equal(b[i], r[i], 10);
    }

    [Fact]
    public void Cholesky_detects_mechanism()
    {
        var singular = DenseMatrix.FromRows(new double[,] { { 1, 1 }, { 1, 1 } });
        Assert.Throws<SingularMatrixException>(() => LinearSolvers.SolveCholesky(singular, [1, 1]));
    }

    [Fact]
    public void Conjugate_gradient_matches_direct_solution()
    {
        var builder = new SparseMatrixBuilder(3, 3);
        var dense = Spd();
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                builder.Add(i, j, dense[i, j]);
        var (x, _) = LinearSolvers.SolveConjugateGradient(builder.Build(), [1, 2, 3]);
        var expected = LinearSolvers.SolveCholesky(dense, [1, 2, 3]);
        for (int i = 0; i < 3; i++) Assert.Equal(expected[i], x[i], 8);
    }

    [Fact]
    public void Sparse_builder_sums_duplicates()
    {
        var b = new SparseMatrixBuilder(2, 2);
        b.Add(0, 0, 1); b.Add(0, 0, 2); b.Add(1, 1, 5);
        var m = b.Build();
        Assert.Equal(3, m[0, 0]);
        Assert.Equal(0, m[0, 1]);
        Assert.Equal(2, m.NonZeroCount);
    }

    [Fact]
    public void Jacobi_eigenvalues_are_sorted_and_correct()
    {
        var (values, vectors) = EigenSolvers.SymmetricJacobi(DenseMatrix.FromRows(new double[,] { { 2, 1 }, { 1, 2 } }));
        Assert.Equal(1, values[0], 10);
        Assert.Equal(3, values[1], 10);
        Assert.Equal(Math.Abs(vectors[0, 0]), Math.Abs(vectors[1, 0]), 10);
    }

    [Fact]
    public void Generalized_eigen_two_storey_shear_frame()
    {
        // Two-storey shear building, k = 1, m = 1: ω² = (3 ∓ √5) / 2.
        var k = DenseMatrix.FromRows(new double[,] { { 2, -1 }, { -1, 1 } });
        var m = DenseMatrix.Identity(2);
        var (values, _) = EigenSolvers.GeneralizedSymmetric(k, m);
        Assert.Equal((3 - Math.Sqrt(5)) / 2, values[0], 10);
        Assert.Equal((3 + Math.Sqrt(5)) / 2, values[1], 10);
    }
}
