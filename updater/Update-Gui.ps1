#requires -Version 5.1
using namespace System.Security.Cryptography
using namespace System.IO

param([switch]$CheckOnly, [string]$PackagePath)
$ErrorActionPreference = 'Stop'

function Get-ComponentVersion([string]$Path, [string]$Name) {
    $identity = [Reflection.AssemblyName]::GetAssemblyName($Path)
    if ($identity.Name -cne $Name) { throw "Ожидалась сборка $Name." }
    return $identity.Version
}
function Test-GuiRunning {
    # Проверяем все сеансы, включая отключённые сессии RDP.
    return [Diagnostics.Process]::GetProcessesByName('ElevateGate.Client').Length -gt 0
}

function Receive-Bundle {
    if ($PackagePath) {
        $source = Get-Item -LiteralPath $PackagePath
        if ($source.PSIsContainer -or $source.Length -gt 16MB) { throw 'Слишком большой пакет.' }
        return ,([File]::ReadAllBytes($source.FullName))
    }
    Add-Type -AssemblyName System.Net.Http
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $client = [Net.Http.HttpClient]::new()
    try {
        $client.DefaultRequestHeaders.UserAgent.ParseAdd("ElevateGateUpdater/1.1")
        $client.Timeout = [TimeSpan]::FromSeconds(60)
        $client.MaxResponseContentBufferSize = 16MB
        $url = 'https://github.com/Nikita-Py-js/ElevateGate/releases/latest/download/ElevateGate.update'
        $bytes = $client.GetByteArrayAsync($url).GetAwaiter().GetResult()
        return ,$bytes
    }
    finally { $client.Dispose() }
}

function Get-VerifiedBundle {
    $public = [File]::ReadAllBytes((Join-Path $PSScriptRoot 'publisher.pub'))
    $key = [CngKey]::Import($public, [CngKeyBlobFormat]::GenericPublicBlob)
    $rsa = [RSACng]::new($key)
    try {
        [byte[]]$package = Receive-Bundle
        if ($rsa.KeySize -ne 3072 -or $package.Length -le 388) { throw 'Неверный формат пакета.' }
        $signature = [byte[]]::new(384)
        $body = [byte[]]::new($package.Length - 384)
        [Array]::Copy($package, $signature, 384)
        [Array]::Copy($package, 384, $body, 0, $body.Length)
        if (!$rsa.VerifyData($body, $signature, [HashAlgorithmName]::SHA256, [RSASignaturePadding]::Pss)) {
            throw 'Недействительная подпись обновления.'
        }
        # Подпись охватывает длину GUI и обе сборки. Имена файлов из сети не принимаются.
        $size = [BitConverter]::ToInt32($body, 0)
        if ($size -le 0 -or $size -ge ($body.Length - 4)) { throw 'Неверные размеры файлов.' }
        $gui = [byte[]]::new($size)
        $service = [byte[]]::new($body.Length - 4 - $size)
        [Array]::Copy($body, 4, $gui, 0, $size)
        [Array]::Copy($body, 4 + $size, $service, 0, $service.Length)
        return @{'ElevateGate.Client'=$gui; ElevateGate=$service}
    }
    finally { $rsa.Dispose(); $key.Dispose() }
}

function Get-ServiceState([string]$ExpectedPath) {
    $svc = Get-CimInstance Win32_Service -Filter "Name='ElevateGate'"
    if (!$svc -or $svc.PathName.Trim().Trim('"') -ne $ExpectedPath) {
        throw "Служба ElevateGate не зарегистрирована для $ExpectedPath"
    }
    return $svc.State
}

function Stop-ManagedService {
    $controller = Get-Service -Name ElevateGate
    try {
        if ($controller.Status -eq 'Running') {
            if ($controller.DependentServices | Where-Object Status -ne 'Stopped') {
                throw 'Есть работающие зависимые службы.'
            }
            $controller.Stop()
        }
        $controller.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(75))
        # SCM может показать Stopped чуть раньше освобождения исполняемого файла.
        foreach ($proc in [Diagnostics.Process]::GetProcessesByName('ElevateGate')) {
            if (!$proc.WaitForExit(5000)) { throw 'Файл службы ещё используется.' }
        }
    }
    finally { $controller.Dispose() }
}

