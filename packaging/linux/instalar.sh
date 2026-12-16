#!/usr/bin/env bash
# Instala Céfiro en Linux como servicio de systemd.
#  - Arch, CachyOS, Manjaro…: instala también OpenRGB, DKMS y el driver de la placa (nct6687d-dkms-git, del AUR).
#  - Otras distribuciones: instala a mano OpenRGB 1.x y el driver nct6687 (https://github.com/Fred78290/nct6687d).
# Uso: sudo ./instalar.sh
set -euo pipefail

INSTALL_DIR=/opt/cefiro
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
USER_NAME="${SUDO_USER:-}"

info() { printf '\e[1;36m==>\e[0m %s\n' "$*"; }
warn() { printf '\e[1;33m  !\e[0m %s\n' "$*"; }
fail() { printf '\e[1;31m  x\e[0m %s\n' "$*" >&2; exit 1; }
as_user() { if [[ -n "$USER_NAME" && "$USER_NAME" != root ]]; then sudo -u "$USER_NAME" -H "$@"; else "$@"; fi; }

[[ $EUID -eq 0 ]] || fail "Ejecútalo con sudo: sudo $0"
command -v systemctl >/dev/null || fail "Céfiro para Linux necesita systemd."

# 1) Lo compilado: junto a este script (paquete) o en artifacts/ (desde el código; se compila si falta).
if [[ -x "$SCRIPT_DIR/../Cefiro.Service" ]]; then
    PUBLISHED="$(cd "$SCRIPT_DIR/.." && pwd)"
else
    REPO="$(cd "$SCRIPT_DIR/../.." && pwd)"
    PUBLISHED="$REPO/artifacts/linux/cefiro"
    if [[ ! -x "$PUBLISHED/Cefiro.Service" ]]; then
        info "Compilando Céfiro${USER_NAME:+ (como $USER_NAME)}…"
        as_user "$REPO/packaging/linux/publicar.sh"
    fi
fi
[[ -x "$PUBLISHED/Cefiro.Service" ]] || fail "No encuentro Cefiro.Service en $PUBLISHED"

# 2) Dependencias.
if command -v pacman >/dev/null; then
    missing=()
    pacman -Q openrgb &>/dev/null || missing+=(openrgb)
    pacman -Q dkms &>/dev/null || missing+=(dkms)
    if ((${#missing[@]})); then
        info "Instalando ${missing[*]}…"
        pacman -S --needed --noconfirm "${missing[@]}"
    fi
else
    command -v openrgb >/dev/null || warn "Falta OpenRGB 1.x: sin él no hay luces. Instálalo con el gestor de paquetes de tu distribución."
fi

board_vendor="$(cat /sys/class/dmi/id/board_vendor 2>/dev/null || true)"
if ! modinfo nct6687 &>/dev/null && [[ "$board_vendor" == *Micro-Star* ]]; then
    helper=""
    for h in paru yay; do command -v "$h" >/dev/null && { helper="$h"; break; }; done
    if [[ -n "$helper" && -n "$USER_NAME" && "$USER_NAME" != root ]]; then
        info "Instalando el driver de la placa (nct6687d-dkms-git) con $helper…"
        as_user "$helper" -S --needed nct6687d-dkms-git \
            || warn "No se pudo instalar el driver: se verán las luces y la CPU/GPU, pero no los ventiladores de la placa."
    else
        warn "Falta el driver nct6687 (AUR: nct6687d-dkms-git). Sin él no se ven ni se controlan los ventiladores de la placa."
    fi
fi

# 3) Archivos del programa (el servicio se para antes: sus ventiladores vuelven a la BIOS).
info "Copiando el programa a $INSTALL_DIR…"
systemctl stop cefiro.service 2>/dev/null || true
rm -rf "$INSTALL_DIR.new"
mkdir -p "$INSTALL_DIR.new"
cp -a "$PUBLISHED/." "$INSTALL_DIR.new/"
rm -rf "$INSTALL_DIR.new/linux"
rm -rf "$INSTALL_DIR"
mv "$INSTALL_DIR.new" "$INSTALL_DIR"
chown -R root:root "$INSTALL_DIR"
chmod -R go-w "$INSTALL_DIR"
ln -sf "$INSTALL_DIR/cefiro-cli" /usr/local/bin/cefiro-cli
[[ -x "$INSTALL_DIR/Cefiro" ]] && ln -sf "$INSTALL_DIR/Cefiro" /usr/local/bin/cefiro

# 4) systemd y drivers para siempre.
info "Configurando systemd y los drivers…"
install -Dm644 "$SCRIPT_DIR/cefiro.service" /etc/systemd/system/cefiro.service
install -Dm644 "$SCRIPT_DIR/modules-load-cefiro.conf" /etc/modules-load.d/cefiro.conf
install -Dm644 "$SCRIPT_DIR/modprobe-cefiro.conf" /etc/modprobe.d/cefiro.conf
# Grupo opcional: sus miembros pueden usar Céfiro también sin sesión local (p. ej. por SSH).
getent group cefiro >/dev/null || groupadd --system cefiro

# 5) Interfaz: menú de aplicaciones y bandeja al iniciar sesión.
if [[ -x "$INSTALL_DIR/Cefiro" && -f "$SCRIPT_DIR/cefiro.desktop" ]]; then
    install -Dm644 "$SCRIPT_DIR/cefiro.desktop" /usr/share/applications/cefiro.desktop
    install -Dm644 "$SCRIPT_DIR/cefiro-bandeja.desktop" /etc/xdg/autostart/cefiro-bandeja.desktop
    [[ -f "$SCRIPT_DIR/cefiro.png" ]] && install -Dm644 "$SCRIPT_DIR/cefiro.png" /usr/share/icons/hicolor/256x256/apps/cefiro.png
    command -v update-desktop-database >/dev/null && update-desktop-database -q /usr/share/applications || true
    command -v gtk-update-icon-cache >/dev/null && gtk-update-icon-cache -q -t /usr/share/icons/hicolor || true
fi

# 6) Drivers ahora mismo (sin reiniciar).
if lsmod | grep -q '^nct6683 '; then
    modprobe -r nct6683 || warn "No se pudo descargar nct6683 (dejará de cargarse al reiniciar)."
fi
modprobe nct6687 2>/dev/null || warn "No se pudo cargar el driver nct6687."
modprobe i2c-dev 2>/dev/null || true

# 7) Servicios.
info "Arrancando OpenRGB y Céfiro…"
systemctl daemon-reload
systemctl enable --now openrgb.service || warn "No se pudo arrancar OpenRGB (mira «journalctl -u openrgb»)."
systemctl enable cefiro.service
systemctl restart cefiro.service
sleep 4
systemctl --no-pager --lines=0 status cefiro.service || true
echo
as_user "$INSTALL_DIR/cefiro-cli" status || true
echo
info "Céfiro instalado. Consola: cefiro-cli · Registros: journalctl -u cefiro (o /var/log/cefiro)"
