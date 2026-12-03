using System.Runtime.InteropServices;
using System.Text;
using CivilEngineering.Cli;

var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
try { Console.OutputEncoding = utf8; }
catch (IOException) { } // no console attached

using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    if (cancel.IsCancellationRequested) return; // a second Ctrl+C ends the process
    e.Cancel = true;
    cancel.Cancel();
};

// "dumb" is how editors and CI systems announce a terminal without ANSI support.
bool ansi = Environment.GetEnvironmentVariable("TERM") != "dumb" && Vt.TryEnable();
// Unix line endings on a redirected stdout keep JSON-RPC and piped text identical on every platform.
await using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = Console.IsOutputRedirected ? "\n" : Environment.NewLine };
using var input = new StreamReader(Console.OpenStandardInput(), utf8);
return await CliApp.RunAsync(args, output, Console.Error, new CliEnvironment
{
    Input = input,
    GetVariable = Environment.GetEnvironmentVariable,
    OutputSupportsColour = ansi && !Console.IsOutputRedirected,
    ErrorSupportsColour = ansi && !Console.IsErrorRedirected,
}, cancel.Token);

/// <summary>Turns on ANSI sequence processing, which older Windows consoles leave off.</summary>
internal static partial class Vt
{
    private const uint EnableVirtualTerminalProcessing = 4;

    public static bool TryEnable()
    {
        if (!OperatingSystem.IsWindows()) return true;
        bool any = false;
        foreach (int which in new[] { -11, -12 }) // stdout, stderr
        {
            nint h = GetStdHandle(which);
            if (GetConsoleMode(h, out uint mode)) any |= (mode & EnableVirtualTerminalProcessing) != 0 || SetConsoleMode(h, mode | EnableVirtualTerminalProcessing);
        }
        return any;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetStdHandle(int which);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetConsoleMode(nint handle, out uint mode);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleMode(nint handle, uint mode);
}
