#!/bin/sh
set -e
mkdir -p /var/lib/aiursoft-lighthappier
chown www-data:www-data /var/lib/aiursoft-lighthappier

# Bootstrap config if missing (matching Docker entrypoint pattern)
if [ ! -f /etc/aiursoft-lighthappier/appsettings.json ]; then
    cp /usr/share/aiursoft-lighthappier/appsettings.json /etc/aiursoft-lighthappier/appsettings.json
fi
# Replace /usr/share copy with symlink to /etc
rm -f /usr/share/aiursoft-lighthappier/appsettings.json
ln -sf /etc/aiursoft-lighthappier/appsettings.json /usr/share/aiursoft-lighthappier/appsettings.json
