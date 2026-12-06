# bobcam

Cámara del móvil Android por cable USB, sin depuración USB y sin WiFi: el móvil usa el anclaje de red USB (RNDIS) y el PC se conecta a su servidor HTTP en el puerto 4799. Incluye visor, control de cámara, grabación y una cámara virtual DirectShow llamada `bobcam` para Discord.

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
2. Activa **Módem USB** en el móvil y conéctalo por cable.
3. Abre `bobcam.exe` en Windows y pulsa **Conectar**.
4. En Discord: **Ajustes › Voz y vídeo › Cámara › bobcam** (reinicia Discord si no aparece).

La app móvil mantiene la cámara activa en primer plano y sigue emitiendo con la pantalla apagada.

## Compilar

```sh
bash android/build.sh   # genera android/bobcam.apk
bash pc/build.sh        # genera pc/build/bobcam.exe
```

El build de Android espera un `android/debug.keystore` local (no incluido en el repositorio). Genera uno con `keytool` o ajusta `android/build.sh`.

## Pruebas

Con la app abierta y el anclaje USB activo:

```sh
python -m unittest discover -s tests -v
```

## Limitaciones

- En el Galaxy S23 Ultra las cuatro cámaras solo anuncian 30 fps a apps externas; los modos de alta velocidad de Camera2 no admiten `ImageReader` y Samsung los bloquea. La app no falsea 60 fps.
- La cámara virtual reutiliza el filtro de DroidCam y ofrece 640×480 a 30 fps. Depende de que DroidCam siga instalado.
- El servidor rechaza conexiones que no lleguen por USB o loopback, aunque escucha en todas las interfaces.
- El ahorro de datos puede bajar la resolución automáticamente para cumplir el límite de kbps.
