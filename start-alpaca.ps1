param(
    [string]$Sdk,
    [int]$Port = 32323
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$server = Join-Path $root 'src\Zyla.Alpaca.Server\bin\Release\net10.0\Zyla.Alpaca.Server.exe'

function Test-X64Atcore([string]$Directory) {
    if ([string]::IsNullOrWhiteSpace($Directory)) { return $false }
    $dll = Join-Path $Directory 'atcore.dll'
    if (-not (Test-Path -LiteralPath $dll)) { return $false }
    $stream = [IO.File]::OpenRead((Resolve-Path -LiteralPath $dll))
    try {
        $reader = New-Object IO.BinaryReader($stream)
        if ($reader.ReadUInt16() -ne 0x5A4D) { return $false }
        $stream.Position = 0x3C
        $pe = $reader.ReadInt32()
        if ($pe -lt 0 -or $pe -gt ($stream.Length - 6)) { return $false }
        $stream.Position = $pe
        if ($reader.ReadUInt32() -ne 0x00004550) { return $false }
        return $reader.ReadUInt16() -eq 0x8664
    }
    finally {
        $stream.Dispose()
    }
}

function Find-SdkDirectory {
    if (-not [string]::IsNullOrWhiteSpace($Sdk)) {
        $full = [IO.Path]::GetFullPath($Sdk)
        if (-not (Test-X64Atcore $full)) {
            throw "SDK directory does not contain a 64-bit atcore.dll: $full"
        }
        return $full
    }

    $candidates = New-Object System.Collections.Generic.List[string]
    $settingsPath = Join-Path $env:LOCALAPPDATA 'ZylaAlpaca\settings.json'
    if (Test-Path -LiteralPath $settingsPath) {
        try {
            $stored = (Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json).SdkDirectory
            if (-not [string]::IsNullOrWhiteSpace($stored)) { $candidates.Add($stored) }
        }
        catch { }
    }

    $programFiles = ${env:ProgramFiles}
    $candidates.Add((Join-Path $programFiles 'Andor Driver Pack 3'))
    $candidates.Add((Join-Path $programFiles 'Andor SDK3'))

    foreach ($candidate in $candidates) {
        if (Test-X64Atcore $candidate) {
            return [IO.Path]::GetFullPath($candidate)
        }
    }

    throw "No 64-bit atcore.dll found. Install Andor Driver Pack 3, or pass -Sdk with the directory that contains atcore.dll."
}

if (-not (Test-Path -LiteralPath $server)) {
    Write-Host 'Building the Release Alpaca server...'
    & dotnet build (Join-Path $root 'ZylaAlpaca.sln') -c Release
    if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE." }
}

$sdkDirectory = Find-SdkDirectory
Write-Host "SDK directory: $sdkDirectory"
Write-Host "Server setup: http://127.0.0.1:$Port/setup"
Write-Host "Camera setup: http://127.0.0.1:$Port/setup/v1/camera/0/setup"
Write-Host 'Press Ctrl+C to stop the server.'
& $server --sdk $sdkDirectory --port $Port
exit $LASTEXITCODE
