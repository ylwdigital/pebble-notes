# Builds the two downloads into publish\:
#   PebbleNotes-<version>-win-x64.zip          one exe, nothing else to install (bigger: includes .NET)
#   PebbleNotes-<version>-win-x64-small.zip    one small exe; needs the .NET 8 Desktop Runtime
# Run from the repo folder:  powershell -ExecutionPolicy Bypass -File build-release.ps1
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$proj = Join-Path $root 'src\PebbleNotes.csproj'
$version = ([xml](Get-Content $proj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$out = Join-Path $root 'publish'
if (Test-Path $out) { Remove-Item -Recurse -Force $out }

function Build($name, [string[]]$extra) {
  $dir = Join-Path $out $name
  dotnet publish $proj -c Release -r win-x64 -p:PublishSingleFile=true -p:DebugType=none -o $dir @extra
  if ($LASTEXITCODE -ne 0) { throw "publish failed: $name" }
  Copy-Item (Join-Path $root 'README.md'), (Join-Path $root 'LICENSE') $dir
  Compress-Archive -Path (Join-Path $dir '*') -DestinationPath (Join-Path $out "PebbleNotes-$version-$name.zip")
}

Build 'win-x64' @('--self-contained', 'true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true')
Build 'win-x64-small' @('--self-contained', 'false')
Get-ChildItem $out -Filter *.zip | ForEach-Object { '{0}  {1:N1} MB' -f $_.Name, ($_.Length / 1MB) }
