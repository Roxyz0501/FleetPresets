$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    dotnet restore FleetPresets/FleetPresets.csproj --locked-mode
    if ($LASTEXITCODE -ne 0) { throw 'Locked restore failed' }
    dotnet build FleetPresets/FleetPresets.csproj --no-restore -c Release --no-incremental -warnaserror
    if ($LASTEXITCODE -ne 0) { throw 'Release build failed' }
    dotnet run --project Tests/Tests.csproj -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }

    $build = Join-Path $PSScriptRoot 'FleetPresets/bin/Release'
    $source = Get-Content -LiteralPath 'FleetPresets/FleetPresets.json' -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($source.Punchline -cnotmatch '^[^\r\n]+ / [^\r\n]+$' -or
        $source.Description -cnotmatch '^できること　.+\n主な操作　.+\n主なコマンド　/fleetpresets .+\n\nFeatures — .+\nHow to use — .+\nCommands — /fleetpresets .+$') {
        throw 'Expected a bilingual listing with the registered command and its effect'
    }
    $manifest = Get-Content -LiteralPath (Join-Path $build 'FleetPresets.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $version = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $build 'FleetPresets.dll')).Version.ToString()
    if ($manifest.AssemblyVersion -ne $version -or $manifest.Author -ne 'Roxyz0501' -or
        $manifest.InternalName -ne 'FleetPresets' -or $manifest.DalamudApiLevel -ne 15 -or
        $manifest.RepoUrl -ne 'https://github.com/Roxyz0501/FleetPresets' -or
        $manifest.IconUrl -ne 'https://raw.githubusercontent.com/Roxyz0501/FleetPresets/main/FleetPresets/images/icon.png' -or
        $manifest.LoadRequiredState -ne 1 -or !$manifest.LoadSync) { throw 'Manifest mismatch' }
    $files = @('FleetPresets.dll', 'FleetPresets.json', 'LICENSE', 'images/icon.png')
    $out = New-Item -ItemType Directory -Force -Path (Join-Path $PSScriptRoot 'artifacts')
    $path = Join-Path $out.FullName ("FleetPresets-" + $version + ".zip")
    $pending = Join-Path $out.FullName ([Guid]::NewGuid().ToString('N') + '.zip')
    $zip = [IO.Compression.ZipFile]::Open($pending,[IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($name in $files) {
            $entry = $zip.CreateEntry($name)
            $entry.LastWriteTime = [DateTimeOffset]::new(2026,12,27,0,0,0,[TimeSpan]::Zero)
            $stream = $entry.Open()
            try { $stream.Write([IO.File]::ReadAllBytes((Join-Path $build $name))) }
            finally { $stream.Dispose() }
        }
    } finally { $zip.Dispose() }
    $zip = [IO.Compression.ZipFile]::OpenRead($pending)
    try {
        if ($zip.Entries.Count -ne $files.Length) { throw 'Unexpected ZIP content' }
        $reader = [IO.StreamReader]::new($zip.GetEntry('FleetPresets.json').Open(), [Text.Encoding]::UTF8)
        try { $packaged = $reader.ReadToEnd() | ConvertFrom-Json }
        finally { $reader.Dispose() }
        foreach ($field in 'InternalName', 'AssemblyVersion', 'Punchline', 'Description') {
            if (![string]::Equals($source.$field, $packaged.$field, [StringComparison]::Ordinal)) {
                throw "Source and ZIP differ in $field"
            }
        }
        foreach ($name in $files) {
            $entry = $zip.GetEntry($name)
            $fromZip = $entry.Open()
            try { $hash = (Get-FileHash -InputStream $fromZip -Algorithm SHA256).Hash }
            finally { $fromZip.Dispose() }
            if ($hash -ne (Get-FileHash -LiteralPath (Join-Path $build $name) -Algorithm SHA256).Hash) {
                throw "Package checksum mismatch for $name"
            }
        }
    } finally { $zip.Dispose() }
    Move-Item -LiteralPath $pending -Destination $path -Force
    Get-Item -LiteralPath $path | Select-Object Name, Length | Format-List
    Get-FileHash -LiteralPath $path -Algorithm SHA256 | Format-List
} finally { Pop-Location }
