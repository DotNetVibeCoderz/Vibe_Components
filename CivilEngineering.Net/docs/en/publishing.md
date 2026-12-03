# Publishing packages

English | [Bahasa Indonesia](../id/publishing.md)

This page is for maintainers.

## Before you pack

1. Set `<Version>` in `Directory.Build.props`. All packages share it.
2. Update the default `CenetVersion` and the package versions in the [templates](templates.md#for-template-authors).
3. Run `dotnet test CivilEngineering.Net.slnx -c Release`.
4. Check that `PACKAGE.md` exists at the repository root. It is packed as the readme shown on nuget.org, so its image links must be absolute.

## Pack

```bash
dotnet pack CivilEngineering.Net.slnx -c Release
```

Packages and symbol packages go to `artifacts/packages`. Each contains the icon, the readme, XML documentation and the MIT licence expression. The `cenet` tool and the templates are packed by the same command. Gallery, tests and samples are not packable.

## Native runtimes

A local `dotnet pack` puts the library built on the current machine under `runtimes/<rid>/native`. Other platforms use the managed implementation.

Release packages come from the CI workflow. It builds the crate for win-x64, linux-x64, linux-arm64, osx-arm64 and osx-x64, places the files under `native/runtimes/<rid>/native`, and packs them all with `-p:SkipRustBuild=true`.

Check the content before you push:

```bash
unzip -l artifacts/packages/CivilEngineering.Rust.Native.0.2.0.nupkg
```

## Use the packages locally

```bash
dotnet nuget add source /full/path/to/CivilEngineering.Net/artifacts/packages --name cenet-local
dotnet add package CivilEngineering.Structural --version 0.2.0
```

NuGet caches packages by version. After repacking the same version, delete the old copy from the global cache (`~/.nuget/packages/civilengineering.*`) or the old build stays in use. `dotnet nuget remove source cenet-local` removes the source again.

## Release

Push a tag on the `Vibe_Components` repository. The workflow builds, tests, packs and pushes to nuget.org with the `NUGET_API_KEY` repository secret.

```bash
git tag civilengineering-net-v0.2.0
git push origin civilengineering-net-v0.2.0
```

## Push by hand

```bash
dotnet nuget push artifacts/packages/*.nupkg --api-key <KEY> --source https://api.nuget.org/v3/index.json --skip-duplicate
```

- Replace `<KEY>` with your nuget.org key. Keep it in a secret store or CI secret. Never commit it, and do not print it in logs.
- Symbol packages (`.snupkg`) next to the packages are pushed automatically.
- `--skip-duplicate` lets you repeat the command after a partial failure.
- Delete old versions from `artifacts/packages` first, because the pattern matches every package in the folder.
- A published version cannot be replaced, only unlisted. Test the packages with the [templates](templates.md) before you push.
