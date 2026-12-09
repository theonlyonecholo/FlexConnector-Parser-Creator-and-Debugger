# Event preview and expected-event tests

Available from **Event preview / tests…** in the main window and log-file tester.
This is an offline preview of supported stages, not the proprietary connector
runtime. The existing log-file result list still tests regex extraction and routing.

## Workflow

1. Load a parser and sample log, then open the preview.
2. Inspect **Configuration snapshot**. The window uses this snapshot; reopen it
   after changing the parser.
3. Choose a **Dependency root** matching your local connector configuration root.
   Relative `extraprocessor[n].filename` paths resolve below this directory.
4. Evaluate the event. The result contains final fields, ordered writes with
   previous/new values, diagnostics and dependency paths.
5. Edit or load **Expected tests (JSON)**, run tests and save them for reuse.

Try `examples/event-pipeline.sdkrfilereader.properties`, either line from its
`.log`, and the examples directory as dependency root. Load
`event-pipeline.expected.json` for two complete assertions.

**INCOMPLETE** means a failed parse, ambiguity, missing dependency, unsupported
operation or other unresolved processing step. Such a case cannot pass an
expected-event test. A complete local result only means the modeled stages were
evaluated; validate production parsers in the target connector.

## Compatibility inspection

The inspector recognizes Regex, JSON, Delimited, Key-value, XML, and Database
indicators in keys and filenames. Any unambiguous single supported family is
evaluated by `EventPipelineSession`; mixed-family or unknown configurations remain
inspectable while marking event evaluation incomplete.
Duplicate keys show their physical source lines and effective last value;
source text is preserved and the preview is marked incomplete.
See [Supported parser formats](PARSER_FORMATS.md) for per-family options and examples.

## Modeled stages

The local order is main token conversion, main event/additional-data assignments,
global conditional maps, selected submessage assignments, selected-pattern
conditional maps, then numbered extra processors. This order is an inspectable
local model, not a certification of every connector version's execution order.

Conditional maps support token/field selectors, ordered value branches and a
default branch without `.values`. Submessage mappings support `$n`, reordered
expressions, declared types/formats and extra assignments.

Supported expressions:

- `__stringConstant`, `__integerConstant`, `__longConstant`
- `__concatenate`, `__ifThenElse`, `__oneOf`, `__oneOfInteger`, `__oneOfLong`, `__oneOfAddress`
- `__safeToInteger`, `__safeToLong`, `__safeToDouble`, `__safeToDate`
- `__toLowerCase`, `__toUpperCase`, `__stringTrim`, `__stringReplace`, `__replaceAll`
- `__regexToken`, `__regexTokenNoWarning`, `__regexTokenAsAddress`, `__regexTokenAsInteger`
- `__getProtocolName`, `__simpleMap`, `__extractNTUser`, `__extractNTDomain`
- `__stringToIPv6Address`, `__hexStringToAddress`, `__numberToAddress`, `__getLongMACAddressByHexString`
- `__parseMultipleTimeStamp`, `__useCurrentYear`, `__createOptionalTimeStampFromString`, `__createTimeStampFromString`, `__createSafeLocalTimeStamp`, `__createLocalTimeStampFromSecondsSinceEpoch`, `__longToTimeStamp`

Expressions can reference tokens, current fields and submessage captures.
Nested calls and quoted arguments are supported. Numeric fallback selects the
first nonempty value before parsing it. Safe numeric failures produce null.
Unknown operations remain unresolved; no arbitrary code is executed.

Token types: String, Integer, Long, Double, IPAddress (strict IPv4 / IPv6),
MacAddress, RegexToken, Date, Time and a TimeStamp subset.
Timestamp, date and time formats supported:

