#!/usr/bin/env bash
# Проверка безопасности собранного APK. Использование: security_check.sh app.apk lint-results.xml
# Код возврата 1, если найдено нарушение.
APK="$1"; LINT="$2"; fail=0
BT=$(ls -d "${ANDROID_HOME:-/usr/local/lib/android/sdk}"/build-tools/* | sort -V | tail -1)

echo "=== 1. Подпись APK ==="
if "$BT/apksigner" verify --verbose --print-certs "$APK" 2>&1 | grep -v "^WARNING" | head -15; then :; fi
"$BT/apksigner" verify "$APK" >/dev/null 2>&1 || { echo "ОШИБКА: подпись не проходит проверку"; fail=1; }
"$BT/apksigner" verify --print-certs "$APK" 2>&1 | grep -qi "Android Debug" && { echo "ОШИБКА: APK подписан отладочным ключом"; fail=1; }

echo; echo "=== 2. Манифест ==="
"$BT/aapt2" dump badging "$APK" > /tmp/badging.txt
"$BT/aapt2" dump xmltree --file AndroidManifest.xml "$APK" > /tmp/manifest.txt
grep -q "application-debuggable" /tmp/badging.txt && { echo "ОШИБКА: приложение отладочное (debuggable)"; fail=1; } || echo "ок: не debuggable"
grep -E "allowBackup" /tmp/manifest.txt | grep -qE "=\(type 0x12\)0xffffffff|=true" && { echo "ОШИБКА: разрешены резервные копии (allowBackup)"; fail=1; } || echo "ок: allowBackup отключён"
grep -E "usesCleartextTraffic" /tmp/manifest.txt | grep -qE "=\(type 0x12\)0xffffffff|=true" && { echo "ОШИБКА: разрешён открытый HTTP"; fail=1; } || echo "ок: открытый HTTP запрещён"
grep -q "targetSdkVersion:'3[4-9]'\|targetSdkVersion:'[4-9][0-9]'" /tmp/badging.txt && echo "ок: targetSdk не ниже 34" || { echo "ОШИБКА: targetSdk ниже 34"; fail=1; }

echo; echo "Запрошенные разрешения:"
ALLOWED="INTERNET REQUEST_INSTALL_PACKAGES REQUEST_DELETE_PACKAGES READ_EXTERNAL_STORAGE WRITE_EXTERNAL_STORAGE MANAGE_EXTERNAL_STORAGE POST_NOTIFICATIONS RECEIVE_BOOT_COMPLETED PACKAGE_USAGE_STATS"
for p in $(grep -oE "uses-permission: name='[^']+'" /tmp/badging.txt | sed "s/.*name='//;s/'//"); do
  short=${p##*.}
  case " $ALLOWED " in *" $short "*) echo "  разрешено: $short";; *) echo "  ОШИБКА, лишнее разрешение: $p"; fail=1;; esac
done

echo; echo "Экспортируемые компоненты (главная Activity и виджет RingWidget):"
python3 - "$APK" <<'PY' || fail=1
import re,subprocess,sys,os
bt=sorted(os.listdir(os.environ.get('ANDROID_HOME','/usr/local/lib/android/sdk')+'/build-tools'))[-1]
out=subprocess.run([os.environ.get('ANDROID_HOME','/usr/local/lib/android/sdk')+'/build-tools/'+bt+'/aapt2','dump','xmltree','--file','AndroidManifest.xml',sys.argv[1]],capture_output=True,text=True).stdout
bad=0
for m in re.finditer(r'E: (activity|service|receiver|provider)[^\n]*\n((?:\s+(?:A:|E: intent-filter)[^\n]*\n)+)',out):
    name=re.search(r'name\([^)]*\)="([^"]+)"',m.group(2))
    exp='exported' in m.group(2) and re.search(r'exported\([^)]*\)=(true|\(type 0x12\)0xffffffff)',m.group(2))
    print('  ',m.group(1),name.group(1) if name else '?', 'ЭКСПОРТИРУЕТСЯ' if exp else 'закрыт')
    if exp and m.group(1)!='activity' and not (name and name.group(1).endswith('RingWidget')): bad=1
sys.exit(bad)
PY

echo; echo "=== 3. Lint (проверки безопасности) ==="
python3 - "$LINT" <<'PY' || fail=1
import sys,xml.etree.ElementTree as ET
SEC={'HardcodedDebugMode','ExportedContentProvider','ExportedReceiver','ExportedService','ExportedActivity','UnsafeProtectedBroadcastReceiver','UnprotectedSMSBroadcastReceiver','TrustAllX509TrustManager','SetJavaScriptEnabled','AllowAllHostnameVerifier','PackagedPrivateKey','SecureRandom','GetInstance','WorldReadableFiles','WorldWriteableFiles','AllowBackup','InsecureBaseConfiguration','CleartextTraffic','UnsafeIntentLaunch','UnsafeDynamicallyLoadedCode','UnsafeNativeCodeLocation','JavascriptInterface','ProtectedPermissions','MissingPermission','SSLCertificateSocketFactoryCreateSocket','BadHostnameVerifier','TrustAllX509TrustManager','ExportedPreferenceActivity','InvalidPackage','PermissionImpliesUnsupportedChromeOsHardware','QueryAllPackagesPermission','ExtraTranslation'}
SEC.discard('ExtraTranslation')
try: root=ET.parse(sys.argv[1]).getroot()
except Exception as e:
    print('Не удалось прочитать отчёт lint:',e); sys.exit(1)
issues=root.findall('issue'); print('Всего замечаний lint:',len(issues))
bad=[i for i in issues if i.get('id') in SEC and i.get('severity') in ('Error','Warning','Fatal')]
for i in issues:
    loc=i.find('location'); print(' ',i.get('severity'),i.get('id'),'-',(i.get('message') or '')[:110],'@',(loc.get('file','').split('/')[-1] if loc is not None else ''))
if bad:
    print('ОШИБКА: замечания безопасности:',', '.join(sorted({i.get('id') for i in bad}))); sys.exit(1)
print('ок: замечаний безопасности нет')
PY

echo; echo "=== 4. Секреты в исходниках ==="
if grep -rInE "(ghp_|github_pat_|AKIA[0-9A-Z]{16}|-----BEGIN (RSA |EC )?PRIVATE KEY-----)" --include=*.kt --include=*.kts --include=*.xml --include=*.yml --include=*.sh . 2>/dev/null | grep -v security_check.sh; then echo "ОШИБКА: найден токен или ключ"; fail=1; else echo "ок: токенов и приватных ключей в тексте нет"; fi
if git ls-files 2>/dev/null | grep -iE '\.(jks|keystore|p12)$'; then echo "ОШИБКА: файл ключа подписи лежит в репозитории"; fail=1; else echo "ок: файлов ключей подписи в репозитории нет"; fi

echo; echo "=== 5. Облако Google Диск (исходники) ==="
CLOUD=$(ls app/src/main/java/ru/drakkkkon/moeochistka/Cloud*.kt)
if grep -nE '"(DELETE|PATCH)"|\.delete\(\)|deleteRecursively' app/src/main/java/ru/drakkkkon/moeochistka/CloudDrive.kt app/src/main/java/ru/drakkkkon/moeochistka/CloudSync.kt app/src/main/java/ru/drakkkkon/moeochistka/CloudRules.kt app/src/main/java/ru/drakkkkon/moeochistka/CloudUi.kt; then echo "ОШИБКА: в коде облака есть удаление или замена"; fail=1; else echo "ок: код загрузки не содержит запросов DELETE/PATCH и удаления файлов"; fi
if grep -nE 'http://' $CLOUD | grep -v '127\.0\.0\.1'; then echo "ОШИБКА: открытый HTTP в коде облака"; fail=1; else echo "ок: открытого HTTP нет (кроме петли 127.0.0.1 для входа Google)"; fi
if grep -nE 'TrustManager|HostnameVerifier|setDefaultSSLSocketFactory|SSLContext' $CLOUD app/src/main/java/ru/drakkkkon/moeochistka/*.kt; then echo "ОШИБКА: ослабление проверки сертификатов"; fail=1; else echo "ок: проверка сертификатов не отключается"; fi
if grep -nE 'Log\.[a-z]\(.*(token|secret|refresh)' -i $CLOUD; then echo "ОШИБКА: секреты в журнале"; fail=1; else echo "ок: секреты не пишутся в журнал"; fi

echo; [ $fail -eq 0 ] && echo "ИТОГ: проверки пройдены" || echo "ИТОГ: есть нарушения"
exit $fail