function Start-ManagedService {
    $controller = Get-Service -Name ElevateGate
    try {
        if ($controller.Status -eq 'Stopped') { $controller.Start() }
        $controller.WaitForStatus('Running', [TimeSpan]::FromSeconds(60))
        Start-Sleep -Seconds 5
        $controller.Refresh()
        if ($controller.Status -ne 'Running') { throw 'Служба завершилась сразу после запуска.' }
    }
    finally { $controller.Dispose() }
}

function Enter-ServiceWindow([string]$Directory) {
    $lockPath = Join-Path $Directory 'ElevateGate.lock'
    if (![File]::Exists($lockPath)) { return $null }
    try { return [File]::Open($lockPath, [FileMode]::Open, [FileAccess]::Read, [FileShare]::None) }
    catch [IOException] {
        if (($_.Exception.HResult -band 65535) -eq 32) { return $null }
        throw
    }
}

function Get-FileDigest([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Restore-Previous([string]$Directory, [string]$Journal) {
    $record = [File]::ReadAllText($Journal) | ConvertFrom-Json
    $servicePath = Join-Path $Directory 'ElevateGate.exe'
    $lease = $null
    try {
        if ($record.Service) {
            $state = Get-ServiceState $servicePath
            if ($state -eq 'Running' -and (Get-FileDigest $servicePath) -eq $record.ElevateGate) {
                # До замены службы сбой мог произойти при попытке её остановки.
                $record.Restart = $false
            } elseif ($state -eq 'Running') {
                $lease = Enter-ServiceWindow $Directory
                if (!$lease) { throw 'Служба занята. Откат отложен.' }
                Stop-ManagedService
            } elseif ($state -ne 'Stopped') { throw "Откат отложен: $state" }
        }
        foreach ($name in 'ElevateGate','ElevateGate.Client') {
            if (!$record.$name) { continue }
            $target = Join-Path $Directory "$name.exe"
            $backup = Join-Path $PSScriptRoot "$name.previous"
            if ((Get-FileDigest $backup) -ne $record.$name) { throw "Повреждена копия $name." }
            if ([File]::Exists($target) -and (Get-FileDigest $target) -eq $record.$name) { continue }
            $restore = Join-Path $PSScriptRoot ([Path]::GetRandomFileName())
            try {
                [File]::Copy($backup, $restore)
                if ([File]::Exists($target)) { [File]::Replace($restore, $target, (Join-Path $PSScriptRoot "$name.failed")) }
                else { [File]::Move($restore, $target) }
            }
            finally { [File]::Delete($restore) }
        }
    }
    finally { if ($lease) { $lease.Dispose() } }
    if ($record.Restart) { Start-ManagedService }
    [File]::Delete($Journal)
}

function Invoke-ElevateGateUpdate([string]$Directory, [switch]$DryRun) {
    $journal = Join-Path $PSScriptRoot 'pending.json'
    if (!$DryRun -and (Test-GuiRunning)) { return 'Отложено: ElevateGate.Client открыт.' }
    $names = 'ElevateGate.Client','ElevateGate'
    $targets = @{}
    foreach ($name in $names) { $targets[$name] = Join-Path $Directory "$name.exe" }
    foreach ($path in @($PSScriptRoot, $Directory, $targets["ElevateGate.Client"], $targets.ElevateGate)) {
        if ((Test-Path -LiteralPath $path) -and ([File]::GetAttributes($path) -band [FileAttributes]::ReparsePoint)) {
            throw "Ссылки и точки подключения не поддерживаются: $path"
        }
    }
    if ([File]::Exists($journal)) {
        if ($DryRun) { return 'Обнаружено незавершённое обновление. Требуется откат.' }
        Restore-Previous $Directory $journal
        return 'Восстановлено состояние до прерванного обновления.'
    }

    $files = Get-VerifiedBundle
    $plan = @()
    $staged = @{}
    $lease = $null
    try {
        foreach ($name in $names) {
            $file = Join-Path $PSScriptRoot ([Path]::GetRandomFileName())
            $stream = [File]::Open($file, [FileMode]::CreateNew, [FileAccess]::Write, [FileShare]::None)
            $staged[$name] = $file
            try { $stream.Write($files[$name], 0, $files[$name].Length) } finally { $stream.Dispose() }
            $current = Get-ComponentVersion $targets[$name] $name
            $next = Get-ComponentVersion $file $name
            if ($next -lt $current) { throw "Отказ от понижения версии $name с $current до $next." }
            if ($next -gt $current) {
                $plan += [pscustomobject]@{Name=$name; Old=$current; New=$next}
            }
        }
        if (!$plan.Count) { return 'Оба компонента актуальны.' }
        $summary = ($plan | ForEach-Object { "$($_.Name) $($_.Old) -> $($_.New)" }) -join ', '
        if ($DryRun) { return "Доступно: $summary." }
        if (Test-GuiRunning) { return 'Отложено: запущен GUI.' }

        $serviceUpdate = $plan | Where-Object Name -eq 'ElevateGate'
        $record = @{ Service=[bool]$serviceUpdate; Restart=$false }
        if ($serviceUpdate) {
            $state = Get-ServiceState $targets.ElevateGate
            if ($state -eq 'Running') {
                if ($serviceUpdate.Old -lt [version]'1.1.0.0') {
                    return 'Отложено: первую замену старой службы проводите при её ручной остановке.'
                }
                $lease = Enter-ServiceWindow $Directory
                if (!$lease) { return 'Отложено: служба занята или нет файла блокировки.' }
                $record.Restart = $true
            } elseif ($state -ne 'Stopped') { return "Отложено: состояние службы $state." }
        }
        foreach ($component in $plan) {
            $name = $component.Name
            $target = $targets[$name]
            if ((Get-ComponentVersion $target $name) -ne $component.Old) { throw "Версия $name изменилась." }
            $backup = Join-Path $PSScriptRoot "$name.previous"
            [File]::Copy($target, $backup, $true)
            $record[$name] = Get-FileDigest $backup
            if ($record[$name] -ne (Get-FileDigest $target)) { throw "Не удалось проверить копию $name." }
        }
        if (Test-GuiRunning) { return 'Отложено: запущен GUI.' }
        [File]::WriteAllText("$journal.new", ($record | ConvertTo-Json -Compress))
        [File]::Move("$journal.new", $journal)
        try {
            if ($record.Restart) {
                Stop-ManagedService
                $lease.Dispose()
                $lease = $null
            }
            foreach ($component in $plan) {
                $name = $component.Name
                if (Test-GuiRunning) { throw 'Во время установки запущен GUI.' }
                if ($serviceUpdate -and (Get-ServiceState $targets.ElevateGate) -ne 'Stopped') {
                    throw 'Состояние службы изменилось.'
                }
                $discard = Join-Path $PSScriptRoot ([Path]::GetRandomFileName())
                [File]::Replace($staged[$name], $targets[$name], $discard)
                [File]::Delete($discard)
            }
            if ($record.Restart) { Start-ManagedService }
            [File]::Delete($journal)
            return "Обновлено: $summary."
        }
        catch {
            $reason = $_.Exception.Message
            if ($lease) { $lease.Dispose(); $lease = $null }
            try { Restore-Previous $Directory $journal }
            catch { throw "Ошибка: $reason Откат не завершён: $($_.Exception.Message)" }
            throw "Выполнен откат: $reason"
        }
    }
    finally {
        if ($lease) { $lease.Dispose() }
        foreach ($file in $staged.Values) { [File]::Delete($file) }
    }
}

# При подключении в тестах загружаются только функции.
if ($MyInvocation.InvocationName -eq '.') { return }
$targetPath = Join-Path $env:ProgramFiles 'ElevateGate'
$log = Join-Path $PSScriptRoot 'update.log'
function Write-UpdateLog([string]$Message) {
    if ([File]::Exists($log) -and [FileInfo]::new($log).Length -gt 1MB) {
        [File]::Delete($log)
    }
    $line = "$(Get-Date -Format s) $Message"
    [File]::AppendAllText($log, $line + [Environment]::NewLine)
    Write-Output $line
}
try {
    $runLock = [File]::Open((Join-Path $PSScriptRoot 'update.lock'), [FileMode]::OpenOrCreate, [FileAccess]::ReadWrite, [FileShare]::None)
    try { $result = Invoke-ElevateGateUpdate $targetPath -DryRun:$CheckOnly }
    finally { $runLock.Dispose() }
    Write-UpdateLog $result
}
catch {
    Write-UpdateLog "Ошибка: $($_.Exception.GetBaseException().Message)"
    throw
}
