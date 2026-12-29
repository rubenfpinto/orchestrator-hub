# Builds the runner installer: publishes the runner and compiles runner.iss.
# Requirements: .NET 10 SDK and Inno Setup 6.4 or later (winget install JRSoftware.InnoSetup).
# Output: deploy\runner\dist\OrchestratorRunner-<version>-setup.exe and its .sha256 file.
param(
    # Version of the installer. Default: the <Version> of Orchestrator.Runner.csproj.
    [string]$Version,
    # Name and identity of the application. Change both only to install a second, separate copy (for tests).
    [string]$AppName = 'Orchestrator Runner',
    [string]$AppId = '6E0C5B5E-6D0B-4E43-9C7B-2F1B7B0B7A51',
    [string]$OutputDir = (Join-Path $PSScriptRoot 'dist')
)
$ErrorActionPreference = 'Stop'

$project = Join-Path $PSScriptRoot '..\..\server\Orchestrator.Runner\Orchestrator.Runner.csproj' | Resolve-Path
if (-not $Version) { $Version = (dotnet msbuild $project -getProperty:Version).Trim() }

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6", "${env:ProgramFiles(x86)}\Inno Setup 6", "$env:ProgramFiles\Inno Setup 6") |
    ForEach-Object { Join-Path $_ 'ISCC.exe' } | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found. Install it with: winget install JRSoftware.InnoSetup' }

$publish = Join-Path $OutputDir 'publish'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish $project -c Release -r win-x64 --self-contained "-p:Version=$Version" -p:PublishReadyToRun=true -o $publish --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

# The same program without a console window, for the scheduled task. The only difference is the subsystem
# in the header of the executable: 3 = console, 2 = window.
$bytes = [IO.File]::ReadAllBytes((Join-Path $publish 'Orchestrator.Runner.exe'))
$header = [BitConverter]::ToInt32($bytes, 0x3C)
$subsystem = $header + 0x5C
if ([BitConverter]::ToUInt32($bytes, $header) -ne 0x4550 -or [BitConverter]::ToUInt16($bytes, $subsystem) -ne 3) { throw 'Unexpected executable format.' }
$bytes[$subsystem] = 2
[IO.File]::WriteAllBytes((Join-Path $publish 'Orchestrator.Runner.Background.exe'), $bytes)

& $iscc /Qp "/DAppVersion=$Version" "/DAppName=$AppName" "/DAppGuid=$AppId" "/DSourceDir=$publish" "/O$OutputDir" (Join-Path $PSScriptRoot 'runner.iss')
if ($LASTEXITCODE -ne 0) { throw 'The installer could not be compiled.' }

$installer = Join-Path $OutputDir "OrchestratorRunner-$Version-setup.exe"
$hash = (Get-FileHash $installer -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$installer.sha256", "$hash  $(Split-Path $installer -Leaf)`n")
Write-Output "$installer`n$hash"
