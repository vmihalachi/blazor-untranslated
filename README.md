# Blazor.Untranslated

A Roslyn analyzer that fails the build when a Blazor component renders literal text instead of a localized
resource. Rule `UNT001`, for `.razor` components in Blazor Server, WebAssembly, static SSR and MAUI Hybrid. MIT.

Blazor.Untranslated grew out of Adjudeca, a Blazor site in three languages, where it keeps every page
translatable. It is `0.x`, so any minor version may change what the rule reports.

**No support.** Built for my own projects and shared as is: issues and pull requests aren't monitored, and any
release may change or break things.

## What it catches

```razor
<h1>Coming soon</h1>
<img src="logo.svg" alt="Company logo" />
<Card Title="Latest news" />
```

```text
Pages/Home.razor(1,5): error UNT001: Literal text "Coming soon" must come from a resource
Pages/Home.razor(2,26): error UNT001: Literal text "Company logo" must come from a resource
Pages/Home.razor(3,14): error UNT001: Literal text "Latest news" must come from a resource
```

The rule reports literal text with letters in:

- markup text and text content (`@("Hello")`, `@(ok ? "Yes" : "No")`, `@($"Hi {name}")`, `@("a" + b)`);
- the attributes people see or hear: `title`, `alt`, `placeholder`, `label`, `aria-label`, `aria-description`,
  `aria-roledescription`, `aria-valuetext`, `aria-placeholder`, `description` and `text`;
- the component parameters with those names, such as `Title`, `Description`, `Label`, `Placeholder` and `Text`,
  generic components included.

It ignores text without letters (numbers, symbols, punctuation), `<script>` and `<style>` content, HTML and Razor
comments, and every other attribute (`class`, `href`, `id`…). Text from a resource, such as `@L["Title"]`, passes.

The rule is an error, so it fails every build: locally, in the IDE and in CI, with no extra step.

## Install

```sh
dotnet add package Blazor.Untranslated
```

The package is a development dependency: it adds nothing to your output and does not flow to projects that
reference yours. It works with the .NET 8, 9, 10 and 11 SDKs.

## Configuration

Both settings are MSBuild properties in the project that renders the components, with items separated by commas:

```xml
<PropertyGroup>
  <!-- Text that is the same in every language, such as brand and plan names. -->
  <UntranslatedAllowedTerms>Contoso,Pro</UntranslatedAllowedTerms>
  <!-- Attributes and component parameters to check besides the defaults. -->
  <UntranslatedTextAttributes>data-tooltip,Caption</UntranslatedTextAttributes>
</PropertyGroup>
```

An allowed term is removed from the text before the check, so `Contoso` passes and `Welcome to Contoso` does not.
Neither property can contain `;` or `#`: the compiler receives them through an analyzer config file, where those
start a comment. A list may be written across lines, one item per line, with or without the commas; the package joins the lines
with commas before the SDK's `GenerateMSBuildEditorConfigFileCore` target writes that file. So a line break always
separates items: an allowed term cannot be wrapped across lines.

`UNT001` is reported in `.razor` files, where `#pragma warning disable` cannot reach it. To turn it off for a
project, add `<NoWarn>$(NoWarn);UNT001</NoWarn>`. `dotnet_diagnostic.UNT001.severity = none` in a `.globalconfig`
file next to the project file, with `is_global = true` as its first line, also works, but only in a project with
at least one C# file: the build looks for that file in the folders of the project's C# files and above them, so a
project with `.razor` files alone never finds it. The same line in `.editorconfig` does nothing: a section there
sets the severity of diagnostics in C# files, and this one is in a `.razor` file.

## Limits

- Text built in `@code` blocks or C# files and rendered through a variable is not detected. Keep such text in
  resources too, and check it in reviews.
- Missing translations of existing keys are not checked: the rule only sees that a resource is used.
- `.cshtml` views and Razor Pages are not checked: only `.razor` components.
- The place of markup text is found by searching the file for it. The search skips the names, keywords and strings
  of C# that Razor maps to the component, such as a handler name, a `@bind` expression, an `@if` condition or an
  `@inject` line. When the same words appear earlier outside text (in a Razor, HTML or `//` comment, a class name, a
  component's tag name or the literal value of another attribute), the error can point at that line. So can the
  error for an attribute whose value is part of an earlier text inside the same static element (`<p>Save all</p>`
  above `<p title="Save">` in one `<div>`): it points into that text.

## How it works

The Razor compiler has already separated markup from C# when the analyzer runs, so the rule sees exactly what
reaches the page instead of guessing through `@if` and `@foreach` blocks. For each `.razor` file it reads the
generated C# and inspects the `RenderTreeBuilder` calls: `AddMarkupContent` (static HTML, parsed for text nodes and
visible attributes), `AddContent` (a string cast to `MarkupString` is parsed the same way, each literal piece on its
own), `AddAttribute` and `AddComponentParameter`. Razor writes an element attribute that mixes text and
expressions, such as `alt="A photo of @Who"`, as a concatenation with a literal for each word; the value gets one
error, with `...` for each expression and its character references decoded (`Tom &amp; Jerry` is `Tom & Jerry`).
So does an explicit concatenation such as `Title="@("Hi " + name)"`, also on a generic component; Razor rejects
mixed text and expressions in a component attribute (RZ9986).

It relies on the shape of that generated code:

- the `#pragma checksum` at the top of each generated file, which names the `.razor` source;
- the `#line` directives around the C# written in a component, which give the place of a literal in an expression
  and tell the C# in the file from its markup text;
- the partial class that every generated file of a component declares. The .NET 11 SDK can write a component's
  declarations, such as `@page`, `@attribute` and `@code` members, to a second generated file, which has no
  `#pragma checksum`; the analyzer finds it as another part of the component's class, reads its `#line`
  directives too and checks its `RenderTreeBuilder` calls when those directives map to the component's `.razor`
  file (a hand-written code-behind file has none);
- literal values at the `RenderTreeBuilder` call sites, wrapped at most in casts, conditionals, concatenation,
  interpolation and `RuntimeHelpers.TypeCheck`;
- the `TypeInference` helpers that render generic components, whose literals sit at the call site;
- the `OpenElement` and `CloseElement` calls around the content of a `<script>` or `<style>` that holds an
  expression, which mark that content as code;
- the `.razor` files passed to the compiler as additional files, which the analyzer uses to point at the line.

A Razor compiler that changes these can silence the rule. The test suite builds fixture components on the .NET 8,
9, 10 and 11 SDKs and compares every reported line with markers in the fixtures, so such a change fails CI here first.

## Develop

```sh
dotnet build                 # the analyzer and the tests
dotnet test                  # packs the analyzer and builds the fixtures in tests/Fixtures with it
dotnet format --verify-no-changes
```

`UNTRANSLATED_FIXTURE_SDK=8.0 dotnet test` builds the fixtures with the newest installed 8.0 SDK instead of the
current one. Coding agents: read `AGENTS.md`.

## Releases

`git tag v0.1.0 && git push --tags` (or Actions → Release → Run workflow with the version, which creates the tag on
main) runs `release.yml`: it tests, packs, pushes the package to NuGet.org through
[Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing) (no stored key: a policy on
nuget.org for repository `vmihalachi/blazor-untranslated` and workflow `release.yml`, plus the `NUGET_USER`
repository variable holding the nuget.org username; without them it says so and attaches the package to the
release instead) and creates a GitHub release from `CHANGELOG.md`.

## License

[MIT](LICENSE). © 2026 Vlad Mihalachi.
