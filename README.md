# Connector Parser Studio

An independent desktop application for creating and testing parser configurations. See [technical references and third-party notices](docs/REFERENCES.md).

Version 2.8.1 adds offline authoring, evaluation and batch
testing for JSON, delimited, key-value, XML and database parsers, along with
downstream extra-processor chaining (`json`, `regex`, `delimited`, `keyvalue`,
`standardkeyvalue`, `xml` and `map`). See
[Parser formats and extra processors](docs/PARSER_FORMATS.md) for details and
worked examples. Version 2.8 also includes editable category CSV maps, a
persistent category dictionary, searchable token snippets and categorization
results in batch log testing; see [Category maps](docs/CATEGORY_MAPS.md).

A cross-platform desktop workbench for authoring connector parsers
across regex, JSON, delimited, key-value, XML and database configurations.
Build a parser from sample logs, inspect capture groups or structured fields,
define tokens and event mapping, and test against sample files.

The new application uses **C# / Avalonia / .NET 10**. Its interface and built-in
help, source comments and documentation are English. Current release: **2.8.6**.
The native interface has been tested on Windows and Ubuntu 26.04 under WSLg.
macOS targets are available from source but have not been runtime-tested.
The original WinForms application remains available for Windows.
The publication package contains only the C# solution and its supporting files.
See [release notes](CHANGELOG.md) and the [cross-platform guide](docs/CROSS_PLATFORM.md).

## Features

- [Multi-format parser support](docs/PARSER_FORMATS.md) for regex, JSON, delimited, key-value, XML and database configurations, plus chained extra processors (`json`, `regex`, `delimited`, `keyvalue`, `standardkeyvalue`, `xml`, `map`).
- JSON and structured token editors with field discovery from sample input and live extracted-value previews.
- [Editable category CSV maps and dictionary](docs/CATEGORY_MAPS.md), with categorization results for every tested log.
- Searchable mapping tokens with captured-text snippets in the dropdown.
- [Offline event preview and expected-field tests](docs/EVENT_PIPELINE.md), with dependency checks, downstream processors, an ordered field-write trace and a searchable field table.
- Target-version schema profiles that check final field types, lengths, ranges and allowed values, aligned with the [field catalog](docs/EVENT_FIELD_CATALOG.md) and the event format reference (Version 27).
- Optional Java regex check that reports java.util.regex/.NET differences and, with a JDK installed, runs the real Java engine.
- dotted XML node paths (`unique.element.path`), the NT subparser and regex/range/expression map files, for local testing.
- Parser-family inspection and duplicate-key diagnostics with source locations.
- Regex preview with capture colors, group-to-message navigation and diagnostics.
- Token generation with captured-text snippets, type selection and a format builder.
- Event mapping editor for tokens, constants and connector expressions, including `additionaldata.*` entries with event field naming checks.
- Multiple submessages, ordered patterns and default routing for regex parsers.
- [Submessage ID previews, search and field selection](docs/SUBMESSAGE_WORKBENCH.md).
- Batch file testing (`.log`, `.txt`, `.csv`, `.tsv`, `.json`, `.jsonl`, `.xml`) with filters, navigation and parser editing.
- Severity rules and extra processor configuration templates.
- Java properties escaping and preservation of unrelated configuration blocks.
- Up to 100 text undo steps, redo and searchable contextual F1 help.
- Commands grouped into File, Parser and Testing; light, dark or system theme and comfortable or compact density (cross-platform edition).
- Compact menus and layouts checked at supported minimum window sizes.

## Requirements

- **.NET 10 SDK** and NuGet access to build the Avalonia edition.
- The prepared Linux x64 / Windows x64 packages include the .NET runtime.
- Linux needs a graphical session and native libraries, including ICU; see the guide.
- Native UI tests require an interactive desktop or Xvfb on Linux.

The cross-platform project uses pinned Avalonia and AvaloniaEdit packages.
On Linux and macOS it uses bundled Selawik (a Segoe UI-compatible font) and Cascadia Mono,
both SIL OFL 1.1, so it looks like the Windows edition; Windows keeps its native fonts.
`ParserCore` and the original WinForms solution remain package-free.
The PDF guide is a development reference, not a runtime dependency.

## Build and run

In the prepared distribution, use **`app/linux-x64/`** on Ubuntu or
**`app/win-x64/`** on Windows. Keep the entire selected folder together.
Run `ConnectorParserStudio.CrossPlatform` (Linux) or
`ConnectorParserStudio.CrossPlatform.exe` (Windows).
See [setup and packaging](docs/CROSS_PLATFORM.md) and [GitHub publishing](docs/GITHUB.md).

From the repository root:

```powershell
dotnet restore csharp/ConnectorParserStudio.slnx --configfile csharp/ParserDesigner.CrossPlatform/NuGet.Config --packages .nuget-packages
dotnet build csharp/ConnectorParserStudio.slnx -c Release --no-restore
dotnet run --project csharp/ParserDesigner.CrossPlatform -c Release --no-build
```

