# Core module reference

All paths below are relative to `csharp/ParserCore`. Values passed between models
are decoded strings unless explicitly described as complete properties source.

## PropertiesDocument.cs

- Constructor: parses logical lines, continuations, comments, separators and escapes.
- `Values` / `Get`: effective values; duplicate keys use the last definition.
- `Decode` / `Escape`: Java properties decoding and ASCII-safe encoding.
- `Set(key, value)`: replaces the existing key in place, removes duplicate definitions,
  appends missing keys, or deletes the key for a null value.
- `RemoveWhere`: removes only keys accepted by the predicate.
- `JoinSources`: adds the required boundary, including after an unfinished continuation.
- `Load` / `Save`: Latin-1/BOM-aware reading and ASCII/Unicode-escaped writing through
  a temporary destination-directory file.

Untouched raw blocks and comments are retained. This is not a byte-for-byte promise
for non-ASCII export. Invalid Unicode escapes produce `FormatException`; I/O failures
are handled by the owning form. Never normalize the whole document just to change
one property.

## RegexDebugger.cs

`Analyze` accepts a decoded expression, input, .NET flags, full-event/trim switches,
timeout and cancellation. `DebugResult` contains match spans, `DebugRow` records,
status, elapsed time and optional syntax diagnostics.

A row identifies match number, group number/name, repeated capture number, success,
original input position, length and value. Group zero is the whole match. Missing
groups have position -1; zero-length captures are valid but not paintable.

Limits: 250,000 input characters, 16,000 expression characters, 1,000 matches,
5,000 rows and a captured-value character budget. The approximate total execution
budget is two seconds plus the currently executing bounded operation. Syntax errors
and regex timeouts become diagnostics; cancellation propagates.

## RegexGroupMap.cs

`Build` returns capturing-group source regions. It handles escapes, character
classes/subtraction, comments, named groups and scoped inline options. Named-group
numbers come from the engine. `At` chooses the narrowest enclosing region.
Invalid, conditional or balancing expressions return no source map. Capture
evaluation remains the debugger's responsibility.

## ParserEvaluator.cs

The constructor validates/compiles an immutable source snapshot. `Evaluate` first
matches the entire event, extracts configured token groups, routes the body by
message ID, then accepts the first matching pattern in order.

`ParseState` distinguishes matched, main mismatch, missing route, submessage
mismatch and error. `ParserResult` exposes message ID, route, description, capture
details, attempts and the selected numeric submessage/pattern indices. With
`details=false`, summary results retain the route but omit capture/attempt lists.

Unknown IDs may use a definition without `messageid`. A known ID whose patterns
fail never falls back to default. `ParserCapture.Group` identifies the submessage
group for editor navigation; mapping names are display labels, not evaluated fields.
Repeated submessage groups expose their last value, unlike debugger capture history.

## TokenGenerator.cs

`Draft` reads engine group numbers, rejects gaps and proposes `TokenDefinition`
records. Names and metadata are retained by index; new names avoid collisions.
`Apply` checks count, contiguous indices, required values and unique names, then
writes the regex and token declarations and removes obsolete token indices.
It does not rename references in mappings or submessages.

## TokenFormats.cs

`Types`, `Suggestions`, `Symbols`, `IsDateTime` and `Help` provide the type catalog
and format-builder content. These are templates based on the guide, not date parsing
or conversion APIs. UI-facing help strings are English. Date/time symbols use
Java conventions, not .NET format strings.

## SubmessageConfiguration.cs

`Load` builds an editable model containing routing token names, trim behavior and
ordered `SubmessageDefinition` entries. Null `MessageId` means default. Unknown
definition and pattern options are kept in dictionaries.

`Apply` rewrites indexed definitions, recomputes counts/indices and validates the
result with `ParserEvaluator`. It retains unrelated configuration and rejects
definitions with no pattern. Limits are 1,000 definitions and 5,000 total patterns.
`NewPattern` creates a broad `(.*)` / `event.message` starting point.

