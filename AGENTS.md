# Agent instructions

## Project

MdCrawler is a .NET 11 command-line tool that merges a Markdown document with
its locally linked Markdown documents. The application is in `src/MdCrawler`;
its xUnit tests are in `tests/MdCrawler.Tests`.

## Style

- Treat the repository `.editorconfig` as authoritative. Match its formatting
  and C# conventions for every file you change.
- In C#, use four spaces, file-scoped namespaces, and `using` directives
  outside the namespace. Keep `System` imports first and separate import
  groups.
- Use `var` for local variable declarations, consistent with the `.editorconfig`
  preferences.
- Use PascalCase for types and public members, camelCase for locals and
  parameters, and `_camelCase` for private instance fields. Follow the
  configured modifier order and prefer `readonly` for fields that need not
  change.
- Nullable reference types and implicit usings are enabled. Keep null handling
  explicit and avoid suppressing nullable diagnostics without a clear reason.
- Keep changes focused and consistent with the existing simple CLI design.
  Avoid introducing frameworks or abstractions without a concrete need.

## Behavior and tests

- Read the relevant README behavior notes before changing crawler or CLI
  behavior; preserve documented boundary, ordering, warning, and output
  guarantees unless the task explicitly changes them.
- Add or update focused tests for behavior changes in
  `tests/MdCrawler.Tests`. Do not skip tests: this repository has an existing
  test suite.
- From the repository root, run `dotnet test .\MdCrawler.slnx` for changes
  affecting code or tests. For documentation-only changes, testing is not
  needed.
- Keep user-facing diagnostics on the appropriate output stream and preserve
  the CLI's exit-code behavior.
