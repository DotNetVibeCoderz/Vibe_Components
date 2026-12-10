using OilGas.Hpc.Cluster;

// OilGas.Hpc.Worker --coordinator host:port [--slots N] [--name NAME]
// Made by Gravicode Studios, led by Kang Fadhil.
string? address = null, name = null;
int slots = Environment.ProcessorCount;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--coordinator" or "-c" when i + 1 < args.Length: address = args[++i]; break;
        case "--slots" or "-s" when i + 1 < args.Length: slots = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--name" or "-n" when i + 1 < args.Length: name = args[++i]; break;
        case "--help" or "-h": address = null; i = args.Length; break;
    }
}
if (address is null)
{
    Console.WriteLine("Usage: OilGas.Hpc.Worker --coordinator host:port [--slots N] [--name NAME]");
    Console.WriteLine("Built-in jobs: volumetrics-mc, reservoir-sim, poisson-subdomain, echo.");
    return 1;
}

var (host, port) = ClusterWorker.ParseAddress(address);
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
var worker = new ClusterWorker(JobHandlerRegistry.CreateDefault(), new ClusterWorkerOptions(name, Math.Max(1, slots)));
Console.WriteLine($"[{worker.Name}] connecting to {host}:{port} with {slots} slot(s)...");
try
{
    await worker.RunAsync(host, port, cts.Token);
}
catch (OperationCanceledException) { }
catch (Exception ex)
{
    Console.Error.WriteLine($"[{worker.Name}] {ex.GetType().Name}: {ex.Message}");
    return 2;
}
Console.WriteLine($"[{worker.Name}] done: {worker.JobsCompleted} job(s) completed, {worker.JobsFailed} failed.");
return 0;
