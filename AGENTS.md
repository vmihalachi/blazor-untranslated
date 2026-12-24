# AGENTS.md — Blazor.Untranslated

MIT Roslyn analyzer for Adjudeca, published as `Blazor.Untranslated`.
`UNT001` rejects literal Razor text that should use localized resources. See Adjudeca ADR-021.

## Layout

| Path | Contents |
|---|---|
| `src/Blazor.Untranslated/` | The analyzer (`LiteralTextAnalyzer.cs`, netstandard2.0), `build/Blazor.Untranslated.props` (declares the two `CompilerVisibleProperty` items), `build/Blazor.Untranslated.targets` (joins a list written across lines) and the release-tracking files `AnalyzerReleases.{Shipped,Unshipped}.md`. |
| `tests/Blazor.Untranslated.Tests/` | xUnit. `FixtureBuild` packs the analyzer, copies the fixture project to a temp folder and runs `dotnet build` on it; `FixtureTests` compares each reported `UNT001` with the markers. |
| `tests/Fixtures/Components/` | A Razor class library with one `.razor` file per case. Every expected diagnostic is a `@*UNT001*@` marker on the line the error points at; a file without markers must build clean. Never part of the solution. |
| `site/` | The GitHub Pages site (static HTML, no build), published by `pages.yml`. |
| `scripts/verify.sh` | Version agreement, formatting and the tests; `--fast` skips the tests. |
| `.github/workflows/` | `ci.yml` (fixtures on the .NET 8, 9, 10 and 11 SDKs), `release.yml` (tag → NuGet + GitHub release), `pages.yml`. |

## Commands

```sh
dotnet build
dotnet test                                    # fixtures with the current SDK
UNTRANSLATED_FIXTURE_SDK=8.0 dotnet test       # fixtures with the newest installed 8.0 SDK, targeting net8.0
dotnet format --verify-no-changes
scripts/verify.sh
```

Where configured, a Stop hook runs `scripts/verify.sh --fast` and `dotnet format --verify-no-changes` on the
files you edited (`.agents/hooks/validate.json`); otherwise run both yourself. Fix what they report before
ending.

For Azure, .NET, ASP.NET Core, or Entity Framework Core, use current Microsoft documentation: the
`microsoft-learn` MCP server where available, otherwise the official website.

## Conventions

- **The rule relies on Razor's generated code**: the `#pragma checksum`, the `#line` directives around C# written
  in a component, the partial class that links the generated files of one component, literals at
  `RenderTreeBuilder` call sites, `RuntimeHelpers.TypeCheck`, the `TypeInference` helpers of generic components,
  the `OpenElement` and `CloseElement` calls around `<script>` and `<style>` content, and `.razor` files as
  additional files. A change in any of them must show up as a failing fixture; add a fixture case with every
  behavior change.
- **Roslyn stays at 4.8** (`Directory.Packages.props`), the compiler of the .NET 8 SDK. A newer reference stops the
  analyzer from loading in older compilers. Don't use APIs newer than 4.8.
- **MSBuild properties are comma-separated**: the analyzer config treats `;` and `#` as comments.
- **New or changed rules** update `AnalyzerReleases.Unshipped.md`; a release moves the entries to `Shipped.md`
  under `## Release X.Y.Z`.
- **Changelog:** every change gets a line under *Unreleased* in `CHANGELOG.md`. SemVer, `0.x`: a change in what the
  rule reports is a minor version.
- **Releasing X.Y.Z:** set the `UntranslatedVersion` default in `Directory.Build.props` and, in `site/index.html`,
  the `vX.Y.Z` label and both `Version="X.Y.Z"` snippets; move *Unreleased* to `## X.Y.Z - YYYY-MM-DD`; run
  `scripts/verify.sh`; commit as `X.Y.Z: <headline change>`. Ask the owner before tagging: `git tag -a vX.Y.Z -m
  "Blazor.Untranslated X.Y.Z" && git push origin vX.Y.Z`, or dispatch `release.yml` with the version. Tags never move.
- C# style is `.editorconfig`; `dotnet format` enforces it in CI. Warnings are errors.
