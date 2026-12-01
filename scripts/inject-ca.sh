#!/system/bin/sh
# Inject the mitmproxy CA as a *system* CA on an Android 14 rootable emulator.
# Android 14 reads system CAs from the conscrypt APEX (/apex/com.android.conscrypt/cacerts),
# which can't be remounted rw. So: build a tmpfs copy of the store + our CA, and bind-mount it
# over the APEX dir in init's namespace, in zygote(s) and in all running app processes.
# Not persistent: rerun after every emulator boot (scripts/mitm-setup.ps1 does this).
# Usage (as root on device): sh /data/local/tmp/inject-ca.sh /data/local/tmp/c8750f0d.0
set -e
CERT="$1"
[ -f "$CERT" ] || { echo "cert not found: $CERT"; exit 1; }
APEX=/apex/com.android.conscrypt/cacerts
TMP=/data/local/tmp/ca-copy

if [ -f "$APEX/$(basename "$CERT")" ]; then echo "CA already injected"; exit 0; fi

rm -rf "$TMP"; mkdir -p -m 700 "$TMP"
cp "$APEX"/* "$TMP"/
cp "$CERT" "$TMP"/

mount -t tmpfs tmpfs /system/etc/security/cacerts
cp "$TMP"/* /system/etc/security/cacerts/
chown root:root /system/etc/security/cacerts/*
chmod 644 /system/etc/security/cacerts/*
chcon u:object_r:system_file:s0 /system/etc/security/cacerts/*
rm -rf "$TMP"

mount --bind /system/etc/security/cacerts "$APEX"

for Z in $(pidof zygote zygote64); do
    nsenter --mount=/proc/$Z/ns/mnt -- mount --bind /system/etc/security/cacerts "$APEX"
    for P in $(ps -o PID -P $Z | grep -v PID); do
        nsenter --mount=/proc/$P/ns/mnt -- mount --bind /system/etc/security/cacerts "$APEX" 2>/dev/null || true
    done
done
echo "CA injected"
