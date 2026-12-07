package com.rober.camlink;

import android.util.Base64;

import org.json.JSONObject;

import java.io.BufferedInputStream;
import java.io.BufferedOutputStream;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.net.URLDecoder;
import java.security.MessageDigest;
import java.util.HashMap;
import java.util.Map;

/** Servidor HTTP mínimo: /stream.mjpg, /snapshot.jpg, /caps, /control, /ping. */
public class CamServer {
    private static final String INDEX =
            "<!doctype html><meta charset=\"utf-8\"><title>bobcam</title>"
            + "<body style=\"font-family:sans-serif;background:#0b0f14;color:#e6edf3;padding:24px\">"
            + "<h1 style=\"color:#00d1b2\">bobcam</h1>"
            + "<p>La cámara del móvil está sirviendo vídeo por USB o WiFi.</p>"
            + "<p>Abre <b>bobcam.exe</b> en el ordenador y pulsa Conectar.</p>"
            + "<p>Clave: la que muestra la app bobcam (usuario: bobcam).</p>"
            + "<ul><li><a style=\"color:#00d1b2\" href=\"/stream.mjpg\">stream.mjpg</a></li>"
            + "<li><a style=\"color:#00d1b2\" href=\"/snapshot.jpg\">snapshot.jpg</a></li>"
            + "<li><a style=\"color:#00d1b2\" href=\"/caps\">caps</a></li></ul></body>";

    private final CameraController camera;
    private final Frames frames;
    private final String token;
    private ServerSocket server;
    private volatile boolean running;
    private Thread acceptThread;

    public CamServer(CameraController camera, String token) {
        this.camera = camera;
        this.frames = camera.frames;
        this.token = token;
    }

    public boolean isRunning() { return running; }

    public synchronized void start() throws IOException {
        if (running) return;
        server = new ServerSocket();
        server.setReuseAddress(true);
        server.bind(new InetSocketAddress(CamService.PORT));
        running = true;
        acceptThread = new Thread(new Runnable() {
            public void run() { acceptLoop(); }
        }, "camlink-server");
        acceptThread.setDaemon(true);
        acceptThread.start();
    }

    public synchronized void stop() {
        running = false;
        if (server != null) {
            try { server.close(); } catch (Exception ignored) { }
            server = null;
        }
        frames.closeAll();
    }

    private void acceptLoop() {
        while (running) {
            try {
                final Socket socket = server.accept();
                if (!isPrivateClient(socket)) {
                    try { socket.close(); } catch (Exception ignored) { }
                    continue;
                }
                Thread t = new Thread(new Runnable() {
                    public void run() { handle(socket); }
                }, "camlink-http");
                t.setDaemon(true);
                t.start();
            } catch (Exception e) {
                if (!running) break;
            }
        }
    }

    /** Solo LAN: loopback, RFC1918/link-local o ULA IPv6. */
    private static boolean isPrivateClient(Socket socket) {
        try {
            InetAddress remote = socket.getInetAddress();
            if (remote == null) return false;
            if (remote.isLoopbackAddress() || remote.isSiteLocalAddress()
                    || remote.isLinkLocalAddress()) {
                return true;
            }
            byte[] address = remote.getAddress();
            return address.length == 16 && (address[0] & 0xfe) == 0xfc;
        } catch (Exception ignored) {
            return false;
        }
    }

    private boolean authorized(String head) {
        for (String line : head.split("\r\n")) {
            if (!line.regionMatches(true, 0, "Authorization:", 0, 14)) continue;
            String value = line.substring(14).trim();
            if (!value.regionMatches(true, 0, "Basic ", 0, 6)) return false;
            try {
                String credentials = new String(
                        Base64.decode(value.substring(6).trim(), Base64.DEFAULT), "UTF-8");
                int colon = credentials.indexOf(':');
                String password = colon >= 0 ? credentials.substring(colon + 1) : credentials;
                return MessageDigest.isEqual(password.getBytes("UTF-8"), token.getBytes("UTF-8"));
            } catch (Exception ignored) {
                return false;
            }
        }
        return false;
    }

    private static void sendUnauthorized(OutputStream out) throws IOException {
        String head = "HTTP/1.1 401 Unauthorized\r\n"
                + "WWW-Authenticate: Basic realm=\"bobcam\"\r\n"
                + "Content-Length: 0\r\n"
                + "Connection: close\r\n\r\n";
        out.write(head.getBytes("UTF-8"));
        out.flush();
    }

