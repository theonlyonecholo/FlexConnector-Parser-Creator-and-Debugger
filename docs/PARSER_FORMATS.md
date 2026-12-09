# Parser formats and extra processors

The cross-platform workbench supports authoring, token discovery, event preview,
offline batch testing for six connector
parser families: regex, JSON, delimited, key-value, XML and database. All
evaluators live in `ParserCore` without external NuGet packages and run locally.

## Family detection

`ParserInspection.Inspect` classifies a `.properties` file using its property
keys and explicit connector parser filename suffixes. Parent directory names are
ignored. Mixed-family configurations (such as `regex` combined with
`key.delimiter`) and unknown files remain inspectable, but event evaluation
marks them incomplete rather than guessing a parser type.

| Family | Typical file suffixes | Primary properties | Example |
| --- | --- | --- | --- |
| Regex | `.sdkrfilereader.properties` | `regex` | `examples/sample-firewall.sdkrfilereader.properties` |
| JSON | `.jsonparser.properties`, `.sdkjsonfilereader.properties` | `trigger.node.location`, `token[n].location` | `examples/json/cloud-audit.jsonparser.properties` |
| Delimited | `.sdkfilereader.properties` | `delimiter`, `delimited.delimiter` | `examples/formats/firewall-csv.sdkfilereader.properties` |
| Key-value | `.sdkkeyvaluefilereader.properties`, `.keyvalueparser.properties` | `key.delimiter`, `key.value.delimiter` | `examples/formats/sysmon-kv.sdkkeyvaluefilereader.properties` |
| XML | `.xmlparser.properties`, `.sdkxmlfilereader.properties` | `trigger.node.location`, `namespace[n].*`, XPath `/@`, `[@` and `//` | `examples/formats/windows-event.xmlparser.properties` |
| Database | `.sdkdatabase.properties`, `.sdkibdatabase.properties`, `.sdktbdatabase.properties` | `query` | `examples/formats/audit-db.sdkdatabase.properties` |

Without a file name (a pasted parser), some locations fit both JSON and XML. URL-style
keys (`http://...`) and keys that start with `@` (`@odata.type`, `@timestamp`) are JSON
keys, not XPath. A parser whose locations are only plain absolute paths such as
`/Event/System/EventID` is treated as JSON unless the Message sample is an XML
document; then the main window evaluates it as XML (`ParserInspection.SampleFamilyHint`).
Save it with a `.xmlparser.properties` name to make the choice permanent.

Checked against the 2,700 parser files released with connector 8.5.2: every
file is classified by its suffix; pasted without a name, 478 of 479 JSON parsers are
detected as JSON and none as XML (the remainder have no family-specific keys).
The 47 released `.xmlparser.properties` files use dotted node paths instead of
XPath, and all of them load and evaluate:

- `unique.element.path=root.children(Event)` selects each event element.
- Token locations walk from the event element: `child(System).child(EventID).text`,
  `child(Data){attribute(Name)=Port}.text`, `attribute(xsi:type)`,
  `parent.attribute(id)`, `child(Item)[2].cdata`, `element` (outer XML).
- Filters compare a relative path with `=`, `!=`, `.In."a,b"` or
  `.Matches."regex"`. An unprefixed name matches the local name in any namespace.

The XML event location editor reads and writes whichever key the parser uses
(`trigger.node.location` for XPath, `unique.element.path` for node paths).
A duplicate token name produces a warning; the last non-null value wins.
`examples/formats/waf-report.*` is an original node-path example with expected
fields.

## JSON parsers

JSON parsers select each event root with `trigger.node.location` (`/` for a
single object per event, or an array path such as `/records` when one document
contains multiple events). Each token uses `token[n].location` relative to the
trigger node or from the document root. When an array trigger is used, envelope
fields outside the array fall back to the document root.

Optional properties include `token[n].isarray=true` to join array elements and
`additionaldata.enabled=true` to expose unmapped leaf values as
`additionaldata.*`. Escaped JSON pointer segments (`~1`, `~0`) and literal keys
containing `/` (such as Azure `http://schemas.microsoft.com/identity/claims/...`
keys) are both supported.

Open **Tokens…** in JSON mode to edit `trigger.node.location` and token paths in
`JsonTokensDialog`, or use **Discover from JSON** to populate leaf paths from
**Message**. Both **Message** and **Test log file…** accept single JSON objects,
top-level arrays and line-delimited JSON (NDJSON, one JSON object per line);
when multiple JSON events are loaded into **Message**, **Event preview / tests…**
provides an **Event 1 of N** stepper to inspect each event. If an existing JSON
parser declares duplicate `token[n].name` entries, local evaluation still runs
using the last non-null match per token name and reports the exact colliding
token indices as warnings in **Diagnostics**.

## Delimited parsers

Delimited parsers read `delimiter` (or `delimited.delimiter`), optional `quote`
(default `"`, or `quote=none` to disable quoting), `trim.tokens` and
`comments.start.with`. Tokens address 0-based columns by index or explicit
`token[n].location`.

Open **Tokens…** to configure separator, quote and trimming options in
`StructuredTokensDialog` and extract sample column values from **Message**.

## Key-value parsers

Key-value parsers read `key.delimiter` (default space; multi-character delimiters
such as `&&` are supported), `key.value.delimiter` (default `=`), `trim.tokens`
(default `true`), `keyvalue.casesensitive` / `casesensitive` / `Casesensitive`,
`concatenatevalues` and `additionaldata.enabled`. Quoted values containing
delimiters or escaped quotes are preserved.

