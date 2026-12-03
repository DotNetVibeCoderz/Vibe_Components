# Contributing

English | [Bahasa Indonesia](../id/contributing.md)

Bug reports, formulas with references, tests, translations and samples are all welcome.

## Set up

1. Install the .NET 10 SDK. Rust is optional.
2. Build and test as described in [Getting started](getting-started.md#build-from-source).
3. Read [Architecture](architecture.md) before adding a type or a project reference.

## Code rules

- Library projects use only the .NET base class library. Discuss a new dependency first.
- Calculate in SI units. Name the unit in the XML documentation of every parameter and result.
- Cite the standard and clause, or the paper, in the XML documentation of each formula.
- Keep the code trimming and AOT compatible: no reflection-based serialisation.
- Use spans, pooling and parallel loops where measurements show a benefit.
- A native kernel needs a managed fallback with the same results.
- Fail with a clear exception, or report an issue in the result. Do not return a silent approximation.

## Tests

Each module has an xUnit project under `tests/`. A new formula needs a test against a published example, a hand calculation or an exact solution. Put the source of the expected value in a comment.

```bash
dotnet test tests/CivilEngineering.Hydrology.Tests
dotnet test tests/CivilEngineering.Hydrology.Tests --filter "FullyQualifiedName~RunoffTests"
```

## Documentation

- Every page exists in English (`docs/en`) and Indonesian (`docs/id`) with the same file name and structure. Change both.
- Code blocks are identical in both languages and must compile. On a module page, the C# blocks form one program from top to bottom.
- Write the limitations as carefully as the features.
- When a workflow changes, update the matching project in `samples/`.

## Samples and templates

Samples are standalone projects that reference the source projects. They are not in the solution, so build them yourself:

```bash
dotnet run --project samples/QuickStart
```

See [Project templates](templates.md#for-template-authors) for how to test templates.

## Pull requests

- Keep one topic in each pull request.
- Describe the engineering background and the reference you used.
- Make sure the solution builds without new warnings and all tests pass.
- Do not include secrets, licensed standards documents or client data.

Contributions are released under the MIT licence of the project.
