# Changelog

## 2.8.7

- Move Open parser to the Parser group in the desktop workbench.
- Update editor labels and help to match the available options.
- Restrict packaging to selected sample files and include the upstream D-Bus library notice.

## 2.8.6 — Independent edition

- Adopt the Connector Parser Studio name and clarify source and affiliation.
- Restore syntax colors, configuration diagnostics and duplicate-pattern checks from the earlier workbench.
- Remove the full-parser suggestion command. Built-in templates and token generation remain available.

## 2.8.5 — 2026-12-09

- Read XML parsers that use `unique.element.path` and node paths (`root`, `parent`, `self`, `child(name)[n]{filter}`, `children(name)`, `attribute(name)`, `text`, `cdata`, `element`), alongside XPath. The XML event location editor reads and writes whichever syntax the parser uses. Duplicate XML token names warn (last non-null value wins) instead of failing. Example: examples/formats/waf-report.*. Backed by the new XmlNodePath class.
- Run `ntsubparser` processors: the source/name fields select `nt/nt_eventlog.<source>.sdkrfilereader.properties` (falling back to `nt_eventlog.common`), with `_include_` expansion that stays inside the dependency root (new PropertiesIncludes class).
- Support `regex.` and `range.` getters (numeric, IPv4 and IPv6 ranges), `set.expr(...)` expression setters and `set.additionaldata.*` in map files. Duplicate getter rows are reported (first row wins) and rejected under `!Flags EnfrcUniqID`. Header-only maps, stray quotes and maps up to 100,000 rows load.
- Add an optional Java regex check (main window, regex mode; JavaRegexCheck and JavaRegexDialog): it lists the constructs that behave differently in java.util.regex and .NET (ASCII `\d \w \s \b`, line terminators for `.`, unsupported syntax) and compares matches per sample line. When a JDK is available (JAVA_HOME or PATH) it also runs the real java.util.regex.
- Add target-version schema profiles (SchemaProfiles.cs, SchemaProfilesDialog): event preview validates final fields against a profile (types, lengths, ranges, IP/MAC, timestamps, allowed values). A documented connector parser CE 24.3 profile is built in; copy and edit your own in Profiles…, stored per user.
- Show event preview results as a searchable field table (field, value, which stage set it, schema check; EventFieldTable), with Trace, Diagnostics and JSON on their own tabs.
- Edit `additionaldata.*` entries in Event mapping (both editions) next to `event.*` fields; `additionaldata.enabled` and `additionaldata.duplicate.keys.allowed` stay settings, and a warning appears when `additionaldata.enabled=false`.
- Group the main commands into File, Parser and Testing.
- Add a dark theme (Light, Dark or follow the system) and a compact density, chosen in the header and saved per user (Appearance.cs). Capture highlights keep dark text in both themes.
- Make the submessage sidebar quieter: smaller commands, a muted pattern count and regex preview per row, and collapsible definitions (double-click, Left/Right, or Collapse all / Expand all). Parsers with more than 12 patterns open with only the selected definition expanded.
- Fix a crash when a dialog was closed right after it opened.

- Align the field catalog with Public event format reference, Version 27: allow 128 characters in `deviceInboundInterface` and `deviceOutboundInterface` (the connector parser table printed 15, so longer interface names were reported as schema errors), and show the event format length 2048 for URI fields.
- Add the documented producer fields `agentSeverity` (allowed values Unknown/Low/Medium/High/Very-High or 0–10), `eventOutcome`, `reason`, `deviceDirection`, `deviceProcessId`, `sourceProcessId`, `destinationProcessId` and `deviceCustomFloatingPoint1`–`4` (Double, checked by the schema profile) with their labels.
- Mark the fields the event format reference reserves for event consumers (`agent*`, `customer*`, zone references, geo-location, `eventId`, parser identification) in the catalog, and warn in Event mapping and the schema check when a parser sets one.
- Check `additionaldata.*` names against the event format custom extension guidelines (one alphanumeric word, preferably VendorProductKeyName, not a dictionary name) and note that additional data is not available to downstream event consumer reports or correlation.
- Update the starter parser and log in `examples/demo.*`.
## 2.8.4 — 2026-12-08

