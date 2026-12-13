#requires -Version 5.1
#requires -RunAsAdministrator
param([switch]$Remove)
$ErrorActionPreference = 'Stop'
$taskName = 'ElevateGate-Update'
if ($Remove) {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
    return
}
if (![Environment]::Is64BitProcess -and [Environment]::Is64BitOperatingSystem) {
    throw 'Запустите 64-разрядную Windows PowerShell.'
}
$target = Join-Path $env:ProgramFiles 'ElevateGate\ElevateGate.Client.exe'
if (!(Test-Path -LiteralPath $target -PathType Leaf)) { throw "Не найден $target" }
$serviceExe = Join-Path $env:ProgramFiles 'ElevateGate\ElevateGate.exe'
if (!(Test-Path -LiteralPath $serviceExe -PathType Leaf)) { throw "Не найден $serviceExe" }
$service = Get-CimInstance Win32_Service -Filter "Name='ElevateGate'"
if (!$service -or $service.PathName.Trim().Trim('"') -ne $serviceExe) {
    throw "Установите службу ElevateGate из $serviceExe без аргументов."
}
$previousTask = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
if ($previousTask.State -eq 'Running') { throw 'Дождитесь завершения текущей проверки.' }
$root = Join-Path $env:ProgramFiles 'ElevateGateUpdater'
$script = Join-Path $root 'Update-Gui.ps1'
$publisher = Join-Path $root 'publisher.pub'
$sourceKey = Join-Path $PSScriptRoot 'publisher.pub'
$hash = (Get-FileHash -LiteralPath $sourceKey -Algorithm SHA256).Hash
if (Test-Path -LiteralPath $root) {
    if ((Get-Item -LiteralPath $root -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'Каталог обновления не должен быть ссылкой.'
    }
    if ((Get-FileHash -LiteralPath $publisher -Algorithm SHA256).Hash -ne $hash) {
        throw 'Ключ издателя отличается от установленного.'
    }
} else {
    New-Item -ItemType Directory -Path $root | Out-Null
    Copy-Item -LiteralPath $sourceKey -Destination $publisher
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Update-Gui.ps1') -Destination $script -Force
$ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$action = New-ScheduledTaskAction -Execute $ps -WorkingDirectory $root -Argument ('-NoProfile -NonInteractive -File "' + $script + '"')
$trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(2) -RepetitionInterval (New-TimeSpan -Hours 1)
$settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 15)
$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
Get-ScheduledTaskInfo -TaskName $taskName | Select-Object TaskName, NextRunTime
Write-Output "SHA-256 открытого ключа: $hash"
