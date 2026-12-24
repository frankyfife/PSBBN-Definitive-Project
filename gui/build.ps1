# Builds PSBBN Manager into gui\dist. Needs the .NET 8 SDK.
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
dotnet publish "$here\PsbbnManager\PsbbnManager.csproj" -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:DebugType=none -o "$here\dist" --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Done: $here\dist\PSBBN-Manager.exe"
