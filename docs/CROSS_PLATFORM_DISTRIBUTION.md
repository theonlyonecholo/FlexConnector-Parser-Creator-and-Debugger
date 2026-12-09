# Connector Parser Studio 2.8.7 — native desktop application

Connector Parser Studio edits parser configurations, previews extracted fields,
and tests parsers against sample files.
[Technical references and third-party notices](REFERENCES.md).

This directory contains a self-contained application, including the .NET runtime.
Keep all files together. No separate .NET installation or PDF is required.

## Linux x64 / Ubuntu

Extract the archive into a directory you own and run from a graphical desktop:

```bash
bash connector-parser-studio.sh
```

The launcher checks for the system libraries below and a display, names any
missing package, and then starts `./ConnectorParserStudio.CrossPlatform`
(which can also be run directly after `chmod +x`).

The application uses X11; Wayland sessions need XWayland. On Ubuntu install:

```bash
sudo apt install libx11-6 libice6 libsm6 libfontconfig1
```

.NET also needs ICU: use `sudo apt install libicu78` on Ubuntu 26.04 or
`sudo apt install libicu74` on Ubuntu 24.04. Do not run the application with sudo.

## Windows x64

Run `ConnectorParserStudio.CrossPlatform.exe`. This release is unsigned;
organizational application policies may require approval from your IT team.

## Getting started

Choose **Parser → Open parser…** and select a configuration from `examples/` (including `examples/json/` and `examples/formats/`),
paste a corresponding sample into Message and press F5.
Use Tokens, Submessages, Event mapping, Category maps and Severity / processors
to edit the parser, and Event preview / tests to verify final event fields.
Test log file evaluates one parser against a sample file and reports routing,
extractions and event-processing completeness. Apply updates the editor; Save
writes the `.properties` file. Press F1 for searchable offline help. Ctrl+Z
undoes up to 100 text edits.

The local preview uses .NET regex (not Java), evaluates a documented subset of
connector operations and extra processors, and simulates database rows offline
without JDBC. Validate saved parsers in the target connector before use.

`SHA256SUMS.txt` covers the distribution files. On Linux verify them with
`sha256sum -c SHA256SUMS.txt`. `licenses/` contains dependency notices, including the SIL OFL 1.1 notices for the
bundled Selawik and Cascadia Mono fonts; these do not declare a license for this
project's own code. Under WSL the Linux build reads the Windows display scale (for
example 150%) and uses it automatically; set `AVALONIA_GLOBAL_SCALE_FACTOR` (for example
`1`) to override it.

This release was tested on Windows and Ubuntu 26.04 x64 under WSLg. macOS can be
built from the source project but has not been runtime-tested or notarized.
