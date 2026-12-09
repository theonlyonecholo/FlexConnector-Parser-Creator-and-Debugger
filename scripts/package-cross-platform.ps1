# Create an independent source tree and matching self-contained native applications.
param(
    [string]$Destination = '',
    [string[]]$Runtimes = @('linux-x64', 'win-x64'),
    [string]$PackageCache = ''
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'packaging-content.ps1')
function Get-RelativePath([string]$BasePath, [string]$TargetPath) {
    $base = [IO.Path]::GetFullPath($BasePath).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $target = [IO.Path]::GetFullPath($TargetPath)
    [Uri]::UnescapeDataString(([Uri]$base).MakeRelativeUri([Uri]$target).ToString()).Replace('/', [IO.Path]::DirectorySeparatorChar)
}
$repositoryRoot = Split-Path $PSScriptRoot -Parent
if ([string]::IsNullOrWhiteSpace($Destination)) {
    # The release folder follows the single solution version in csharp/Directory.Build.props.
    $version = ([xml](Get-Content -LiteralPath (Join-Path $repositoryRoot 'csharp/Directory.Build.props') -Raw)).Project.PropertyGroup.Version
    if ([string]::IsNullOrWhiteSpace($version)) { throw 'Version not found in csharp/Directory.Build.props.' }
    $Destination = Join-Path $repositoryRoot "GitHub-Ready/Connector-Parser-Studio-$version"
}
$Destination = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $Destination) { throw "Destination already exists: $Destination" }
foreach ($rid in $Runtimes) {
    if ($rid -notin @('linux-x64', 'linux-arm64', 'win-x64', 'win-arm64', 'osx-x64', 'osx-arm64')) { throw "Unsupported runtime: $rid" }
}
$cache = if ($PackageCache) { [IO.Path]::GetFullPath($PackageCache) } else { Join-Path $repositoryRoot '.nuget-packages' }
$project = Join-Path $repositoryRoot 'csharp/ParserDesigner.CrossPlatform/ParserDesigner.CrossPlatform.csproj'
New-Item -ItemType Directory -Path $Destination | Out-Null

