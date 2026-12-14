<#
.SYNOPSIS
    Builds the release downloads into dist\ and (optionally) installs NewStart.

      NewStart.exe        self-contained single file: the portable download, and what the
                          setup installs
      NewStart-Setup.exe  per-user installer (needs Inno Setup 6)

    Upload both to a GitHub release tagged v<version> (the <Version> in NewStart.csproj).
    The in-app updater picks the one that matches how a copy was installed, and checks it
    against the SHA-256 checksum GitHub publishes for it.

.EXAMPLE
    .\build.ps1             # build the exe and the setup
    .\build.ps1 -Install    # build, then run the setup silently for this user
#>
param([switch]$Install)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$version = ([xml](Get-Content NewStart\NewStart.csproj -Raw)).Project.PropertyGroup.Version |
    Where-Object { $_ } | Select-Object -First 1
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "couldn't read <Version> from NewStart\NewStart.csproj" }

dotnet publish NewStart -p:PublishProfile=win-x64
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

New-Item -ItemType Directory -Force dist | Out-Null
Copy-Item NewStart\bin\publish\NewStart.exe dist\NewStart.exe -Force

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
          "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
          "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 is needed for NewStart-Setup.exe: winget install JRSoftware.InnoSetup" }

& $iscc /Q "/DAppVersion=$version" installer.iss
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed" }

Write-Host "Built dist\NewStart.exe and dist\NewStart-Setup.exe ($version)"
Get-FileHash dist\NewStart.exe, dist\NewStart-Setup.exe -Algorithm SHA256 |
    ForEach-Object { Write-Host ("  {0}  {1}" -f $_.Hash.ToLower(), (Split-Path $_.Path -Leaf)) }

if (-not $Install) { return }

& dist\NewStart-Setup.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