    private void handle(Socket socket) {
        boolean keepOpen = false;
        try {
            socket.setSoTimeout(10000);
            socket.setTcpNoDelay(true);
            InputStream in = new BufferedInputStream(socket.getInputStream());
            OutputStream out = new BufferedOutputStream(socket.getOutputStream());
            String head = readHead(in);
            if (head.length() == 0) return;
            String first = head.split("\r\n", 2)[0];
            String[] parts = first.split(" ");
            if (parts.length < 2) return;
            String target = parts[1];
            String path;
            String query;
            int qm = target.indexOf('?');
            if (qm >= 0) {
                path = target.substring(0, qm);
                query = target.substring(qm + 1);
            } else {
                path = target;
                query = "";
            }

            // /ping queda abierto para el descubrimiento; el resto exige la clave.
            if (!"/ping".equals(path) && !authorized(head)) {
                sendUnauthorized(out);
                return;
            }

            if ("/ping".equals(path)) {
                byte[] body = ("{\"app\":\"bobcam\",\"version\":1,\"port\":" + CamService.PORT + "}")
                        .getBytes("UTF-8");
                send(out, 200, "application/json", body);
            } else if ("/caps".equals(path)) {
                send(out, 200, "application/json", camera.caps().toString().getBytes("UTF-8"));
            } else if ("/cameras".equals(path)) {
                send(out, 200, "application/json", camera.cameras().toString().getBytes("UTF-8"));
            } else if ("/control".equals(path)) {
                JSONObject result = camera.control(parseQuery(query));
                send(out, 200, "application/json", result.toString().getBytes("UTF-8"));
            } else if ("/snapshot.jpg".equals(path)) {
                byte[] frame = frames.latest();
                if (frame == null) {
                    send(out, 503, "text/plain; charset=utf-8", "Sin imagen todavía".getBytes("UTF-8"));
                } else {
                    send(out, 200, "image/jpeg", frame);
                }
            } else if ("/stream.mjpg".equals(path)) {
                Frames.Client client = frames.add(socket, out);
                if (client == null) {
                    send(out, 503, "text/plain; charset=utf-8",
                            "Demasiados visores conectados".getBytes("UTF-8"));
                    return;
                }
                keepOpen = true;
            } else if ("/".equals(path)) {
                send(out, 200, "text/html; charset=utf-8", INDEX.getBytes("UTF-8"));
            } else {
                send(out, 404, "text/plain; charset=utf-8", "No encontrado".getBytes("UTF-8"));
            }
        } catch (Exception ignored) {
            // conexión cortada o petición inválida
        } finally {
            if (!keepOpen) {
                try { socket.close(); } catch (Exception ignored) { }
            }
        }
    }

    private static void send(OutputStream out, int code, String type, byte[] body) throws IOException {
        String reason = code == 200 ? "OK" : code == 404 ? "Not Found" : code == 503 ? "Service Unavailable" : "Error";
        String head = "HTTP/1.1 " + code + " " + reason + "\r\n"
                + "Content-Type: " + type + "\r\n"
                + "Content-Length: " + body.length + "\r\n"
                + "Cache-Control: no-store\r\n"
                + "Connection: close\r\n\r\n";
        out.write(head.getBytes("UTF-8"));
        out.write(body);
        out.flush();
    }

    private static String readHead(InputStream in) throws IOException {
        ByteArrayOutputStream buf = new ByteArrayOutputStream();
        int state = 0;
        while (buf.size() < 8192) {
            int b = in.read();
            if (b < 0) break;
            buf.write(b);
            if (state == 0 && b == '\r') state = 1;
            else if (state == 1 && b == '\n') state = 2;
            else if (state == 2 && b == '\r') state = 3;
            else if (state == 3 && b == '\n') break;
            else state = 0;
        }
        return buf.toString("UTF-8");
    }

    private static Map<String, String> parseQuery(String query) {
        Map<String, String> map = new HashMap<String, String>();
        if (query == null || query.length() == 0) return map;
        String[] pairs = query.split("&");
        for (String pair : pairs) {
            int eq = pair.indexOf('=');
            try {
                if (eq < 0) {
                    map.put(URLDecoder.decode(pair, "UTF-8"), "");
                } else {
                    map.put(URLDecoder.decode(pair.substring(0, eq), "UTF-8"),
                            URLDecoder.decode(pair.substring(eq + 1), "UTF-8"));
                }
            } catch (Exception ignored) { }
        }
        return map;
    }
}