## EventMapping.cs

- `Fields`: catalog of event field types (connector parser table plus the event format reference (Version 27)
  producer fields); custom fields remain supported.
- `Load` / `IsDirectField` / `IsAdditionalDataField` / `IsMappingTarget`: select direct
  `event.name`-style assignments and `additionaldata.name` entries. `additionaldata.enabled`
  and `additionaldata.duplicate.keys.allowed` are settings, never entries.
- `IsConsumerOnly`: fields the event format reference reserves for event consumers (`agent*` except
  `agentSeverity`, `customer*`, zone references, geo-location, `eventId`, parser
  identification). `rawEvent` is deliberately excluded; see the field catalog document.
- `AdditionalDataNameWarnings`: event format custom extension naming checks (one alphanumeric
  word, not an Extension Dictionary full or short name).
- `Tokens`: declared token names and types.
- `Constant`: builds a quoted `__stringConstant` expression.
- `Apply`: rejects invalid keys, empty expressions and duplicate targets; replaces
  direct and additionaldata assignments while preserving submessage mappings and other
  properties.
- `Warnings`: advisory missing-reference/type warnings, missing `event.name`, unknown
  fields, requestUrl/component conflicts, consumer-only targets, additionaldata naming,
  `additionaldata.enabled=false` and the Additional Data reporting limitation.

## EventFieldCatalog.cs

`EventFieldCatalog.BuiltIn` holds the documented type, length, restriction and source
of every `EventMapping.Fields` entry (connector parser CE 24.3 pp. 184–189; event format reference (Version 27)
for the added producer fields and the interface lengths, `CefSource`). Local overrides
and additions are stored in `event-fields.json`; see [Event field catalog](EVENT_FIELD_CATALOG.md).

## SchemaProfiles.cs

- `SchemaFieldRule` / `SchemaProfile`: one field's type, maximum length, numeric range
  and allowed values; a named set of rules.
- `SchemaValidator.Validate` / `Check`: errors for over-length values, non-numeric or
  out-of-range Integer/Long, non-Double values, invalid IP/MAC addresses and
  non-millisecond timestamps; warnings for disallowed values, fields missing from the
  profile and consumer-only fields. `additionaldata.*` is not validated.
- `SchemaProfileStore`: the built-in `Documented` profile (derived from the field
  catalog, with transportProtocol and agentSeverity allowed values) plus local profiles
  in `schema-profiles.json` (atomic save; at most 100 profiles of 2,000 fields).

## EventFieldTable.cs

`EventFieldTable.Build` turns an `EventPreview` into `EventFieldRow`s (field, value,
the last trace stage that wrote the value, schema check and severity), `event.*` first.
`Filter` requires every search word to match; `error` and `warning` match by severity.

## JavaRegexCheck.cs

- `Analyze`: findings for constructs that differ between java.util.regex and .NET
  (ASCII `\d \w \s \b` in Java, Java's extra `.` line terminators, syntax only one
  engine accepts).
- `EmulateJavaDefaults`: rewrites a pattern so .NET approximates Java's defaults.
- `Compare`: per sample line, the .NET result, the emulated result and, when
  `FindJava` locates a JDK (JAVA_HOME or PATH), the real java.util.regex result from a
  temporary source-file program (30 s timeout, temporary folder removed).
- `Describe`: plain-text report used by the dialog.

Expressions are stored unchanged after properties escaping. No expression evaluator
or return-type inference is provided. Warnings must not silently delete assignments.

## AdvancedConfiguration.cs

`ValidateSeverity`, `SeverityMatches`, `EvaluateSeverity` and `PreviewSeverity`
handle exact values, comma-separated lists and inclusive numeric ranges,
normalizing matching levels to `Low`, `Medium`, `High` or `Very-High`.
Overlapping rules are reported as ambiguous.

`ValidateProcessors` checks counts, contiguous indices, known types, required filenames
and recognized booleans. `ProcessorTemplate` generates editable starting blocks.
`Apply` updates severity and processor properties while retaining other content.
Linked files are neither located nor executed by this module.

