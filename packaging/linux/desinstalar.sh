#!/usr/bin/env bash
# Desinstala Céfiro de Linux. Al parar el servicio, los ventiladores vuelven a la BIOS.
# Uso: sudo ./desinstalar.sh [--borrar-configuracion]
set -euo pipefail

[[ $EUID -eq 0 ]] || { echo "Ejecútalo con sudo: sudo $0" >&2; exit 1; }

systemctl disable --now cefiro.service 2>/dev/null || true
rm -f /etc/systemd/system/cefiro.service \
      /etc/modules-load.d/cefiro.conf /etc/modprobe.d/cefiro.conf \
      /usr/local/bin/cefiro-cli /usr/local/bin/cefiro \
      /usr/share/applications/cefiro.desktop /etc/xdg/autostart/cefiro-bandeja.desktop \
      /usr/share/icons/hicolor/256x256/apps/cefiro.png
rm -rf /opt/cefiro
systemctl daemon-reload

if [[ "${1:-}" == "--borrar-configuracion" ]]; then
    rm -rf /var/lib/cefiro /var/log/cefiro
    echo "Configuración y registros borrados."
else
    echo "Tu configuración se queda en /var/lib/cefiro por si vuelves a instalarlo."
fi

echo "Céfiro desinstalado. OpenRGB y el driver nct6687 siguen instalados (quítalos con pacman si no los quieres)."
echo "Lo guardado en la memoria de la placa y la RAM se queda: las luces seguirán como estén."