Each token matches a source key named by `token[n].location`, `token[n].key` or
`token[n].name`. Set `concatenatevalues=true` to combine duplicate keys with
commas instead of retaining only the last value.

## XML parsers

XML parsers use `trigger.node.location` to locate each event element (such as
`/` or `/Events/Event`) and optional `namespace[n].prefix` / `namespace[n].uri`
declarations. Token locations accept relative or absolute XPaths to elements and
`@attribute` values. Default-namespaced documents (`xmlns="..."`) also resolve
via local-name fallback when plain element paths are written.

For safety, XML parsing disables DTDs and external entities
(`DtdProcessing.Prohibit`, `XmlResolver = null`, zero entity expansion and a
4 MB input limit). In **Test log file…**, container documents whose root
contains repeated child elements of the same name split into one batch entry per
event element while preserving root attributes and namespaces. **Suggest
parser…** selects XML mode automatically when sample input begins with `<`.

## Database parsers

Database parsers configure a SQL statement in `query` and map result-set column
names in `token[n].location`, `token[n].column` or `token[n].name`. Optional
`additionaldata.enabled=true` exposes unmapped columns.

The workbench does not execute SQL or open JDBC connections. Paste sample rows
into **Message** (or load a file in **Test log file…**) as JSON objects or
arrays, CSV with a header row, or key=value lines. **Discover from sample**
reads sample columns and can also extract projected column names and aliases from
`SELECT ... FROM`. Event preview adds a diagnostic noting that database rows are
simulated offline.

## Chaining formats with extra processors

A parent parser (such as a syslog regex parser placing the payload in
`event.message`) can chain downstream processors via **Severity / processors…**:

```properties
extraprocessor.count=1
extraprocessor[0].type=json
extraprocessor[0].filename=syslog-payload.jsonparser.properties
extraprocessor[0].field=event.message
extraprocessor[0].flexagent=true
extraprocessor[0].clearfieldafterparsing=false
extraprocessor[0].overrideeventmappings=true
```

Local evaluation supports `json`, `regex`, `delimited`, `keyvalue`,
`standardkeyvalue`, `xml` and `map` processors. Set **Dependency root** in
**Event preview / tests…** (or save the parser before opening **Test log
file…**) so relative filenames resolve beneath that directory.

When `filename` omits the extension, `MapFileProcessor.Inspect` checks standard
family suffixes (`.jsonparser.properties`, `.sdkrfilereader.properties`,
`.sdkfilereader.properties`, `.keyvalueparser.properties`,
`.xmlparser.properties`, `.properties`). For `standardkeyvalue`, `key.delimiter`
defaults to `,` if omitted in the referenced file. `field` defaults to
`event.message`; `overrideeventmappings=false` retains non-null parent values;
`clearfieldafterparsing=true` removes the source field after downstream parsing.
Conditional processor rules (`conditionfield`, `conditiontype` and
`conditionvalues`) are evaluated before running each processor; non-matching
processors are skipped cleanly in the trace. Nested processor depth is bounded
to 8 levels, and paths outside the dependency root are rejected.

## Workbench features for multi-format editing

- **New…** (`NewParserDialog`) provides starter configurations and sample
  messages for all six parser families.
- **MainWindow** adapts tab headers, sync buttons and regex-only options to the
  active parser family and provides resizable `GridSplitter` panes for multi-line
  JSON and XML payloads.
- **Event preview / tests…** includes **Previous event** and **Next event**
  controls to inspect every event emitted from JSON array triggers, multi-event
  XML documents and multi-row database samples.
- On Linux/X11 and WSLg, Avalonia runs with `X11PlatformOptions.OverlayPopups`
  enabled so tooltips and dropdowns render inside the window overlay without
  XWayland/RDP popup resize artifacts.

## Worked examples

- `examples/json/cloud-audit.jsonparser.properties` (`.jsonl`, `.expected.json`):
  standalone JSON parser with `additionaldata.enabled=true` and conditional maps.
- `examples/json/syslog-json.sdkrfilereader.properties` with
  `syslog-payload.jsonparser.properties`: syslog regex header delegating a JSON
  body via `extraprocessor[0].type=json`.
- `examples/formats/firewall-csv.sdkfilereader.properties` (`.log`,
  `.expected.json`): quoted CSV delimited parser.
- `examples/formats/sysmon-kv.sdkkeyvaluefilereader.properties` (`.log`,
  `.expected.json`): multi-character `&&` key-value parser with additional data.
- `examples/formats/windows-event.xmlparser.properties` (`.xml`,
  `.expected.json`): multi-event XML parser with element and `@attribute` XPaths.
- `examples/formats/waf-report.xmlparser.properties` (`.xml`, `.expected.json`):
  node-path XML parser (`unique.element.path`, `child(...)`, filters,
  `attribute(...)`, `parent`) for a fictional web application firewall report.
- `examples/formats/audit-db.sdkdatabase.properties` (`.json`,
  `.expected.json`): database parser tested offline against JSON sample rows.
- `examples/formats/syslog-kv.sdkrfilereader.properties` with
  `syslog-kv-detail.keyvalueparser.properties`: syslog regex delegating a
  key-value body via `extraprocessor[0].type=keyvalue`.

## Scope

Local evaluation is an offline authoring preview, not the connector
runtime. Live JDBC queries, arbitrary undocumented `__`
operations, `RegexToken` substitutions and connector-specific multiline ingestion
are not executed locally. Always validate saved `.properties` files in the
target connector before production deployment.
