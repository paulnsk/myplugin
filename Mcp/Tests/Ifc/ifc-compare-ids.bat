<# : batch
@echo off
setlocal
if "%~2"=="" (
    echo Usage: %~nx0 first.ifc second.ifc
    exit /b 2
)
set "IFC_A=%~f1"
set "IFC_B=%~f2"
set "IFC_SCRIPT=%~f0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "[Console]::OutputEncoding = [Text.Encoding]::UTF8; Invoke-Expression (Get-Content -LiteralPath $env:IFC_SCRIPT -Encoding UTF8 -Raw)"
exit /b %errorlevel%
#>
# Сравнивает GlobalId объектов в двух IFC-файлах. Наборы свойств, связи, системы, типы, проект, площадка,
# здания и этажи не сравниваются. Код выхода: 0 — совпадают, 1 — различаются, 2 — ошибка.
$files = $env:IFC_A, $env:IFC_B
foreach ($file in $files) {
    if (-not (Test-Path -LiteralPath $file)) {
        Write-Host "Файл не найден: $file"
        exit 2
    }
}

function Get-IfcObjects([string]$file) {
    # @{} не различает регистр, а в GlobalId он значим.
    $objects = New-Object System.Collections.Hashtable
    Select-String -LiteralPath $file -Pattern "^#\d+=\s*(IFC\w+)\('([^']{22})',[^,]*,'?([^',]*)" | ForEach-Object {
        $groups = $_.Matches[0].Groups
        $type = $groups[1].Value
        if ($type -notmatch '^IFC(PROPERTYSET|REL|SYSTEM|ELEMENTQUANTITY|PROJECT|SITE|BUILDING$|BUILDINGSTOREY)|TYPE$') {
            $name = [regex]::Replace($groups[3].Value, '\\X2\\([0-9A-F]+)\\X0\\', {
                param($m)
                -join ($m.Groups[1].Value -split '(?<=\G.{4})' | Where-Object { $_ } | ForEach-Object { [char][Convert]::ToInt32($_, 16) })
            })
            $objects[$groups[2].Value] = "$type $name"
        }
    }
    return $objects
}

$first = Get-IfcObjects $files[0]
$second = Get-IfcObjects $files[1]
$onlyFirst = @($first.Keys | Where-Object { -not $second.ContainsKey($_) })
$onlySecond = @($second.Keys | Where-Object { -not $first.ContainsKey($_) })

Write-Host "Объектов: $($first.Count) и $($second.Count)"
if ($onlyFirst.Count -eq 0 -and $onlySecond.Count -eq 0) {
    Write-Host "GlobalId объектов совпадают."
    exit 0
}

Write-Host "Различаются: только в первом файле $($onlyFirst.Count), только во втором $($onlySecond.Count)."
foreach ($side in @(@{ Title = 'Только в первом'; Ids = $onlyFirst; Objects = $first }, @{ Title = 'Только во втором'; Ids = $onlySecond; Objects = $second })) {
    if ($side.Ids.Count -eq 0) { continue }
    Write-Host "$($side.Title) (первые 10):"
    $side.Ids | Select-Object -First 10 | ForEach-Object { Write-Host "  $_  $($side.Objects[$_])" }
}
exit 1
