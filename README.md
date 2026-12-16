<p align="center">
  <img src="docs/banner.png" alt="Céfiro: ventiladores e iluminación RGB para Windows y Linux" />
</p>

<p align="center">
  <a href="https://github.com/jonasGarra/Cefiro/releases/latest"><img src="https://img.shields.io/github/v/release/jonasGarra/Cefiro?label=versi%C3%B3n&color=00b8cc" alt="Versión" /></a>
  <a href="https://github.com/jonasGarra/Cefiro/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/jonasGarra/Cefiro/ci.yml?branch=main&label=pruebas" alt="Pruebas" /></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows" alt="Windows 10 y 11" />
  <img src="https://img.shields.io/badge/Linux-systemd-FCC624?logo=linux&logoColor=black" alt="Linux con systemd" />
  <img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet" alt=".NET 10" />
  <a href="LICENSE"><img src="https://img.shields.io/github/license/jonasGarra/Cefiro?label=licencia&color=7c4dff" alt="Licencia" /></a>
</p>

<p align="center"><b>Ventiladores e iluminación RGB para tu PC, con seguridad para tu líquida.</b><br/>
Windows 11 y Linux · .NET 10 · LibreHardwareMonitor + PawnIO / hwmon + nct6687 · OpenRGB 1.x</p>

<p align="center">
  <a href="https://github.com/jonasGarra/Cefiro/releases/latest"><b>⬇️ Descargar el instalador</b></a> ·
  <a href="#instalación">Instalación</a> ·
  <a href="#linux">Linux</a> ·
  <a href="#luces-permanentes-guardar-en-la-placa">Luces permanentes</a> ·
  <a href="#seguridad-del-hardware">Seguridad</a> ·
  <a href="#compilar-desde-el-código">Compilar</a>
</p>

---

Céfiro controla los ventiladores (placa y gráfica) y las luces RGB (placa, ventiladores ARGB, líquida y RAM)
desde una sola aplicación, en **Windows y en Linux**. Un **servicio** (de Windows o de systemd) hace el trabajo con el
hardware aunque cierres la ventana, y la **interfaz** solo muestra y cambia ajustes: no necesita permisos de administrador.
Con **Guardar en la placa**, las luces se guardan en la memoria de la placa y de la RAM y se ven igual en la BIOS, al
arrancar y en cualquier sistema, aunque Céfiro no esté abierto.

## Qué hace

