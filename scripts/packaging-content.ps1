# Keep developer reference documents and working data out of both packages.
function Test-PackageSourceFile([string]$RelativePath) {
    $path = $RelativePath.Replace('\', '/')
    if ($path -match '(^|/)(\.git|bin|obj|\.vs|build|screenshots|__history|__recovery)(/|$)') { return $false }
    if ($path.StartsWith('examples/')) { return $script:packagedExamples -ccontains $path }
    if ($path.StartsWith('docs/')) { return [IO.Path]::GetExtension($path) -in @('.md', '.txt', '.png', '.svg') }
    if ($path -match '^csharp/ParserDesigner\.CrossPlatform/Assets/') {
        return $path -in @(
            'csharp/ParserDesigner.CrossPlatform/Assets/app-icon.ico',
            'csharp/ParserDesigner.CrossPlatform/Assets/app-icon.png',
            'csharp/ParserDesigner.CrossPlatform/Assets/app-icon.svg'
        ) -or $path -match '^csharp/ParserDesigner\.CrossPlatform/Assets/Fonts/(CascadiaMono-(Bold|Regular)\.ttf|selawk(b|l|sb|sl)?\.ttf|(CascadiaMono|Selawik)-OFL\.txt)$'
    }
    if ($path.StartsWith('scripts/')) { return [IO.Path]::GetExtension($path) -in @('.ps1', '.sh', '.py') -or $path -eq 'scripts/packaged-examples.txt' }
    if ($path.StartsWith('.github/')) { return $path -eq '.github/workflows/ci.yml' }
    if ($path.StartsWith('csharp/')) {
        return [IO.Path]::GetExtension($path) -in @('.cs', '.csproj', '.props', '.slnx', '.config') -or $path.EndsWith('/packages.lock.json')
    }
    return $false
}

$script:packagedExamples = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'packaged-examples.txt') |
    Where-Object { $_ -and !$_.StartsWith('#') })

function Copy-PackagedExamples([string]$Root, [string]$Output) {
    foreach ($path in $script:packagedExamples) {
        if ($path -notmatch '^examples/(?:[A-Za-z0-9._-]+/)*[A-Za-z0-9._-]+$' -or ($path -split '/') -contains '..') {
            throw "Invalid example path in packaged-examples.txt: $path"
        }
        $target = Join-Path $Output $path
        New-Item -ItemType Directory -Force -Path (Split-Path $target -Parent) | Out-Null
        Copy-Item -LiteralPath (Join-Path $Root $path) -Destination $target
    }
}
