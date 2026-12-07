#!/usr/bin/env python3
"""Pruebas de integración de bobcam contra el servidor del móvil.

Requiere que la app esté corriendo con conexión por USB o WiFi. Ejecutar desde
la raíz del proyecto:

    python -m unittest discover -s tests -v

La IP se puede forzar con BOBCAM_HOST y la clave con BOBCAM_TOKEN
(la clave aparece en la pantalla de la app).

Nota: el Galaxy S23 Ultra (y la serie S de Samsung) no expone 60 fps a apps
externas por Camera2; sus rangos normales llegan a 30 y los de alta velocidad
no admiten ImageReader. Las pruebas comprueban que bobcam anuncia solo lo que
el móvil soporta, entrega el FPS máximo real y que el ahorro de datos reduce
el caudal. En un móvil que sí anuncie 60, se prueba también ese modo.
"""
import base64
import json
import os
import socket
import time
import unittest
import urllib.error
import urllib.request

PORT = 4799
DEFAULT_HOSTS = ["10.41.122.240", "192.168.42.129", "192.168.42.1", "127.0.0.1"]


def auth_value(token=None):
    key = os.environ.get("BOBCAM_TOKEN", "") if token is None else token
    if not key:
        return ""
    return "Basic " + base64.b64encode(("bobcam:" + key).encode("utf-8")).decode("ascii")


def http_get(host, path, timeout=8, auth=True, token=None):
    url = "http://%s:%d%s" % (host, PORT, path)
    headers = {}
    if auth:
        value = auth_value(token)
        if value:
            headers["Authorization"] = value
    request = urllib.request.Request(url, headers=headers)
    with urllib.request.urlopen(request, timeout=timeout) as response:
        return response.read().decode("utf-8")


def find_host():
    env = os.environ.get("BOBCAM_HOST")
    hosts = [env] if env else []
    hosts += [host for host in DEFAULT_HOSTS if host not in hosts]
    for host in hosts:
        try:
            body = http_get(host, "/ping", timeout=2)
            if "bobcam" in body:
                return host
        except Exception:
            continue
    raise RuntimeError(
        "No se encontró bobcam; activa el anclaje USB o define BOBCAM_HOST con la IP WiFi")


class BobcamStreamTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.host = find_host()
        cls.control("fps=60&auto=1&target_kbps=8000&exp=auto&size=1280x720")

    @classmethod
    def control(cls, query):
        body = http_get(cls.host, "/control?" + query, timeout=20)
        return json.loads(body)

    @classmethod
    def caps(cls):
        return json.loads(http_get(cls.host, "/caps"))

    def measure_stream(self, seconds):
        start = time.monotonic()
        sock = socket.create_connection((self.host, PORT), timeout=4)
        value = auth_value()
        auth_head = ("Authorization: %s\r\n" % value) if value else ""
        request = ("GET /stream.mjpg HTTP/1.1\r\nHost: %s:%d\r\n%sConnection: close\r\n\r\n"
                   % (self.host, PORT, auth_head)).encode("ascii")
        sock.sendall(request)
        sock.settimeout(0.5)
        frames = 0
        received = 0
        tail = b""
        while time.monotonic() - start < seconds:
            try:
                chunk = sock.recv(65536)
            except socket.timeout:
                continue
            except OSError:
                break
            if not chunk:
                break
            received += len(chunk)
            data = tail + chunk
            frames += data.count(b"--frame")
            tail = data[-6:]
        elapsed = max(time.monotonic() - start, 0.001)
        sock.close()
        return frames / elapsed, received * 8.0 / elapsed / 1000.0

    def test_00_ping_is_public_and_the_rest_requires_the_token(self):
        if not os.environ.get("BOBCAM_TOKEN"):
            self.skipTest("BOBCAM_TOKEN no definido")
        self.assertIn("bobcam", http_get(self.host, "/ping", auth=False),
                      "/ping debe seguir abierto para el descubrimiento")
        with self.assertRaises(urllib.error.HTTPError) as ctx:
            http_get(self.host, "/caps", auth=False)
        self.assertEqual(ctx.exception.code, 401)
        with self.assertRaises(urllib.error.HTTPError) as ctx:
            http_get(self.host, "/caps", token="clave-incorrecta")
        self.assertEqual(ctx.exception.code, 401)

    def test_01_fps_capabilities_are_honest_and_saving_defaults(self):
        caps = self.caps()
        self.assertIn("fpsOptions", caps, "El servidor debe anunciar las opciones de FPS")
        self.assertIn(30, caps["fpsOptions"], "El móvil debe ofrecer 30 fps")
        self.assertIn(caps["fps"], caps["fpsOptions"],
                      "El FPS activo debe estar entre los anunciados")

        requested = self.control("fps=60")
        if 60 in caps["fpsOptions"]:
            self.assertEqual(requested["fps"], 60,
                             "Si el móvil anuncia 60 fps, deben aplicarse")
            self.assertIn(60, requested["fpsOptions"])
        else:
            # No se puede fingir 60 fps: el móvil no lo expone a apps externas.
            self.assertEqual(requested["fps"], caps["fps"])
            self.assertNotIn(60, requested["fpsOptions"])
            if requested.get("fpsNote"):
                self.assertIn("60 fps", requested["fpsNote"])

        caps = self.control("auto=1&target_kbps=8000&exp=auto")
        self.assertTrue(caps.get("qualityAuto"),
                        "El ahorro de datos debe estar disponible")
        self.assertEqual(int(caps.get("targetKbps", 0)), 8000)

    def test_02_stream_reaches_supported_fps(self):
        caps = self.control("fps=60&size=1280x720&auto=1&target_kbps=8000&exp=auto&resize=0")
        supported = float(caps["fps"])
        time.sleep(3.0)
        fps, kbps = self.measure_stream(2.5)
        self.assertGreaterEqual(
            fps, supported * 0.9,
            "Se esperaban ~%.0f fps y llegaron %.1f fps (%.0f kbps)"
            % (supported, fps, kbps))

    def test_03_saving_mode_reduces_bandwidth_and_can_cap_it(self):
        # Base de calidad alta para comparar en la misma escena.
        self.control("auto=0&quality=80&size=1280x720&fps=30&resize=0")
        time.sleep(1.5)
        _, baseline_kbps = self.measure_stream(2.0)

        caps = self.control("auto=1&target_kbps=8000&exp=auto&size=1280x720&fps=30&resize=0")
        time.sleep(4.5)
        caps = self.caps()
        self.assertTrue(caps.get("qualityAuto"))
        self.assertEqual(int(caps.get("targetKbps", 0)), 8000)
        _, saved_kbps = self.measure_stream(2.0)
        if baseline_kbps > 9000.0:
            self.assertLessEqual(
                saved_kbps, baseline_kbps * 0.8,
                "El ahorro debe reducir claramente el caudal: base %.0f -> auto %.0f kbps"
                % (baseline_kbps, saved_kbps))

        # A 640x480 el JPEG sí puede cumplir el objetivo de 8 Mbps.
        self.control("auto=1&target_kbps=8000&exp=auto&size=640x480&fps=30&resize=0")
        time.sleep(3.5)
        fps, capped_kbps = self.measure_stream(2.5)
        self.assertLessEqual(
            capped_kbps, 9500.0,
            "El límite de 8000 kbps no se respetó a 640x480: %.0f kbps" % capped_kbps)

    def test_04_manual_quality_mode(self):
        caps = self.control("auto=0&quality=60")
        self.assertIs(caps.get("qualityAuto"), False)
        self.assertEqual(int(caps.get("quality", 0)), 60)

    def test_05_all_cameras_are_listed_and_switchable(self):
        caps = self.caps()
        cameras = caps.get("cameras") or []
        self.assertGreaterEqual(len(cameras), 2, "El móvil debe exponer sus cámaras")
        ids = [str(camera.get("id")) for camera in cameras
               if isinstance(camera, dict) and camera.get("id") is not None]
        self.assertIn(str(caps.get("cameraId")), ids,
                      "La cámara activa debe estar en la lista")
        for camera_id in ids:
            switched = self.control("camera=" + camera_id)
            self.assertEqual(str(switched.get("cameraId")), camera_id,
                             "No se pudo cambiar a la cámara " + camera_id)
            self.assertIsNone(switched.get("error"),
                              "Error al abrir la cámara " + camera_id)

    def test_06_saving_mode_auto_lowers_resolution(self):
        # 1 Mbps no se alcanza a 720p ni con calidad mínima, sea cual sea la escena.
        caps = self.control(
            "fps=30&auto=1&target_kbps=1000&size=1280x720&camera=0&exp=auto&resize=1")
        self.assertEqual(caps.get("size"), "1280x720")
        self.assertEqual(str(caps.get("cameraId")), "0")
        time.sleep(12.0)
        caps = self.caps()
        self.assertTrue(caps.get("qualityAuto"))
        self.assertNotEqual(
            caps.get("size"), "1280x720",
            "El ahorro debe bajar la resolución cuando 720p no cumple el objetivo")
        fps, kbps = self.measure_stream(2.5)
        self.assertLessEqual(
            kbps, 8000.0,
            "Tras ajustar la resolución el caudal debe bajar: %.0f kbps a %.1f fps"
            % (kbps, fps))

    @classmethod
    def tearDownClass(cls):
        # Deja el equipo razonable: ahorro a 8 Mbps, 720p, cámara trasera.
        try:
            cls.control("fps=60&auto=1&target_kbps=8000&exp=auto&size=1280x720&camera=back&resize=1")
        except Exception:
            pass


if __name__ == "__main__":
    unittest.main(verbosity=2)
