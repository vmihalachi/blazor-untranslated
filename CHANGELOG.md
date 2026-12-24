# Changelog

All notable changes to Blazor.Untranslated. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and the project uses [Semantic Versioning](https://semver.org/). Every change gets a line under *Unreleased*.

## Unreleased

### Changed
- Added the Mistral Vibe project configuration (`.vibe/config.toml` with the Microsoft Learn MCP server) and made
  the contributor guide's Stop hook wording conditional.
- Updated the build SDK to .NET 11.0.101 and Microsoft.NET.Test.Sdk to 18.13.0.
- Simplified the contributor guidance for coding agents and updated the shared edit validation hook.
- Moved the shared development hooks to `.agents/hooks` and removed the retired agent configuration.
- The repository builds and tests with the .NET 11 SDK, and the fixture tests also run on the .NET 11 SDK. The
  package is unchanged: it stays on netstandard2.0 and Roslyn 4.8 and still loads in the .NET 8, 9 and 10 SDKs.
- The site publishes with `actions/configure-pages` v6, `actions/upload-pages-artifact` v5 and
  `actions/deploy-pages` v5, which run on Node 24. Build and test tooling moves to Microsoft.CodeAnalysis.Analyzers
  5.12.0, Microsoft.NET.Test.Sdk 18.12.0 and xunit.runner.visualstudio 4.0.2; Roslyn stays at 4.8.

### Fixed
- A literal inside an interpolation hole (`@($"{Count} {(Count == 1 ? "item" : "items")}")`, the same in a `title`,
  `$"{name ?? "Someone"} joined"`, a nested `$"{"Inner words"}"`) is reported. Before, only the text between the holes
  was checked, so these words reached the user untranslated and the build passed.
- An attribute that mixes text and expressions (`alt="A photo of the team with @Who"`) gets one error, not one for
  each word: Razor writes every word of such a value as its own literal. The message shows the text with `...` in
  place of each expression (`Send this message to ... right now`), and points at the value where it is written,
  across a line break or repeated spaces. A concatenation written as a parameter value
  (`Title="@("Hello " + who + " and welcome")"`, on a generic component too) is one error the same way. The
  branches of a conditional in the value are still reported on their own. Character references in the value are
  decoded, as in static markup: the message shows `Tom & Jerry`, and a value whose only letters are in references
  (`&amp; @Who &#8212;`) is not reported.
- A string cast to `MarkupString` (`@((MarkupString)"&nbsp;")`, `@((MarkupString)"<br />")`) is checked as HTML,
  like static markup: tags, attribute names and character references are no longer reported as text, while words in
  its text nodes and visible attributes still are. A tag split across pieces of a concatenation or interpolation is
  still read as text.
- The README and the site said that `.editorconfig` can turn `UNT001` off. It cannot. `NoWarn` does, and so does a
  `.globalconfig` file in a project with at least one C# file; both now say so.
- The content of a `<script>` or `<style>` element that holds a Razor expression (`color: @color;`, JSON-LD with a
  value) is no longer reported. Before, only an element without expressions was ignored.
- `UntranslatedAllowedTerms` or `UntranslatedTextAttributes` written across lines reached the analyzer cut at the
  first line break, so the items after it did nothing and nothing said so. The package now ships
  `build/Blazor.Untranslated.targets`, which joins the lines with commas before the build writes the analyzer config
  file: one item per line works with or without the commas.
- HTML 5 named character references that HTML 4 lacks (`&check;`, `&vellip;`) in static markup no longer count as
  text. A text that is nothing but such a reference to a letter (`&abreve;`) is no longer reported either.
- A literal that appears more than once in a component is reported at each of its lines, and a literal that is also
  a resource key (`@L["Home"]` above `title="Home"`) at its own line. Before, every such error pointed at the first
  occurrence of the text in the file. A literal in an expression is reported at its exact line and column. Markup
  text below a C# string with the same words in `@code` or `@attribute`, UTF-8 strings (`"Save"u8`) included, is
  reported at its own line too.
- Markup text equal to a C# name written earlier in the component (`@onclick="Save"` above the text `Save`,
  `@bind="Name"`, `@inject IStringLocalizer<Home>` above `<h1>Home</h1>`) is reported at its own line. Before, the
  error pointed at the C# name.
- On the .NET 11 SDK, literals passed to `RenderTreeBuilder` in a `@code` block without markup
  (`RenderFragment Empty => b => b.AddContent(0, "No results yet");`) were not checked: that SDK writes such a block
  to a second generated file without a `#pragma checksum`. They are now reported, as on the .NET 8, 9 and 10 SDKs.
- Text in a custom element whose name starts with `style-` or `script-` (`<style-guide>`) is reported. Before, when a
  later `</style>` (for `style-`) or `</script>` (for `script-`) closed in the same static markup, the text from the
  custom element up to that close tag was skipped, including the text of any elements in between.

## 0.1.0 - 2026-10-09

The first release: Adjudeca's `ADJ1001` analyzer, extracted and made generic.

### Added
- Rule `UNT001`: fails the build when a `.razor` component renders literal text with letters in markup, text
  content, the `title`, `alt`, `placeholder`, `label`, `description`, `text` and `aria-*` text attributes, or the
  component parameters with those names, generic components included.
- `UntranslatedAllowedTerms`: comma-separated terms allowed in literal text (was `LocalizationAllowedTerms`).
- `UntranslatedTextAttributes`: comma-separated attribute and parameter names checked besides the defaults.
- The package: the analyzer in `analyzers/dotnet/cs`, `build/Blazor.Untranslated.props` declaring both properties,
  a development dependency built against Roslyn 4.8 so it loads in the .NET 8, 9 and 10 SDKs.
- Tests that build fixture components with the package on each of those SDKs.
