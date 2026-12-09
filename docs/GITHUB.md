# Publishing this project on GitHub

For the cross-platform edition, use `scripts/verify-cross-platform.ps1` (or the Bash equivalent)
and `scripts/package-cross-platform.ps1`. The new package has `app/linux-x64/`
and `app/win-x64/`, each with its own runtime, notices and checksums. Attach separate
platform archives to a Release. The `scripts/package.ps1` script packages the WinForms
distribution described below. See [cross-platform packaging](CROSS_PLATFORM.md).

The prepared directory is an independent repository root: source, documentation,
examples and scripts live together; `app/` contains the compiled application.
The `app/` binaries are intentionally not ignored, so they can be synchronized
alongside the sources. For release downloads, ZIP `app/` and attach it to a GitHub
Release; retain the runtime requirement in the release description.

## First upload

Before publishing, confirm permission to distribute the project and its contributions.
This repository has no project-wide license. Keep each bundled dependency's notices.

1. Open the prepared directory in GitHub Desktop or another Git client.
2. Initialize a repository in this directory, review the files and create a commit.
3. Publish it to the chosen GitHub repository. No remote, account or credentials
   are preconfigured by this package.

Equivalent local setup from the prepared directory:

```powershell
git init -b main
git add .
git status
git commit -m "Initial C# parser designer"
```

Create/select your remote repository separately, then connect and push it using
your preferred Git client. Do not paste access tokens into source or scripts.

## What is excluded

`.gitignore` excludes temporary build output, SDK caches and IDE settings.
Synthetic `.log` examples remain included because they are
part of the regression tests.

Package scripts exclude PDF manuals. Bundled samples are selected by `scripts/packaged-examples.txt`.
Do not commit vendor material such as manuals, shipped connector parsers, map
files or samples copied from them. Examples and fixtures must be original,
synthetic content (documentation IP ranges such as 192.0.2.0/24, invented
product names), and help text must be written in the project's own words with
page references to the public guides.

## Updating a release

Use the verification and packaging scripts for the intended edition. Publish
matching source and application packages from the same build. The packaging
script generates the SHA-256 manifest for each application package.

The package does not initialize Git or upload files automatically.
