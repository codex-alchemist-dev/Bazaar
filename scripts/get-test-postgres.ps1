<#
.SYNOPSIS
  Installs a PostgreSQL 18 server for database tests on a Windows machine that cannot run Linux containers.
.DESCRIPTION
  Downloads the Zonky embedded PostgreSQL binaries (Apache-2.0 packaging of the upstream PostgreSQL build) from Maven Central
  and unpacks them to V:\TOOL\postgres (override with -Target). Tests then start a throwaway server from it by themselves
  (src/Bazaar.Testing/Postgres/ManagedPostgres.cs); no service is installed and nothing is written to C:.
  Set BAZAAR_TEST_PG_BIN to the bin folder if you install somewhere else.
#>
param(
    [string]$Version = '18.7.0',
    [string]$Target = 'V:\TOOL\postgres'
)
$ErrorActionPreference = 'Stop'
$work = Join-Path $env:TEMP "bazaar-pg-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force -Path $work, $Target | Out-Null
$jar = Join-Path $work 'pg.jar'
Invoke-WebRequest "https://repo1.maven.org/maven2/io/zonky/test/postgres/embedded-postgres-binaries-windows-amd64/$Version/embedded-postgres-binaries-windows-amd64-$Version.jar" -OutFile $jar
Expand-Archive $jar -DestinationPath $work
tar -xf (Join-Path $work 'postgres-windows-x86_64.txz') -C $Target
Remove-Item $work -Recurse -Force
Write-Host "PostgreSQL $Version unpacked to $Target. Database tests now start a server from $Target\bin by themselves."
