# bobcam

Cámara del móvil Android por cable USB o WiFi, sin depuración USB: por cable el móvil usa el anclaje de red USB (RNDIS) y el PC lo detecta solo; por WiFi ambos equipos van en la misma red y el PC se conecta al servidor HTTP del móvil (puerto 4799) con la IP que muestra la app. Incluye visor, control de cámara, grabación y una cámara virtual DirectShow llamada `bobcam` para Discord.

## Descarga

- [bobcam.apk](https://github.com/RobertMaxCode/bobcam/releases/latest/download/bobcam.apk) — app para Android 8.0 o superior.
- [bobcam.exe](https://github.com/RobertMaxCode/bobcam/releases/latest/download/bobcam.exe) — cliente para Windows 10/11 (.NET Framework 4.8).

## Estructura

- `android/`: app Android (Java, Camera2, sin AndroidX).
- `pc/`: cliente Windows en C# 5 / WinForms para .NET Framework 4.8.
- `tests/`: pruebas de integración contra el servidor del móvil.
- `tools/`: enumerador de cámaras DirectShow.

## Requisitos

- Android 8.0 o superior.
- Windows 10/11 con .NET Framework 4.8.
- Para compilar el APK: Android SDK con build-tools 37.0.0 y plataforma android-34.
- Para la cámara virtual: DroidCam instalado (se reutiliza su filtro DirectShow firmado).

## Uso

1. Instala `bobcam.apk` en el móvil y ábrelo.
2. Por cable: activa **Módem USB** y conecta el móvil. Por WiFi: conecta el móvil y el PC a la misma red.
3. Abre `bobcam.exe` en Windows y pulsa **Conectar**. Por cable lo encuentra solo; por WiFi, escribe la IP que muestra la app.

La app móvil mantiene la cámara activa en primer plano y sigue emitiendo con la pantalla apagada.

## Compilar

```sh
bash android/build.sh   # genera android/bobcam.apk
bash pc/build.sh        # genera pc/build/bobcam.exe
```

El build de Android espera un `android/debug.keystore` local (no incluido en el repositorio). Genera uno con `keytool` o ajusta `android/build.sh`.

## Pruebas

Con la app abierta y conexión por USB o WiFi (`BOBCAM_HOST` fuerza una IP):

```sh
BOBCAM_HOST=192.168.1.50 python -m unittest discover -s tests -v
```

## Limitaciones

- La cámara virtual reutiliza el filtro de DroidCam y ofrece 640×480 a 30 fps. Depende de que DroidCam siga instalado.
- Por WiFi, cualquier equipo de la misma red puede ver y controlar la cámara mientras el servidor esté activo; úsalo solo en redes de confianza.
- El ahorro de datos puede bajar la resolución automáticamente para cumplir el límite de kbps.
