#requires -Version 5.1
using namespace System.Security.Cryptography
using namespace System.IO

param(
    [switch]$InitializeKey,
    [string]$ReferencePath
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'ElevateGate.Client\ElevateGate.Client.csproj'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = & $vswhere -latest -prerelease -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' | Select-Object -First 1
if (!$msbuild) { throw 'Не найден MSBuild.' }
$extra = @()
if ($ReferencePath) { $extra += "/p:ReferencePath=$((Resolve-Path -LiteralPath $ReferencePath).Path)" }
& $msbuild (Join-Path $repo "ElevateGate.slnx") /t:Restore /p:RestorePackagesConfig=true /v:minimal
if ($LASTEXITCODE) { throw "Не удалось восстановить пакеты." }
& $msbuild $project @extra /t:Rebuild /p:Configuration=Release /p:OutputPath=bin/Publish/ /v:minimal
if ($LASTEXITCODE) { throw 'Сборка завершилась с ошибкой.' }
$exe = Join-Path $repo 'ElevateGate.Client\bin\Publish\ElevateGate.Client.exe'
$version = [version][Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion
$tag = 'v' + $version.ToString(3)
if ($version.Revision -ne 0) { throw 'Ожидается версия X.Y.Z.0.' }
$serviceExe = Join-Path $repo "ElevateGate\bin\Publish\ElevateGate.exe"
$serviceVersion = [Reflection.AssemblyName]::GetAssemblyName($serviceExe).Version
if ($serviceVersion -lt [version]'1.1.0.0') { throw 'Нужна служба с поддержкой блокировки обновления.' }
if ([Reflection.AssemblyName]::GetAssemblyName($exe).Version -ne $version -or
    [version][Diagnostics.FileVersionInfo]::GetVersionInfo($serviceExe).FileVersion -ne $serviceVersion) {
    throw "AssemblyVersion и AssemblyFileVersion должны совпадать у каждого компонента."
}
$outDir = Join-Path $repo "releases\$tag"
$kit = Join-Path $outDir 'Server'
New-Item -ItemType Directory -Path $kit -Force | Out-Null

# Закрытый ключ остаётся в Windows CNG текущего пользователя.
$name = 'ElevateGate.Release.v1'
if (![CngKey]::Exists($name)) {
    if (!$InitializeKey) { throw 'Ключ не найден. Используйте исходный профиль издателя.' }
    $options = [CngKeyCreationParameters]::new()
    $options.KeyUsage = [CngKeyUsages]::Signing
    $options.Parameters.Add([CngProperty]::new('Length', [BitConverter]::GetBytes(3072), [CngPropertyOptions]::None))
    $key = [CngKey]::Create([CngAlgorithm]::Rsa, $name, $options)
} else {
    $key = [CngKey]::Open($name)
}
$rsa = [RSACng]::new($key)
try {
    $bytes = [File]::ReadAllBytes($exe)
    $serviceBytes = [File]::ReadAllBytes($serviceExe)
    $bundle = [byte[]]([BitConverter]::GetBytes($bytes.Length) + $bytes + $serviceBytes)
    if ($bundle.Length + 384 -gt 16MB) { throw 'Слишком большой пакет.' }
    $bundleSignature = $rsa.SignData($bundle, [HashAlgorithmName]::SHA256, [RSASignaturePadding]::Pss)
    [File]::WriteAllBytes((Join-Path $outDir 'ElevateGate.update'), [byte[]]($bundleSignature + $bundle))
    $public = $key.Export([CngKeyBlobFormat]::GenericPublicBlob)
    [File]::WriteAllBytes((Join-Path $kit 'publisher.pub'), $public)
}
finally { $rsa.Dispose(); $key.Dispose() }
Copy-Item -LiteralPath $exe,$serviceExe -Destination $outDir -Force
foreach ($file in 'Update-Gui.ps1','Install-GuiUpdate.ps1') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $kit -Force
}
$kitFiles = 'Update-Gui.ps1','Install-GuiUpdate.ps1','publisher.pub' | ForEach-Object { Join-Path $kit $_ }
$kitFiles += Join-Path $outDir 'ElevateGate.update'
Compress-Archive -LiteralPath $kitFiles -DestinationPath (Join-Path $outDir 'ElevateGate-Server.zip') -Force
Write-Output "Релиз $tag готов: $outDir"