Push-Location $repositoryRoot
try {
    foreach ($rid in $Runtimes) {
        $output = Join-Path $Destination "app/$rid"
        dotnet publish $project -c Release -r $rid --self-contained true -o $output --source https://api.nuget.org/v3/index.json "-p:RestorePackagesPath=$cache" --nologo
        if ($LASTEXITCODE -ne 0) { throw "Publish failed for $rid. The destination is incomplete." }
        # Symbols are excluded by Git; keep them out of the release manifest as well.
        Get-ChildItem -LiteralPath $output -Recurse -File -Filter '*.pdb' | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
        Copy-Item -LiteralPath (Join-Path $repositoryRoot 'docs/CROSS_PLATFORM_DISTRIBUTION.md') -Destination (Join-Path $output 'README.md')
        Copy-Item -LiteralPath (Join-Path $repositoryRoot 'docs/REFERENCES.md') -Destination $output
        if ($rid -like 'linux-*') {
            # Launcher that checks ICU, X11 libraries and a display before starting the application.
            $launcher = 'connector-parser-studio.sh'
            $launcherText = [IO.File]::ReadAllText((Join-Path $repositoryRoot "scripts/linux/$launcher"))
            [IO.File]::WriteAllText((Join-Path $output $launcher), $launcherText.Replace("`r`n", "`n"), [Text.UTF8Encoding]::new($false))
        }
        Copy-PackagedExamples $repositoryRoot $output
        $licenses = Join-Path $output 'licenses'
        New-Item -ItemType Directory -Path $licenses | Out-Null
        Copy-Item -Path (Join-Path $repositoryRoot 'docs/licenses/*') -Destination $licenses

        # Include upstream package notices, including bundled native libraries/runtime.
        $assets = Get-Content -LiteralPath (Join-Path $repositoryRoot 'csharp/ParserDesigner.CrossPlatform/obj/project.assets.json') -Raw | ConvertFrom-Json
        $packageDirectories = @($assets.libraries.PSObject.Properties | Where-Object { $_.Value.type -eq 'package' } | ForEach-Object { Join-Path $cache $_.Value.path })
        $runtimeRoot = Join-Path $cache "microsoft.netcore.app.runtime.$rid"
        $packageDirectories += @(Get-ChildItem -LiteralPath $runtimeRoot -Directory | Select-Object -ExpandProperty FullName)
        $inventory = [Collections.Generic.List[string]]::new()
        $mit = @'
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
'@
        foreach ($directory in ($packageDirectories | Sort-Object -Unique)) {
            $spec = Get-ChildItem -LiteralPath $directory -Filter '*.nuspec' | Select-Object -First 1
            if (-not $spec) { throw "Package metadata missing: $directory" }
            [xml]$xml = Get-Content -LiteralPath $spec.FullName
            $meta = $xml.package.metadata
            $name = "$($meta.id)-$($meta.version)"
            $inventory.Add("$name | $($meta.license.InnerText) | $($meta.repository.url)")
            $upstream = @(Get-ChildItem -LiteralPath $directory -File | Where-Object Name -Match '^(LICEN[CS]E|COPYING|THIRD.PARTY|NOTICE)')
            $licenseFiles = @($upstream | Where-Object Name -Match '^(LICEN[CS]E|COPYING)')
            $localNotice = Get-ChildItem -LiteralPath $licenses -File | Where-Object Name -Like "$name-COPYING*"
            if ($meta.license.InnerText -eq 'MIT' -and !$licenseFiles.Count -and !$localNotice) {
                $copyright = [string]$meta.copyright
                if ([string]::IsNullOrWhiteSpace($copyright)) {
                    throw "Missing upstream copyright notice for $name. Add the versioned notice to docs/licenses."
                }
                [IO.File]::WriteAllText((Join-Path $licenses "$name-MIT.txt"), "$copyright`n`n$mit`n")
            }
            foreach ($notice in $upstream) {
                Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $licenses "$name-$($notice.Name)")
            }
        }
        [IO.File]::WriteAllLines((Join-Path $licenses 'DEPENDENCIES.txt'), $inventory)
        $manifest = Get-ChildItem -LiteralPath $output -Recurse -File | Sort-Object FullName | ForEach-Object {
            (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + (Get-RelativePath $output $_.FullName).Replace('\', '/')
        }
        [IO.File]::WriteAllLines((Join-Path $output 'SHA256SUMS.txt'), $manifest)
    }
    # Copy after publishing so generated dependency lock files agree with the build.
    foreach ($directory in @('.github', 'csharp', 'docs', 'examples', 'scripts')) {
        foreach ($file in Get-ChildItem -LiteralPath (Join-Path $repositoryRoot $directory) -Recurse -File) {
            $relative = Get-RelativePath $repositoryRoot $file.FullName
            if (!(Test-PackageSourceFile $relative)) { continue }
            $target = Join-Path $Destination $relative
            New-Item -ItemType Directory -Force -Path (Split-Path $target -Parent) | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $target
        }
    }
    foreach ($name in @('.gitignore', '.gitattributes', '.editorconfig', 'README.md', 'CONTRIBUTING.md', 'CHANGELOG.md', 'global.json')) {
        Copy-Item -LiteralPath (Join-Path $repositoryRoot $name) -Destination (Join-Path $Destination $name)
    }
    $ignore = Join-Path $Destination '.gitignore'
    [IO.File]::WriteAllLines($ignore, @(Get-Content -LiteralPath $ignore | Where-Object { $_ -notin @('__history/', '__recovery/', 'Win32/', 'Win64/', '*.dproj.local', '*.identcache', '*.dcu') }))
    Write-Output "Created source and self-contained applications: $Destination"
}
finally { Pop-Location }
