<#
.SYNOPSIS
  Backup and restore drill on a clean managed Windows install (doc 33, "Local instance bundle" [PROPOSED]; runbook docs/runbooks/backup-restore-drill.md).
.DESCRIPTION
  Windows counterpart of backup-restore-drill.sh. It installs a clean managed instance with scripts/install/install-windows.ps1, writes real state
  (a chat message with its event, a board card, a Vault note), takes an `instance backup` while the host runs, destroys the data root and the boot
  root, runs `instance restore` with the escrowed KEK, starts the host, checks every piece of state, the KEK custody and the sealed columns, restarts
  the host and checks again. Exit 0 = every check passed; non-zero = the first failed step (the log says which).
  The KEK is DPAPI-wrapped (doc 14), so the escrowed copy restores on this machine and account only. Everything stays under -Prefix (never C:) and
  binds to 127.0.0.1. -SkipInstall reuses an install made earlier with install-windows.ps1 -KeepRunning at the same prefix and ports.
.EXAMPLE
  pwsh scripts/drill/backup-restore-drill.ps1 -PgBundle V:\git\pg-bundle -Prefix V:\git\bazaar-drill
#>
[CmdletBinding()]
param(
    [string]$Prefix = 'V:\git\bazaar-drill',
    [string]$Log = '',
    [string]$PgBundle = '',
    [string]$Work = '',
    [int]$StatusPort = 7390,
    [int]$DbPort = 54320,
    [switch]$SkipInstall
)
$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if ($Prefix -match '^[cC]:') { Write-Error 'the prefix must not be on C:'; exit 64 }
New-Item -ItemType Directory -Force -Path $Prefix | Out-Null
$Prefix = (Resolve-Path $Prefix).Path
if (-not $Log) { $Log = Join-Path $Prefix ("drill-{0}.log" -f (Get-Date -Format 'yyyyMMddTHHmmssZ')) }
if (-not $Work) { $Work = Join-Path $Prefix 'drill-work' }
New-Item -ItemType Directory -Force -Path $Work | Out-Null
Set-Content -Path $Log -Value '' -Encoding utf8
$DataRoot = Join-Path $Prefix 'data'; $AppDir = Join-Path $Prefix 'app'; $BootRoot = Join-Path $Prefix 'boot'; $PgMajor = 18
$HostLog = Join-Path $Prefix 'host.log'; $HostErr = Join-Path $Prefix 'host.err.log'; $Status = "http://127.0.0.1:$StatusPort"
$Bundle = Join-Path $Work 'bundle'; $Escrow = Join-Path $Work 'kek-escrow'
$BundleRoot = if ($PgBundle) { (Resolve-Path $PgBundle).Path } else { Join-Path $Prefix 'pg' }
$PgBin = Join-Path $BundleRoot "$PgMajor\bin"
$PgData = Join-Path $DataRoot "pg\$PgMajor\data"
$TmpDir = Join-Path $Prefix 'tmp'
New-Item -ItemType Directory -Force -Path $TmpDir | Out-Null
$env:TEMP = $TmpDir; $env:TMP = $TmpDir; $env:NUGET_PACKAGES = (Join-Path $Prefix 'nuget')
$env:DOTNET_CLI_HOME = (Join-Path $Prefix 'dotnet-home'); $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
$env:Bazaar__Host__BootRoot = $BootRoot; $env:Bazaar__Host__DataRoot = $DataRoot
$env:Bazaar__Database__Mode = 'Managed'; $env:Bazaar__Database__BundleRoot = $BundleRoot; $env:Bazaar__Database__DataRoot = $DataRoot; $env:Bazaar__Database__Port = "$DbPort"
$env:Bazaar__Http__BlobRoot = (Join-Path $DataRoot 'blobs'); $env:DOTNET_ENVIRONMENT = 'Development'
$env:Bazaar__Ops__DataDirectory = (Join-Path $DataRoot 'ops'); $env:Bazaar__Kodo__DataDirectory = (Join-Path $DataRoot 'kodo')
$env:Bazaar__Host__DataVolume__DevOptOut = 'true'; $env:Bazaar__SealedVault__MountRootAttested = 'true'; $env:Bazaar__SealedGit__TempRoot = (Join-Path $DataRoot 'vault-mount\tmp')
$dotnet = (Get-Command dotnet).Source; $HostDll = Join-Path $AppDir 'Bazaar.Server.Host.dll'
$script:Step = 0; $script:StepName = ''; $script:HostProc = $null; $script:T0 = Get-Date
function Log([string]$m) { $line = "$((Get-Date).ToUniversalTime().ToString('s'))Z $m"; Add-Content -Path $Log -Value $line -Encoding utf8; Write-Host $line }
function Step([string]$name) { $script:Step++; $script:StepName = $name; Log "=== step $($script:Step): $name" }
function Ok { Log "--- ok: $($script:StepName)" }
function Die([string]$m) { Log "!!! FAILED at step $($script:Step) ($($script:StepName)): $m"; Log "log: $Log"; Stop-Host; exit 1 }
function Read-Shared([string]$Path) {
    if (-not (Test-Path $Path)) { return '' }
    $fs = [IO.File]::Open($Path, 'Open', 'Read', 'ReadWrite'); try { (New-Object IO.StreamReader $fs).ReadToEnd() } finally { $fs.Dispose() }
}
function Get-Code([string]$Url) {
    try { [int](Invoke-WebRequest $Url -UseBasicParsing -TimeoutSec 3).StatusCode } catch { if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { 0 } }
}
# Runs the host assembly with a verb; returns the output lines and sets $script:ExitCode. Output also goes to the log.
function Invoke-HostCommand([string[]]$Arguments) {
    $out = Join-Path $TmpDir 'cmd.out'; $err = Join-Path $TmpDir 'cmd.err'
    Log ('$ dotnet Bazaar.Server.Host.dll ' + ($Arguments -join ' '))
    $quoted = $Arguments | ForEach-Object { if ($_ -match '[\s"]') { '"' + $_ + '"' } else { $_ } }
    $p = Start-Process -FilePath $dotnet -ArgumentList (@($HostDll) + $quoted) -NoNewWindow -PassThru -RedirectStandardOutput $out -RedirectStandardError $err
    if (-not $p.WaitForExit(900000)) { $p.Kill(); $script:ExitCode = 124 } else { $p.WaitForExit(); $script:ExitCode = $p.ExitCode }
    $lines = @(Get-Content $out -ErrorAction SilentlyContinue) + @(Get-Content $err -ErrorAction SilentlyContinue)
    foreach ($l in $lines) { Log "  $l" }
    Log "  exit=$($script:ExitCode)"
    $lines
}
# A hard-killed host cannot stop its cluster (no SIGTERM for a console process), so the cluster is stopped here, as a clean shutdown would.
# pg_ctl start leaves the postmaster holding its stdio, so a PowerShell pipe (`| Out-Null`) would never see end of file: the output goes to files instead.
function Invoke-PgCtl([string[]]$Arguments) {
    $quoted = $Arguments | ForEach-Object { if ($_ -match '[\s"]') { '"' + $_ + '"' } else { $_ } }
    $p = Start-Process -FilePath (Join-Path $PgBin 'pg_ctl.exe') -ArgumentList $quoted -NoNewWindow -PassThru -RedirectStandardOutput (Join-Path $TmpDir 'pgctl.out') -RedirectStandardError (Join-Path $TmpDir 'pgctl.err')
    if (-not $p.WaitForExit(120000)) { $p.Kill(); return 124 }
    $p.WaitForExit(); $p.ExitCode
}
function Stop-Cluster {
    if (Test-Path (Join-Path $PgData 'postmaster.pid')) { Invoke-PgCtl @('-D', $PgData, '-m', 'fast', '-w', 'stop') | Out-Null }
}
function Stop-Host {
    if ($script:HostProc -and -not $script:HostProc.HasExited) { Stop-Process -Id $script:HostProc.Id -Force -ErrorAction SilentlyContinue; $script:HostProc.WaitForExit(30000) | Out-Null }
    $script:HostProc = $null
    Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" | Where-Object { $_.CommandLine -like '*Bazaar.Server.Host.dll*' -and $_.CommandLine -like "*Status:Port=$StatusPort*" } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Seconds 1
    Stop-Cluster
}
function Start-HostReady {
    Remove-Item $HostLog, $HostErr -ErrorAction SilentlyContinue
    $script:HostProc = Start-Process -FilePath $dotnet -ArgumentList @('Bazaar.Server.Host.dll', "--Bazaar:Host:Status:Port=$StatusPort") -WorkingDirectory $AppDir -NoNewWindow -PassThru -RedirectStandardOutput $HostLog -RedirectStandardError $HostErr
    for ($i = 1; $i -le 180; $i++) {
        if ($script:HostProc.HasExited) { Log 'host exited:'; (Read-Shared $HostLog) -split "`n" | Select-Object -Last 30 | ForEach-Object { Log "  $_" }; return $false }
        if ((Get-Code "$Status/health/ready") -eq 200) { Log "host ready after ~${i}s"; return $true }
        Start-Sleep -Seconds 1
    }
    (Read-Shared $HostLog) -split "`n" | Select-Object -Last 30 | ForEach-Object { Log "  $_" }
    $false
}
# The cluster with a throwaway trust file, so the drill can read and write rows without the sealed superuser password. The host must be stopped.
$TrustHba = Join-Path $Work 'trust_hba.conf'
function Open-Pg {
    Set-Content -Path $TrustHba -Value "host all all 127.0.0.1/32 trust`nhost all all ::1/128 trust" -Encoding ascii
    $hba = $TrustHba -replace '\\', '/'
    $code = Invoke-PgCtl @('-D', $PgData, '-o', "-p $DbPort -h 127.0.0.1 -c hba_file=$hba", '-l', (Join-Path $Work 'pg.log'), '-w', 'start')
    if ($code -ne 0) { Die 'could not open the cluster' }
}
function Close-Pg { Invoke-PgCtl @('-D', $PgData, '-m', 'fast', '-w', 'stop') | Out-Null }
function Invoke-Sql([string]$Sql) {
    $r = $Sql | & (Join-Path $PgBin 'psql.exe') -h 127.0.0.1 -p $DbPort -U bazaar_admin postgres -v ON_ERROR_STOP=1 -Atq 2>&1
    if ($LASTEXITCODE -ne 0) { throw "psql failed: $r" }
    $r
}
# The Vault is always sealed (doc 61): at rest it is ciphertext under sealed\, and the plaintext mount exists only while the host runs.
function Get-VaultSealedSha {
    $root = Join-Path $DataRoot 'sealed'
    $lines = Get-ChildItem -Path $root -Recurse -File | Where-Object { $_.Name -notin @('scope.lock', 'scope.lease') } | Sort-Object { $_.FullName.Substring($root.Length) } |
        ForEach-Object { "$($_.FullName.Substring($root.Length) -replace '\\','/') $((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())" }
    $sha = [Security.Cryptography.SHA256]::Create()
    (($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($lines -join "`n")))) | ForEach-Object { $_.ToString('x2') }) -join ''
}
function Get-VaultPlainLeft { $v = Join-Path $DataRoot 'vault-mount\vault'; if ((Test-Path $v) -and (Get-ChildItem $v -Force | Select-Object -First 1)) { 'yes' } else { 'no' } }
$script:AuditN = 0
function Get-Fingerprint {
    $n = $script:AuditN
    $sql = "select 'message_versions', count(*)::text from gc_message_version union all select 'message_body_hex', encode(body_ct,'hex') from gc_message_version union all select 'gc_head_seq', head_seq::text from gc union all select 'cards', count(*)::text from tasks union all select 'card_title', title from tasks union all select 'audit_prefix_rows', count(*)::text from audit_log where seq <= $n union all select 'audit_prefix_md5', md5(string_agg(encode(hash,'hex'), ',' order by seq)) from audit_log where seq <= $n union all select 'audit_chain_breaks', count(*)::text from (select prev_hash, lag(hash) over (order by seq) as before from audit_log) c where before is not null and prev_hash <> before union all select 'entry_ref_sealed_rows', count(*)::text from entry_ref where snapshot_ct is not null union all select 'entry_ref_plain_rows', count(*)::text from entry_ref where snapshot_ct is null union all select 'entry_ref_sealed_value', encode(snapshot_ct,'hex') || ' ' || encode(snapshot_nonce,'hex') || ' ' || snapshot_key_id::text from entry_ref where snapshot_ct is not null union all select 'dek_wrapped_md5', md5(string_agg(encode(wrapped_dek,'hex'),',' order by dek_id)) from column_dek union all select 'tables', count(*)::text from information_schema.tables where table_schema='public'"
    $rows = Invoke-Sql $sql | ForEach-Object { $_ -replace '\|', ' ' }
    $rows
    "vault_sealed_sha $(Get-VaultSealedSha)"
    "vault_plain_left $(Get-VaultPlainLeft)"
    "sealed_password_sha256 $((Get-FileHash (Join-Path $DataRoot 'secrets\managed-postgres-superuser.sealed') -Algorithm SHA256).Hash.ToLowerInvariant())"
    $sha = [Security.Cryptography.SHA256]::Create(); $all = [IO.MemoryStream]::new()
    foreach ($f in (Get-ChildItem (Join-Path $DataRoot 'config') -Filter *.json | Sort-Object Name)) { $b = [IO.File]::ReadAllBytes($f.FullName); $all.Write($b, 0, $b.Length) }
    "config_sha256 $([BitConverter]::ToString($sha.ComputeHash($all.ToArray())).Replace('-', '').ToLowerInvariant())"
}
function Save-Fingerprint([string]$Path) { Get-Fingerprint | Sort-Object | Set-Content -Path $Path -Encoding utf8 }
function Compare-Fingerprint([string]$A, [string]$B) {
    $d = Compare-Object (Get-Content $A) (Get-Content $B)
    if ($d) { $d | ForEach-Object { Log "  diff: $($_.SideIndicator) $($_.InputObject)" }; $false } else { $true }
}
function Reset-Roots { foreach ($d in $DataRoot, $BootRoot) { cmd /c "rmdir /s /q `"$d`"" 2>&1 | Out-Null; New-Item -ItemType Directory -Force -Path $d | Out-Null } }

if (-not $SkipInstall) {
    Step 'clean managed install'
    $flags = @('-NoProfile', '-File', (Join-Path $Root 'scripts\install\install-windows.ps1'), '-Prefix', $Prefix, '-Log', "$Log.install", '-StatusPort', "$StatusPort", '-DbPort', "$DbPort", '-KeepRunning', '-NoRecoveryCheck')
    if ($PgBundle) { $flags += @('-PgBundle', $PgBundle) }
    $p = Start-Process pwsh -ArgumentList $flags -NoNewWindow -PassThru -RedirectStandardOutput "$Log.install.out" -RedirectStandardError "$Log.install.err"
    $p.WaitForExit()
    if ($p.ExitCode -ne 0) { Get-Content "$Log.install" -Tail 20 | ForEach-Object { Log $_ }; Die 'install-windows.ps1 failed' }
    Ok
}
if (-not (Test-Path $HostDll)) { Die "no install at $Prefix" }

Step 'write real state (chat message, board card, Vault note)'
Stop-Host; Open-Pg
$seed = @"
begin;
do `$`$
declare g uuid; creator uuid; n bigint;
begin
  select gc_id, created_by into g, creator from gc order by created_at limit 1;
  select coalesce(max(seq),0) + 1 into n from gc_event where gc_id = g;
  insert into gc_event(gc_id, seq, kind, author_kind, author_id, source_trust, message_id, version, payload)
    values (g, n, 'message', 'human', creator, 'owner', '01a25d99-0000-7000-8000-000000000001', 1, '{"drill":"pre-backup message"}');
  insert into gc_message(gc_id, message_id, first_seq, author_id) values (g, '01a25d99-0000-7000-8000-000000000001', n, creator);
  insert into gc_message_version(gc_id, message_id, version, seq, body_ct, body_nonce, key_id, editor_id)
    values (g, '01a25d99-0000-7000-8000-000000000001', 1, n, '\x6472696c6c', '\x00', (select dek_id from column_dek limit 1), creator);
  update gc set head_seq = n where gc_id = g;
end `$`$;
insert into kanban_project(project_id, name) values ('01a25d99-0000-7000-8000-0000000000a1', 'Drill project');
insert into tasks(project_id, title, state, origin_gc_id)
  select '01a25d99-0000-7000-8000-0000000000a1', 'Drill card', 'ready', gc_id from gc order by created_at limit 1;
insert into entry_ref(gc_id, seq, ref_kind, ref_id, snapshot)
  select gc_id, head_seq, 'task', 'drill-card', '{"title":"Drill card","note":"drill-sealed-value"}' from gc order by created_at limit 1;
commit;
"@
try { Invoke-Sql $seed | Out-Null } catch { Die "seed SQL failed: $_" }
# The install's setup made the default Vault through the sealed provider, so the Vault note is its sealed Constitution; no plaintext copy may be left.
if ((Get-VaultPlainLeft) -ne 'no') { Die 'a plaintext Vault is left on disk with the host stopped' }
if (-not (Get-ChildItem -Path (Join-Path $DataRoot 'sealed') -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 1)) { Die 'no sealed Vault files exist' }
# A real sealed-column value: the operator seals the plain entry_ref row with the host's own command (doc 63 section 9), host stopped, so the
# backup carries a ciphertext that only the KEK chain can open. The seal runs before the audit head is read because it appends audit rows.
Close-Pg
$out = (Invoke-HostCommand @('storage', 'seal-backfill', '--table', 'entry_ref', '--maintenance', '--confirm-backup')) -join "`n"
Stop-Cluster; Start-Sleep -Seconds 2
if ($out -notmatch 'done: 1 rows sealed in entry_ref') { Die 'the drill row was not sealed' }
Open-Pg
if ([int](Invoke-Sql 'select count(*) from entry_ref where snapshot_ct is not null and snapshot is null') -ne 1) { Die 'the sealed row still holds plain text' }
$script:AuditN = [int](Invoke-Sql 'select coalesce(max(seq),0) from audit_log'); if ($script:AuditN -le 0) { Die 'no audit rows' }
Log "audit head before the backup: $($script:AuditN)"
Save-Fingerprint (Join-Path $Work 'fingerprint.before')
Close-Pg
Get-Content (Join-Path $Work 'fingerprint.before') | ForEach-Object { Log "  $_" }
if ((Get-Content (Join-Path $Work 'fingerprint.before')).Count -lt 16) { Die 'the fingerprint is incomplete' }
Ok

Step 'instance backup while the host runs'
if (-not (Start-HostReady)) { Die 'host did not start' }
Remove-Item $Bundle -Recurse -Force -ErrorAction SilentlyContinue
Invoke-HostCommand @('instance', 'backup', '--to', $Bundle) | Out-Null
if ($script:ExitCode -ne 0) { Die 'instance backup failed' }
if (-not (Test-Path (Join-Path $Bundle 'manifest.json'))) { Die 'no manifest' }
if (Get-ChildItem $Bundle -Recurse -Filter 'kek*.bin*' -ErrorAction SilentlyContinue) { Die 'a KEK file is in the bundle' }
Log 'escrowing the KEK offline copy (outside the bundle and the install)'
Remove-Item $Escrow -Recurse -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $BootRoot 'keys') $Escrow -Recurse
Ok

Step 'negative checks: a populated target and an existing bundle folder are refused'
Stop-Host
$out = (Invoke-HostCommand @('instance', 'restore', '--from', $Bundle, '--kek', $Escrow)) -join "`n"
if ($out -notmatch 'not empty') { Die 'restore over a populated install was not refused' }
$out = (Invoke-HostCommand @('instance', 'backup', '--to', $Bundle)) -join "`n"
if ($out -notmatch 'already exists') { Die 'backup over an existing folder was not refused' }
Ok

Step 'disaster: destroy the data root and the boot root'
Reset-Roots
Ok

Step 'negative control: a wrong KEK restores files but the host must refuse to start'
$wrong = Join-Path $Work 'kek-wrong'; Remove-Item $wrong -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force $wrong | Out-Null
$bytes = New-Object byte[] 64; [Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
[IO.File]::WriteAllBytes((Join-Path $wrong 'kek-dpapi.bin'), $bytes)
Invoke-HostCommand @('instance', 'restore', '--from', $Bundle, '--kek', $wrong) | Out-Null
if (Start-HostReady) { Die 'the host started with a wrong KEK' }
Log 'the host refused to start with a wrong KEK, as it must'
Stop-Host; Reset-Roots
Ok

Step 'instance restore with the escrowed KEK'
$tampered = "$Bundle.tampered"; Remove-Item $tampered -Recurse -Force -ErrorAction SilentlyContinue
Copy-Item $Bundle $tampered -Recurse
Add-Content -Path (Join-Path $tampered 'data\config\custody.json') -Value 'x'
$out = (Invoke-HostCommand @('instance', 'restore', '--from', $tampered, '--kek', $Escrow)) -join "`n"
if ($out -notmatch 'does not match the manifest') { Die 'a tampered bundle was not refused' }
if (Get-ChildItem $DataRoot -Force -ErrorAction SilentlyContinue) { Die 'a refused restore wrote into the data root' }
Remove-Item $tampered -Recurse -Force
Invoke-HostCommand @('instance', 'restore', '--from', $Bundle, '--kek', $Escrow) | Out-Null
if ($script:ExitCode -ne 0) { Die 'instance restore failed' }
Ok

Step 'start the restored host (data volume guard, KEK, sealed password) and check readiness'
if (-not (Start-HostReady)) { Die 'the restored host did not become ready' }
Log ((Invoke-WebRequest "$Status/health/ready" -UseBasicParsing -TimeoutSec 5).Content)
# The admin status file (doc 58) is written under the data root, and the bundle leaves that folder out, so this one is the restored host's own.
$statusFile = Join-Path $DataRoot 'ops\server-status.json'
for ($i = 1; $i -le 30 -and -not ((Test-Path $statusFile) -and (Get-Item $statusFile).Length -gt 0); $i++) { Start-Sleep -Seconds 1 }
if (-not ((Test-Path $statusFile) -and (Get-Item $statusFile).Length -gt 0)) { Die 'the host wrote no status file under the data root' }
if ((Read-Shared $HostLog) -match '(?i)permission denied|UnauthorizedAccess') { Die 'the host log reports a permission problem' }
Ok

Step 'sealed columns and the data encryption keys open under the restored KEK'
$out = (Invoke-HostCommand @('storage', 'seal-backfill', 'verify')) -join "`n"
if ($script:ExitCode -ne 0) { Die 'seal-backfill verify failed after restore' }
if ($out -notmatch 'verify entry_ref.snapshot: plain remaining 0, both forms 0, neither 0, sampled 1, failed to open 0') { Die 'the sealed entry_ref row did not open under the restored KEK' }
Ok

Step 'verify every piece of state against the fingerprint taken before the backup'
Stop-Host; Open-Pg
Save-Fingerprint (Join-Path $Work 'fingerprint.after'); Close-Pg
if (-not (Compare-Fingerprint (Join-Path $Work 'fingerprint.before') (Join-Path $Work 'fingerprint.after'))) { Die 'state differs after the restore' }
Ok

Step 'restart the restored host and verify again'
if (-not (Start-HostReady)) { Die 'the host did not restart' }
Stop-Host
if (-not (Start-HostReady)) { Die 'the host did not restart a second time' }
Stop-Host; Open-Pg
Save-Fingerprint (Join-Path $Work 'fingerprint.restart'); Close-Pg
if (-not (Compare-Fingerprint (Join-Path $Work 'fingerprint.before') (Join-Path $Work 'fingerprint.restart'))) { Die 'state differs after the restart' }
(Read-Shared $HostLog) -split "`n" | Where-Object { $_ -match 'ERROR|exception' -and $_ -notmatch 'registered no health contract' } | Select-Object -First 5 | ForEach-Object { Log $_ }
Ok

Log ("=== SUMMARY: backup and restore drill passed in {0}s; log {1}; work folder {2}" -f [int]((Get-Date) - $script:T0).TotalSeconds, $Log, $Work)
exit 0
