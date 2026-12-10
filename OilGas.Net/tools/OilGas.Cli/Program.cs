using System.CommandLine;
using OilGas.Cli;
using OilGas.Core;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var root = new RootCommand($"{OilGasInfo.Name} CLI — {OilGasInfo.Tagline}\n{OilGasInfo.CreditEn}.");
foreach (var cmd in Commands.All()) root.Subcommands.Add(cmd);
return root.Parse(args).Invoke();
