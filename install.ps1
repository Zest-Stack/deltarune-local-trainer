param(
    [string]$GameRoot = ''
)
$ErrorActionPreference='Stop'

function Test-DeltaruneDir([string]$Dir) {
    if ([string]::IsNullOrWhiteSpace($Dir) -or !(Test-Path -LiteralPath $Dir -PathType Container)) { return $false }
    if (Test-Path -LiteralPath (Join-Path $Dir 'DELTARUNE.exe')) { return $true }
    for ($ch = 1; $ch -le 5; $ch++) {
        if (Test-Path -LiteralPath (Join-Path $Dir "chapter$($ch)_windows\data.win")) { return $true }
    }
    return $false
}

function Find-DeltaruneDir {
    $candidates = New-Object System.Collections.Generic.List[string]
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $add = {
        param($p)
        if (![string]::IsNullOrWhiteSpace($p)) {
            $n = $p.Trim().Trim('"').TrimEnd('\', '/')
            if ($n.Length -gt 0 -and $seen.Add($n)) { $candidates.Add($n) }
        }
    }

    foreach ($regPath in @(
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1671210',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1671210'
    )) {
        if (Test-Path $regPath) {
            $loc = (Get-ItemProperty -Path $regPath -Name InstallLocation -ErrorAction SilentlyContinue).InstallLocation
            & $add $loc
        }
    }

    $steamRoots = @()
    foreach ($entry in @(
        @{ Path='HKCU:\Software\Valve\Steam'; Name='SteamPath' },
        @{ Path='HKLM:\SOFTWARE\WOW6432Node\Valve\Steam'; Name='InstallPath' },
        @{ Path='HKLM:\SOFTWARE\Valve\Steam'; Name='InstallPath' }
    )) {
        if (Test-Path $entry.Path) {
            $val = (Get-ItemProperty -Path $entry.Path -Name $entry.Name -ErrorAction SilentlyContinue).($entry.Name)
            if (![string]::IsNullOrWhiteSpace($val)) { $steamRoots += $val.Replace('/', '\') }
        }
    }

    foreach ($root in $steamRoots) {
        & $add (Join-Path $root 'steamapps\common\DELTARUNE')
        foreach ($vdf in @((Join-Path $root 'steamapps\libraryfolders.vdf'), (Join-Path $root 'config\libraryfolders.vdf'))) {
            if (Test-Path -LiteralPath $vdf) {
                $content = Get-Content -LiteralPath $vdf -Raw -ErrorAction SilentlyContinue
                foreach ($m in [regex]::Matches($content, '"path"\s*"([^"]+)"', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)) {
                    $lib = $m.Groups[1].Value.Replace('\\', '\').Replace('/', '\')
                    & $add (Join-Path $lib 'steamapps\common\DELTARUNE')
                }
            }
        }
    }

    foreach ($drive in [System.IO.DriveInfo]::GetDrives()) {
        if ($drive.DriveType -ne [System.IO.DriveType]::Fixed -or !$drive.IsReady) { continue }
        $r = $drive.RootDirectory.FullName
        & $add (Join-Path $r 'Steam\steamapps\common\DELTARUNE')
        & $add (Join-Path $r 'SteamLibrary\steamapps\common\DELTARUNE')
        & $add (Join-Path $r 'Program Files (x86)\Steam\steamapps\common\DELTARUNE')
        & $add (Join-Path $r 'Program Files\Steam\steamapps\common\DELTARUNE')
        & $add (Join-Path $r 'Games\DELTARUNE')
        & $add (Join-Path $r 'DELTARUNE')
    }

    foreach ($c in $candidates) {
        if (Test-DeltaruneDir $c) { return $c }
    }
    return ''
}

if ([string]::IsNullOrWhiteSpace($GameRoot)) {
    $GameRoot = Find-DeltaruneDir
    if ([string]::IsNullOrWhiteSpace($GameRoot)) {
        $GameRoot = (Read-Host '未自动检测到 DELTARUNE 目录，请手动输入游戏根目录路径').Trim().Trim('"')
    } else {
        Write-Host "已自动检测到游戏目录：$GameRoot"
    }
}
if (!(Test-DeltaruneDir $GameRoot)) {
    throw "无效的 DELTARUNE 游戏目录：$GameRoot（可使用 -GameRoot 参数手动指定）"
}

$gameRoot = $GameRoot.TrimEnd('\', '/')
$outRoot='C:\Users\Administrator\Documents\Codex\2026-10-31\yio\outputs\DELTARUNE修改器'
$patchRoot='C:\Users\Administrator\Documents\Codex\2026-10-31\yio\work\patched'
$backupName='codex_trainer_backup_20261031'
$backupRoot=Join-Path $gameRoot $backupName
if(Test-Path -LiteralPath $backupRoot){throw 'Backup directory already exists. Refusing to overwrite.'}
$records=@()
foreach($ch in 1..5){
    $relative="chapter$($ch)_windows\data.win"
    $original=Join-Path $gameRoot $relative
    $patch=Join-Path $patchRoot "chapter$ch.win"
    if(!(Test-Path -LiteralPath $patch) -or (Get-Item -LiteralPath $patch).Length -lt 1000000){throw "Missing patch $ch"}
    $records+=@{Relative=$relative;Original=$original;Patch=$patch;Backup=(Join-Path $backupRoot "chapter$ch.win");OriginalHash=(Get-FileHash -LiteralPath $original).Hash;PatchHash=(Get-FileHash -LiteralPath $patch).Hash}
}
New-Item -ItemType Directory -Path $backupRoot | Out-Null
foreach($r in $records){Copy-Item -LiteralPath $r.Original -Destination $r.Backup;if((Get-FileHash -LiteralPath $r.Backup).Hash -ne $r.OriginalHash){throw 'Backup validation failed'}}
$done=@()
try{
    foreach($r in $records){
        if((Get-FileHash -LiteralPath $r.Original).Hash -ne $r.OriginalHash){throw 'Game changed during installation'}
        $temp=$r.Original+'.cdt-install'
        Copy-Item -LiteralPath $r.Patch -Destination $temp
        [IO.File]::Replace($temp,$r.Original,[NullString]::Value)
        $done+=$r
        if((Get-FileHash -LiteralPath $r.Original).Hash -ne $r.PatchHash){throw 'Installed patch validation failed'}
    }
    $lines=$records|ForEach-Object{"$($_.Relative)`t$backupName\$([IO.Path]::GetFileName($_.Backup))`t$($_.OriginalHash)`t$($_.PatchHash)"}
    [IO.File]::WriteAllLines((Join-Path $outRoot 'installed.tsv'),[string[]]$lines)
    [IO.File]::WriteAllLines((Join-Path $backupRoot 'installed.tsv'),[string[]]$lines)
    'Installed and hash-verified all five chapter patches. Save files were not accessed.'
}catch{
    foreach($r in $done){Copy-Item -LiteralPath $r.Backup -Destination $r.Original -Force}
    throw
}
