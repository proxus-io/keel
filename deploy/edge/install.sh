#!/usr/bin/env bash
# Installs a published Keel host (Native AOT, linux-x64 / linux-arm64) as a systemd service:
#
#   sudo deploy/edge/install.sh <publish-dir> [<executable-name>]
#
# <publish-dir> holds the binary, appsettings.json and db/ (the migration history). Get one from the container image:
#   id=$(docker create --platform linux/arm64 <image>) && docker cp "$id":/app ./keel-app && docker rm "$id"
# or publish on a Linux machine of the target architecture (dotnet publish samples/Sample.Host -c Release -r linux-arm64 -o out,
# then cp -r samples/Sample.Host/db out/). The binary needs glibc >= 2.38 (Ubuntu 24.04, Debian 13) and tzdata, ca-certificates.
# Upgrades: run the script again with the new folder (binary replaced, /etc/keel/keel.env kept), then `keel migrate apply`.
set -euo pipefail
SRC=${1:?usage: install.sh <publish-dir> [<executable-name>]}
APP=${2:-}
if [[ -z $APP ]]; then
  for f in "$SRC"/*; do
    if [[ -f $f && -x $f && $f != *.so && $f != *.sh ]]; then APP=$(basename "$f"); break; fi
  done
fi
[[ -n $APP && -x $SRC/$APP ]] || { echo "no executable found in $SRC" >&2; exit 1; }
HERE=$(cd "$(dirname "$0")" && pwd)

id keel >/dev/null 2>&1 || useradd --system --home-dir /var/lib/keel --shell /usr/sbin/nologin keel
install -d -m 0755 /opt/keel
install -d -m 0750 -o root -g keel /etc/keel
install -d -m 0750 -o keel -g keel /var/lib/keel /var/lib/keel/files
# Replace the application folder atomically enough for a stopped service; settings live in /etc/keel, data in /var/lib/keel.
HAS_SYSTEMD=0; [[ -d /run/systemd/system ]] && HAS_SYSTEMD=1
[[ $HAS_SYSTEMD -eq 0 ]] || systemctl stop keel 2>/dev/null || true
rm -rf /opt/keel.new && cp -r "$SRC" /opt/keel.new
rm -f /opt/keel.new/appsettings.Development.json /opt/keel.new/*.dbg
chown -R root:root /opt/keel.new && chmod -R go-w /opt/keel.new
rm -rf /opt/keel.old && mv /opt/keel /opt/keel.old && mv /opt/keel.new /opt/keel
[[ -f /etc/keel/keel.env ]] || { sed "s/^KEEL_APP=.*/KEEL_APP=$APP/" "$HERE/keel.env.example" > /etc/keel/keel.env; chown root:keel /etc/keel/keel.env; chmod 0640 /etc/keel/keel.env; echo "Edit /etc/keel/keel.env, then: systemctl start keel"; }
install -m 0644 "$HERE/keel.service" /etc/systemd/system/keel.service
# A `keel` command for operators: runs the binary with the service's settings and user.
cat > /usr/local/bin/keel <<'SH'
#!/bin/sh
# Line by line, not sourced: connection strings contain ';'.
while IFS= read -r line; do case $line in ''|'#'*) ;; *) export "$line" ;; esac; done < /etc/keel/keel.env
cd /opt/keel && exec runuser -u keel -- /opt/keel/"$KEEL_APP" keel "$@"
SH
chmod 0755 /usr/local/bin/keel
if [[ $HAS_SYSTEMD -eq 1 ]]; then systemctl daemon-reload && systemctl enable keel >/dev/null; else echo "systemd is not running: unit installed, not enabled"; fi
echo "Installed $APP $(/opt/keel/"$APP" keel version 2>/dev/null || true). Next: keel migrate apply && systemctl restart keel"
