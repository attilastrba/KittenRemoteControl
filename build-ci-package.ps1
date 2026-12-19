param(
    [string]$OutputPath = "$PSScriptRoot/artifacts"
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/scripts/release-common.ps1"

$OutputPath = [IO.Path]::GetFullPath($OutputPath)
$stubPath = Join-Path $OutputPath 'stubs'
$runtimePath = Join-Path $OutputPath 'runtime'
New-Item -ItemType Directory -Path $stubPath, $runtimePath -Force | Out-Null

foreach ($project in @(
    'KSA_stub/KSA_stub.csproj',
    'StarMap_stub/StarMap_stub.csproj',
    'Brutal_stub/Brutal_stub.csproj',
    'Harmony_stub/Harmony_stub.csproj'
)) {
    & dotnet build (Join-Path $PSScriptRoot $project) -c Release -o $stubPath --nologo
    if ($LASTEXITCODE -ne 0) { throw "Stub build failed: $project" }
}

& dotnet build "$PSScriptRoot/KittenRemoteControl/KittenRemoteControl.csproj" `
    -c Release -o $runtimePath `
    "-p:KSA_DLLS_PATH=$stubPath" "-p:STARMAP_PATH=$stubPath" --nologo
if ($LASTEXITCODE -ne 0) { throw 'Stub-backed mod build failed.' }

$utf8 = New-Object System.Text.UTF8Encoding($false)
foreach ($name in @('KittenRemoteControl.deps.json', 'mod.toml')) {
    $path = Join-Path $runtimePath $name
    [IO.File]::WriteAllText($path, [IO.File]::ReadAllText($path).Replace("`r`n", "`n"), $utf8)
}

$files = [ordered]@{}
foreach ($name in @('KittenRemoteControl.dll', 'KittenRemoteControl.deps.json', 'mod.toml')) {
    $files[$name] = (Get-FileHash (Join-Path $runtimePath $name) -Algorithm SHA256).Hash.ToLowerInvariant()
}
$info = [ordered]@{
    version = Get-ReleaseVersion
    targetFramework = 'net10.0'
    sourceSha256 = Get-SourceFingerprint
    gameAssemblyVersion = 'stub'
    starMapApiVersion = 'stub'
    sdk = (& dotnet --version | Out-String).Trim()
    files = $files
}
[IO.File]::WriteAllText((Join-Path $runtimePath 'build-info.json'),
    (($info | ConvertTo-Json -Depth 4).Replace("`r`n", "`n")) + "`n", $utf8)

& "$PSScriptRoot/package-release.ps1" -RuntimePath $runtimePath -OutputPath $OutputPath
if ($LASTEXITCODE -ne 0) { throw 'Stub-backed package creation failed.' }