Use `csharp/ConnectorParserStudio.slnx` in your IDE for the new edition.
The original Windows solution is `csharp/ConnectorParserStudio.Windows.slnx`;
its build/run requirements are documented in [distribution details](docs/DISTRIBUTION.md).

## Quick start

1. Use **Open…** to load an example from `examples/`.
2. Paste a log into **Message** and edit the decoded expression in **Regex**.
3. Press **F5**. Click a capturing group to highlight its captured text.
4. Use the toolbar to configure **Tokens**, **Submessages**, **Event mapping** and severity.
5. Use **Test log file…** to test multiple sample events.
6. Apply dialog changes, then **Save / Ctrl+S** to save the configuration.

Press **F1** in an editor for contextual help. See the complete
[User guide](docs/USER_GUIDE.md) for detailed usage.

The token editor includes a read-only sample of each token captured from the
current Message. Hover over a sample for more text and its original position.
Empty and unmatched captures are distinguished; snippets are not written to the parser.

## Verification

```powershell
./scripts/verify-cross-platform.ps1
```

On Ubuntu/macOS use `bash scripts/verify-cross-platform.sh`.
This runs core and Avalonia UI regression executables and checks formatting.
Tests return a nonzero exit code on failure. Screenshots are saved next to the UI
test executable, or to `PARSER_SCREENSHOTS` when set. `scripts/verify.ps1` still checks WinForms.

The same checks also run under `dotnet test` (one test per core check, plus the
UI program), so IDE test explorers can list them:

```bash
dotnet test --project csharp/ConnectorParserStudio.Tests -c Release
```

GitHub Actions runs the verification on Windows and Ubuntu for every push and pull
request (`.github/workflows/ci.yml`); Linux UI checks run under Xvfb.

## Scope and limitations

This is an authoring and preview tool, **not a complete connector runtime**.
Regex previews use .NET regex; connector uses Java regex, so group numbering and some
syntax or Unicode behavior can differ. **Java regex check…** lists the known differences.

The offline event pipeline evaluates supported token types/formats (including
recognized `event.deviceTimeZone` values), a documented subset of connector `__`
operations, direct/conditional/submessage mappings, `severity.map.*` normalization,
CSV maps, native `categorizer/` lookups, multiline/line-filter rules in batch
loading, and chained or conditional `json`, `regex`, `delimited`, `keyvalue`,
`standardkeyvalue`, `xml` and `ntsubparser` extra processors. Database parsers are simulated
offline against JSON, CSV, or key=value sample rows (no live JDBC execution).
Arbitrary undocumented operations, `RegexToken` token-type conversions and
connector-specific transport features remain outside local preview scope. Validate saved parsers in the target connector before use.

## Documentation

- [Supported parser formats & extra-processor chaining](docs/PARSER_FORMATS.md)
- [Event preview, pipeline stages, schema profiles & expected-event tests](docs/EVENT_PIPELINE.md)
- [Event field catalog and event format alignment](docs/EVENT_FIELD_CATALOG.md)
- [Cross-platform setup, code map and publishing](docs/CROSS_PLATFORM.md)
- [Architecture and data flow](docs/ARCHITECTURE.md)
- [Core modules and contracts](docs/CORE_REFERENCE.md)
- [UI modules and editing lifecycle](docs/UI_REFERENCE.md)
- [Development, testing and extension recipes](docs/DEVELOPMENT.md)
- [User guide](docs/USER_GUIDE.md)
- [Contribution guidelines](CONTRIBUTING.md)
- [Packaging and GitHub publishing](docs/GITHUB.md)

The module references cover the complete C# solution.

## Repository layout

```text
csharp/
  ParserCore/              Parser/configuration logic without WinForms
  ParserDesigner/          Desktop application and offline help
  ParserCore.Tests/        Core regression executable (one file per topic)
  ConnectorParserStudio.Tests/          `dotnet test` adapter for the core and native UI suites
  ParserDesigner.UiTests/  WinForms integration/regression executable
  ParserDesigner.CrossPlatform/        Avalonia desktop application
  ParserDesigner.CrossPlatform.Tests/  Native cross-platform UI tests
examples/                 Sample Regex, JSON (`examples/json/`), and Delimited/KV/XML/DB (`examples/formats/`) parsers & fixtures
docs/                     Architecture, module references and usage guide
scripts/verify.ps1        Reproducible verification entry point
scripts/package.ps1       Clean source/application packaging
scripts/verify-cross-platform.*        Avalonia verification (PowerShell/Bash)
scripts/package-cross-platform.ps1     Self-contained platform packaging
app/                      Compiled application in prepared distributions
```

The repository currently has no project-wide redistribution license. Third-party components retain their own licenses.
