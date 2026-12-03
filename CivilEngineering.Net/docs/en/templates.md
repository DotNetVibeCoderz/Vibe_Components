# Project templates

English | [Bahasa Indonesia](../id/templates.md)

The `CivilEngineering.Templates` package adds three starters to `dotnet new`.

| Short name | Creates | Main packages |
|---|---|---|
| `cenet-console` | Console app that analyses a steel beam with SNI 1727 combinations and checks it against SNI 1729 | `Core`, `Structural` |
| `cenet-blazor` | Blazor web app that opens an IFC file, counts clashes, and shows a quantity table and chart | `BIM`, `Visualization` |
| `cenet-avalonia` | Avalonia 12 desktop app (Fluent theme, MVVM) with an interactive beam calculator | `Structural`, CommunityToolkit.Mvvm |

## Install

From nuget.org, once the package is published:

```bash
dotnet new install CivilEngineering.Templates
```

From a local build of this repository:

```bash
dotnet pack CivilEngineering.Net.slnx -c Release
dotnet new install artifacts/packages/CivilEngineering.Templates.0.2.0.nupkg
```

List them with `dotnet new list cenet`.

## Create and run a project

```bash
dotnet new cenet-console -n MyBeam
dotnet run --project MyBeam

dotnet new cenet-blazor -n SiteViewer
dotnet run --project SiteViewer

dotnet new cenet-avalonia -n BeamDesk
dotnet run --project BeamDesk
```

The console app prints:

```text
Combination        Mmax (kN.m)     Vmax (kN)
1.4D                     52.49         34.99
1.2D + 1.6L             131.39         87.59

WF 350x175: Flexure (major axis): ratio 0.675 OK (SNI 1729:2020 / AISC 360-16 F2)
Live load deflection 7.5 mm, limit L/360 = 16.7 mm
```

## Options

| Option | Meaning | Default |
|---|---|---|
| `-n`, `--name` | Project name and root namespace | Folder name |
| `--CenetVersion` | Version of the CivilEngineering.Net packages | `0.2.0` |
| `--skipRestore` | Do not restore after creation | `false` |

## Before the packages are on nuget.org

The projects reference version 0.2.0 of the packages, which is on nuget.org. To build against packages you packed yourself, put this `nuget.config` in the folder where you create the project, **before** you run `dotnet new`:

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="cenet-local" value="C:\path\to\CivilEngineering.Net\artifacts\packages" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
```

## Uninstall

```bash
dotnet new uninstall CivilEngineering.Templates
```

## For template authors

The sources are in `templates/CivilEngineering.Templates/content`. Each folder is a normal project with a `.template.config/template.json`. The `Directory.*` files in `content` stop the projects from inheriting the repository settings. They are not packed. Increase the default `CenetVersion` together with the package version.

To test a change, pack, install the package, create each template **outside** the repository and build it.