- Match the Windows display scale under WSL automatically: the Linux build reads the Windows scale (for example 150%) at startup, so it is the same size as the Windows build however it is started. AVALONIA_GLOBAL_SCALE_FACTOR still overrides it.
- Skip blank and whitespace-only lines when splitting NDJSON files into events (they were tested as failed events); entries keep their original line numbers. Database sample rows do the same.
- Treat an empty JSON root array (`[]`) as zero events instead of one event containing `[]`.
- Detect pasted JSON parsers with `@`-prefixed keys (`@odata.type` in Microsoft Defender/Graph alerts, `@timestamp`) as JSON instead of XML.
- Evaluate a pasted parser whose locations are plain absolute paths (fitting both JSON and XML) as XML when the Message sample is an XML document, across preview, batch testing and event preview.

- Show parser quality hints after a batch run: declared tokens that never received a value, and how many unmapped additionaldata fields each event adds (with the complete lists in the tooltip). Backed by the new ParserCoverage class.
- Run the core regression checks under `dotnet test` (one test per check) through the new ConnectorParserStudio.Tests project, which also runs the native UI program; the root global.json opts into Microsoft.Testing.Platform.
- Add a GitHub Actions workflow that verifies Windows and Ubuntu (UI checks under Xvfb) and builds the Windows Forms edition.
- Split the core tests into topic files and JsonParser.cs into partial files plus JsonTokenGenerator.cs, without behavior changes.
- Ship a Linux launcher, connector-parser-studio.sh, that names missing ICU/X11 packages or a missing display instead of failing with .NET's ICU error, and refuses to run as root.

## 2.8.3 — 2026-12-08