## LogFile.cs

`Read` returns numbered `LogEntry` records, including blank lines. It accepts UTF-8
with BOM detection or Latin-1, checks cancellation during reading, and rejects
files over 32 MB or 50,000 lines. `ApplyParserRules` and `ReadForParser` optionally
assemble multiline events (`multiline.starts.regex`, `multiline.ends.regex`) while
preserving starting line numbers and apply `ignore.regex` and `line.filter.regex`.

## ParserInspection.cs

`Inspect` classifies `.properties` configurations into `Regex`, `JSON`, `Delimited`,
`Key-value`, `XML`, `Database`, mixed, or `Unknown` using property keys and explicit
connector parser filename suffixes (ignoring parent directory names). Also reports
duplicate keys with physical line numbers.

## JsonParser.cs, JsonParser.*.cs, JsonTokenGenerator.cs

`JsonParserEvaluator` is a partial class: `JsonParser.cs` holds the records and
evaluation, `JsonParser.Inspection.cs` leaf inspection and `SplitBatchEntries`,
`JsonParser.Paths.cs` path resolution and type inference, and `JsonParser.Spans.cs`
the UTF-16 value-span mapping. `JsonTokenGenerator` has its own file.


- `JsonParserEvaluator`: evaluates standalone and extra-processor JSON parsers
  (`trigger.node.location`, relative/absolute JSON pointer `token[n].location`,
  literal `/` keys, envelope root fallback, `isarray`, `additionaldata.enabled`,
  multi-line NDJSON evaluation in `Evaluate` and `InspectLeaves` with shifted
  UTF-16 value spans, non-blocking `Warnings` for duplicate token names with
  last-non-null merge in `EventPipeline`, and `SplitBatchEntries` for
  objects/arrays/NDJSON).
- `JsonTokenGenerator`: drafts, applies (reporting exact colliding indices on
  duplicate token names), and suggests JSON parser configurations from sample
  payloads.

## StructuredParsers.cs, DelimitedParser.cs, KeyValueParser.cs, XmlParser.cs, DatabaseParser.cs

`StructuredParsers.cs` holds the shared result records and `StructuredParserHelpers`;
each family's evaluator lives in its own file. Together they provide offline evaluators,
leaf discoverers, configuration writers, and parser suggesters for the remaining
connector parser families (zero external NuGet dependencies):

- `DelimitedParserEvaluator`: `delimiter`/`delimited.delimiter`, `quote`, `trim.tokens`,
  `comments.start.with`, and column tokens with exact UTF-16 spans.
- `KeyValueParserEvaluator`: `key.delimiter` (single- or multi-char), `key.value.delimiter`,
  quoted values, case sensitivity, `concatenatevalues`, and `additionaldata.enabled`.
- `XmlParserEvaluator`: XXE-safe XML (`DtdProcessing.Prohibit`, `XmlResolver = null`),
  `trigger.node.location`, `namespace[n].prefix/uri`, XPath + default-namespace fallback,
  `@attribute` selectors, and container-root batch splitting. Connector parsers that use
  `unique.element.path` and node-path token locations are evaluated through
  `XmlNodePath`; `ReadTrigger` / `WriteTrigger` keep the key that matches the syntax.
  Duplicate token names produce `Warnings` (last non-null value wins).

## XmlNodePath.cs

Parser and evaluator for dotted node paths: `root`, `self`, `parent`,
`child(name)[n]{filter}`, `children(name)`, `attribute(name|prefix:name)`, `text`,
`cdata` and `element`. Filters use `=`, `!=`, `.In."a,b"` and `.Matches."regex"`.
An unprefixed name matches the local name in any namespace. `LooksLikeNodePath`
supports family detection; `FromRelativeXPath` / `FromAbsoluteXPath` convert discovered
XPath leaves for parsers that use node paths.

## PropertiesIncludes.cs