```text
yyyy-MM-dd HH:mm:ss
yyyy-MM-dd HH:mm:ss.SSS
'"'yyyy-MM-dd HH:mm:ss'"'
yyyy/MM/dd HH:mm:ss
yyyy/MM/dd HH:mm:ss.SSS
MM/dd/yyyy HH:mm:ss
MM/dd/yyyy HH:mm:ss.SSS
hh:mm:ss aa MM/dd/yyyy
HH:mm MM/dd/yy
dd/MMM/yyyy:HH:mm:ss Z
dd/MMM/yyyy:HH:mm:ss
MMM dd HH:mm:ss
MMM  d HH:mm:ss
MMM dd HH:mm:ss yyyy
EEE MMM dd HH:mm:ss yyyy
yyyyMMdd'T'HHmmssSSS
yyyyMMddHHmmssSSSZ
yyyyMMddHHmmss
yyyy-MM-dd
yyyy/MM/dd
MM/dd/yyyy
HH:mm:ss
HH:mm:ss.SSS
yyyy-MM-dd'T'HH:mm:ss
yyyy-MM-dd'T'HH:mm:ss'Z'
yyyy-MM-dd'T'HH:mm:ss.SSS'Z'
yyyy-MM-dd'T'HH:mm:ss z
yyyy-MM-dd'T'HH:mm:ssX
yyyy-MM-dd'T'HH:mm:ssXXX
yyyy-MM-dd'T'HH:mm:ss.SSSXXX
yyyy-MM-dd'T'HH:mm:ss.SSSSSSSXXX
yyyy-MM-dd'T'HH:mm:ssZ
yyyy-MM-dd'T'HH:mm:ss.SSSZ
```

Timestamps become epoch milliseconds; timestamps without offsets use the
configured `event.deviceTimeZone` when recognized (IANA/Windows IDs or fixed
UTC offsets) and otherwise fall back to UTC. Unrecognized time zones are
reported as incomplete. Target integer, long, address and timestamp fields
receive type checks. `severity.map.*` rules normalize `event.deviceSeverity`
into `event.agentSeverity` (`Low`, `Medium`, `High`, `Very-High`), while
overlapping rules are reported as ambiguous and incomplete. Schema lengths and
destination-specific ranges are checked separately against the selected schema
profile (see below).

## Map files

Explicit `map` extra processors support CSV headers such as:

```csv
event.destinationPort,set.event.applicationProtocol
80,http
22,ssh
```

All getters must match. Getter headers:

- `event.X` (or a bare field name): exact match. Rows are looked up by key.
- `regex.event.X`: the cell is a regex that must match the whole value; rows are
  tried in file order and the first match wins.
- `range.event.X`: `low-high` (or `low..high`, needed for IPv6) inclusive ranges of
  decimal numbers or IP addresses; a single value matches exactly.

Setter headers are `set.event.X`, `set.additionaldata.X` and
`set.expr(a|b).event.X`. An expression setter cell is an connector expression over
the declared variables, taken from the current event fields (with or without the
`event.` prefix); a declared variable that is not set is null.

Quoted cells, embedded newlines and doubled quotes are supported; a quote inside an
unquoted cell is literal text. A map without getters can contain one unconditional
row, and a map with only a header row matches nothing.
Options include `allowoverwrite`, `casesensitive`, `trimgettertokens`,
`trimsettertokens` and `charencoding`; corresponding CSV flags are supported.
Overwrite, case sensitivity and trimming default to true.
Existing non-null values are retained when overwrite is disabled.

Local default encoding is strict UTF-8, whereas the connector's default can
depend on its platform. ASCII and Latin-1 are also supported. Select an explicit
encoding for reproducible tests.

Duplicate getter tuples follow the connector: the first row wins and the trace names
the ignored duplicates. `!Flags EnfrcUniqID` (unique IDs enforced) rejects them.
Unavailable or unsupported processing stops later processors rather than
pretending they ran. Files are limited to 4 MB, 100,000 rows and 128 columns.
All 319 map files shipped with connector 8.5.2 load.
Paths must resolve beneath the selected root; use trusted local dependencies.

## Chained parser extra processors

