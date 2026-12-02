$ErrorActionPreference = 'Stop';
$root = [IO.Path]::GetFullPath($env:MYTALI_BETA_ROOT);
Set-Location -LiteralPath $root;
$directory = Join-Path $root 'artifacts\beta-local';
New-Item -ItemType Directory -Path $directory -Force | Out-Null;
& dotnet restore 'tools\ReleaseTools\ReleaseTools.csproj' -p:NuGetAudit=false -m:1;
if ($LASTEXITCODE -ne 0) { throw 'Release tools restore failed' };
& dotnet build 'tools\ReleaseTools\ReleaseTools.csproj' --no-restore -c Release -m:1 -p:UseSharedCompilation=false;
if ($LASTEXITCODE -ne 0) { throw 'Release tools build failed' };
& dotnet 'tools\ReleaseTools\bin\Release\net10.0-windows\ReleaseTools.dll' key-info (Join-Path $directory 'update-public-key.json');
if ($LASTEXITCODE -ne 0) { throw 'Manifest key preparation failed' };

if ($env:MYTALI_EXPECTED_UPDATE_KEY_ID) { $created = Get-Content -LiteralPath (Join-Path $root 'artifacts\beta-local\update-public-key.json') -Raw | ConvertFrom-Json; if ($created.KeyId -ne $env:MYTALI_EXPECTED_UPDATE_KEY_ID) { throw 'Existing updater key differs; stop before packaging a key rotation' } };