`Expand` replaces `_include_` lines with the referenced properties files beneath a
dependency root (at most 8 levels, cycle detection, 4 MB in total) and reports
problems instead of throwing. Used by `EventPipelineSession` and the NT subparser.
- `DatabaseParserEvaluator`: `query` + SQL `SELECT` column extraction, evaluated offline
  against JSON, CSV (with header), or key=value sample rows.

## JavaRegexCompat.cs

`RewritePossessiveQuantifiers` translates Java-only possessive quantifiers
(`*+`, `++`, `?+`, `{m,n}+`) outside character classes into equivalent .NET
atomic groups `(?>...)` without altering capture-group numbering.

## EventExpressions.cs

Allowlisted evaluator for supported connector expressions (`__stringConstant`,
`__integerConstant`, `__longConstant`, `__concatenate`, `__ifThenElse`,
`__oneOf`, `__oneOfInteger`, `__oneOfLong`, `__oneOfAddress`, `__safeToInteger`,
`__safeToLong`, `__safeToDouble`, `__safeToDate`, `__toLowerCase`,
`__toUpperCase`, `__stringTrim`, `__stringReplace`, `__replaceAll`,
`__regexToken`, `__regexTokenNoWarning`, `__regexTokenAsAddress`,
`__regexTokenAsInteger`, `__getProtocolName`, `__simpleMap` in both `"k=v"` and
`(value, default, k1, v1, ...)` forms, `__extractNTUser`, `__extractNTDomain`,
`__stringToIPv6Address`, `__hexStringToAddress`, `__numberToAddress`,
`__getLongMACAddressByHexString`, `__parseMultipleTimeStamp`,
`__useCurrentYear`, `__createOptionalTimeStampFromString`,
`__createTimeStampFromString`, `__createSafeLocalTimeStamp`,
`__createLocalTimeStampFromSecondsSinceEpoch` and `__longToTimeStamp`), token
type conversions (`String`, `Integer`, `Long`, `Double`, `IPAddress`,
`MacAddress`, `RegexToken`, `Date`, `Time`, `TimeStamp`), and
`TryResolveTimeZone` for IANA/Windows IDs and fixed UTC offsets.

## EventPipeline.cs & MapFileProcessor.cs

- `EventPipelineSession`: compiles a configuration snapshot once and caches regexes,
  CSV maps, native categorizer maps, and downstream parser sub-sessions across batch
  evaluations. Evaluates all 6 parser families (`Evaluate`, `EvaluateWithSummary`,
  `EvaluateAll`), `ignore.regex`/`line.filter.regex`, `severity.map.*` normalization,
  and chained or conditional (`conditionfield`/`conditiontype`/`conditionvalues`)
  `map`, `json`, `regex`, `delimited`, `keyvalue`, `standardkeyvalue`, `xml` and
  `ntsubparser` extra processors with cycle-depth bounds. `ntsubparser` selects
  `nt/nt_eventlog.<source>.sdkrfilereader.properties` from `eventsourcefield`, falling
  back to `nt_eventlog.common`.
- `MapFileProcessor`: enforces root-path containment, resolves connector parser filename
  stems for parser extra processors, and loads bounded CSV maps (100,000 rows):
  exact, `regex.` and `range.` getters, `set.event.*`, `set.additionaldata.*` and
  `set.expr(...)` setters, first-row-wins duplicates and `!Flags EnfrcUniqID`.
  `InRange` handles decimal and IPv4/IPv6 ranges.
- `ParserCoverage` (`ParserCoverage.cs`): aggregates the `EventPreview`s of a batch
  run into quality hints: declared tokens (`EventPipelineSession.TokenNames`) that
  never received a value, and the average number and keys of unmapped
  additional-data fields. Single-threaded; used by the batch window.

## Error handling convention

Draft validation uses exceptions for invalid configuration; forms catch expected
format/argument/I/O errors and present them. Runtime mismatches are result states,
not exceptional control flow. Do not catch cancellation as an ordinary parse error.
The exact exception contract of a new API should be documented alongside its tests.