In addition to `map` (CSV), `EventPipelineSession` executes downstream `json`, `regex`,
`delimited`, `keyvalue`, `standardkeyvalue`, and `xml` extra processors locally against
the configured `field` (default `event.message`). Conditional processor properties
(`conditionfield`, `conditiontype`, `conditionvalues`) are evaluated before running
each processor, skipping non-matching processors without failing the event. Filename
stems without a `.properties` suffix resolve standard family extensions beneath the
dependency root, `overrideeventmappings` and `clearfieldafterparsing` are respected,
and recursive nesting is bounded to 8 levels. `EventPipelineSession` compiles
configuration and caches loaded maps and sub-sessions once across batch runs;
`EvaluateAll` emits all triggered events for JSON array triggers, multi-event XML
documents, and multi-row Database samples, which can be stepped through in
**Event preview / tests…**. `ignore.regex` and `line.filter.regex` are evaluated in
both single-event preview and batch loading, and `multiline.starts.regex` /
`multiline.ends.regex` assemble multiline events when opening files in **Test log
file…**.

`ntsubparser` processors select a Windows application parser from the event: the
`eventsourcefield` value (for example `Microsoft-Windows-Security-Auditing`) is
lowercased and reduced to letters and digits, and
`nt/nt_eventlog.<source>.sdkrfilereader.properties` beneath the dependency root
parses `eventnamefield`. When no file exists for the source,
`nt/nt_eventlog.common.sdkrfilereader.properties` is used. Parser files may use
`_include_` lines; includes resolve beneath the dependency root, at most 8 levels
deep, without cycles and within 4 MB in total.

## Schema profiles

**Event preview / tests…** checks the final fields against a schema profile:
type (integer, long, IP or MAC address, epoch-millisecond timestamp), maximum
length, numeric range and allowed values. Errors and warnings appear in the
Schema check column of the field table and in the status line. Fields missing
from the profile are warnings, and so are fields the event format reference reserves for
event consumers (see [Event field catalog](EVENT_FIELD_CATALOG.md)).
`additionaldata.*` entries are not checked.

The built-in **connector parser 24.3 (documented)** profile comes from the event
field catalog. **Profiles…** copies it into editable per-user profiles (JSON,
stored as `schema-profiles.json` in the application data folder), for example to
model a destination that truncates or rejects values differently.

## Expected-event JSON

```json
{
  "version": 1,
  "cases": [
    {
      "name": "HTTP event",
      "log": "user=alice action=allow port=80",
      "fields": {
        "event.sourceUserName": "alice",
        "event.destinationPort": "80",
        "event.message": "HTTP traffic"
      },
      "absentFields": ["event.sourceAddress"]
    }
  ]
}
```

All non-null expected values are strings, including numbers and epoch timestamps.
Null asserts a present field with a null value; `absentFields` asserts no field.
Only listed fields are compared. Optional `route` checks the exact route string
reported by the preview. At least one assertion is required per case.
Limits: version 1, 500 cases, 4 MB fixture and 250,000 characters per log.

PASS requires complete processing and matching assertions. FAIL means complete
processing but mismatching assertions. INCOMPLETE takes precedence over FAIL.
Input changes cancel pending work and invalidate previous output.

## Boundaries and sources

Arbitrary undocumented operations, external scripts, automatic map directory
processing, live JDBC execution and the complete connector runtime are not
implemented here. Recognized unsupported stages are reported, but the inspector
is not an exhaustive validator of all possible keys. Regex evaluation uses .NET;
**Java regex check…** in the main window reports the known differences and, when a
JDK is installed, runs the same pattern in java.util.regex. All evaluation and
dependency reads are local.

The [category-map editor](CATEGORY_MAPS.md) creates exact event-class-ID CSVs,
and a local `categorizer/` directory opts into native categorizer preview after
supported processing. Batch testing now also runs event processing and shows
category values and incomplete processing separately from regex matches.

The implementation was checked against the public
[connector parser Developer's Guide, CE 24.3, July 2024](https://www.microfocus.com/documentation/arcsight/arcsight-smartconnectors-25.1/pdfdoc/flexconn_devguide/flexconn_devguide.pdf)
(in particular map files and extra processors) and the official
[Sub Messages documentation](https://www.microfocus.com/documentation/arcsight/arcsight-smartconnectors-8.4/flexconn_devguide/Content/convertFlex/Sub_Messages.htm).
The PDF's own version is CE 24.3 despite the hosting URL containing 25.1.
