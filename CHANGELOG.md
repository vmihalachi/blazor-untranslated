# Changelog

All notable changes to Blazor.Untranslated. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and the project uses [Semantic Versioning](https://semver.org/). Every change gets a line under *Unreleased*.

## Unreleased

### Changed
- The repository builds and tests with the .NET 11 SDK, and the fixture tests also run on the .NET 11 SDK. The
  package is unchanged: it stays on netstandard2.0 and Roslyn 4.8 and still loads in the .NET 8, 9 and 10 SDKs.

### Fixed
- A literal that appears more than once in a component is reported at each of its lines, and a literal that is also
  a resource key (`@L["Home"]` above `title="Home"`) at its own line. Before, every such error pointed at the first
  occurrence of the text in the file. A literal in an expression is reported at its exact line and column.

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