| | |
|---|---|
| **Panel** | Temperatura, uso, frecuencia y consumo de CPU y GPU, RAM, VRM y chipset, RPM de cada ventilador y de la bomba. Medidores animados, historial de 60 s / 10 min / 1 h y un esquema de la caja con los ventiladores girando a su velocidad real y los LEDs con su color actual. |
| **Ventiladores** | Modos rápidos (Silencioso, Equilibrado, Rendimiento, Máximo, todo en BIOS). Por cada salida: nombre, modo BIOS / fijo / curva, editor de curva con puntos arrastrables y la temperatura en directo, temperatura de referencia (CPU, GPU, VRM, caja, la más alta o la media), histéresis, suavizado de subida y bajada, mínimo, empujón de arranque, parada a 0 RPM (solo caja), grupos y calibración automática. |
| **Iluminación** | Vista previa en directo de cada zona y LED. Estático, respiración, arcoíris, ola, ciclo de color, cometa, temperatura, música (sonido del PC) y los modos propios de cada dispositivo. Por dispositivo, zona o LED; rueda de color, HEX y favoritos; brillo y velocidad generales; sincronizar todo con un clic; modo noche (apagar o atenuar por horario). |
| **Guardar en la placa** | Cada cambio de luces se escribe en la memoria del controlador RGB de la placa (Mystic Light) y de la RAM: se ven igual en la BIOS, al arrancar, en Windows y en Linux sin Céfiro. Mientras tanto se usan los efectos propios de cada dispositivo (no gastan CPU). Ver [Luces permanentes](#luces-permanentes-guardar-en-la-placa). |
| **Perfiles** | Ventiladores y luces guardados juntos. Se activan desde la app, desde el icono de la bandeja, con un atajo de teclado global o al abrir un programa (y al cerrarlo vuelve lo que tenías). Importar y exportar en JSON. |
| **Avisos** | Notificaciones de Windows si la CPU o la GPU se calientan demasiado, si un ventilador o la bomba se paran, si se pierde un sensor o si salta el modo de emergencia. |
| **Ajustes** | Color de acento (o que siga a las luces del PC), °C / °F, inicio con Windows, bandeja, cómo está montado el PC, programas que interfieren, estado del servicio y registros. |

### Capturas · Windows

| Panel (datos reales) | Ventiladores |
|---|---|
| ![Panel con datos reales](docs/capturas/panel.png) | ![Ventiladores en modo Equilibrado](docs/capturas/ventiladores.png) |
| **Editor de curva** | **Iluminación por zona** |
| ![Editor de curva con el mínimo de seguridad de la bomba](docs/capturas/curva.png) | ![Iluminación con efectos distintos por zona y dispositivo](docs/capturas/iluminacion.png) |

### Capturas · Linux

La misma aplicación en Linux (CachyOS, KDE Plasma), con datos reales del PC de referencia.

| Panel | Iluminación con «Guardar en la placa» |
|---|---|
| ![Panel en Linux con datos reales](docs/capturas/linux/panel.png) | ![Iluminación en Linux: lo guardado en la memoria de la placa y la RAM](docs/capturas/linux/iluminacion.png) |
| **Ajustes: estado y consumo del servicio** | |
| ![Ajustes en Linux: servicio como root, driver nct6687 y consumo](docs/capturas/linux/ajustes.png) | |

## Seguridad del hardware

Estas reglas están en el servicio y **ningún ajuste, perfil importado o error de la interfaz puede saltárselas**:

- **Bomba**: nunca por debajo del **60 %** y nunca parada. Si una salida gira como una bomba (más de 2300 RPM con poca señal), se protege como bomba aunque se diga otra cosa.
- **Radiador**: nunca por debajo del **30 %**. **Gráfica**: nunca por debajo del mínimo de la tarjeta (30 % en una RTX 5070).
- **Modo de emergencia**: si la CPU llega a **90 °C** o la GPU a **85 °C** (configurable), todos los ventiladores al 100 % hasta que bajen 8 °C durante 15 s.
- **Sensores**: si deja de leerse la temperatura de la CPU durante 3 s (configurable), **todos** los ventiladores vuelven a la BIOS;
  si falla solo la temperatura que sigue un ventilador, ese ventilador vuelve a la BIOS.
- **Si Céfiro se cierra, se detiene o falla, los ventiladores vuelven a la BIOS.** Windows reinicia el servicio solo si falla (a los 5 s, 15 s y 60 s).
- Todo valor se valida antes de enviarlo al hardware (rangos, roles, mínimos, curvas monótonas).

Por eso la **curva de la BIOS tiene que ser segura por sí sola** (ver «Ajustes de la BIOS»).

En Linux hay dos redes de seguridad más para el caso en que el servicio muera de golpe (en Windows el chip se queda
con el último valor hasta que el servicio vuelve a arrancar):
- el **watchdog del driver nct6687**: Céfiro lo renueva cada segundo mientras manda en algún conector; si deja de
  hacerlo, el propio driver devuelve todo a la BIOS en 15 s;
- systemd ejecuta `Cefiro.Service --release-fans` cada vez que el servicio se para, **también si lo matan**, y devuelve
  a la BIOS los conectores y los ventiladores de la gráfica que se hayan quedado en manual.

## Luces permanentes: guardar en la placa

La pantalla de la BIOS de MSI no guarda colores (solo tiene «LEDs encendidos/apagados»). Los colores y efectos los
guarda el **controlador RGB de la placa** (Mystic Light, el mismo que usa MSI Center) en su memoria flash, y la placa
los vuelve a cargar en cada arranque. Lo mismo hace la **RAM Corsair** con sus modos de hardware. Céfiro escribe ahí,
a través de OpenRGB, así que da igual el sistema: **las luces se ven igual en la BIOS, al arrancar, en Windows y en
Linux aunque Céfiro no esté abierto**.

- Actívalo en *Iluminación › Guardar en la placa* (o `cefiro-cli placa on`). Desde entonces, **cada cambio tuyo** se
  guarda 2 s después de que dejes de tocar (así no se gasta la memoria flash con cada clic). *Guardar ahora*
  (`cefiro-cli guardar`) lo escribe al momento, aunque el interruptor esté apagado.
- Con la opción activada, Céfiro usa los **efectos propios de cada dispositivo** en lugar de animarlos él: lo que ves
  es exactamente lo que queda guardado, y las luces no gastan CPU.
- **Al arrancar, Céfiro no pisa lo guardado**: si cambiaste las luces desde el otro sistema, se respeta (manda el último
  cambio, hecho desde donde sea).
- Los **perfiles automáticos** (al abrir un juego) se ven, pero no se guardan; al cerrar el programa vuelve lo guardado.
- Lo que el hardware no sabe hacer solo se aproxima: **Música** y **Temperatura** dejan guardado su primer color, y un
  color distinto para un LED suelto queda como color de su zona. La interfaz lo avisa.

| Efecto de Céfiro | Placa MSI (Mystic Light) | RAM Corsair |
|---|---|---|
| Estático / Apagado | «Static» (un color por zona) | «Custom» (un color por LED) |
| Respiración | «Breathing» | «Color Pulse» |
| Arcoíris | «Rainbow wave» | «Rainbow Wave» |
| Ola · Ciclo de color · Cometa | «Color wave» · «Color shift» · «Meteor» | «Color Wave» · «Color Shift» · «Rain» |
| Modo del dispositivo | el mismo modo | el mismo modo, o el más parecido |
| Música · Temperatura | su primer color, fijo | su primer color, fijo |

La placa guarda con una orden explícita (la misma que usa MSI Center); la RAM Corsair guarda sola cada cambio de modo.
Las cadenas ARGB van en paralelo, así que no hay colores distintos por ventilador dentro de una misma cadena.

## Compatibilidad (PC de referencia)

Céfiro funciona con lo que soportan LibreHardwareMonitor y OpenRGB. Este es el PC en el que se ha desarrollado y probado (detalles y pruebas en [`docs/COMPATIBILIDAD.md`](docs/COMPATIBILIDAD.md)):

| Componente | Leer | Ventiladores | RGB |
|---|---|---|---|
| Ryzen 7 7700X | ✅ temperatura, uso, frecuencia, consumo | — | — |
| RTX 5070 | ✅ temperatura, hot spot, uso, consumo, RPM | ✅ (mínimo 30 %; 0 RPM solo en modo automático) | ❌ OpenRGB no ve su iluminación |
| MSI X670E Gaming Plus WiFi (NCT6687D) | ✅ CPU, sistema, VRM, chipset, voltajes | ✅ los 8 conectores | ✅ JRGB1/2 y JRAINBOW1/2 |
| Nautilus 360 RS (bomba en CPU_FAN1, radiador en PUMP_FAN1) | ✅ RPM | ✅ con los mínimos de arriba | ✅ por JRAINBOW2 |
| RS120 ARGB de la caja (todos en SYS_FAN4) | ✅ RPM | ✅ todos a la vez (comparten conector) | ✅ por JRAINBOW1 (8 LEDs, en paralelo) |
| Vengeance RGB DDR5 ×2 | ✅ temperatura | — | ✅ 10 LEDs por módulo |

Limitaciones por cómo está cableado: los ventiladores que comparten conector o cadena ARGB no se pueden
controlar por separado (todos giran igual y repiten los mismos 8 LEDs).

## Requisitos

1. **Windows 11 x64** (o Windows 10 22H2).
2. **PawnIO** (driver firmado que usa LibreHardwareMonitor para hablar con la placa): <https://pawnio.eu>. Sin él no hay lecturas ni control de los ventiladores de la placa.
3. **OpenRGB 1.x** con el **servidor SDK** activo en el puerto **6742** y arrancando con Windows: <https://openrgb.org>.
   Puede ir como servicio de Windows o como programa: en OpenRGB, pestaña *Settings*, marca
   *Start at login*, *Start minimized* y *Start server*. Céfiro se reconecta solo si OpenRGB se reinicia.
4. **Nada más mandando sobre las luces o los ventiladores**: cierra o desinstala iCUE, el módulo **Mystic Light de MSI Center**,
   Armoury Crate, SignalRGB o L-Connect, y apaga la **iluminación dinámica de Windows**
   (*Configuración › Personalización › Iluminación dinámica*). Céfiro te avisa si detecta alguno.

No hace falta instalar .NET: el instalador lleva todo lo necesario.

## Ajustes de la BIOS (MSI Click BIOS 5)

En *Hardware Monitor* (pulsa **F7** para el modo avanzado):

- **Modo de los conectores**: pon **PWM** en CPU_FAN1, PUMP_FAN1 y SYS_FAN4 (los RS120 y la bomba son de 4 pines).
  «Auto» también sirve si la BIOS detecta bien el tipo.
- **Curvas de la BIOS seguras**, porque son las que mandan cuando Céfiro está en modo BIOS o no está en marcha:
  - **CPU_FAN1 (donde va la bomba en el PC de referencia)**: que nunca baje del **60 %**; lo más seguro es dejarla al **100 %** fijo (desactiva *Smart Fan Mode* en ese conector).
    Lo ideal sería conectar la bomba a **PUMP_FAN1** (va al 100 % por defecto) y los ventiladores del radiador a CPU_FAN1;
    Céfiro detecta el cambio solo.
  - **PUMP_FAN1 (el radiador)** y **SYS_FAN4 (la caja)**: una curva normal por temperatura de la CPU.
- **CPU Fan Fail Warning Control**: **Enabled** (avisa al arrancar si la bomba no gira).

## Instalación

1. Descarga **`Cefiro-Setup-1.0.1.exe`** de [Releases](https://github.com/jonasGarra/Cefiro/releases/latest) y ejecútalo. Como no está firmado, Windows SmartScreen puede avisar:
   *Más información › Ejecutar de todas formas*.
2. La primera página comprueba PawnIO, OpenRGB y los programas que pueden interferir.
3. Se instala en `C:\Program Files\Cefiro`:
   - el **servicio «Céfiro»** (inicio automático, cuenta de sistema, se reinicia solo si falla);
   - la **aplicación** (menú Inicio) y, si lo eliges, su **inicio en la bandeja al iniciar sesión** (sin UAC);
   - `cefiro-cli.exe` para diagnóstico.
4. Al terminar se abre Céfiro. Los ventiladores empiezan en **modo BIOS**: no cambia nada hasta que elijas un modo.

Instalación desatendida: `Cefiro-Setup-1.0.1.exe /SILENT` (sin abrir la app al terminar).

**Desinstalar**: *Configuración › Aplicaciones › Céfiro*. El servicio se detiene (los ventiladores vuelven a la BIOS)
y se borra; tu configuración se queda en `%ProgramData%\Cefiro` por si vuelves a instalarlo.

## Primeros pasos

1. **Panel**: comprueba que las temperaturas y las RPM coinciden con lo que esperas.
2. **Ventiladores**: pulsa **Equilibrado**. Si quieres afinar, abre los ajustes de un ventilador (icono de la derecha) y arrastra los puntos de la curva.
   Para la caja puedes pasar la **calibración automática** y luego *Aplicar mínimos calibrados*.
3. **Iluminación**: elige un efecto y un color. Para dar a la RAM o a la líquida algo distinto, desactiva *Sincronizar todo* y pulsa el dispositivo, la zona o un LED concreto.
4. **Perfiles**: con todo a tu gusto, *Nuevo perfil con lo actual*. Ponle un atajo (p. ej. Ctrl+Alt+1) o asócialo a un juego (`juego.exe`).

El efecto **Música** y los **atajos de teclado** necesitan que la app esté abierta (vale con que esté en la bandeja):
el servicio corre en otra sesión de Windows y no puede oír el sonido ni el teclado del usuario.

## Archivos

| Qué | Dónde |
|---|---|
| Configuración del hardware (ventiladores, luces, perfiles, calibración) | `%ProgramData%\Cefiro\config\` |
| Registros del servicio | `%ProgramData%\Cefiro\logs\servicio-AAAAMMDD.log` |
| Preferencias y registros de la interfaz | `%APPDATA%\Cefiro\` |

## Herramienta de consola

`cefiro-cli.exe` (en la carpeta de instalación) habla con el servicio: `status`, `catalog`, `monitor`, `history`,
`fans`, `watch-fans`, `fan`, `preset`, `calibrate`, `safety`, `lights`, `light`, `zone`, `identify`, `pattern`,
`music`, `audio-selftest` y `all-bios` (devuelve todos los ventiladores a la BIOS al momento).

## Rendimiento medido

**Windows** (Ryzen 7 7700X, 16 hilos):

| | CPU (del total) | Memoria |
|---|---|---|
| Servicio, en reposo | 0,12–0,17 % | ~118 MB |
| Servicio con arcoíris a 30 fps | 0,18 % | |
| App en la bandeja | 0,04 % | ~146 MB |
| App con la ventana abierta en el Panel (animado) | ~0,9 % | ~188 MB |
| OpenRGB con un efecto fijo | ~0 % | ~31 MB |

**Linux** (el mismo PC, CachyOS con el núcleo 7.3, medido el 30-11-2026):

| | CPU (del total) | Memoria |
|---|---|---|
| Servicio de systemd (root): 80 sensores cada segundo, 10 salidas de ventilador y las luces | **0,065 %** (1 % de un núcleo; 2–4 ms por lectura) | ~110 MB (RSS), **~48 MB privada** |
| OpenRGB (servicio) con las luces guardadas en la placa | **0,022 %** | ~28 MB (6 MB privada) |
| Interfaz dibujando páginas | solo mientras cambia algo | ~114 MB privada, ~160 MB RSS |
| Con «Guardar en la placa» | las luces no gastan CPU: las anima el hardware | |

La unidad de systemd del servicio ya lleva dos ajustes medidos que bajan la memoria de ~113 a ~94 MB: presupuesto de la
generación 0 del GC de 4 MB (`DOTNET_GCgen0size`) y sin las tablas de idiomas de ICU (`DOTNET_SYSTEM_GLOBALIZATION_INVARIANT`).
Los valores en directo están en *Ajustes › Servicio y hardware* y en `cefiro-cli status`.

## Linux

Probado en **CachyOS** (Arch) con KDE Plasma y el mismo PC de referencia. Funciona en cualquier distribución con
systemd, OpenRGB 1.x y, para los ventiladores de la placa MSI, el driver **nct6687**.

| Componente en Linux | Leer | Controlar | Cómo |
|---|---|---|---|
| CPU (temperatura, uso, frecuencia, consumo) | ✅ | — | `k10temp`, `/proc/stat`, `cpufreq`, RAPL (el consumo, solo como root) |
| Gráfica NVIDIA (temperatura, uso, consumo, relojes, VRAM, RPM) | ✅ | ✅ ventiladores | NVML (`libnvidia-ml`, viene con el driver de NVIDIA) |
| RAM (uso y temperatura de cada módulo) | ✅ | — | `/proc/meminfo` y `spd5118` (DDR5) o `jc42` (DDR4) |
| Placa MSI (temperaturas, voltajes, RPM, los 8 conectores) | ✅ | ✅ | driver **nct6687** (AUR: `nct6687d-dkms-git`) |
| Luces (placa, ventiladores, líquida, RAM) | — | ✅ | OpenRGB 1.x como servicio de systemd (solo en `127.0.0.1`) |

El driver `nct6683` que trae el núcleo también reconoce el chip, pero en placas MSI **solo lee**: el instalador lo bloquea
y carga `nct6687`.

### Instalación

```bash
git clone https://github.com/jonasGarra/Cefiro.git && cd Cefiro
sudo pacman -S --needed dotnet-sdk openrgb dkms
paru -S --needed nct6687d-dkms-git
packaging/linux/publicar.sh
sudo artifacts/linux/cefiro/linux/instalar.sh
```

`instalar.sh` deja:
- el programa en `/opt/cefiro` (autocontenido: no hace falta .NET para usarlo) y `cefiro-cli` en `/usr/local/bin`;
- la unidad **`cefiro.service`** (arranca con el sistema, se reinicia sola si falla, endurecida con las opciones de
  systemd que admite: sin acceso a `/home`, sistema en solo lectura salvo `/sys`, `/var/lib/cefiro` y `/var/log/cefiro`);
- `openrgb.service` (el del paquete de OpenRGB) activado;
- `nct6687` e `i2c-dev` cargados al arrancar y `nct6683` bloqueado;
- la interfaz en el menú de aplicaciones y en la bandeja al iniciar sesión.

En otras distribuciones instala a mano OpenRGB 1.x y el driver de <https://github.com/Fred78290/nct6687d>; el resto del
instalador sirve igual. Para desinstalar, desde la carpeta del código: `sudo packaging/linux/desinstalar.sh` (los
ventiladores vuelven a la BIOS, lo guardado en la placa se queda y tu configuración sigue en `/var/lib/cefiro`).

### Cómo funciona en Linux

- La interfaz y `cefiro-cli` hablan con el servicio por el socket **`/run/cefiro/cefiro.sock`**. El núcleo de Linux dice
  quién se conecta y solo se acepta a **root**, al grupo **`cefiro`** o a quien tenga una **sesión local** abierta en el PC
  (como los «usuarios interactivos» de Windows); una sesión remota por SSH, solo si está en el grupo `cefiro`.
- El **efecto Música** lo escucha la interfaz (el monitor de la salida de PipeWire/PulseAudio), igual que en Windows.
- Los **perfiles automáticos** reconocen los programas de Linux y los `.exe` de los juegos de Steam/Proton, así que un
  perfil sirve en los dos sistemas.
- Avisos del escritorio con `notify-send`; icono en la bandeja (KDE, GNOME con AppIndicator…).

| Qué | Dónde (Linux) |
|---|---|
| Configuración del hardware | `/var/lib/cefiro/config/` |
| Lo guardado en la placa (para no reescribirlo) | `/var/lib/cefiro/config/iluminacion-placa.json` |
| Registros del servicio | `journalctl -u cefiro` y `/var/log/cefiro/` |
| Preferencias de la interfaz | `~/.config/cefiro/interfaz.json` |

## Compilar desde el código

Requisitos: **SDK de .NET 10** (cualquier 10.0.x) en Windows o en Linux. Para el instalador de Windows, **Inno Setup 6**.
Toda la solución compila también en Linux (la interfaz WPF incluida, aunque solo se ejecuta en Windows).

```powershell
dotnet build Cefiro.slnx
dotnet test --solution Cefiro.slnx
```

- **Modo demo** (hardware simulado, no toca nada): `src\Cefiro.App\bin\Debug\net10.0-windows10.0.19041.0\Cefiro.exe --demo`
- **Capturas del diseño**: `Cefiro.exe --demo --capture <carpeta>` guarda una imagen de cada página y sale.
- **Servicio en consola** (para el hardware real, como administrador): `Cefiro.Service.exe --console`; en demo: `--demo --console`.
- **Publicar e instalador**: `powershell -ExecutionPolicy Bypass -File build\publicar.ps1`
  (deja la app autocontenida en `artifacts\publish\Cefiro` y el instalador en `artifacts\instalador`).
- **Linux**: `packaging/linux/publicar.sh` (deja todo en `artifacts/linux/cefiro`). Interfaz en demo:
  `dotnet run --project src/Cefiro.Desktop -- --demo`; capturas sin pantalla: `Cefiro --demo --capture <carpeta>`;
  servicio en consola sin root (solo lee): `Cefiro.Service --console`.

### Proyectos

| Proyecto | Qué es |
|---|---|
| `Cefiro.Core` | Núcleo: bucle de hardware, curvas, histéresis, seguridad, emergencia, calibración, efectos, perfiles. Sin dependencias de hardware. |
| `Cefiro.Hardware` | LibreHardwareMonitor (sensores y ventiladores en Windows) y el puente con OpenRGB. |
| `Cefiro.Hardware.Linux` | Linux: hwmon (nct6687, k10temp, spd5118…), `/proc`, RAPL y NVML; watchdog del nct6687 y rescate de ventiladores. |
| `Cefiro.OpenRgb` | Cliente propio del protocolo del SDK de OpenRGB (versión 6). |
| `Cefiro.Ipc` | Contratos y transporte entre la interfaz y el servicio: named pipe `\\.\pipe\cefiro` en Windows, socket Unix `/run/cefiro/cefiro.sock` en Linux. |
| `Cefiro.Service` | El servicio: servicio de Windows o unidad de systemd (registros con Serilog). |
| `Cefiro.App` | Interfaz de Windows: WPF (WPF-UI, LiveCharts2, H.NotifyIcon, CommunityToolkit.Mvvm). |
| `Cefiro.Desktop` | Interfaz de Linux: Avalonia 11 (bandeja, avisos del escritorio y capturas sin pantalla). |
| `Cefiro.Audio` | Captura del sonido del PC (WASAPI loopback en Windows, PipeWire/PulseAudio en Linux) y espectro para el efecto Música. |
| `Cefiro.Demo` | Hardware simulado con la forma del PC de referencia. |
| `tools/` | `cefiro-cli`, `Cefiro.HwProbe` (diagnóstico del hardware) y `Cefiro.IconGen` (genera el icono). |
| `packaging/linux/` | Compilar e instalar en Linux: `publicar.sh`, `instalar.sh`, `desinstalar.sh`, unidad de systemd y configuración de módulos. |
| `tests/` | Pruebas: curvas, histéresis, emergencia, IPC, OpenRGB, iluminación, guardado en la placa, backend de Linux, audio y perfiles. |

## Problemas frecuentes

- **«Conectando con el servicio…» todo el rato**: comprueba en `services.msc` que «Céfiro» está *En ejecución*; si no arranca, mira su registro.
- **No salen los ventiladores de la placa**: falta PawnIO o el servicio no tiene permisos (Ajustes › Servicio y hardware lo indica).
- **«OpenRGB no responde»**: OpenRGB no está abierto o no tiene el servidor SDK activo en el puerto 6742.
- **Las luces cambian solas**: hay otro programa mandando (Ajustes › Programas que pueden interferir).
- **Linux: «Sin servicio» en la interfaz**: `systemctl status cefiro` y `journalctl -u cefiro -e`. Si dice que no tienes
  permiso, añade tu usuario al grupo `cefiro` (`sudo usermod -aG cefiro $USER` y vuelve a iniciar sesión).
- **Linux: no salen los ventiladores de la placa**: `lsmod | grep nct66` tiene que mostrar `nct6687` (no `nct6683`).
  Si falta, instala `nct6687d-dkms-git` y ejecuta `sudo modprobe nct6687`.
- **Las luces no se guardan en la placa**: hace falta OpenRGB 1.x con protocolo 3 o superior (`cefiro-cli lights` muestra
  el protocolo y lo guardado en cada dispositivo).
- **Los ventiladores de una cadena tienen LEDs de más o de menos**: en Iluminación, ajusta con − / + los LEDs de JRAINBOW1/2 (8 por ventilador si van en paralelo).

## Créditos

[LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL 2.0),
[PawnIO](https://pawnio.eu), [OpenRGB](https://openrgb.org) (se usa su servidor SDK; no se incluye),
[WPF-UI](https://github.com/lepoco/wpfui), [LiveCharts2](https://github.com/beto-rodriguez/LiveCharts2),
[CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet), [H.NotifyIcon](https://github.com/HavenDV/H.NotifyIcon),
[NAudio](https://github.com/naudio/NAudio) (MIT) y [Serilog](https://serilog.net) (Apache 2.0).

## Licencia

Código bajo licencia [MIT](LICENSE). Céfiro no incluye OpenRGB ni PawnIO: se instalan aparte y cada uno tiene su propia licencia.
Céfiro no está afiliado a Corsair, MSI, NVIDIA ni AMD; las marcas citadas son de sus respectivos dueños.

> ⚠️ Controlar ventiladores y bombas tiene riesgos. Céfiro aplica límites de seguridad estrictos, pero lo usas bajo tu responsabilidad:
> revisa que la curva de la BIOS sea segura antes de nada.