- Give Linux and macOS the Windows look: bundle Selawik (Microsoft's open, Segoe UI-compatible font) for the interface and Cascadia Mono for editors, both SIL OFL 1.1, instead of falling back to system fonts such as DejaVu. Windows keeps its native fonts.
- Document AVALONIA_GLOBAL_SCALE_FACTOR for matching the Windows display scale under WSLg.

## 2.8.2 — 2026-12-08

- Detect pasted JSON parsers whose token locations contain URL-style keys (for example identity/claims/http://schemas.microsoft.com/...) as JSON instead of XML; "://" is no longer treated as XPath "//".
- Set the solution version once in csharp/Directory.Build.props for ParserCore, both desktop editions and the tests (the core library and WinForms edition previously built as 1.1.0); the window title and the default release folder of scripts/package-cross-platform.ps1 now follow it.
- Split StructuredParsers.cs into per-family files and MainWindow.cs into partial files without behavior changes.

## 2.8.1 — 2026-12-08

- Add standalone and extra-processor JSON parser support, including trigger.node.location, array triggers, root fallback, isarray, additionaldata.enabled, multi-line NDJSON evaluation in Message, duplicate token name warnings with last-non-null fallback, and a JSON token editor.
- Add offline authoring, field discovery, highlighting, event preview and batch testing for delimited, key-value, XML (with DTD/XXE protection) and database (offline sample-row simulation) parsers.
- Evaluate chained regex, delimited, key-value, standardkeyvalue, JSON, XML and CSV map extra processors locally with filename stem resolution, conditional processor rules (conditionfield/conditiontype/conditionvalues), overwrite rules and nested-depth bounds.
- Evaluate severity.map.* normalization into event.agentSeverity, recognized event.deviceTimeZone offsets/zones, Java possessive quantifiers (*+, ++, ?+, {m,n}+), XQuery separation, expanded token types/formats, URL-style JSON keys, common connector expressions (__ifThenElse, __oneOfAddress, __extractNTUser/Domain, __replaceAll, __createOptionalTimeStampFromString, __simpleMap, __regexToken*, __useCurrentYear, epoch/hex/MAC/IPv6 helpers), and multiline/line-filter log rules.
- Add format-aware MainWindow tabs and controls, automatic tab switching and color-coded status feedback on explicit Test / Debug (F5), live Configuration .properties caret-to-Message highlighting with wrapped-line scrolling, resizable editor panes with GridSplitters, a New parser template picker for all six families, and a multi-event stepper in EventPreviewDialog.
- Clamp window sizes, minimums and positions into the active display working area for small, high-DPI and remote-console screens, add Escape-to-close on secondary dialogs, and place SubmessagesDialog Message ID and body previews side-by-side for compact heights.
- Extend offline parser suggestion to all six parser families with automatic JSON and XML detection, and add live extracted token snippets in event mapping across all families.
- Reuse compiled EventPipelineSession snapshots across batch runs and fix parser inspection, map path containment, timestamp/IPv4 conversion, properties layout and WinForms minimum-size layout issues.
- Enable X11 overlay popups in the cross-platform edition to prevent tooltip and dropdown resize glitches under WSLg and XWayland.
- Add worked examples in examples/json/ and examples/formats/, documentation in docs/PARSER_FORMATS.md, and expanded core and UI regression coverage.

## 2.8.0 — 2026-10-20

- Add an exact-ID category CSV editor with searchable rows and a persistent, editable category dictionary.
- Export parser map processors or vendor/product native categorizer maps, preserving existing processor order.
- Preview native categorization from a local categorizer directory, including already-categorized event skipping.
- Search event-mapping tokens by name or captured text and show snippets in the dropdown.
- Evaluate event processing in batch log tests, with category values, map-row traces and incomplete/uncategorized filters.
- Add documented deployment distinctions, examples, core regressions and Windows/Linux UI coverage.

## 2.7.3 — 2026-10-20

- Complete action-button icons for navigation, creation, editing, format insertion and confirmation dialogs.
- Replace redundant text arrows/pluses with descriptive labels; retain shortcuts and meaningful format syntax.
- Allow button captions to wrap and apply consistent spacing to dynamically inserted actions.
- Give mapping Remove buttons sufficient width and simplify the compact submessage sidebar and tabs.
- Preserve a usable submessage results area at minimum size and bound long route diagnostics.
- Extend Windows/Linux UI checks to icon coverage and compact dialog bounds; retain the 2.7.2 mouse-click crash regressions.

## 2.7.2 — 2026-10-20

- Fix a reproducible Linux/WSLg stack overflow when clicking the submessage Message ID input preview.
- Restore the editor's normal minimum viewport height to prevent recursive caret scrolling during mouse selection.
- Add routed mouse press/release regressions for body and ID previews, compact windows and wrapped IDs.

## 2.7.1 — 2026-10-20

- Add an original application icon to native windows and the Windows executable.
- Add consistent vector action icons while retaining visible labels and accessible button names.
- Bundle editable SVG/PNG/ICO assets and an offline regeneration script.
- Document proposed visual improvements in docs/VISUAL_DESIGN.md.

## 2.7.0 — 2026-10-20

- Show the raw routing ID token and its extraction status above the submessage body.
- Keep URLs and email addresses as plain editor text so capture highlights can split them correctly.
- Add searchable connector field selection to submessage mappings, sharing the persistent custom field catalog.
- Search submessage IDs, patterns and mapping values while preserving draft edits and original indices.

## 2.6.0 — 2026-10-20

- Detect unsupported parser families and report duplicate property keys with source lines.
- Add an offline event preview with supported conversions, conditional maps, submessage assignments and a field-write trace.
- Resolve explicit map dependencies and preview exact-match CSV processors in order, including overwrite rules.
- Add reusable JSON expected-event tests with PASS, FAIL and INCOMPLETE results.
- Include worked parser, CSV maps and expected-event fixtures. See docs/EVENT_PIPELINE.md for supported behavior and limitations.

## 2.5.0 — 2026-10-20

- Show documented event-field types, lengths, ranges, restrictions and source/version in the mapping catalog.
- Add persistent local field definitions and overrides, with restoration of built-ins.
- Use locally defined types in mapping diagnostics without changing existing parser assignments.
- Update metadata from the public connector parser CE 24.3 guide, including oldFileSize/oldFileType and 4000-length custom strings.
- Preserve the regex insertion point during caret-driven element highlighting and asynchronous preview refresh in both editors.
- Document a public Sysmon parser review and prioritized compatibility improvements.

## 2.4.0 — 2026-10-20

- Add a shared persistent local regex preset library with create, edit, delete and full-selection validation in the main and submessage editors.
- Include editable IPv4, IPv6, ASCII FQDN, MAC, integer and UUID presets with documented scope.
- Add one-step undoable selection replacement and capturing-group wrapping.

## 2.3.5 — 2026-10-20

- Enable automatic submessage previews by default, including regex edits and pattern switching, and restore caret-to-capture highlighting after asynchronous refresh.
- Document default definitions with ordered pattern alternatives and verify first-match, no-match and known-ID behavior.
- Expose local submessage limits and enforce the per-definition pattern limit when exporting unfinished drafts as well as validated configurations.

## 2.3.4 — 2026-10-20

- Color selected log details by parser stage: green for matched extraction, red for a failed stage or unresolved routing token, and orange for partial or uncertain results.
- Explain partial-prefix estimates, missing suffixes and empty inputs without claiming an exact regex failure location.
- Keep capture selection in blue and compute partial previews only for the selected log, with cancellation on navigation.

## 2.3.3 — 2026-10-19

- Explain missing submessage routes in log-file details: routing token, captured ID, configured exact IDs, and why no pattern was tested.
- Clarify that message IDs are exact values rather than display labels.
- Add a Windows NetFt example with one default submessage and four regex alternatives, plus tab-delimited sample logs and routing regression coverage.

## 2.3.2 — 2026-10-19

- Keep the extracted body visible while editing or switching submessage patterns.
- Extract main tokens independently of invalid or unfinished submessage drafts; saving still validates all patterns.
- Add body and message-ID token dropdowns from declared main tokens, with automatic input refresh.
- Explain unavailable body values and cover initial loading, invalid patterns, and dropdown changes with regression tests.

## 2.3.1 — 2026-10-19

- Display the extracted submessage.token value as the submessage workbench input, with token-relative capture and partial-debug highlights.
- Keep the editable full event in an Original log tab and extract the configured token when the window opens or F5 is pressed.
- Clear missing/stale body previews and distinguish an empty captured value from failed extraction.
- Verify token selection against the local and official connector parser Developer's Guide and add regressions for body changes and failed main matching.

## 2.3.0 — 2026-10-19

- Preview matching regex prefixes when the complete regex fails, in both the main window and submessages.
- Highlight partial text in orange and navigate individual regex elements while preserving original-log offsets.
- Keep actual parser matching and routing separate from the explicitly labeled partial hypothesis.
- Bound prefix probes and cover nested groups, alternatives, quantifiers, anchors, trimming and cancellation with regressions.

## 2.2.1 — 2026-10-19

- Insert new properties beside their category and indexed siblings instead of at the end of the parser.
- Preserve existing submessage and extra processor positions during editor updates.
- Preserve unchanged raw lines and newline style, and avoid repeated processor-comment duplication.
- Cover tokens, nested submessages, event mapping, severity, processors and repeated saves with regression tests.

## 2.2.0 — 2026-10-19

- Redesigned the shared cross-platform submessage editor with persistent message/regex editors,
  separate capture, element, field, advanced-mapping and diagnostics tabs, and clear routing status.
- Added regex-element stepping, clickable capture previews, F5 and optional automatic preview.
- Added independent selected-pattern debugging without changing actual message-ID or pattern routing.
- Preserved full-log highlight offsets through trimming and long body captures; added regression coverage.

## 2.1.0 — 2026-10-19

- Added offline parser proposals from sample logs, with tokens, inferred event fields,
  ordered submessage alternatives, conventional textual severity mappings and sample coverage.
- Added raw token snippets and string-constant previews to event mapping.
- Added source-order regex element navigation with message highlights and explicit unsupported-syntax diagnostics.
- Added regression tests and a guide describing inference assumptions and debugging limits.

## 2.0.1 — 2026-10-14

- Added visible borders and inner padding to message, regex and configuration editors.
- Aligned text inputs, type selectors and buttons across native platforms.
- Kept token format builders on the same row and allocated more width to formats.
- Removed unnecessary input minimum widths that could overflow narrow grid columns.
- Widened the regex timeout input to prevent clipped values on Linux.
- Added native regression checks for wrapped regexes, compact viewports and token alignment.
- Validated the UI on Windows and Ubuntu 26.04 LTS under WSLg.

## 2.0.0 — 2026-10-14

- Added a native Avalonia desktop edition with Windows, Linux and macOS targets.
- Reused ParserCore for properties, regex debugging, token generation, event mapping,
  severity rules, extra processors and ordered submessage routing.
- Added colored message captures, regex group navigation, token snippets, format
  templates, 100-step undo/redo, offline English help and a log-file workbench.
- Added native UI regression tests and self-contained Linux x64 / Windows x64 packaging.
- Verified the native UI on Windows and Ubuntu 26.04 LTS x64 under WSLg.
- Kept the existing Windows WinForms solution available separately. macOS targets
  are available from source but have not been runtime-tested in this release.

## 1.1.0 — 2026-10-14

- Translated all application menus, dialogs, tooltips, accessibility descriptions,
  validation messages and test results into English.
- Translated all eleven searchable offline help topics and the user guide.
- Updated UI regression expectations and screenshots for the English interface.
- Set English framework diagnostic messages without changing the culture used
  for data or regular expressions. Native Windows dialogs follow Windows language settings.
- Prepared C# sources and a matching framework-dependent application package.

Requires Windows and .NET 10 Windows Desktop Runtime. Parser properties, token
names, user log content and connector expressions are preserved as entered.
