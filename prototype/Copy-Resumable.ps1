<#
.SYNOPSIS
    Resumable copy of a (network) folder tree, with a live PROGRESS.md.

.DESCRIPTION
    First run scans the source and splits it into units (whole subtrees of at most
    -MaxUnitFiles files / -MaxUnitBytes bytes; bigger directories are split into
    "their own files" plus their child directories). Each unit is copied with
    robocopy and appended to state\done.txt when it succeeds.

    Re-running the script skips units in done.txt; the unit that was interrupted is
    re-run, and robocopy skips the files in it that already match.
    PROGRESS.md is rewritten every -RefreshSeconds while the copy runs.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\Copy-Resumable.ps1 -Source '\\server\share\folder' -Destination 'D:\folder'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Destination,
    [string]$StateDir,
    [string]$ProgressFile,
    [int]$MaxUnitFiles = 3000,
    [long]$MaxUnitBytes = 4GB,
    [int]$RefreshSeconds = 2,
    [int]$MaxAttempts = 3,
    [int]$Threads = 16,
    [switch]$Rescan
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $StateDir) { $StateDir = Join-Path $scriptDir 'state' }
if (-not $ProgressFile) { $ProgressFile = Join-Path $scriptDir 'PROGRESS.md' }
$Source = $Source.TrimEnd('\')
$Destination = $Destination.TrimEnd('\')

$FullBlock = [string][char]0x2588
$LightBlock = [string][char]0x2591
$Utf8NoBom = New-Object System.Text.UTF8Encoding $false

$ManifestFile = Join-Path $StateDir 'manifest.csv'
$ConfigFile = Join-Path $StateDir 'config.json'
$DoneFile = Join-Path $StateDir 'done.txt'
$LogDir = Join-Path $StateDir 'logs'
$UnitLog = Join-Path $StateDir 'current-unit.log'
$ScanLog = Join-Path $StateDir 'scan.log'
$LockFile = Join-Path $StateDir 'run.lock'
$ConsoleOut = Join-Path $StateDir 'robocopy-console.txt'

New-Item -ItemType Directory -Force -Path $StateDir, $LogDir | Out-Null

# Held open for the whole run; the OS releases it if the process dies.
try {
    $lock = [System.IO.File]::Open($LockFile, 'OpenOrCreate', 'ReadWrite', 'None')
}
catch {
    throw "Another copy run is already active (could not lock $LockFile)."
}

#region helpers
function Format-Size([double]$bytes) {
    if ($bytes -ge 1TB) { return '{0:N2} TB' -f ($bytes / 1TB) }
    if ($bytes -ge 1GB) { return '{0:N2} GB' -f ($bytes / 1GB) }
    if ($bytes -ge 1MB) { return '{0:N1} MB' -f ($bytes / 1MB) }
    if ($bytes -ge 1KB) { return '{0:N0} KB' -f ($bytes / 1KB) }
    return '{0:N0} B' -f $bytes
}

function Format-Duration([double]$seconds) {
    if ($seconds -lt 0 -or [double]::IsInfinity($seconds) -or [double]::IsNaN($seconds)) { return '--' }
    $t = [TimeSpan]::FromSeconds([Math]::Round($seconds))
    if ($t.TotalHours -ge 1) { return '{0}h {1:D2}m' -f [int][Math]::Floor($t.TotalHours), $t.Minutes }
    return '{0}m {1:D2}s' -f $t.Minutes, $t.Seconds
}

function Get-Bar([double]$fraction, [int]$width) {
    $fraction = [Math]::Max(0, [Math]::Min(1, $fraction))
    $filled = [int][Math]::Floor($fraction * $width)
    return ($FullBlock * $filled) + ($LightBlock * ($width - $filled))
}

function Get-Fraction([double]$part, [double]$whole) {
    if ($whole -le 0) { return 1.0 }
    return $part / $whole
}

function Write-TextFile([string]$path, [string]$text) {
    # The editor may hold the file open for a moment while previewing it.
    for ($i = 0; $i -lt 5; $i++) {
        try { [System.IO.File]::WriteAllText($path, $text, $Utf8NoBom); return }
        catch { Start-Sleep -Milliseconds 100 }
    }
}

function Join-Rel([string]$root, [string]$rel) {
    if ([string]::IsNullOrEmpty($rel)) { return $root }
    return "$root\$rel"
}

function Quote-Arg([string]$value) { return '"' + $value + '"' }

# Reads lines appended to a robocopy /UNILOG file while robocopy is still writing it.
function Open-Tail([string]$path) {
    for ($i = 0; $i -lt 50; $i++) {
        if (Test-Path -LiteralPath $path) {
            try {
                $fs = [System.IO.File]::Open($path, 'Open', 'Read', 'ReadWrite, Delete')
                return @{ Reader = New-Object System.IO.StreamReader($fs, [System.Text.Encoding]::Unicode, $true); Pending = '' }
            }
            catch { }
        }
        Start-Sleep -Milliseconds 100
    }
    return $null
}

function Read-TailLines($tail) {
    if ($null -eq $tail) { return @() }
    $text = $tail.Pending + $tail.Reader.ReadToEnd()
    if ($text.Length -eq 0) { return @() }
    $parts = $text -split "`r?`n"
    $tail.Pending = $parts[-1]
    if ($parts.Count -eq 1) { return @() }
    return $parts[0..($parts.Count - 2)]
}

function Close-Tail($tail) {
    if ($null -ne $tail) { $tail.Reader.Dispose() }
}

function Test-SourceReachable {
    try { return [bool](Test-Path -LiteralPath $Source) } catch { return $false }
}
#endregion

#region progress page
$script:Status = 'Starting'
$script:StatusDetail = ''
$script:RunStart = Get-Date
$script:Units = @()
$script:DoneIds = New-Object 'System.Collections.Generic.HashSet[int]'
$script:Failed = New-Object System.Collections.ArrayList
$script:Current = $null          # current unit
$script:LiveBytes = 0L           # bytes of finished files in the current unit (this attempt)
$script:LiveFiles = 0
$script:CurrentFile = ''
$script:CurrentFileSize = 0L
$script:LastMessage = ''
$script:TransferredDone = 0L     # bytes actually copied this run by finished units
$script:Samples = New-Object System.Collections.Generic.Queue[object]
$script:ChecklistCache = $null
$script:ScanLines = 0
$script:LastRender = [DateTime]::MinValue

function Get-Checklist {
    if ($null -ne $script:ChecklistCache) { return $script:ChecklistCache }
    $sb = New-Object System.Text.StringBuilder
    foreach ($u in $script:Units) {
        $mark = if ($script:DoneIds.Contains($u.Id)) { 'x' } else { ' ' }
        $name = if ($u.Rel) { $u.Rel } else { '(root)' }
        $mode = if ($u.Mode -eq 'Tree') { 'folder + subfolders' } else { 'files only' }
        [void]$sb.AppendLine(('- [{0}] #{1} `{2}` - {3}, {4:N0} files, {5}' -f $mark, $u.Id, $name, $mode, $u.Files, (Format-Size $u.Bytes)))
    }
    $script:ChecklistCache = $sb.ToString()
    return $script:ChecklistCache
}

function Update-Progress([switch]$Force) {
    $now = Get-Date
    if (-not $Force -and ($now - $script:LastRender).TotalSeconds -lt $RefreshSeconds) { return }
    $script:LastRender = $now

    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine('# Copy progress')
    [void]$sb.AppendLine()
    [void]$sb.AppendLine("**Status:** $($script:Status)")
    if ($script:StatusDetail) { [void]$sb.AppendLine(); [void]$sb.AppendLine($script:StatusDetail) }
    [void]$sb.AppendLine()
    [void]$sb.AppendLine("- **Source:** ``$Source``")
    [void]$sb.AppendLine("- **Destination:** ``$Destination``")
    [void]$sb.AppendLine("- **Updated:** $($now.ToString('yyyy-MM-dd HH:mm:ss')) (every $RefreshSeconds s while running)")
    [void]$sb.AppendLine()

    if ($script:Units.Count -eq 0) {
        if ($script:ScanLines -gt 0) {
            [void]$sb.AppendLine(('Scanning the source: {0:N0} entries listed so far...' -f $script:ScanLines))
        }
        Write-TextFile $ProgressFile $sb.ToString()
        return
    }

    $totalBytes = 0L; $totalFiles = 0L; $doneBytes = 0L; $doneFiles = 0L; $doneUnits = 0
    $byTop = [ordered]@{}
    foreach ($u in $script:Units) {
        $totalBytes += $u.Bytes; $totalFiles += $u.Files
        if (-not $byTop.Contains($u.Top)) { $byTop[$u.Top] = @{ Bytes = 0L; Files = 0L; DoneBytes = 0L; DoneFiles = 0L; Units = 0; DoneUnits = 0 } }
        $t = $byTop[$u.Top]
        $t.Bytes += $u.Bytes; $t.Files += $u.Files; $t.Units++
        if ($script:DoneIds.Contains($u.Id)) {
            $doneBytes += $u.Bytes; $doneFiles += $u.Files; $doneUnits++
            $t.DoneBytes += $u.Bytes; $t.DoneFiles += $u.Files; $t.DoneUnits++
        }
    }
    if ($null -ne $script:Current -and -not $script:DoneIds.Contains($script:Current.Id)) {
        $liveB = [Math]::Min($script:LiveBytes, $script:Current.Bytes)
        $liveF = [Math]::Min($script:LiveFiles, $script:Current.Files)
        $doneBytes += $liveB; $doneFiles += $liveF
        $byTop[$script:Current.Top].DoneBytes += $liveB
        $byTop[$script:Current.Top].DoneFiles += $liveF
    }

    # Speed over the last 60 s, from bytes actually transferred this run.
    $transferred = $script:TransferredDone + $script:LiveBytes
    $script:Samples.Enqueue(@($now, $transferred))
    while ($script:Samples.Count -gt 1 -and ($now - $script:Samples.Peek()[0]).TotalSeconds -gt 60) { [void]$script:Samples.Dequeue() }
    $first = $script:Samples.Peek()
    $window = ($now - $first[0]).TotalSeconds
    $speed = if ($window -gt 0) { ($transferred - $first[1]) / $window } else { 0 }
    $eta = if ($speed -gt 0) { ($totalBytes - $doneBytes) / $speed } else { -1 }

    $fraction = Get-Fraction $doneBytes $totalBytes
    [void]$sb.AppendLine('## Overall')
    [void]$sb.AppendLine()
    [void]$sb.AppendLine('```text')
    [void]$sb.AppendLine(('[{0}] {1,6:N2}%' -f (Get-Bar $fraction 40), ($fraction * 100)))
    [void]$sb.AppendLine(('Size   {0} of {1}' -f (Format-Size $doneBytes), (Format-Size $totalBytes)))
    [void]$sb.AppendLine(('Files  {0:N0} of {1:N0}' -f $doneFiles, $totalFiles))
    [void]$sb.AppendLine(('Units  {0:N0} of {1:N0}' -f $doneUnits, $script:Units.Count))
    [void]$sb.AppendLine(('Speed  {0}/s (last minute)   ETA {1}   Running {2}' -f (Format-Size $speed), (Format-Duration $eta), (Format-Duration ($now - $script:RunStart).TotalSeconds)))
    [void]$sb.AppendLine('```')
    [void]$sb.AppendLine()

    if ($null -ne $script:Current) {
        $c = $script:Current
        $name = if ($c.Rel) { $c.Rel } else { '(root)' }
        $mode = if ($c.Mode -eq 'Tree') { 'folder + subfolders' } else { 'files only' }
        [void]$sb.AppendLine('## Now copying')
        [void]$sb.AppendLine()
        [void]$sb.AppendLine(('- **Unit #{0}:** `{1}` ({2}, {3:N0} files, {4})' -f $c.Id, $name, $mode, $c.Files, (Format-Size $c.Bytes)))
        $uf = Get-Fraction ([Math]::Min($script:LiveBytes, $c.Bytes)) $c.Bytes
        [void]$sb.AppendLine(('- **Unit progress:** `{0}` {1:N0}%  ({2:N0} files copied in this attempt)' -f (Get-Bar $uf 20), ($uf * 100), $script:LiveFiles))
        if ($script:CurrentFile) {
            [void]$sb.AppendLine(('- **File:** `{0}` ({1})' -f $script:CurrentFile, (Format-Size $script:CurrentFileSize)))
        }
        if ($script:LastMessage) { [void]$sb.AppendLine("- **Last robocopy message:** ``$($script:LastMessage)``") }
        [void]$sb.AppendLine()
    }

    [void]$sb.AppendLine('## By top-level folder')
    [void]$sb.AppendLine()
    [void]$sb.AppendLine('| Folder | Progress | Size | Files |')
    [void]$sb.AppendLine('|---|---|---|---|')
    foreach ($key in $byTop.Keys) {
        $t = $byTop[$key]
        $f = Get-Fraction $t.DoneBytes $t.Bytes
        $icon = if ($t.DoneUnits -eq $t.Units) { ' (done)' } else { '' }
        [void]$sb.AppendLine(('| `{0}`{1} | `{2}` {3,5:N1}% | {4} / {5} | {6:N0} / {7:N0} |' -f $key, $icon, (Get-Bar $f 20), ($f * 100), (Format-Size $t.DoneBytes), (Format-Size $t.Bytes), $t.DoneFiles, $t.Files))
    }
    [void]$sb.AppendLine()

    if ($script:Failed.Count -gt 0) {
        [void]$sb.AppendLine('## Failed units (this run)')
        [void]$sb.AppendLine()
        [void]$sb.AppendLine('These are not in `state\done.txt`; run the script again to retry them.')
        [void]$sb.AppendLine()
        foreach ($f in $script:Failed) { [void]$sb.AppendLine("- $f") }
        [void]$sb.AppendLine()
    }

    [void]$sb.AppendLine(('<details><summary>All units ({0:N0}) - checked means copied</summary>' -f $script:Units.Count))
    [void]$sb.AppendLine()
    [void]$sb.Append((Get-Checklist))
    [void]$sb.AppendLine()
    [void]$sb.AppendLine('</details>')

    Write-TextFile $ProgressFile $sb.ToString()
}
#endregion

#region scan
function Invoke-Scan {
    $script:Status = 'Scanning source (one-time, builds the unit list)'
    Update-Progress -Force
    Remove-Item -LiteralPath $ScanLog -ErrorAction SilentlyContinue

    # /L lists without copying; a destination that does not exist makes every file show as new.
    $probe = Join-Path $env:TEMP ('mover-scan-' + [guid]::NewGuid().ToString('N'))
    $argLine = @((Quote-Arg $Source), (Quote-Arg $probe), '/L', '/E', '/BYTES', '/FP', '/NP', '/NJH', '/NJS', '/XJ', '/R:3', '/W:10', "/UNILOG:$(Quote-Arg $ScanLog)") -join ' '
    $proc = Start-Process -FilePath 'robocopy.exe' -ArgumentList $argLine -NoNewWindow -PassThru -RedirectStandardOutput $ConsoleOut
    [void]$proc.Handle
    $tail = Open-Tail $ScanLog
    while (-not $proc.HasExited) {
        $script:ScanLines += @(Read-TailLines $tail).Count
        Update-Progress
        Start-Sleep -Milliseconds 500
    }
    Close-Tail $tail
    $proc.WaitForExit()
    if ($proc.ExitCode -ge 8) { throw "Scan failed: robocopy exit code $($proc.ExitCode). See $ScanLog" }

    $prefix = "$Source\"
    $fileCount = @{}; $byteCount = @{}; $children = @{}
    $errors = 0
    foreach ($line in [System.IO.File]::ReadLines($ScanLog, [System.Text.Encoding]::Unicode)) {
        if ($line -match '\bERROR \d+ \(0x') { $errors++; continue }
        $parts = $line.Split("`t")
        if ($parts.Count -lt 2) { continue }
        $path = $parts[-1]
        if (-not $path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { continue }
        $rel = $path.Substring($prefix.Length)
        if ($rel.EndsWith('\') -or $rel.Length -eq 0) {
            $rel = $rel.TrimEnd('\')
            if (-not $fileCount.ContainsKey($rel)) {
                $fileCount[$rel] = 0L; $byteCount[$rel] = 0L; $children[$rel] = New-Object System.Collections.Generic.List[string]
                if ($rel.Length -gt 0) {
                    $i = $rel.LastIndexOf('\')
                    $parent = if ($i -lt 0) { '' } else { $rel.Substring(0, $i) }
                    if ($children.ContainsKey($parent)) { $children[$parent].Add($rel) }
                }
            }
        }
        else {
            $i = $rel.LastIndexOf('\')
            $parent = if ($i -lt 0) { '' } else { $rel.Substring(0, $i) }
            $size = 0L
            [void][long]::TryParse($parts[-2].Trim(), [ref]$size)
            if (-not $fileCount.ContainsKey($parent)) { $fileCount[$parent] = 0L; $byteCount[$parent] = 0L; $children[$parent] = New-Object System.Collections.Generic.List[string] }
            $fileCount[$parent]++
            $byteCount[$parent] += $size
        }
    }
    if (-not $fileCount.ContainsKey('')) { throw "Scan produced no entries for $Source. See $ScanLog" }

    # Subtree totals, deepest directories first.
    $treeFiles = @{}; $treeBytes = @{}
    foreach ($k in $fileCount.Keys) { $treeFiles[$k] = $fileCount[$k]; $treeBytes[$k] = $byteCount[$k] }
    $ordered = $fileCount.Keys | Where-Object { $_.Length -gt 0 } | Sort-Object { $_.Split([char]92).Length } -Descending
    foreach ($k in $ordered) {
        $i = $k.LastIndexOf('\')
        $parent = if ($i -lt 0) { '' } else { $k.Substring(0, $i) }
        $treeFiles[$parent] += $treeFiles[$k]
        $treeBytes[$parent] += $treeBytes[$k]
    }

    $units = New-Object System.Collections.Generic.List[object]
    $stack = New-Object System.Collections.Generic.Stack[string]
    $stack.Push('')
    while ($stack.Count -gt 0) {
        $rel = $stack.Pop()
        $kids = $children[$rel]
        $top = if ($rel.Length -eq 0) { '(root files)' } else { $rel.Split('\')[0] }
        if ($kids.Count -eq 0 -or ($treeFiles[$rel] -le $MaxUnitFiles -and $treeBytes[$rel] -le $MaxUnitBytes)) {
            $units.Add([pscustomobject]@{ Id = $units.Count + 1; Mode = 'Tree'; Rel = $rel; Top = $top; Files = $treeFiles[$rel]; Bytes = $treeBytes[$rel] })
        }
        else {
            $units.Add([pscustomobject]@{ Id = $units.Count + 1; Mode = 'Files'; Rel = $rel; Top = $top; Files = $fileCount[$rel]; Bytes = $byteCount[$rel] })
            $sorted = @($kids | Sort-Object -Descending)
            foreach ($k in $sorted) { $stack.Push($k) }
        }
    }

    $units | Export-Csv -LiteralPath $ManifestFile -NoTypeInformation -Encoding UTF8
    [pscustomobject]@{ Source = $Source; Destination = $Destination; ScannedAt = (Get-Date).ToString('s'); ScanErrors = $errors } |
        ConvertTo-Json | Set-Content -LiteralPath $ConfigFile -Encoding UTF8
    Remove-Item -LiteralPath $DoneFile -ErrorAction SilentlyContinue
    return $errors
}

function Read-Manifest {
    return @(Import-Csv -LiteralPath $ManifestFile | ForEach-Object {
            [pscustomobject]@{ Id = [int]$_.Id; Mode = $_.Mode; Rel = $_.Rel; Top = $_.Top; Files = [long]$_.Files; Bytes = [long]$_.Bytes }
        })
}
#endregion

#region copy
# Returns the robocopy exit code; updates the live counters while it runs.
function Invoke-Unit($unit) {
    $src = Join-Rel $Source $unit.Rel
    $dst = Join-Rel $Destination $unit.Rel
    $rcArgs = @((Quote-Arg $src), (Quote-Arg $dst), '/COPY:DAT', '/DCOPY:DAT', '/XJ', '/XX', '/R:3', '/W:10', '/BYTES', '/FP', '/NP', '/NDL', '/NJH', '/NJS', "/MT:$Threads", "/UNILOG:$(Quote-Arg $UnitLog)")
    if ($unit.Mode -eq 'Tree') { $rcArgs += '/E' }
    # Restartable mode resumes a half-copied file, but is slow for small files.
    if ($unit.Files -gt 0 -and ($unit.Bytes / $unit.Files) -ge 8MB) { $rcArgs += '/Z' }

    Remove-Item -LiteralPath $UnitLog -ErrorAction SilentlyContinue
    $script:LiveBytes = 0L; $script:LiveFiles = 0; $script:CurrentFile = ''; $script:CurrentFileSize = 0L; $script:LastMessage = ''
    $startedBytes = 0L; $startedFiles = 0

    $proc = Start-Process -FilePath 'robocopy.exe' -ArgumentList ($rcArgs -join ' ') -NoNewWindow -PassThru -RedirectStandardOutput $ConsoleOut
    [void]$proc.Handle
    $script:Proc = $proc
    $tail = Open-Tail $UnitLog

    $consume = {
        foreach ($line in @(Read-TailLines $tail)) {
            if ($line.Trim().Length -eq 0) { continue }
            $parts = $line.Split("`t")
            $path = $parts[-1]
            $size = 0L
            if ($parts.Count -ge 3 -and -not $path.EndsWith('\') -and [long]::TryParse($parts[-2].Trim(), [ref]$size)) {
                # robocopy prints a file's line when it starts copying it.
                $startedBytes += $size; $startedFiles++
                $script:CurrentFile = $path.Substring([Math]::Min($path.Length, $Source.Length + 1))
                $script:CurrentFileSize = $size
                $script:LiveBytes = $startedBytes - $size
                $script:LiveFiles = $startedFiles - 1
            }
            else {
                $script:LastMessage = $line.Trim()
            }
        }
    }

    while (-not $proc.HasExited) {
        . $consume
        Update-Progress
        Start-Sleep -Milliseconds 150
    }
    $proc.WaitForExit()
    . $consume
    Close-Tail $tail
    $script:Proc = $null

    if (Test-Path -LiteralPath $UnitLog) {
        $header = "===== Unit #$($unit.Id) [$($unit.Mode)] '$($unit.Rel)' exit=$($proc.ExitCode) at $((Get-Date).ToString('s'))"
        Add-Content -LiteralPath $script:RunLog -Value $header -Encoding UTF8
        Add-Content -LiteralPath $script:RunLog -Value ([System.IO.File]::ReadAllText($UnitLog, [System.Text.Encoding]::Unicode)) -Encoding UTF8
    }

    if ($proc.ExitCode -lt 8) {
        $script:TransferredDone += $startedBytes
    }
    else {
        $script:TransferredDone += [Math]::Max(0, $startedBytes - $script:CurrentFileSize)
    }
    $script:LiveBytes = 0L; $script:LiveFiles = 0; $script:CurrentFile = ''
    return $proc.ExitCode
}

function Wait-ForSource {
    $since = Get-Date
    while (-not (Test-SourceReachable)) {
        $script:Status = "Waiting for the network (source unreachable since $($since.ToString('HH:mm:ss')), checking every 15 s)"
        Update-Progress -Force
        Start-Sleep -Seconds 15
    }
}
#endregion

$script:RunLog = Join-Path $LogDir ("robocopy-{0}.log" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
$script:Proc = $null
$completedNormally = $false

try {
    Wait-ForSource

    $needScan = $Rescan -or -not (Test-Path -LiteralPath $ManifestFile) -or -not (Test-Path -LiteralPath $ConfigFile)
    if (-not $needScan) {
        $cfg = Get-Content -LiteralPath $ConfigFile -Raw | ConvertFrom-Json
        if ($cfg.Source -ne $Source -or $cfg.Destination -ne $Destination) {
            throw "state\ belongs to a different copy ($($cfg.Source) -> $($cfg.Destination)). Use another -StateDir, or -Rescan to start over."
        }
    }
    if ($needScan) {
        $scanErrors = Invoke-Scan
        if ($scanErrors -gt 0) { $script:StatusDetail = "Note: the scan hit $scanErrors read errors; see ``state\scan.log``." }
    }

    $script:Units = Read-Manifest
    if (Test-Path -LiteralPath $DoneFile) {
        foreach ($line in [System.IO.File]::ReadAllLines($DoneFile)) {
            $id = 0
            if ([int]::TryParse($line.Trim(), [ref]$id)) { [void]$script:DoneIds.Add($id) }
        }
    }

    $pending = @($script:Units | Where-Object { -not $script:DoneIds.Contains($_.Id) })
    Write-Host ("{0} units, {1} already done, {2} to go." -f $script:Units.Count, ($script:Units.Count - $pending.Count), $pending.Count)
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null

    foreach ($unit in $pending) {
        $script:Current = $unit
        $attempt = 1
        while ($true) {
            $script:Status = if ($attempt -eq 1) { 'Copying' } else { "Copying (attempt $attempt of $MaxAttempts for this unit)" }
            Update-Progress -Force
            $code = Invoke-Unit $unit
            if ($code -lt 8) {
                Add-Content -LiteralPath $DoneFile -Value $unit.Id -Encoding ASCII
                [void]$script:DoneIds.Add($unit.Id)
                $script:ChecklistCache = $null
                Write-Host ("[{0}] done #{1} {2} (exit {3})" -f (Get-Date -Format 'HH:mm:ss'), $unit.Id, $unit.Rel, $code)
                break
            }
            if (-not (Test-SourceReachable)) {
                # Network drop: wait it out and retry without spending an attempt.
                Wait-ForSource
                continue
            }
            if ($attempt -ge $MaxAttempts) {
                $name = if ($unit.Rel) { $unit.Rel } else { '(root)' }
                [void]$script:Failed.Add(("#{0} ``{1}`` - robocopy exit code {2}; details in ``state\logs\{3}``" -f $unit.Id, $name, $code, (Split-Path $script:RunLog -Leaf)))
                Write-Host ("[{0}] FAILED #{1} {2} (exit {3})" -f (Get-Date -Format 'HH:mm:ss'), $unit.Id, $unit.Rel, $code)
                break
            }
            $attempt++
        }
    }

    $script:Current = $null
    if ($script:Failed.Count -eq 0) {
        $script:Status = "Done - every unit copied (finished $((Get-Date).ToString('yyyy-MM-dd HH:mm:ss')))"
    }
    else {
        $script:Status = "Finished with $($script:Failed.Count) failed unit(s) - run the script again to retry them"
    }
    $completedNormally = $true
    Update-Progress -Force
    Write-Host $script:Status
}
finally {
    if ($null -ne $script:Proc -and -not $script:Proc.HasExited) {
        try { $script:Proc.Kill() } catch { }
    }
    if (-not $completedNormally) {
        $script:Status = "Stopped at $((Get-Date).ToString('yyyy-MM-dd HH:mm:ss')) - run the script again to resume"
        Update-Progress -Force
    }
    $lock.Dispose()
}
