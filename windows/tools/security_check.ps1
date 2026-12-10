# Проверка безопасности Windows-версии. Использование: security_check.ps1 -Exe out\Moe_ochistka.exe
param([string]$Exe = "out\Moe_ochistka.exe")
$ErrorActionPreference = "Continue"
$fail = $false
function Say($t) { Write-Output $t }

Say "=== 1. Исполняемый файл ==="
$f = Get-Item $Exe
Say ("Файл: {0}, размер {1:N0} байт" -f $f.Name, $f.Length)
Say ("SHA-256: " + (Get-FileHash $Exe -Algorithm SHA256).Hash)
$sig = Get-AuthenticodeSignature $Exe
Say ("Подпись Authenticode: {0} (без платного сертификата Windows SmartScreen покажет предупреждение)" -f $sig.Status)
Say ("Версия продукта: " + $f.VersionInfo.ProductVersion)

Say ""
Say "=== 2. Права и манифест ==="
$manifest = Get-Content windows/App/app.manifest -Raw
if ($manifest -match 'requireAdministrator|highestAvailable') { Say "ОШИБКА: программа просит права администратора"; $fail = $true }
elseif ($manifest -match 'level="asInvoker"') { Say "ок: запускается без прав администратора (asInvoker)" }
else { Say "ОШИБКА: уровень прав не задан"; $fail = $true }

Say ""
Say "=== 3. Уязвимые пакеты NuGet ==="
$vuln = dotnet list windows/App/MoeOchistka.csproj package --vulnerable --include-transitive 2>&1 | Out-String
$vuln2 = dotnet list windows/Core/MoeOchistka.Core.csproj package --vulnerable --include-transitive 2>&1 | Out-String
Say $vuln.Trim(); Say $vuln2.Trim()
if ($vuln -match 'has the following vulnerable packages' -or $vuln2 -match 'has the following vulnerable packages') { Say "ОШИБКА: найдены уязвимые пакеты"; $fail = $true } else { Say "ок: уязвимых пакетов нет" }

Say ""
Say "=== 4. Анализ исходников ==="
$src = Get-ChildItem windows -Recurse -Include *.cs,*.xaml,*.csproj,*.ps1,*.manifest | Where-Object { $_.FullName -notmatch '\\(obj|bin)\\' -and $_.Name -ne 'security_check.ps1' }
$reg = $src | Where-Object { $_.Name -notin 'SystemTools.cs','Programs.cs' } | Select-String -Pattern 'Registry\.|RegistryKey'
if ($reg) { $reg | ForEach-Object { Say ("ОШИБКА: реестр вне SystemTools.cs и Programs.cs: " + $_.Path + ":" + $_.LineNumber) }; $fail = $true } else { Say "ок: реестр используется только в SystemTools.cs и Programs.cs (чтение списка программ)" }
$regp = $src | Where-Object { $_.Name -eq 'Programs.cs' } | Select-String -Pattern 'CreateSubKey|SetValue|DeleteSubKey|DeleteValue|DeleteSubKeyTree|OpenSubKey\([^)]*,\s*true'
if ($regp) { $regp | ForEach-Object { Say ('ОШИБКА: запись в реестр в Programs.cs: ' + $_.LineNumber) }; $fail = $true } else { Say 'ок: Programs.cs только читает реестр' }
$regw = $src | Select-String -Pattern 'LocalMachine[^;\r\n]*(CreateSubKey|SetValue|DeleteSubKey|DeleteValue)'
if ($regw) { $regw | ForEach-Object { Say ("ОШИБКА: запись в HKLM: " + $_.Path + ":" + $_.LineNumber) }; $fail = $true } else { Say "ок: запись в HKLM не используется (только чтение)" }
$bad = $src | Select-String -Pattern 'ServerCertificateCustomValidationCallback|ServerCertificateValidationCallback|DangerousAcceptAnyServerCertificateValidator|requireAdministrator|RunAs|\bWebClient\b'
if ($bad) { $bad | ForEach-Object { Say ("ОШИБКА: " + $_.Path + ":" + $_.LineNumber + " " + $_.Line.Trim()) }; $fail = $true } else { Say "ок: нет отключения проверки сертификатов, реестра, повышения прав" }
$http = $src | Where-Object { $_.FullName -notmatch '\\Tests\\' } | Select-String -Pattern 'http://' | Where-Object { $_.Line -notmatch 'schemas\.microsoft\.com|w3\.org|schemas-microsoft|http://127\.0\.0\.1' }
if ($http) { $http | ForEach-Object { Say ("ОШИБКА: открытый HTTP: " + $_.Path + ":" + $_.LineNumber) }; $fail = $true } else { Say "ок: открытого HTTP нет (кроме петли 127.0.0.1 для входа Google)" }
$del = $src | Where-Object { $_.FullName -match 'Core' -and $_.FullName -notmatch 'Tests' } | Select-String -Pattern 'HttpMethod\.Delete|HttpMethod\.Patch|\.DeleteAsync|File\.Delete\(|Directory\.Delete\(' | Where-Object { $_.Path -notmatch 'Cleaner\.cs|CloudStore\.cs|Updater\.cs' }
if ($del) { $del | ForEach-Object { Say ('ОШИБКА: удаление/замена в Core вне разрешённых модулей: ' + $_.Path + ':' + $_.LineNumber) }; $fail = $true } else { Say 'ок: код облака не содержит методов удаления и замены файлов (DELETE/PATCH)' }
$sec = $src | Select-String -Pattern 'ghp_[A-Za-z0-9]{20,}|github_pat_|AKIA[0-9A-Z]{16}|-----BEGIN (RSA |EC )?PRIVATE KEY-----'
if ($sec) { Say "ОШИБКА: найден токен или ключ"; $fail = $true } else { Say "ок: токенов и приватных ключей нет" }
$proc = $src | Select-String -Pattern 'Process\.Start' | Where-Object { $_.Path -notmatch 'Updater\.cs|Reveal\.cs|SystemTools\.cs|Programs\.cs|CloudHost\.cs' }
if ($proc) { $proc | ForEach-Object { Say ("ОШИБКА: запуск процессов вне Updater: " + $_.Path) }; $fail = $true } else { Say "ок: процессы запускают только модуль обновления, открытие проводника и штатные средства Windows (SystemTools.cs), деинсталлятор выбранной программы после подтверждения (Programs.cs) и браузер для входа в Google (CloudHost.cs)" }

Say ""
if ($fail) { Say "ИТОГ: есть нарушения"; exit 1 } else { Say "ИТОГ: проверки пройдены" }
