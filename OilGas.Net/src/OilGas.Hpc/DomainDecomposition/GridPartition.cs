namespace OilGas.Hpc.DomainDecomposition;

/// <summary>
/// One box subdomain of a structured grid. Owned ranges [I0, I1) × [J0, J1) × [K0, K1) tile the grid without overlap;
/// the extended ranges [EI0, EI1) … add <see cref="GridPartition.Overlap"/> cell layers (clipped at the grid boundary).
/// </summary>
public sealed record SubdomainBox(int Index, int I0, int I1, int J0, int J1, int K0, int K1, int EI0, int EI1, int EJ0, int EJ1, int EK0, int EK1)
{
    /// <summary>Owned (non-overlapping) cell count.</summary>
    public int OwnedCount => (I1 - I0) * (J1 - J0) * (K1 - K0);
    /// <summary>Extended (overlapping) cell count.</summary>
    public int ExtendedCount => (EI1 - EI0) * (EJ1 - EJ0) * (EK1 - EK0);

    /// <summary>True if the extended boxes of two subdomains intersect or touch (share a face) — i.e. their local solves are coupled.</summary>
    public bool CoupledWith(SubdomainBox o) =>
        EI0 <= o.EI1 && o.EI0 <= EI1 && EJ0 <= o.EJ1 && o.EJ0 <= EJ1 && EK0 <= o.EK1 && o.EK0 <= EK1;
}

/// <summary>
/// Box partition of an nx·ny·nz grid into px·py·pz subdomains with <c>overlap</c> extra cell layers on interior sides
/// (the overlapping Schwarz decomposition). Cells are in natural ordering (i fastest, then j, then k).
/// </summary>
public sealed class GridPartition
{
    /// <summary>Create a partition.</summary>
    /// <param name="nx">Cells in x.</param>
    /// <param name="ny">Cells in y.</param>
    /// <param name="nz">Cells in z.</param>
    /// <param name="px">Subdomains in x.</param>
    /// <param name="py">Subdomains in y.</param>
    /// <param name="pz">Subdomains in z.</param>
    /// <param name="overlap">Overlap layers (≥ 0).</param>
    public GridPartition(int nx, int ny, int nz, int px, int py, int pz = 1, int overlap = 1)
    {
        if (px < 1 || py < 1 || pz < 1 || px > nx || py > ny || pz > nz)
            throw new ArgumentOutOfRangeException(nameof(px), "Subdomain counts must be between 1 and the grid size in each direction.");
        ArgumentOutOfRangeException.ThrowIfNegative(overlap);
        Nx = nx; Ny = ny; Nz = nz; Px = px; Py = py; Pz = pz; Overlap = overlap;
        var boxes = new List<SubdomainBox>(px * py * pz);
        for (int sk = 0; sk < pz; sk++)
        for (int sj = 0; sj < py; sj++)
        for (int si = 0; si < px; si++)
        {
            int i0 = si * nx / px, i1 = (si + 1) * nx / px;
            int j0 = sj * ny / py, j1 = (sj + 1) * ny / py;
            int k0 = sk * nz / pz, k1 = (sk + 1) * nz / pz;
            boxes.Add(new SubdomainBox(boxes.Count, i0, i1, j0, j1, k0, k1,
                Math.Max(0, i0 - overlap), Math.Min(nx, i1 + overlap),
                Math.Max(0, j0 - overlap), Math.Min(ny, j1 + overlap),
                Math.Max(0, k0 - overlap), Math.Min(nz, k1 + overlap)));
        }
        Subdomains = boxes;
        Owner = new int[nx * ny * nz];
        foreach (var s in boxes)
            for (int k = s.K0; k < s.K1; k++)
            for (int j = s.J0; j < s.J1; j++)
            for (int i = s.I0; i < s.I1; i++) Owner[i + j * nx + k * nx * ny] = s.Index;
        Colors = ComputeColors(boxes);
    }

    /// <summary>Cells in x.</summary>
    public int Nx { get; }
    /// <summary>Cells in y.</summary>
    public int Ny { get; }
    /// <summary>Cells in z.</summary>
    public int Nz { get; }
    /// <summary>Subdomains in x.</summary>
    public int Px { get; }
    /// <summary>Subdomains in y.</summary>
    public int Py { get; }
    /// <summary>Subdomains in z.</summary>
    public int Pz { get; }
    /// <summary>Overlap layers.</summary>
    public int Overlap { get; }
    /// <summary>Total cell count.</summary>
    public int CellCount => Nx * Ny * Nz;
    /// <summary>Number of subdomains.</summary>
    public int Count => Subdomains.Count;
    /// <summary>The subdomains.</summary>
    public IReadOnlyList<SubdomainBox> Subdomains { get; }
    /// <summary>Owning (non-overlapping) subdomain of every cell.</summary>
    public int[] Owner { get; }

    /// <summary>
    /// Subdomain colouring for parallel multiplicative Schwarz: subdomains of the same colour have uncoupled extended boxes,
    /// so solving them simultaneously is identical to solving them one after another.
    /// </summary>
    public IReadOnlyList<int[]> Colors { get; }

    /// <summary>Extended cell indices (global, natural order) of a subdomain.</summary>
    public int[] ExtendedCells(SubdomainBox s)
    {
        var cells = new int[s.ExtendedCount];
        int m = 0;
        for (int k = s.EK0; k < s.EK1; k++)
        for (int j = s.EJ0; j < s.EJ1; j++)
        for (int i = s.EI0; i < s.EI1; i++) cells[m++] = i + j * Nx + k * Nx * Ny;
        return cells;
    }

    /// <summary>Choose a near-cubic px·py·pz split of <paramref name="subdomains"/> boxes for an nx·ny·nz grid.</summary>
    public static (int Px, int Py, int Pz) Factor(int subdomains, int nx, int ny, int nz)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(subdomains, 1);
        (int, int, int) best = (subdomains, 1, 1);
        double bestScore = double.MaxValue;
        for (int px = 1; px <= subdomains; px++)
        {
            if (subdomains % px != 0) continue;
            int rest = subdomains / px;
            for (int py = 1; py <= rest; py++)
            {
                if (rest % py != 0) continue;
                int pz = rest / py;
                if (px > nx || py > ny || pz > nz) continue;
                // minimize interface area ~ sum of box surface
                double bx = (double)nx / px, by = (double)ny / py, bz = (double)nz / pz;
                double score = (px > 1 ? by * bz : 0) + (py > 1 ? bx * bz : 0) + (pz > 1 ? bx * by : 0) + Math.Max(bx, Math.Max(by, bz)) * 1e-6;
                if (score < bestScore) { bestScore = score; best = (px, py, pz); }
            }
        }
        return best;
    }

    private static int[][] ComputeColors(List<SubdomainBox> boxes)
    {
        var color = new int[boxes.Count];
        int ncolors = 0;
        for (int s = 0; s < boxes.Count; s++)
        {
            var used = new HashSet<int>();
            for (int t = 0; t < s; t++) if (boxes[s].CoupledWith(boxes[t])) used.Add(color[t]);
            int c = 0;
            while (used.Contains(c)) c++;
            color[s] = c;
            ncolors = Math.Max(ncolors, c + 1);
        }
        var groups = new int[ncolors][];
        for (int c = 0; c < ncolors; c++)
        {
            var g = new List<int>();
            for (int s = 0; s < boxes.Count; s++) if (color[s] == c) g.Add(s);
            groups[c] = g.ToArray();
        }
        return groups;
    }
}
